#!/usr/bin/env bash
# Builds the test app from the Xcode project that Unity made, runs it on a virtual iPhone, and gets its results.
# Usage: run_on_iphone.sh <folder of the Xcode project> <folder for the results>
set -euo pipefail

project=$1
results=$2
xcodebuild -project "$project/Unity-iPhone.xcodeproj" -scheme Unity-iPhone -sdk iphonesimulator -configuration Release \
  -derivedDataPath xcode CODE_SIGNING_ALLOWED=NO -quiet build
app=$(find xcode/Build/Products -maxdepth 2 -name '*.app' -print -quit)
id=$(/usr/libexec/PlistBuddy -c 'Print CFBundleIdentifier' "$app/Info.plist")

# The newest iPhone with a version of iOS that this Xcode knows. The computer also has newer ones, for its other Xcodes.
phone=$(xcrun simctl list devices available -j | python3 -c '
import json, re, sys
sdk = [int(number) for number in sys.argv[1].split(".")]
devices = json.load(sys.stdin)["devices"]
def version(runtime):
    return [int(number) for number in re.findall(r"\d+", runtime.split("iOS-")[-1])]
runtimes = sorted((r for r in devices if ".iOS-" in r and devices[r] and version(r) <= sdk), key=version)
print([d for d in devices[runtimes[-1]] if re.match(r"iPhone \d", d["name"])][-1]["udid"])
' "$(xcrun --sdk iphonesimulator --show-sdk-version)")
xcrun simctl boot "$phone"
xcrun simctl bootstatus "$phone" -b
xcrun simctl install "$phone" "$app"
files=$(xcrun simctl get_app_container "$phone" "$id" data)/Documents
xcrun simctl launch --stdout="$PWD/$results/phone.log" --stderr="$PWD/$results/phone-errors.log" "$phone" "$id"

for _ in $(seq 150); do
  sleep 10
  if [ -f "$files/app-results.xml" ]; then
    cp "$files/app-results.xml" "$results/"
    break
  fi
  running=$(xcrun simctl spawn "$phone" launchctl list)
  if ! grep -qF "$id" <<< "$running"; then
    echo "::error::The test app ended before it had results. The log of the phone is in the test results."
    break
  fi
done
head -2 "$results/app-results.xml" | grep ' failed="0"'
