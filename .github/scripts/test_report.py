#!/usr/bin/env python3
"""Writes the results and the coverage of a Unity test run as sections of the pull request's CI report."""

# Every section is a folder named ci-report-* with a report.md: the title, a one-line summary, then the details. The
# "CI report" workflow collects the uploaded folders of all runs.

import argparse
import json
import os
import sys
import xml.etree.ElementTree as ET
from pathlib import Path

MAX_FAILED = 30
MAX_MESSAGE = 300
MAX_CLASSES = 10


def write(out, key, title, summary, details):
    """Writes one section of the report, and adds it to the job summary."""
    folder = Path(out) / f"ci-report-{key}"
    folder.mkdir(parents=True, exist_ok=True)
    (folder / "report.md").write_text("\n".join([title, summary, details, ""]), encoding="utf-8")
    if os.environ.get("GITHUB_STEP_SUMMARY"):
        with open(os.environ["GITHUB_STEP_SUMMARY"], "a", encoding="utf-8") as file:
            file.write(f"### {title}\n\n{summary}\n\n{details}\n\n")
    print(f"{title}: {summary}")


def report_tests(results, key, title, out):
    """Reports how many tests passed, and each failed one with the start of its message. Returns whether any test ran."""
    counts = {"passed": 0, "failed": 0, "skipped": 0}
    seconds, failed = 0.0, []
    files = sorted(Path(results).glob("*-results.xml"))
    for file in files:
        run = ET.parse(file).getroot()
        for name in counts:
            counts[name] += int(run.get(name, 0))
        seconds += float(run.get("duration", 0))
        for case in run.iter("test-case"):
            if case.get("result") == "Failed":
                message = " ".join((case.findtext("failure/message") or "").split())
                failed.append(f"- `{case.get('fullname')}`: {message[:MAX_MESSAGE]}")
    if not files or not sum(counts.values()):
        write(out, key, title, "No test results", "Unity ended before it ran a test. The log of the job tells why.")
        print(f"::error title={title}::Unity ran no test.")
        return False
    details = "\n".join(failed[:MAX_FAILED]) or f"They took {seconds / 60:.1f} minutes."
    if len(failed) > MAX_FAILED:
        details += f"\n- and {len(failed) - MAX_FAILED} more"
    write(out, key, title, ", ".join(f"{count} {name}" for name, count in counts.items()), details)
    return True


def report_coverage(file, minimum, out):
    """Reports the line coverage and the classes with the most lines no test runs. Returns whether it is high enough."""
    data = json.loads(Path(file).read_text(encoding="utf-8-sig"))
    percent = data["summary"]["linecoverage"]
    classes = [entry for assembly in data["coverage"]["assemblies"] for entry in assembly["classesinassembly"]]
    classes.sort(key=lambda entry: entry["coveredlines"] - entry["coverablelines"])
    rows = ["| Classes with the most lines no test runs | Line coverage | Lines |", "| --- | --- | --- |"]
    for entry in classes[:MAX_CLASSES]:
        name = entry["name"].replace("Plugins.CountlySDK.", "")
        rows.append(f"| {name} | {entry['coverage']}% | {entry['coverablelines'] - entry['coveredlines']} |")
    write(out, "coverage", "Coverage", f"Line coverage {percent}%", "\n".join(rows))
    if percent < minimum:
        print(f"::error title=Coverage::Line coverage is {percent}%, and it has to be at least {minimum}%. Add tests for the new code.")
    return percent >= minimum


def main():
    """Writes the sections, and exits non-zero when no test ran or the coverage is too low."""
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--results", required=True, help="folder with the NUnit result files of Unity")
    parser.add_argument("--key", default="tests", help="name of the test section's folder, after ci-report-")
    parser.add_argument("--title", default="Tests", help="title of the test section")
    parser.add_argument("--coverage", help="Summary.json of the coverage report")
    parser.add_argument("--minimum-coverage", type=float, default=0, help="line coverage in percent below which to fail")
    parser.add_argument("--out", required=True, help="folder to write the sections to")
    args = parser.parse_args()

    good = report_tests(args.results, args.key, args.title, args.out)
    if args.coverage and Path(args.coverage).is_file():
        good = report_coverage(args.coverage, args.minimum_coverage, args.out) and good
    if not good:
        sys.exit(1)


if __name__ == "__main__":
    main()
