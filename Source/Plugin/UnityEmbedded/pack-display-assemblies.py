"""Store compiled Unity display assemblies, reusing their unchanged font bytes."""
import argparse
from hashlib import sha256
import json
from pathlib import Path
from zipfile import ZIP_DEFLATED, ZipFile

parser = argparse.ArgumentParser()
parser.add_argument("build", type=Path, help="Directory with Mono, Mono6, and IL2CPP compiler output")
args = parser.parse_args()
root = Path(__file__).resolve().parent
plugin = "BepInEx/plugins/FusionUnityEmbedded/FusionUnityEmbedded.dll"
archives = {"Mono": ["UnityEmbeddedMono64.zip", "UnityEmbeddedMono32.zip"],
            "Mono6": ["UnityEmbeddedMono6.zip"], "IL2CPP": ["UnityEmbeddedIl2Cpp64.zip", "UnityEmbeddedIl2Cpp32.zip"]}

def common_length(a, b):
    low, high = 0, min(len(a), len(b))
    while low < high:
        mid = (low + high + 1) // 2
        if a[:mid] == b[:mid]:
            low = mid
        else:
            high = mid - 1
    return low

anchor = (root / "FontAssets/page-01.sdf.gz").read_bytes()
destination = root / "DisplayAssemblies.zip"
temporary = destination.with_suffix(".tmp")
manifest = []
with ZipFile(temporary, "w", ZIP_DEFLATED) as update:
    for runtime, names in archives.items():
        with ZipFile(root / "Resources" / names[0]) as package:
            old = package.read(plugin)
        new = (args.build / runtime / "FusionUnityEmbedded.dll").read_bytes()
        i, j = old.index(anchor), new.index(anchor)
        left = common_length(old[:i][::-1], new[:j][::-1])
        right = common_length(memoryview(old)[i:], memoryview(new)[j:])
        head, tail = new[:j-left], new[j+right:]
        assert head + old[i-left:i+right] + tail == new
        update.writestr(runtime + "/head.bin", head)
        update.writestr(runtime + "/tail.bin", tail)
        manifest.append(dict(runtime=runtime, archives=names, offset=i-left, count=left+right,
                             original=sha256(old).hexdigest(), compiled=sha256(new).hexdigest()))
    update.writestr("assemblies.json", json.dumps(manifest, indent=2))
temporary.replace(destination)
