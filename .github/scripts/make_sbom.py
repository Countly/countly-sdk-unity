#!/usr/bin/env python3
"""Writes the list of all parts that the SDK brings into a game (SBOM), as a CycloneDX 1.6 file."""

# The versions come from the files of the SDK, and the Android libraries from the "list" task of .github/android-libraries.
# The JSON library has no version here, because the SDK does not contain it: each game installs its own.

import argparse
import datetime
import hashlib
import json
import re
import sys
import uuid
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
CONSTANTS = "Assets/Countly/Plugins/CountlySDK/Helpers/Constants.cs"
DATABASE = "Assets/Countly/Plugins/iBoxDB/iBoxDB.NET2.dll"


def find(pattern, text, what):
    """Returns the first group of the pattern in the text, and ends the script when the text does not have it."""
    match = re.search(pattern, text)
    if not match:
        sys.exit(f"::error::could not find {what}")
    return match.group(1)


def sha256(path):
    """Returns the hash of a file in the form that CycloneDX wants."""
    return [{"alg": "SHA-256", "content": hashlib.sha256(Path(path).read_bytes()).hexdigest()}]


def library(purl, name, scope, origin, condition, **fields):
    """Returns one part of the list. Its package URL is also the name that the rest of the list uses for it."""
    notes = [{"name": "countly:origin", "value": origin}, {"name": "countly:condition", "value": condition}]
    return {"bom-ref": purl, "type": "library", "name": name, "purl": purl, "scope": scope, **fields, "properties": notes}


def read_android_libraries(file):
    """Returns what each library of the Gradle list needs. The push library of the SDK has the name "sdk"."""
    needs = {}
    for line in Path(file).read_text(encoding="utf-8").splitlines():
        parent, child = line.split()
        needs.setdefault(parent, set()).add(child)
        needs.setdefault(child, set())
    if not needs.get("sdk"):
        sys.exit(f"::error::{file} has no library of the push library")
    return needs


def maven_url(coordinates):
    """Returns the package URL of "<group>:<name>:<version>"."""
    group, name, version = coordinates.split(":")
    return f"pkg:maven/{group}/{name}@{version}"


def make_list(libraries_file, package):
    """Returns the whole list as CycloneDX wants it."""
    version = find(r'\bSdkVersion\s*=\s*"([^"]+)"', (ROOT / CONSTANTS).read_text(encoding="utf-8-sig"), f"SdkVersion in {CONSTANTS}")
    # Windows keeps the version of a DLL as UTF-16 text.
    database_text = (ROOT / DATABASE).read_bytes().decode("utf-16-le", errors="replace")
    database_version = find(r"FileVersion\0+([\d.]+)", database_text, f"the version of {DATABASE}")
    needs = read_android_libraries(libraries_file)

    sdk = {
        "bom-ref": "countly-sdk-unity",
        "type": "library",
        "group": "countly",
        "name": "countly-sdk-unity",
        "version": version,
        "purl": f"pkg:github/countly/countly-sdk-unity@{version}",
        "licenses": [{"license": {"id": "MIT"}}],
        "externalReferences": [{"type": "vcs", "url": "https://github.com/Countly/countly-sdk-unity"}],
    }
    if package:
        sdk["hashes"] = sha256(package)
    parts = [
        library(f"pkg:nuget/iBoxDB@{database_version}", "iBoxDB", "required", f"file {DATABASE} of the package", "always",
                version=database_version, hashes=sha256(ROOT / DATABASE)),
        library("pkg:nuget/Newtonsoft.Json", "Newtonsoft.Json", "required",
                "Unity package com.unity.nuget.newtonsoft-json, which the game installs", "always, in the version of the game",
                licenses=[{"license": {"id": "MIT"}}]),
    ]
    own = [part["bom-ref"] for part in parts]
    for coordinates in sorted(set(needs) - {"sdk"}):
        group, name, library_version = coordinates.split(":")
        origin = "the push library of the SDK" if coordinates in needs["sdk"] else "a library that the push library needs"
        parts.append(library(maven_url(coordinates), name, "optional", origin,
                             "Android apps with the scripting define symbol COUNTLY_ENABLE_ANDROID_PUSH", group=group, version=library_version))

    dependencies = [{"ref": sdk["bom-ref"], "dependsOn": own + sorted(maven_url(child) for child in needs["sdk"])}]
    dependencies += [{"ref": reference} for reference in own]
    dependencies += [{"ref": maven_url(parent), "dependsOn": sorted(maven_url(child) for child in children)}
                     for parent, children in sorted(needs.items()) if parent != "sdk"]
    return {
        "bomFormat": "CycloneDX",
        "specVersion": "1.6",
        "serialNumber": f"urn:uuid:{uuid.uuid4()}",
        "version": 1,
        "metadata": {
            "timestamp": datetime.datetime.now(datetime.timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ"),
            "supplier": {"name": "Countly", "url": ["https://countly.com"]},
            "component": sdk,
        },
        "components": parts,
        "dependencies": dependencies,
    }


def main():
    """Writes the list to a file, and prints how many parts it has."""
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--libraries", required=True, help='output of the "list" task of .github/android-libraries')
    parser.add_argument("--package", help="the download package, whose hash goes into the list")
    parser.add_argument("output", help="file to write, *.cdx.json")
    args = parser.parse_args()

    parts = make_list(args.libraries, args.package)
    Path(args.output).write_text(json.dumps(parts, indent=2) + "\n", encoding="utf-8")
    print(f"{args.output} lists {len(parts['components'])} parts of version {parts['metadata']['component']['version']}.")


if __name__ == "__main__":
    main()
