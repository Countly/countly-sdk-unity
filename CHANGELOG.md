## XX.XX.XX
* ! Minor breaking change ! Push notifications on Android now need the scripting define symbol "COUNTLY_ENABLE_ANDROID_PUSH" in the Android player settings. Without it, the push library and Firebase stay out of the build.
* ! Minor breaking change ! Repeated calls of the same "UserProfile" method for the same property are now combined until they are saved, for example two calls of "IncrementBy" add up. Different changes of the same property are sent one after the other. Until now only the latest call was sent.
* ! Minor breaking change ! The Android push library moved to "Assets/Countly/Plugins/Android/Notifications.androidlib" and has no sample "google-services.xml" any more. Put the file of your Firebase project into its "res/values" folder, and delete the old "Notifications" folder when you update.
* ! Minor breaking change ! Running views now stop while the app is paused, for example in the background, and then start again as new visits. This time no longer counts for a view. View IDs keep working. A view that the app never stops also starts again, so stop it when its screen closes.
* ! Minor breaking change ! SDK Behavior Settings are now supported and enabled by default. Changes made on SDK Manager > SDK Behavior Settings on your server will affect SDK behavior directly, and take precedence over the configuration of the app, for example over "SetRequiresConsent".
* ! Minor breaking change ! Every request is now sent as an HTTP POST. "EnableForcedHttpPost" and "IsForcedHttpPostEnabled" are deprecated and no longer needed.
* ! Minor breaking change ! Set the final server URL if yours redirects. The SDK follows a redirect only to the same endpoint, such as "/i", never from "https" to "http" and never with the status 303. On WebGL the browser drops the data of a request redirected with 301, 302 or 303.
* Added "SetLogListener" to "CountlyConfiguration" for receiving every log message of the SDK and its "LogLevel", also while logging is disabled. The listener is called inside the SDK's own calls, so it should return quickly and must not call the SDK.
* Added the health check feature. The SDK now sends a health check request once after each initialization. Like any request, it updates the user's last seen time on the server.
* Added "DisableHealthCheck()" configuration option to turn off the health check request.
* Added "SetSDKBehaviorSettings" configuration option to provide SDK Behavior Settings that apply until the SDK has the first answer of the server.
* Added "DisableSDKBehaviorSettingsUpdates()" configuration option to turn off the requests for the SDK Behavior Settings. Settings that are already stored still apply.
* Added "DisableViewRestartForManualRecording()" configuration option to leave the views stopped when the app comes back from the background, for an app that starts its views itself then.
* Added "ChangeServerUrl" function in "Countly.Instance" to change the server URL after init.
* Added "ChangeAppKey" function in "Countly.Instance" to change the app key after init.
* Added "FlushQueues" function in "Countly.Instance" to clear the request and event queues.
* Added "ReplaceAllAppKeysInQueueWithCurrentAppKey" function in "Countly.Instance" to set the current app key on all queued requests.
* Added "RemoveDifferentAppKeysFromQueue" function in "Countly.Instance" to remove queued requests of other app keys.
* Added "AttemptToSendStoredRequests" function in "Countly.Instance" to send stored requests right away.
* Fixed a bug where an exception thrown on every frame was reported on every frame, which filled the request queue and dropped older requests. An automatically caught exception is now reported once per minute while its message and stack trace stay the same.
* Fixed a bug where closing a desktop app did not end its session, so that a session shorter than the update interval counted as 0 seconds. The end is now stored, and the next start sends it.
* Fixed a bug where, on WebGL, the SDK stopped sending the recorded data and extending the session after a pause, while the game time stood still, or with manual sessions.
* Fixed a bug where the duration of a view could be a second too long or too short.
* Fixed a bug where only the first view after the initialization was marked as the first view of a session. It is now the first view of every session.
* Fixed a bug where an unsent request could be dropped if the queue changed while a request was being sent.
* Fixed a bug where crash reports contained the name the user gave to the device, instead of its model.
* Fixed a bug where errors reported with "SendCrashReportAsync" were lost while automatic crash reporting was off, when they came from a background thread, or when they had no stack trace.
* Fixed a bug where the battery level of a crash report was sent as a fraction instead of a percentage.
* Fixed a bug where "ChangeDeviceIdWithMerge" and "ChangeDeviceIdWithoutMerge" accepted a null or empty device ID, after which no request was sent any more. Such an ID is now ignored with a warning, and an app that is already affected sends its data again after the update.
* Fixed a bug where the server ignored the second of two equal requests from the same millisecond, for example two equal user property changes. Every request and event now has its own timestamp.
* Fixed a bug where the request queue could stop sending after an unexpected network error.
* Fixed a bug where the breadcrumbs of a crash report were sent again with every later one. They are now cleared after each report, and when the "Crashes" consent is removed.
* Fixed a bug where a request got one more "rr" parameter with every failed try, and where the number in it did not go down while the queue was sent.
* Fixed a bug where the segmentation of sent events stayed in the local database, so that the database grew with every event and recording events became slower over time.
* Fixed a bug where calls before "Init" threw an exception into the app. They are now ignored with a warning. For this, features such as "Countly.Instance.Events" are no longer null before "Init". Use "Countly.Instance.IsSDKInitialized" to check if the SDK has started.
* Fixed a bug where no call worked any more after the scene with the Countly prefab was loaded a second time.
* Fixed a bug where the SDK did not compile for PlayStation 4 and Xbox One.
* Fixed a bug where "Init" threw an exception when the local database was damaged or in use by a second copy of the app. The SDK then keeps its data in memory until the app ends, and replaces a damaged database at the next start. When only some of the stored data is damaged, it removes this part.
* Fixed a bug where a null breadcrumb, two keys that are equal after the cut to the key length limit, a reserved key such as "name" in the segmentation of a stopped view, or a "UserDetails" value that is null or has no JSON form threw an exception into the app.
* Fixed a bug where, on WebGL, requests carried all of their parameters and the checksum in the URL as well as in the body. They are now sent in the body only, like on the other platforms.
* Fixed a bug where the time of an open view counted for the next user after a device ID change without merge, and went on counting after the "Views" consent was removed. Open views now end at that moment.
* Fixed a bug where "RemoteConfigs.Update" never got the remote config values of the server, and "RemoteConfigs.Configs" held "result": "Success" instead.
* Fixed a bug where, with manual sessions, a device ID change without merge saved the pending "UserProfile" values of the previous user for the new user.
* Fixed a bug where a "UserProfile" change could be sent twice or get lost, or the SDK stopped sending until the next start, when two threads saved the profile at the same time, for example the session timer of the SDK and the app.
* Fixed a bug where the deprecated "UserDetails.SaveAsync" sent nothing, so that the values of "Set", "Increment" and the other calls before it were lost.
* Fixed a bug where a "UserProfile" value that has no JSON form, such as a "Vector3", kept all other custom values from being saved.
* Fixed a bug where a device ID change from a background thread, for example in the callback of a login, was not stored and not sent to the server.
* Fixed a bug where an invalid server URL was not reported at init, and where no data arrived when the URL ended with several "/" characters. The SDK now logs an error for the first and removes the characters with a warning.
* Fixed a bug where a failed "RemoteConfigs.Update" had no error message when something other than a Countly server answered, for example the login page of a network.
* The deprecated "RecordOpenViewAsync", "RecordCloseViewAsync" and the "SendCrashReportAsync" overload with a "LogType" now log a warning that names the call to use instead.
* Invalid configuration values, except the server URL, and a second "Init" call are now logged at warning level instead of error level. Messages of the SDK's own session handling, such as a session that has not started yet, are now logged at debug level.
* Fixed a bug where no event of a user was sent any more after a text was cut in the middle of an emoji, or after many events with many details waited together. The events that were kept back are sent after the update.
* Fixed a bug where a user property or a crash report was lost when a text in it was cut in the middle of an emoji.
* Fixed a bug where Unity left the push library out of Android builds, so that no push notification arrived. The library now also works on Android 12 and later, and asks for the notification permission on Android 13 and later.
* Fixed a bug where the server ignored the push token of iOS devices, and the taps on push notifications of both platforms.
* Fixed a bug where removing the "Sessions" consent did not end the running session, so that the time since its last update was lost, and where giving it began the session only after the server had answered, or not at all when it was given on a background thread.
* Fixed a bug where, on iOS, the app crashed when a notification of another sender opened it, and a tap on a Countly notification that opened the closed app was not recorded.
* Fixed a bug where a device kept getting the push notifications of a user after a device ID change without merge or after the "Push" consent was removed. The SDK now clears the push token on the server in these cases.
* Fixed a bug where the session was not extended and the recorded data was not sent regularly while the server had not answered the first request.
* Fixed a bug where a small key or value length limit also cut names and values of the SDK itself, for example the name of a view event or of the user property "organization", so that the server did not get them.
* Fixed a bug where custom user properties were dropped when an app set more than 100 of them before saving. The SDK now sends them in several requests, and saves by itself at 100 pending changes.
* Fixed a bug where the user picture was dropped when its URL was longer than 256 characters. URLs with up to 4096 characters are now sent.
* Fixed a bug where "AddSegmentationToViewWithName" did not find a view whose name is longer than the key length limit.
* Fixed a bug where a call could throw an exception into the app when the request queue was full and was sent at the same moment.
* Fixed a bug where the "_locale" metric held the name of the device language, such as "German", instead of its code, such as "de". The server could not match it with the translations of a push notification.
* Fixed a bug where a request that was queued while others were being sent waited for the next session update, up to a minute by default.

