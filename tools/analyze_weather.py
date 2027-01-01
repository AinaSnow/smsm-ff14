"""Summarize SMSM r18 probe CSV. Python 3.10+, standard library only."""
import argparse
import csv
import math

from pathlib import Path


def windows(rows, settle=15.0, minimum=60.0):
    """A fixed transition tuple is a candidate plateau, not proof of stable weather."""
    previous = None
    start = None
    values = []
    for row in rows:
        t, rain = float(row["seconds"]), float(row["rainRaw"])
        key = (int(row["territory"]), int(row["weather"]))
        transition = tuple(float(row[k]) for k in ("activeTime", "currentTime", "progress"))
        if not all(map(math.isfinite, (t, rain, *transition))):
            raise ValueError("non-finite sample")
        if (previous is None or int(row["segmentStart"]) or key != previous[1]
                or not 0 < t - previous[0] <= 1 or transition != previous[2]):
            if values and values[-1][0] - values[0][0] >= minimum:
                yield previous[1], previous[2], values
            values = []
            start = t
        if t - start >= settle:
            values.append((t, rain))
        previous = t, key, transition
    if values and values[-1][0] - values[0][0] >= minimum:
        yield previous[1], previous[2], values


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("csv", type=Path)
    args = parser.parse_args()
    with args.csv.open(encoding="utf-8-sig", newline="") as f:
        groups = list(windows(csv.DictReader(f)))
    if not groups:
        print("Insufficient data: need 15 s settling + 60 s with unchanged transition fields.")
    for (zone, weather), transition, samples in groups:
        raw = [v for _, v in samples]
        print(f"zone={zone} weather={weather} transition={transition} "
              f"seconds={samples[0][0]:.2f}..{samples[-1][0]:.2f} n={len(raw)} "
              f"raw={min(raw)}..{max(raw)} span={max(raw)-min(raw):.8g} distinct={len(set(raw))}")


if __name__ == "__main__":
    main()
