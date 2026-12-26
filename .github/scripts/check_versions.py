#!/usr/bin/env python3
"""Fails the build when the version the SDK reports is not the newest release in CHANGELOG.md."""

# Both are written by hand, and no build notices a forgotten one: the app then reports a wrong sdk_version to the server.
# The first CHANGELOG.md heading is "## XX.XX.XX" while the next release is not decided. The SDK still reports the
# release before it then. With --release, as the Release workflow runs it, the first heading must be a version.

import re
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
CONSTANTS = "Assets/Countly/Plugins/CountlySDK/Helpers/Constants.cs"
CHANGELOG = "CHANGELOG.md"
UNRELEASED = "XX.XX.XX"


def main():
    """Compares both versions, prints them, and exits non-zero when they disagree."""
    constant = re.search(r'\bSdkVersion\s*=\s*"([^"]+)"', (ROOT / CONSTANTS).read_text(encoding="utf-8-sig"))
    headings = re.findall(r"^## (\S+)\s*$", (ROOT / CHANGELOG).read_text(encoding="utf-8-sig"), re.MULTILINE)
    if not constant or not headings:
        sys.exit(f"::error::could not find SdkVersion in {CONSTANTS} or a version heading in {CHANGELOG}")

    released = next((heading for heading in headings if heading != UNRELEASED), None)
    print(f"SdkVersion {constant.group(1)}, newest release in {CHANGELOG} {released}, first heading {headings[0]}")
    if constant.group(1) != released:
        sys.exit(f"::error file={CONSTANTS}::SdkVersion is {constant.group(1)}, but {CHANGELOG} says {released}")
    if "--release" in sys.argv[1:] and headings[0] == UNRELEASED:
        sys.exit(f"::error file={CHANGELOG}::the first heading is {UNRELEASED}, so there is no version to release")
    if UNRELEASED in headings[1:]:
        sys.exit(f"::error file={CHANGELOG}::only the first heading can be {UNRELEASED}")


if __name__ == "__main__":
    main()
