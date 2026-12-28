## XX.XX.XX
* ! Minor breaking change ! With "EnableManualSessionControl", the SDK no longer begins a session for the next user after a device ID change without merge. Call "BeginSession" for this user.

## 26.12.0
* ! Minor breaking change ! Push notifications on Android now need the scripting define symbol "COUNTLY_ENABLE_ANDROID_PUSH" in the Android player settings.
* ! Minor breaking change ! The Android push library moved to "Assets/Countly/Plugins/Android/Notifications.androidlib". Put the "google-services.xml" of your Firebase project into its "res/values" folder, and delete the old "Notifications" folder.
* ! Minor breaking change ! Repeated calls of the same "UserProfile" method for the same property are now combined until they are saved, for example two calls of "IncrementBy" add up. Until now only the last call was sent.
* ! Minor breaking change ! Running views now stop while the app is paused, for example in the background, and then start again as new visits. This time no longer counts for a view. Stop each view that the user leaves, because an open one counts again after every pause.
* ! Minor breaking change ! SDK Behavior Settings are now supported and enabled by default. Changes made on SDK Manager > SDK Behavior Settings on your server will affect SDK behavior directly, and take precedence over the configuration of the app.
* ! Minor breaking change ! Every request is now sent as an HTTP POST. "EnableForcedHttpPost" and "IsForcedHttpPostEnabled" are deprecated.
* ! Minor breaking change ! A request now waits for the server for up to 30 seconds by default. Use "SetRequestTimeoutDuration" to change this.
* ! Minor breaking change ! The SDK no longer follows every redirect. Set the final server URL if yours redirects.
* ! Minor breaking change ! The message of a crash report is now cut at 200 characters by default, like a line of its stack trace. A crash with a longer message starts a new crash group on your server. Use "SetMaxStackTraceLineLength" to change this limit.
* Added "SetLogListener" to "CountlyConfiguration" for receiving the SDK's log messages, also while logging is disabled.
* Added "SetGlobalCrashFilterCallback" configuration option to change or drop a crash report before it is sent.
* Added the health check feature. The SDK now sends a health check request once after each initialization.
* Added "DisableHealthCheck()" configuration option to turn off the health check request.
* Added "EnableManualSessionControl()" configuration option and "BeginSession", "UpdateSession" and "EndSession" functions in "Countly.Instance.Sessions" for an app that controls its sessions itself.
* Added "EnableManualSessionControlHybridMode()" configuration option to let the SDK update the sessions that the app begins and ends.
* Added "SetSDKBehaviorSettings" configuration option to provide SDK Behavior Settings that apply until the SDK has the first answer of the server.
* Added "DisableSDKBehaviorSettingsUpdates()" configuration option to turn off the requests for the SDK Behavior Settings.
* Added "DownloadAllKeys", "DownloadSpecificKeys" and "DownloadOmittingKeys" functions in "Countly.Instance.RemoteConfigs" to download all or only some remote config values.
* Added "GetValue", "GetValues" and "ClearAll" functions in "Countly.Instance.RemoteConfigs" to read and delete the stored remote config values.
* Added "RegisterDownloadCallback" and "RemoveDownloadCallback" functions in "Countly.Instance.RemoteConfigs" and "RemoteConfigRegisterGlobalCallback" configuration option for receiving the result of every remote config download.
* Added "EnableRemoteConfigAutomaticTriggers()" configuration option to download the remote config values after init and when the user changes.
* Added "EnableRemoteConfigValueCaching()" configuration option to keep the remote config values of the last user until new ones are downloaded.
* Added "EnrollIntoABTestsForKeys", "ExitABTestsForKeys", "GetValueAndEnroll" and "GetAllValuesAndEnroll" functions in "Countly.Instance.RemoteConfigs" to let a user take part in A/B tests.
* Added "EnrollABOnRCDownload()" configuration option to let a user take part in the A/B tests of all downloaded remote config values.
* Added functions that start with "Testing" in "Countly.Instance.RemoteConfigs" to see the A/B tests and to choose a variant during development.
* Added "DisableViewRestartForManualRecording()" configuration option to leave the views stopped when the app comes back from the background.
* Added "EnableAutomaticViewTracking()" configuration option to record every scene as a view.
* Added "SetAutomaticViewTrackingExclusions" configuration option to leave out scenes from the automatic view tracking.
* Added "EnableTempConsentMode()" configuration option to record in memory until the user gives or removes consent.
* Added "ChangeServerUrl" function in "Countly.Instance" to change the server URL after init.
* Added "ChangeAppKey" function in "Countly.Instance" to change the app key after init.
* Added "FlushQueues" function in "Countly.Instance" to clear the request and event queues.
* Added "ReplaceAllAppKeysInQueueWithCurrentAppKey" function in "Countly.Instance" to set the current app key on all queued requests.
* Added "RemoveDifferentAppKeysFromQueue" function in "Countly.Instance" to remove queued requests of other app keys.
* Added "AttemptToSendStoredRequests" function in "Countly.Instance" to send stored requests right away.
* Added a backoff mechanism, which is enabled by default. After a slow answer of the server, the SDK waits for a minute before it sends more stored requests.
* Added "DisableBackoffMechanism()" configuration option to turn off the backoff mechanism.
* Added a cool-down after a failed request. The SDK now waits for 60 seconds before it tries the request again.
* Added "SetFailedRequestCooldown" configuration option to change this time.
* Added "AddCustomNetworkRequestHeaders" configuration option, and function in "Countly.Instance", to send HTTP headers of the app with every request.
* Added "SetRequestTimeoutDuration" configuration option to set how long a request waits for the server.
* Added "SetRequestDropAgeHours" configuration option to drop stored requests that are older than the given time.
* Added "SetMaxValueSizePicture" configuration option to set the maximum length of the user's picture URL. By default it is 4096.
* Added "RecordMetrics" function in "Countly.Instance" to send the device metrics without a session.
* Added "EnableRequestCompression()" configuration option to compress large requests for servers that support this.
* Changed the default icon of push notifications on Android to a bell.
* Added a list of all parts of the SDK (SBOM, in the CycloneDX format) to the files of each release.
* Fixed a bug where no push notification arrived on Android, because Unity left the push library out of the build. It now also works on Android 12 and later, and asks for the notification permission on Android 13 and later.
* Fixed a bug where the server ignored the push token of iOS devices, and the taps on push notifications of both platforms.
* Fixed a bug where a device kept getting the push notifications of a user after a device ID change without merge or after the "Push" consent was removed.
* Fixed a bug where Xcode could not build an iOS app, because the framework "UserNotifications" was missing in the project.
* Fixed a bug where, on iOS, the app crashed when a notification of another sender opened it, and a tap that opened the closed app was not recorded.
* Fixed a bug where calls before "Init" threw an exception into the app. They are now ignored with a warning. Use "Countly.Instance.IsSDKInitialized" to check if the SDK has started.
* Fixed a bug where "Init" threw an exception when the local database was damaged or in use by a second copy of the app.
* Fixed a bug where no call worked any more after the scene with the Countly prefab was loaded a second time.
* Fixed a bug where the SDK did not compile for PlayStation 4 and Xbox One.
* Fixed a bug where some invalid values, such as a null breadcrumb, threw an exception into the app.
* Fixed a bug where a call could throw an exception into the app while a full request queue was being sent.
* Fixed a bug where an invalid server URL was not reported at init, and where no data arrived when the URL ended with several "/" characters.
* Fixed a bug where exceptions on another thread, for example during a download, and exceptions while the app had no focus were not reported.
* Fixed a bug where an exception thrown on every frame was reported on every frame. It is now reported once per minute.
* Fixed a bug where errors reported with "SendCrashReportAsync" could be lost, for example when they came from a background thread, had no stack trace, or automatic crash reporting was disabled.
* Fixed a bug where crash reports contained the name the user gave to the device, instead of its model.
* Fixed a bug where the battery level of a crash report was sent as a fraction instead of a percentage.
* Fixed a bug where the server could not read whether the device was online, or the app in the background, during a crash.
* Fixed a bug where the breadcrumbs of a crash report were sent again with every later one.
* Fixed a bug where a crash report could carry the breadcrumbs of the user before, after a device ID change without merge.
* Fixed a bug where "NaN" and infinity in a user property, or in the segmentation of an event or a crash report, were sent as text. They are now left out.
* Fixed a bug where an event with a count below 1 or a negative duration was sent with these values. A count of 1 and no duration are used now.
* Fixed a bug where no crash report arrived from games with a high "Managed Stripping Level".
* Fixed a bug where the data that an app recorded in its own "OnApplicationQuit" could be lost, and, without automatic sessions, the user properties it set shortly before it went to the background.
* Fixed a bug where closing a desktop app did not end its session, so that a short session counted as 0 seconds.
* Fixed a bug where giving or removing the "Sessions" consent did not begin or end the session right away.
* Fixed a bug where the session was not extended, and data was not sent regularly, until the server had answered the first request.
* Fixed a bug where a change of the time of the device, for example to summer time, made a session or a timed event longer or shorter.
* Fixed a bug where only the first view after the initialization was marked as the first view of a session, also when no session was running.
* Fixed a bug where the duration of a view could be a second too long or too short.
* Fixed a bug where an open view went on for the next user after a device ID change without merge, and after the "Views" consent was removed.
* Fixed a bug where "AddSegmentationToViewWithName" did not find a view whose name is longer than the key length limit.
* Fixed a bug where a small key or value length limit also cut the data of the SDK itself, so that views and user properties such as "organization" were lost.
* Fixed a bug where changing the device ID to a null or empty value stopped all sending. Such an ID is now ignored.
* Fixed a bug where a device ID change from a background thread was not stored and not sent to the server.
* Fixed a bug where, on WebGL, the SDK stopped sending data after a pause.
* Fixed a bug where, on WebGL, requests carried their data in the URL as well as in the body.
* Fixed a bug where requests that started at the same moment could hold up the background tasks of the app for a few seconds, on devices with few processors.
* Fixed a bug where an unsent request could be dropped, or the request queue could stop sending after an unexpected network error.
* Fixed a bug where the server ignored the second of two equal requests from the same millisecond.
* Fixed a bug where a request that was queued while others were being sent waited for up to a minute.
* Fixed a bug where the local database grew with every event, so that recording events became slower over time.
* Fixed a bug where "RemoteConfigs.Update" never got the remote config values of the server.
* Fixed a bug where a failed "RemoteConfigs.Update" had no error message when something other than a Countly server answered.
* Fixed a bug where pending "UserProfile" changes could be saved for the next user, sent twice or lost.
* Fixed a bug where the next user got the location of the user before, when consent is required.
* Fixed a bug where the location of the configuration was lost when the "Location" consent was given after init, and where "DisableLocation" had no effect before this consent.
* Fixed a bug where one "UserProfile" value without a JSON form, such as a "Vector3", kept all other custom values from being saved.
* Fixed a bug where custom user properties were dropped when an app set more than 100 of them before saving.
* Fixed a bug where the user picture was dropped when its URL was longer than 256 characters. The limit is now 4096 characters.
* Fixed a bug where the deprecated "UserDetails.SaveAsync" sent nothing.
* Fixed a bug where a text that looks like a date, for example in the segmentation of an event, could reach the server in another form and time zone.
* Fixed a bug where a text cut in the middle of an emoji lost the user property or crash report it was in, or stopped the events of a user.
* Fixed a bug where the "_locale" metric held the name of the device language, such as "German", instead of its code, such as "de".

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