## 24.8.2
* Fixed a bug where adding segmentation to a view more than once ("AddSegmentationToViewWithID"/"AddSegmentationToViewWithName") discarded every call after the first.
* Fixed a bug where mandatory view segmentation keys ("name", "visit", "start", "segment") could be dropped when custom segmentation reached the segmentation value limit.
* Fixed a bug where custom user property keys and values were not truncated to the configured limits.
* Fixed a bug where recording an event mutated the caller-provided segmentation dictionary.
* Fixed a bug where ending a timed event ("EndEvent") skipped segmentation sanitization and event ID generation.
* Fixed a bug where request parameter values containing reserved characters were not correctly URL-encoded.
* Fixed a bug where the SDK failed to compile under the ".NET Framework" API Compatibility Level due to a dependency on the System.Web assembly.

## 24.8.1
* Updated user properties caching mechanism according to sessions.

## 24.8.0
* Added support for string key and Array/List value to all user given segmentations.
* Added "SetID(string newDeviceId)" function in "Countly.Instance.Device" for managing device id changes.
* Added "Countly.Instance.UserProfile" with following calls and functionality
  * "Increment" for incrementing custom property value by 1
  * "IncrementBy" for incrementing custom property value by provided value.
  * "SaveMax" for saving maximal value between existing and provided.
  * "SaveMin" for saving minimal value between existing and provided.
  * "Multiply" for multiplying custom property value by provided value.
  * "Pull" for removing value from array.
  * "Push" for inserting value to array which can have duplicates.
  * "PushUnique" for inserting value to array of unique values.
  * "Save" for sending provided values to server.
  * "SetOnce" for setting value if it does not exist.
  * "SetProperties" for setting either custom user properties or predefined user properties.
  * "SetProperty" for setting a single user property. It can be either a custom one or one of the predefined ones.
