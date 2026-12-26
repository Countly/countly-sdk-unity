#!/usr/bin/env bash
# Runs the test app on the Android phone that is connected, and gets its results.
# Usage: run_on_android.sh <.apk> <folder for the results>
set -euo pipefail

apk=$1
results=$2
# The test runner of Unity gives this name to every test app.
app=com.UnityTestRunner.UnityTestRunner
files=/sdcard/Android/data/$app/files

adb install -g "$apk"
# Android explains the full screen mode above the first app that uses it, and this takes the focus from the app.
adb shell settings put secure immersive_mode_confirmations confirmed
adb logcat -c
adb shell monkey -p "$app" -c android.intent.category.LAUNCHER 1

for _ in $(seq 150); do
  sleep 10
  if adb shell test -f "$files/app-results.xml"; then
    adb pull "$files/app-results.xml" "$results/"
    break
  fi
  if ! adb shell pidof "$app" > /dev/null; then
    echo "::error::The test app ended before it had results. The log of the phone is in the test results."
    break
  fi
done
adb logcat -d > "$results/phone.log"
head -2 "$results/app-results.xml" | grep ' failed="0"'
