"""Summarize shader uploads by the number of sessions in which they were seen."""

import argparse
import csv
import sys
from collections import Counter
from pathlib import Path


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("usage_directory", type=Path, help="Player's Logs/ShaderUsage directory")
    parser.add_argument("--shader", help="Filter by exact shader name")
    args = parser.parse_args()

    files = sorted(args.usage_directory.glob("*.tsv"))
    if not files:
        parser.error(f"No session TSV files in {args.usage_directory}")

    fields = ("BuildGuid", "GraphicsApi", "LaunchPreset", "Shader", "Pass", "Stage", "Keywords")
    sessions = Counter()
    for path in files:
        with path.open(encoding="utf-8-sig", newline="") as stream:
            reader = csv.DictReader(stream, delimiter="\t", quoting=csv.QUOTE_NONE)
            if reader.fieldnames != list(fields):
                parser.error(f"Unexpected header in {path}")
            variants = {
                tuple(row[field] for field in fields)
                for row in reader
                if args.shader is None or row["Shader"] == args.shader
            }
            sessions.update(variants)

    writer = csv.writer(sys.stdout, delimiter="\t", lineterminator="\n")
    writer.writerow((*fields, "SessionsSeen"))
    for variant, count in sorted(sessions.items()):
        writer.writerow((*variant, count))


if __name__ == "__main__":
    main()
