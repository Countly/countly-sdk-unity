#!/usr/bin/env python3
"""Waits for the workflows that the push of a commit to staging started, and fails when one of them did not pass."""

import json
import subprocess
import sys
import time

# A workflow that GitHub did not start can only be noticed by its name. Other workflows of the commit count as well.
EXPECTED = [
    "Build and Test",
    "CodeQL",
    "Dependency security",
    "Package",
    "Operating systems",
    "Repository checks",
    "Unity versions",
    "Update from the last release",
]
RUNNING = "running"
PASSED = "success"
# The tests on a Mac can wait long until one is free
MINUTES = 150


def read_results(commit):
    """Returns the result of every workflow of the commit by its name. Without an answer from GitHub, all are running."""
    query = f"repos/{{owner}}/{{repo}}/actions/runs?head_sha={commit}&event=push&branch=staging&per_page=100"
    answer = subprocess.run(["gh", "api", query], check=False, stdout=subprocess.PIPE, encoding="utf-8")
    if answer.returncode != 0:
        return dict.fromkeys(EXPECTED, RUNNING)
    results = dict.fromkeys(EXPECTED, "not started")
    # GitHub lists the newest run first.
    for run in reversed(json.loads(answer.stdout)["workflow_runs"]):
        results[run["name"]] = run["conclusion"] or RUNNING
    return results


def main():
    """Reads the results once a minute until every workflow has ended."""
    if len(sys.argv) != 2:
        sys.exit("Usage: wait_for_checks.py <commit>")
    for _ in range(MINUTES):
        results = read_results(sys.argv[1])
        print(", ".join(f"{name}: {result}" for name, result in results.items()), flush=True)
        if RUNNING not in results.values():
            break
        time.sleep(60)
    missing = [f"{name} ({result})" for name, result in results.items() if result != PASSED]
    if missing:
        sys.exit(f"::error::No release, as these checks of staging did not pass: {', '.join(missing)}. "
                 "Start them again, and then this job.")


if __name__ == "__main__":
    main()