* Added the following calls in "Countly.Instance.Views":
  * "StartView" for starting a view.
  * "StartAutoStoppedView" for starting an auto-stopped view.
  * "StopViewWithName" for stopping a view by name.
  * "StopViewWithID" for stopping a view by ID.
  * "PauseViewWithID" for pausing a view by ID.
  * "ResumeViewWithID" for resuming a paused view by ID.
  * "StopAllViews" for stopping all views.
  * "SetGlobalViewSegmentation" for setting global view segmentation data.
  * "AddSegmentationToViewWithID" for adding segmentation data to a view by ID.
  * "AddSegmentationToViewWithName" for adding segmentation data to a view by name.
  * "UpdateGlobalViewSegmentation" for updating global view segmentation data.
* Deprecated the following calls from "Countly.Instance.Views":
  * "RecordOpenViewAsync": Use "StartView" instead.
  * "RecordCloseViewAsync": Use "StopView" instead.
  * "ReportActionAsync": This will be removed in the future.
* Deprecated "Countly.Instance.UserDetails" added "Countly.Instance.UserProfile" as replacement, mentioned above. 
* Fixed a bug that allowed to make it possible to close non-started views.
* Fixed issues that allowed to record User Profiles without consent.
* Fixed a bug that caused requests being stuck in the queue for WebGL build targets.

