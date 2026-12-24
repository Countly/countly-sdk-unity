#!/usr/bin/env python3
"""Packs the committed files of Assets/Countly into a .unitypackage, as the export of the Unity editor does."""

# A .unitypackage is a compressed tar archive with a folder per asset, named by the GUID in the asset's .meta file:
# "asset" is the file (a folder has none), "asset.meta" its .meta file, and "pathname" the path in the project.

import io
import re
import subprocess
import sys
import tarfile
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
CONTENT = ["Assets/Countly", "Assets/Countly.meta"]
META = ".meta"


def add(archive, name, content):
    """Adds a file to the archive, without a time, so that the same assets always make the same package."""
    entry = tarfile.TarInfo(name)
    entry.size = len(content)
    archive.addfile(entry, io.BytesIO(content))


def main():
    """Writes the package to the path given as the argument, and prints how many assets it holds."""
    if len(sys.argv) != 2:
        sys.exit("Usage: make_package.py <file.unitypackage>")
    listed = subprocess.run(["git", "ls-files", "-z", "--", *CONTENT], cwd=ROOT, check=True, capture_output=True)
    paths = sorted(path for path in listed.stdout.decode("utf-8").split("\0") if path)
    metas = [path for path in paths if path.endswith(META)]
    missing = sorted(set(paths) - set(metas) - {path[: -len(META)] for path in metas})
    if missing:
        sys.exit(f"::error::no {META} file for {', '.join(missing)}")

    with tarfile.open(sys.argv[1], "w:gz", format=tarfile.USTAR_FORMAT) as archive:
        for meta in metas:
            asset = meta[: -len(META)]
            content = (ROOT / meta).read_bytes()
            guid = re.search(rb"^guid: ([0-9a-f]{32})", content, re.MULTILINE).group(1).decode("ascii")
            if (ROOT / asset).is_file():
                add(archive, f"{guid}/asset", (ROOT / asset).read_bytes())
            add(archive, f"{guid}/asset.meta", content)
            add(archive, f"{guid}/pathname", asset.encode("utf-8"))
    print(f"{sys.argv[1]} holds {len(metas)} assets.")


if __name__ == "__main__":
    main()
