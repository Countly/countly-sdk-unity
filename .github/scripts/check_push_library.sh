#!/usr/bin/env bash
# Fails when an Android build does not have the push library of the SDK.
# Usage: check_push_library.sh <folder with the .apk>
#
# Unity leaves a plugin folder it does not recognize out of the build, and the build still succeeds.
set -euo pipefail

apk=$(find "$1" -name '*.apk' -print -quit)
tools=("$ANDROID_HOME"/build-tools/*)
manifest=$("${tools[-1]}/aapt2" dump xmltree --file AndroidManifest.xml "$apk")
for name in ly.count.unity.push.RemoteNotificationsService ly.count.unity.push.NotificationActivity com.google.firebase.provider.FirebaseInitProvider; do
  if ! grep -qF "\"$name\"" <<< "$manifest"; then
    echo "::error title=Push library missing::$apk does not declare $name. The project defines COUNTLY_ENABLE_ANDROID_PUSH for Android, so the Notifications.androidlib folder and its Firebase dependency belong into this build."
    exit 1
  fi
done
echo "$apk has the push library."
