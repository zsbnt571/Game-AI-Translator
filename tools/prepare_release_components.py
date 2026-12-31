"""Prepare portable build inputs for Fusion-owned binaries with diagnostic paths."""
import argparse
import hashlib
import io
import json
from pathlib import Path, PureWindowsPath
import re
import struct
import zipfile


NATIVE = (
    "NativeBridge/Payload/FusionUnityNative.dll",
    "WolfBridge/Payload/FusionWolf.dll",
    "WolfBridge/Payload/FusionWolfLaunch.exe",
)
MANAGED = (
    "Plugin/UnityEmbedded/Resources/UnityEmbeddedIl2Cpp32.zip",
    "Plugin/UnityEmbedded/Resources/UnityEmbeddedIl2Cpp64.zip",
    "Plugin/UnityEmbedded/Resources/UnityEmbeddedMono6.zip",
)


def sha(data):
    return hashlib.sha256(data).hexdigest()


def changed_ranges(before, after):
    if len(before) != len(after):
        raise ValueError("A component changed length")
    ranges = []
    for index, (old, new) in enumerate(zip(before, after)):
        if old != new:
            if ranges and ranges[-1][1] == index:
                ranges[-1][1] += 1
            else:
                ranges.append([index, index + 1])
    return ranges


def sections(data):
    pe = struct.unpack_from("<I", data, 60)[0]
    if data[:2] != b"MZ" or data[pe:pe + 4] != b"PE\0\0":
        raise ValueError("Invalid PE input")
    count = struct.unpack_from("<H", data, pe + 6)[0]
    optional = pe + 24
    plus = struct.unpack_from("<H", data, optional)[0] == 0x20B
    directory = optional + (112 if plus else 96)
    if struct.unpack_from("<II", data, directory + 4 * 8)[1]:
        raise ValueError("Cannot alter a signed PE image")
    start = optional + struct.unpack_from("<H", data, pe + 20)[0]
    result = {}
    for index in range(count):
        header = start + index * 40
        name = data[header:header + 8].rstrip(b"\0").decode("ascii")
        length, offset = struct.unpack_from("<II", data, header + 16)
        result[name] = (offset, offset + length)
    return result, directory, start, count


def diagnostic_fields(data, managed):
    sec, directory, start, count = sections(data)
    if managed:
        # Read CodeView only via the PE debug directory. Preserve its GUID and age.
        rva, size = struct.unpack_from("<II", data, directory + 6 * 8)
        for index in range(count):
            virtual_size, address, raw_size, raw = struct.unpack_from("<IIII", data, start + index * 40 + 8)
            if address <= rva < address + max(virtual_size, raw_size):
                table = raw + rva - address
                break
        else:
            raise ValueError("Missing managed debug directory")
        for entry in range(table, table + size, 28):
            kind, length, _, offset = struct.unpack_from("<IIII", data, entry + 12)
            if kind != 2 or data[offset:offset + 4] != b"RSDS":
                continue
            pos = offset + 24
            end = data.index(0, pos, offset + length)
            name = data[pos:end].decode("utf-8")
            if PureWindowsPath(name).is_absolute() and name.lower().endswith(".pdb"):
                yield pos, end, "utf-8", PureWindowsPath(name).name, "CodeView PDB path"
    else:
        # These native release binaries retain the JSON header name used by assertion diagnostics.
        lo, hi = sec[".rdata"]
        for match in re.finditer(rb"[A-Za-z]\x00:\x00[\\/]\x00", data[lo:hi]):
            pos = lo + match.start()
            end = pos
            while end + 2 <= hi and data[end:end + 2] != b"\0\0":
                end += 2
            name = data[pos:end].decode("utf-16le", errors="replace")
            if PureWindowsPath(name).name.casefold() == "json.hpp":
                yield pos, end, "utf-16le", "json.hpp", "C++ assertion header path"


def portable_image(original, managed):
    result = bytearray(original)
    fields = list(diagnostic_fields(original, managed))
    for start, end, encoding, basename, reason in fields:
        length = (end - start) // (2 if encoding == "utf-16le" else 1)
        prefix = "build/"
        neutral = prefix + "_" * (length - len(prefix) - len(basename) - 1) + "/" + basename
        value = neutral.encode(encoding)
        if len(value) != end - start:
            raise ValueError("Path is too short for same-length substitution")
        result[start:end] = value
    result = bytes(result)
    differences = changed_ranges(original, result)
    for a, b in differences:
        if not any(start <= a < b <= end for start, end, *_ in fields):
            raise ValueError("Non-diagnostic bytes changed")
    return result, dict(bytes=len(original), before=sha(original), after=sha(result),
                        fields=[dict(start=a, endExclusive=b, kind=kind) for a, b, _, _, kind in fields],
                        changedRanges=differences)


def portable_archive(original):
    with zipfile.ZipFile(io.BytesIO(original)) as archive:
        matches = [name for name in archive.namelist() if name.split("/")[-1] == "FusionUnityEmbedded.dll"]
        if len(matches) != 1:
            raise ValueError("Expected exactly one Fusion-owned managed component")
        name = matches[0]
        component, receipt = portable_image(archive.read(name), True)
        receipt["member"] = name
        if not receipt["changedRanges"]:
            return original, receipt
        result = io.BytesIO()
        with zipfile.ZipFile(result, "w") as output:
            output.comment = archive.comment
            for entry in archive.infolist():
                output.writestr(entry, component if entry.filename == name else archive.read(entry.filename))
        data = result.getvalue()
    with zipfile.ZipFile(io.BytesIO(original)) as old, zipfile.ZipFile(io.BytesIO(data)) as new:
        if old.namelist() != new.namelist() or any(
                old.read(n) != new.read(n) for n in old.namelist() if n != name):
            raise ValueError("An unrelated ZIP member changed")
    return data, receipt


