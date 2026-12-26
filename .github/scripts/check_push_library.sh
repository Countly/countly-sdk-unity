#!/usr/bin/env bash
# Fails when an Android build does not have the push library of the SDK, or has it although the game does not want it.
# Usage: check_push_library.sh <folder with the .apk> [none]
#
# Unity leaves a plugin folder it does not recognize out of the build, and the build still succeeds.
set -euo pipefail

apk=$(find "$1" -name '*.apk' -print -quit)
tools=("$ANDROID_HOME"/build-tools/*)
manifest=$("${tools[-1]}/aapt2" dump xmltree --file AndroidManifest.xml "$apk")
if [ "${2:-}" = none ]; then
  if grep -F -e ly.count.unity.push -e com.google.firebase -e POST_NOTIFICATIONS <<< "$manifest"; then
    echo "::error title=Push library in the wrong game::$apk has parts of the push library, although the project does not define COUNTLY_ENABLE_ANDROID_PUSH."
    exit 1
  fi
  echo "$apk has no push library."
  exit 0
fi
for name in ly.count.unity.push.RemoteNotificationsService ly.count.unity.push.NotificationActivity com.google.firebase.provider.FirebaseInitProvider; do
  if ! grep -qF "\"$name\"" <<< "$manifest"; then
    echo "::error title=Push library missing::$apk does not declare $name. The project defines COUNTLY_ENABLE_ANDROID_PUSH for Android, so the Notifications.androidlib folder and its Firebase dependency belong into this build."
    exit 1
  fi
done
echo "$apk has the push library."
