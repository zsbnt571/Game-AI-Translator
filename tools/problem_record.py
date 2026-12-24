"""Print a Fusion local problem record as a single page."""
import argparse
import json
from datetime import datetime
from pathlib import Path

def stamp(ms):
    return datetime.fromtimestamp(ms / 1000).isoformat(timespec="milliseconds") if ms else "—"

def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("record", type=Path, help="record directory or record.json")
    path = parser.parse_args().record
    data = json.loads((path / "record.json" if path.is_dir() else path).read_text("utf-8-sig"))
    record = data["record"]
    print(stamp(record["time"]), record["reason"], record["speaker"])
    print(" | ".join(f"{k}={v}" for k, v in record["metadata"].items()))
    print("Screenshot", data.get("screenshot") or "—")
    for line in record["lines"] + ([record["trigger"]] if record.get("trigger") else []):
        print(line["text"])
        print("  ", " ".join(f"{k}={stamp(line[k])}" for k in ("seen","finished","sent","reply","validated","painted")))
        print("  ", " ".join(f"{k}={line[k]}" for k in ("attempts","accepted","cache","catalog","ahead")))
    for event in data["before"] + data["after"]:
        print(stamp(event["time"]), event["kind"], event["text"])

if __name__ == "__main__":
    main()