PACKAGE_HELPERS = (
    "adapters/yukar/FusionYukarBridge.exe",
    "tools/cover-capture/FusionCoverCapture.dll",
    "tools/unreal-catalog/FusionUnrealCatalog.dll",
)


REFERENCE_PATHS = ("AssetRipper.CIL.dll", "AssetRipper.Primitives.dll")
REFERENCE_DIRECTORY = "UnitySchema/References/"
RUNTIME_PAYLOADS = {
    "UnrealBridge/UnrealRuntime.zip": {"FusionSlate.dll": False},
    "Plugin/UnityEmbedded/Resources/UnityEmbeddedIl2Cpp32.zip": {
        name: True for name in REFERENCE_PATHS
    },
    "Plugin/UnityEmbedded/Resources/UnityEmbeddedIl2Cpp64.zip": {
        name: True for name in REFERENCE_PATHS
    },
}


def portable_payload(original, members):
    """Normalize only known diagnostic fields, including nested runtime copies."""
    records = {}
    result = io.BytesIO()
    with zipfile.ZipFile(io.BytesIO(original)) as source, zipfile.ZipFile(result, "w") as output:
        output.comment = source.comment
        for entry in source.infolist():
            name = PureWindowsPath(entry.filename).name
            data = source.read(entry)
            if name in members:
                if name in records:
                    raise ValueError("Ambiguous runtime payload")
                data, records[name] = portable_image(data, members[name])
            output.writestr(entry, data)
    if members.keys() != records.keys():
        raise ValueError("Missing runtime payload")
    with zipfile.ZipFile(io.BytesIO(original)) as a, zipfile.ZipFile(result) as b:
        if a.namelist() != b.namelist() or any(
                a.read(n) != b.read(n) for n in a.namelist() if PureWindowsPath(n).name not in members):
            raise ValueError("Unrelated component changed")
    return result.getvalue(), records


def normalize_public_inputs(source, output):
    """Stage already prepared component inputs without changing vendor originals."""
    if output.resolve() == source.resolve() or output.resolve().is_relative_to(source.resolve()):
        raise ValueError("Use a separate staging directory")
    report = {}
    for rel, members in RUNTIME_PAYLOADS.items():
        prepared = output / rel if rel in MANAGED and (output / rel).is_file() else source / rel
        data, record = portable_payload(prepared.read_bytes(), members)
        target = output / rel
        target.parent.mkdir(parents=True, exist_ok=True)
        target.write_bytes(data)
        report[rel] = record
    for name in REFERENCE_PATHS:
        rel = REFERENCE_DIRECTORY + name
        data, record = portable_image((source / rel).read_bytes(), True)
        target = output / rel
        target.parent.mkdir(parents=True, exist_ok=True)
        target.write_bytes(data)
        report[rel] = record
    return report


def prepare_package_helpers(previous, payload):
    """Replace only CodeView paths in packaged helper and reference copies."""
    records = {}
    # These unsigned libraries also appear in the source references and IL2CPP payload.
    references = tuple("tools/unity-schema/" + n for n in REFERENCE_PATHS)
    for relative in (*PACKAGE_HELPERS, *references):
        source = previous / relative
        target = payload / relative
        if target.samefile(source):
            raise ValueError("The helper output must be independent of the reference installation")
        clean, record = portable_image(source.read_bytes(), True)
        target.write_bytes(clean)
        records[relative] = record
    return records


def prepare(source, output, previous=None):
    source = source.resolve()
    output = output.resolve()
    if output.is_relative_to(source) or (previous and output.is_relative_to(previous.resolve())):
        raise ValueError("Prepare in a separate build directory")
    output.mkdir(parents=True, exist_ok=False)
    report = {}
    for rel in (*NATIVE, *MANAGED):
        path = source / rel
        # Local upgrades use the adapter actually deployed with the reference release.
        if previous and rel.startswith("WolfBridge/"):
            path = previous / "adapters/wolf" / path.name
        original = path.read_bytes()
        clean, record = portable_archive(original) if rel in MANAGED else portable_image(original, False)
        target = output / rel
        target.parent.mkdir(exist_ok=True, parents=True)
        target.write_bytes(clean)
        record.update(inputSha256=sha(original), outputSha256=sha(clean))
        report[rel] = record
    if all((source / rel).is_file() for rel in RUNTIME_PAYLOADS):
        report["publicDiagnostics"] = normalize_public_inputs(source, output)
        for rel in RUNTIME_PAYLOADS.keys() & report.keys():
            report[rel]["outputSha256"] = sha((output / rel).read_bytes())
    (output / "component-verification.json").write_text(json.dumps(report, indent=2), encoding="utf-8")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("source", type=Path)
    parser.add_argument("output", type=Path)
    parser.add_argument("--previous", type=Path)
    args = parser.parse_args()
    prepare(args.source, args.output, args.previous)
