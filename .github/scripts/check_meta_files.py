#!/usr/bin/env python3
"""Fails the build when a file or folder under Assets/ and its .meta file do not come together, or two share a GUID."""

# Unity keeps the ID of every asset in a .meta file next to it, and makes up a new ID when that file is missing. So a
# forgotten .meta file builds everywhere, but the asset has another ID on every computer: references to it break, and an
# update of the package does not find the asset it replaces.

import re
import subprocess
import sys
from collections import defaultdict
from pathlib import Path, PurePosixPath

ROOT = Path(__file__).resolve().parents[2]
ASSETS = "Assets"
META = ".meta"


def committed():
    """Returns every committed path under Assets/ that Unity does not ignore."""
    out = subprocess.run(["git", "ls-files", "-z", "--", ASSETS], cwd=ROOT, check=True, capture_output=True).stdout
    paths = [PurePosixPath(path) for path in out.decode("utf-8").split("\0") if path]
    return [path for path in paths if not any(part.startswith(".") or part.endswith("~") for part in path.parts)]


def guid(meta):
    """Returns the GUID a .meta file carries, or nothing when it has none."""
    match = re.search(r"^guid: ([0-9a-f]{32})\s*$", (ROOT / meta).read_text(encoding="utf-8-sig"), re.MULTILINE)
    return match.group(1) if match else None


def main():
    """Compares the assets with their .meta files and exits non-zero when something does not fit."""
    paths = committed()
    metas = {path.with_suffix(""): path for path in paths if path.suffix == META}
    files = {path for path in paths if path.suffix != META}
    folders = {parent for path in files for parent in path.parents if parent.parts and parent != PurePosixPath(ASSETS)}
    assets = files | folders

    errors = [f"::error file={asset}::{asset} has no {META} file. Open the project in Unity and commit the one it makes."
              for asset in sorted(assets - metas.keys())]
    errors += [f"::error file={metas[asset]}::{metas[asset]} belongs to nothing. Delete it, or commit {asset}."
               for asset in sorted(metas.keys() - assets)]

    owners = defaultdict(list)
    for asset, meta in sorted(metas.items()):
        owners[guid(meta)].append(asset)
    errors += [f"::error file={metas[asset]}::{metas[asset]} carries no GUID." for asset in owners.pop(None, [])]
    errors += [f"::error file={metas[shared[1]]}::{' and '.join(map(str, shared))} share the GUID {key}."
               for key, shared in owners.items() if len(shared) > 1]

    if errors:
        print("\n".join(errors))
        sys.exit(1)
    print(f"All {len(files)} files and {len(folders)} folders under {ASSETS}/ have their own {META} file.")


if __name__ == "__main__":
    main()