## 23.12.1
* Added 'UnityWebRequest' as the networking handler for WebGL builds.
* Gathered SDK content under the 'Countly' folder for better structure and to avoid mixing with other files.

## 23.12.0
* Added functionality to allow passing custom or overridden metrics.
* Deprecated CountlyConfiguration constructor. A replacement constructor with parameters added.
* Deprecated "ServerUrl" string in "CountlyConfiguration" class.
* Deprecated "AppKey" string in "CountlyConfiguration" class.
* Deprecated "DeviceId" string in "CountlyConfiguration" class. A setter method is added.
* Deprecated "Salt" string in "CountlyConfiguration" class. A setter method is added.
* Deprecated "RequiresConsent" bool in CountlyConfiguration class. A setter method is added.
* Deprecated "EnablePost" bool in "CountlyConfiguration" class. A setter method is added.
* Deprecated "EnableTestMode" bool in "CountlyConfiguration" class.
* Deprecated "EnableConsoleLogging" bool in "CountlyConfiguration" class. A setter method is added.
* Deprecated "EnableManualSessionHandling" bool in "CountlyConfiguration" class.
* Deprecated "EnableAutomaticCrashReporting" bool in "CountlyConfiguration" class. A setter method is added.
* Deprecated "SessionDuration" integer in "CountlyConfiguration" class. A setter method is added.
* Deprecated "MaxKeyLength" integer in "CountlyConfiguration" class. A setter method is added.
* Deprecated "MaxValueSize" integer in "CountlyConfiguration" class. A setter method is added.
* Deprecated "MaxSegmentationValues" integer in "CountlyConfiguration" class. A setter method is added.
* Deprecated "MaxStackTraceLinesPerThread" integer in "CountlyConfiguration" class. A setter method is added.
* Deprecated "MaxStackTraceLineLength" integer in "CountlyConfiguration" class. A setter method is added.
* Deprecated "EventQueueThreshold" integer in "CountlyConfiguration" class. A setter method is added.
* Deprecated "StoredRequestLimit" integer in "CountlyConfiguration" class. A setter method is added.
* Deprecated "TotalBreadcrumbsAllowed" integer in "CountlyConfiguration" class. A setter method is added.
* Deprecated "NotificationMode" enum in "CountlyConfiguration" class. A setter method is added.

## 23.06.1
* Added app version metric to every request sent.
* Fixed a bug that caused build issues when not running inside the editor.

## 23.06.0
* Deprecated "CrushReports" and "OptionalParameters" getters, in "Countly" class are removed.
* Deprecated "EnableFirstAppLaunchSegment" and "IgnoreSessionCooldown" bools are removed from the "CountlyConfiguration" class.
* Deprecated "LogCallback" method in "CrashReportsCountlyService" class is removed.
* Deprecated "ChangeDeviceIdAndEndCurrentSessionAsync" and "ChangeDeviceIdAndMergeSessionDataAsync" methods, in "DeviceIdCountlyService" class are removed.
* Deprecated "ReportCustomEventAsync" method, in "EventCountlyService" class is removed.
* Deprecated "SetCustomUserDetailsAsync" method, in "UserDetailsCountlyService" class is removed.
* Deprecated "RecordOpenViewAsync" and "RecordCloseViewAsync"in "ViewCountlyService" class are removed
* Deprecated "SetCustomeUserDetail" method in "UserDetails" class is removed.
  
