"""Add reproducible text fixtures alongside the existing document benchmark."""

import argparse
from pathlib import Path


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("root", type=Path, help="Existing benchmark data directory")
    parser.add_argument("--mib-per-file", type=int, default=32)
    options = parser.parse_args()
    if not options.root.is_dir() or options.mib_per_file < 1:
        parser.error("root must exist and --mib-per-file must be positive")

    destination = options.root / "text-benchmark"
    destination.mkdir()
    target = "DIRTRAIL_BENCH_TARGET_2026"
    limit = options.mib_per_file * 1024 * 1024
    for index in range(16):
        csv = index % 2 == 0
        path = destination / f"sample-{index:02d}.{'csv' if csv else 'txt'}"
        line = (f'{index},検証データ,{"a" * 96}\r\n' if csv
                else f'{index} 検証データ {"a" * 96}\r\n').encode()
        block = line * (65536 // len(line))
        with path.open("xb") as stream:
            if csv:
                stream.write(b"id,label,value\r\n")
            while stream.tell() + len(block) <= limit:
                stream.write(block)
            if index % 4 < 2:
                stream.write(line.replace(b"a" * 96, target.encode()))
    print(f"Created 16 files under {destination} (8 expected text hits).")


if __name__ == "__main__":
    main()