* "SendCrashReportAsync" method in "CrashReportsCountlyService" class is deprecated. A replacement method with different parameter list was added.

## 22.06.1
* ! Minor breaking change ! The unhandled crash handler will no longer report messages with the LogType "errors". It will report only messages of the type "exceptions".
* Default max segmentation value count changed from 30 to 100

## 22.06.0
* Adding device ID type information to all requests.

## 22.02.0
* Added device ID type.
* Added calls to record Timed Events
* Add new 'segmentation' parameter in 'RecordOpenViewAsync' method to record view with segmentation.
* When changing consent, the SDK will now send the full state of the consent and not just the delta.
* Added platform information to push actioned events.

## 21.11.0
* !! Major breaking change !! Changing device ID without merging will now clear the current consent. Consent has to be given again after performing this action.
* 'UserCustomDetailAsync (CountlyUserDetailsModel userDetailsModel)' is deprecated.
* Fixed issues with how parameter tampering protection was handled.
* Device id can be changed without giving any consent.

## 20.11.5
* Added new configuration fields to manipulate internal SDK value and key limits.
* Warning! This release will introduce configurable maximum size limits for values and keys throughout the SDK. If they would exceed the limits, they would be truncated.
* Fixed a bug that caused requests to arrive out of their intended order

## 20.11.4
* Added "lock" checks for all public SDK methods.
* Fixed race issue bug that occured when events are combined into a request.

## 20.11.3
* Fixed potential timing issues in situations where events are combined into a request.

## 20.11.2
* Added Consent feature
* Added data type checking for segmentation
* Added functionality to disable automatic session tracking

* Reworked automatic session handling and fixed session timer issue.
* Reworked init, added a new way to init the SDK from code. That will be the mandatory method going further.

* Fixed potential issues with the internal event queue
* Fixed potential issues in the request queue and reworked its behavior
* Fixed issues with location handling and reworked some aspects of its behavior
* Fixed potential issues by calculating Timestamp, dow, hours, and tz from the same time moment
* Fixed crashes that could happen on Application quit

* "EnableFirstAppLaunchSegment" in SDK configuration has been deprecated and its functionality has been removed. This variable is going to be removed in the future.
* "LogCallback" in "CrashReportsCountlyService" is deprecated, this is going to be removed in the future.
* Changed the default Device ID generation mechanism for ios devices. Now it will use 'SystemInfo.deviceUniqueIdentifier' as it's source instead of 'iOS.Device.advertisingIdentifier'
* "ChangeDeviceIdAndEndCurrentSessionAsync" and "ChangeDeviceIdAndMergeSessionDataAsync" in the SDK Device module have been deprecated and this is going to be removed in the future.
* "ReportCustomEventAsync" in the SDK Event module has been deprecated and this is going to be removed in the future.

## 20.11.1
* Fixed ID generation issue for iOS devices. Now SDK using 'SystemInfo.deviceUniqueIdentifier' instead 'Device.advertisingIdentifier'

## 20.11.0
* Added Sample App
* Added test mode feature 
* Added logging flag which now will prevent any console logs to be made
* Added push notification "clicked" and "received" callbacks

* Reworked push notifications. Added support for push buttons and actioned events
* Reworked push notification native plugins

* Updated Remote Config
* Tweaked how location recording should be done
* Changed SDK namespaces and sdk structure

* Removed Wrapper classes and unnecessary interfaces
* Removed Unity Mobile Notifications Plugin
* Renamed Crash Reporting interface 

* Fixed undesired request queue behavior
