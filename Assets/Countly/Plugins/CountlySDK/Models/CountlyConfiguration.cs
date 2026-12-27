using System;
using System.Collections.Generic;
using JetBrains.Annotations;
using Notifications;
using Plugins.CountlySDK.Enums;
using Plugins.CountlySDK.Helpers;
using Plugins.CountlySDK.Services;
using UnityEngine;

namespace Plugins.CountlySDK.Models
{
    [Serializable]
    public class CountlyConfiguration
    {
        /// <summary>
        /// URL of the Countly server to submit data to.
        /// Mandatory field.
        /// </summary>
        [Obsolete("ServerUrl is deprecated. Use CountlyConfiguration(string appKey, string serverUrl) instead.")]
        public string ServerUrl = null;

        /// <summary>
        /// App key for the application being tracked.
        /// Mandatory field.
        /// </summary>
        [Obsolete("AppKey is deprecated. Use CountlyConfiguration(string appKey, string serverUrl) instead.")]
        public string AppKey = null;

        /// <summary>
        /// Unique ID for the device the app is running on.
        /// </summary>
        [Obsolete("DeviceId is deprecated. Use SetDeviceId(string deviceId) instead.")]
        public string DeviceId = null;

        /// <summary>
        /// Set to prevent parameter tampering.
        /// </summary>
        [Obsolete("Salt is deprecated. Use SetParameterTamperingProtectionSalt(string salt) instead.")]
        public string Salt = null;

        /// <summary>
        /// Has no effect. Every request is sent as an HTTP POST.
        /// </summary>
        [Obsolete("EnablePost is deprecated and has no effect. Every request is sent as an HTTP POST.")]
        public bool EnablePost = false;

        /// <summary>
        /// Set to true if you want the SDK to pretend that it's functioning.
        /// </summary>
        [Obsolete("EnableTestMode is deprecated. This is going to be removed in the future.")]
        public bool EnableTestMode = false;

        /// <summary>
        /// Set to true if you want to enable countly internal debugging logs.
        /// </summary>
        [Obsolete("EnableConsoleLogging is deprecated. Use EnableLogging() instead.")]
        public bool EnableConsoleLogging = false;

        /// <summary>
        /// Set mode of push notification.
        /// </summary>
        [Obsolete("NotificationMode is deprecated. Use SetNotificationMode(TestMode mode) instead.")]
        public TestMode NotificationMode = TestMode.None;

        /// <summary>
        /// Set to true to enable manual session handling.
        /// </summary>
        [Obsolete("EnableManualSessionHandling is deprecated. This is going to be removed in the future.")]
        public readonly bool EnableManualSessionHandling = false;

        /// <summary>
        /// Sets the interval for the automatic update calls
        /// min value 1 (1 second), max value 600 (10 minutes)
        /// </summary>
        [Obsolete("SessionDuration is deprecated. Use SetUpdateSessionTimerDelay(int duration) instead.")]
        public int SessionDuration = 60;

        /// <summary>
        /// Maximum size of all string keys
        /// </summary>
        [Obsolete("MaxKeyLength is deprecated. Use SetMaxKeyLength(int length) instead.")]
        public int MaxKeyLength = 128;

        /// <summary>
        /// Maximum size of all values in our key-value pairs
        /// </summary>
        [Obsolete("MaxValueSize is deprecated. Use SetMaxValueSize(int size) instead.")]
        public int MaxValueSize = 256;

        /// <summary>
        /// Max amount of custom (dev provided) segmentation in one event
        /// </summary>
        [Obsolete("MaxSegmentationValues is deprecated. Use SetMaxSegmentationValues(int values) instead.")]
        public int MaxSegmentationValues = 100;

        /// <summary>
        /// Limits how many stack trace lines would be recorded per thread
        /// </summary>
        [Obsolete("MaxStackTraceLinesPerThread is deprecated. Use SetMaxStackTraceLinesPerThread(int lines) instead.")]
        public int MaxStackTraceLinesPerThread = 30;

        /// <summary>
        /// Limits how many characters are allowed per stack trace line
        /// </summary>
        [Obsolete("MaxStackTraceLineLength is deprecated. Use SetMaxStackTraceLineLength(int length) instead.")]
        public int MaxStackTraceLineLength = 200;

        /// <summary>
        /// Set threshold value for the number of events that can be stored locally.
        /// </summary>
        [Obsolete("EventQueueThreshold is deprecated. Use SetEventQueueSizeToSend(int threshold) instead.")]
        public int EventQueueThreshold = 100;

        /// <summary>
        /// Set limit for the number of requests that can be stored locally.
        /// </summary>
        [Obsolete("StoredRequestLimit is deprecated. Use SetMaxRequestQueueSize(int limit) instead.")]
        public int StoredRequestLimit = 1000;

        /// <summary>
        /// Set the maximum amount of breadcrumbs.
        /// </summary>
        [Obsolete("TotalBreadcrumbsAllowed is deprecated. Use SetMaxBreadcrumbCount(int amount) instead.")]
        public int TotalBreadcrumbsAllowed = 100;

        /// <summary>
        /// Set true to enable uncaught crash reporting.
        /// </summary>
        [Obsolete("EnableAutomaticCrashReporting is deprecated. Use DisableAutomaticCrashReporting() instead.")]
        public bool EnableAutomaticCrashReporting = true;

        /// <summary>
        /// Set if consent should be required.
        /// </summary>
        [Obsolete("RequiresConsent is deprecated. Use SetRequiresConsent(bool enable) instead.")]
        public bool RequiresConsent = false;

        internal bool AutoSendUserPropertiesOnSessions = true;
        internal bool IsTempConsentModeEnabled;

        internal ISafeIDGenerator SafeViewIDGenerator = null;
        internal ISafeIDGenerator SafeEventIDGenerator = null;

        internal string City = null;
        internal string Location = null;
        internal string IPAddress = null;
        internal string CountryCode = null;
        internal bool IsLocationDisabled = false;
        internal readonly Dictionary<string, string> CustomNetworkRequestHeaders = new Dictionary<string, string>();
        internal int RequestTimeoutDuration = 30;
        internal int FailedRequestCooldown = 60;
        internal int RequestDropAgeHours;
        internal int MaxValueSizePicture = Countly.MaxValueSizePictureDefault;
        internal bool IsRequestCompressionEnabled;
        internal bool IsBackoffMechanismDisabled;
        private bool _isAutomaticSessionTrackingDisabled = false;
        internal Action<string, LogLevel> LogListener = null;
        internal GlobalCrashFilterCallback CrashFilter;
        internal bool HealthCheckEnabled = true;
        internal bool RestartViews = true;
        internal string[] AutomaticViewTrackingExclusions = new string[0];
        private bool _isAutomaticViewTrackingEnabled;
        internal string ProvidedBehaviorSettings;
        internal bool AreBehaviorSettingsUpdatesDisabled;
        internal bool IsRemoteConfigDownloadedAutomatically;
        internal bool AreRemoteConfigValuesCached;
        internal bool IsABEnrolledOnRCDownload;
        internal readonly List<RCDownloadCallback> RemoteConfigCallbacks = new List<RCDownloadCallback>();

        /// <summary>
        /// The SDK behavior settings in use. A value they have takes precedence over the one the developer set.
        /// </summary>
        internal volatile BehaviorSettingsModel BehaviorSettings = BehaviorSettingsModel.Empty;

        /// <summary>
        /// Whether the SDK records the scenes as views. The developer sets it, and the SDK behavior settings can override it.
        /// </summary>
        internal bool IsAutomaticViewTrackingEnabled => BehaviorSettings.AutomaticViewTracking ?? _isAutomaticViewTrackingEnabled;

        /// <summary>
        /// Whether the SDK begins and ends no sessions by itself. The developer sets it, and the SDK behavior settings can
        /// override it.
        /// </summary>
        internal bool IsAutomaticSessionTrackingDisabled
        {
            get { return !(BehaviorSettings.AutomaticSessionTracking ?? !_isAutomaticSessionTrackingDisabled); }
            set { _isAutomaticSessionTrackingDisabled = value; }
        }

        /// <summary>
        /// Whether the SDK updates the sessions that the app begins and ends itself.
        /// </summary>
        internal bool IsManualSessionUpdatedBySDK;

        /// <summary>
        /// Set in the configuration of the services that exist until init. They ignore every call with a warning.
        /// </summary>
        internal bool IsBeforeInit;

        internal Consents[] GivenConsent { get; private set; }
        internal string[] EnabledConsentGroups { get; private set; }
        internal List<INotificationListener> NotificationEventListeners;
        internal Dictionary<string, Consents[]> ConsentGroups { get; private set; }
        internal Dictionary<string, string> overridenMetrics;
        private Dictionary<string, object> providedUserProperties = new Dictionary<string, object>();
        internal MetricHelper metricHelper;

        /// <summary>
        /// Parent must be undestroyable
        /// </summary>
        public GameObject Parent = null;

        [Obsolete("CountlyConfiguration() is deprecated, this is going to be removed in the future. Use CountlyConfiguration(string appKey, string serverUrl) instead.")]
        public CountlyConfiguration()
        {
            ConsentGroups = new Dictionary<string, Consents[]>();
            NotificationEventListeners = new List<INotificationListener>();
        }

        public CountlyConfiguration(string appKey, string serverUrl)
        {
            AppKey = appKey;
            ServerUrl = serverUrl;

            ConsentGroups = new Dictionary<string, Consents[]>();
            NotificationEventListeners = new List<INotificationListener>();
        }

        internal CountlyConfiguration(CountlyAuthModel authModel, CountlyConfigModel config)
        {
            ConsentGroups = new Dictionary<string, Consents[]>();
            ServerUrl = authModel.ServerUrl;
            AppKey = authModel.AppKey;
            DeviceId = authModel.DeviceId;

            Salt = config.Salt;
#pragma warning disable CS0618
            EnablePost = config.EnablePost;
#pragma warning restore CS0618
            EnableManualSessionHandling = config.EnableManualSessionHandling;
            EnableTestMode = config.EnableTestMode;
            EnableConsoleLogging = config.EnableConsoleLogging;
            NotificationMode = config.NotificationMode;
            SessionDuration = config.SessionDuration;
            EventQueueThreshold = config.EventQueueThreshold;
            StoredRequestLimit = config.StoredRequestLimit;
            TotalBreadcrumbsAllowed = config.TotalBreadcrumbsAllowed;
            EnableAutomaticCrashReporting = config.EnableAutomaticCrashReporting;
            NotificationEventListeners = new List<INotificationListener>();
        }

        public override string ToString()
        {
            return $"{nameof(ServerUrl)}: {ServerUrl}, {nameof(AppKey)}: {AppKey}, {nameof(DeviceId)}: {DeviceId}, {nameof(EnableTestMode)}: {EnableTestMode}, {nameof(EnableConsoleLogging)}: {EnableConsoleLogging}, {nameof(EventQueueThreshold)}: {EventQueueThreshold}, {nameof(StoredRequestLimit)}: {StoredRequestLimit}";
        }

        /// <summary>
        /// Disabled the automatic session tracking. It does the same as "EnableManualSessionControl".
        /// </summary>
        public void DisableAutomaticSessionTracking()
        {
            IsAutomaticSessionTrackingDisabled = true;
        }

        /// <summary>
        /// Lets the app begin, update and end the sessions itself with "Countly.Instance.Sessions". By default the SDK does this:
        /// a session runs while the app is in the foreground.
        /// </summary>
        /// <returns>Modified instance of the CountlyConfiguration</returns>
        public CountlyConfiguration EnableManualSessionControl()
        {
            IsAutomaticSessionTrackingDisabled = true;

            return this;
        }

        /// <summary>
        /// Lets the SDK update the sessions regularly that the app begins and ends itself. Works only together with
        /// "EnableManualSessionControl".
        /// </summary>
        /// <returns>Modified instance of the CountlyConfiguration</returns>
        public CountlyConfiguration EnableManualSessionControlHybridMode()
        {
            IsManualSessionUpdatedBySDK = true;

            return this;
        }

        /// <summary>
        /// Disabled the location tracking on the Countly server
        /// </summary>
        public void DisableLocation()
        {
            IsLocationDisabled = true;
        }

        /// <summary>
        /// Give consent to features in case consent is required.
        /// </summary>
        /// <param name="consents">array of consent for which consent should be given</param>
        public void GiveConsent([NotNull] Consents[] consents)
        {
            GivenConsent = consents;
        }

        /// <summary>
        /// Group multiple consents into a consent group
        /// </summary>
        /// <param name="groupName">name of the consent group that will be created</param>
        /// <param name="consents">array of consent to be added to the consent group</param>
        /// <returns></returns>
        public void CreateConsentGroup([NotNull] string groupName, [NotNull] Consents[] consents)
        {
            ConsentGroups[groupName] = consents;
        }

        /// <summary>
        /// Give consent to the provided consent groups
        /// </summary>
        /// <param name="groupName">array of consent group for which consent should be given</param>
        /// <returns></returns>
        public void GiveConsentToGroup([NotNull] string[] groupName)
        {
            EnabledConsentGroups = groupName;
        }

        /// <summary>
        /// Add Notification listener.
        /// </summary>
        /// <param name="listener"></param>
        public void AddNotificationListener(INotificationListener listener)
        {
            NotificationEventListeners.Add(listener);
        }

        #region Setters
        /// <summary>
        /// Set metric overrides.
        /// </summary>
        public void SetMetricOverride(Dictionary<string, string> overridenMetrics)
        {
            this.overridenMetrics = overridenMetrics;
        }

        /// <summary>
        /// Set location parameters that will be used from init on. When consent is required, they wait for the "Location" consent.
        /// </summary>
        /// <param name="countryCode">ISO Country code for the user's country</param>
        /// <param name="city">Name of the user's city</param>
        /// <param name="gpsCoordinates">comma separate lat and lng values.<example>"56.42345,123.45325"</example> </param>
        /// <param name="ipAddress">user's IP Address</param>
        /// <returns></returns>
        public CountlyConfiguration SetLocation(string countryCode, string city, string gpsCoordinates, string ipAddress)
        {
            City = city;
            IPAddress = ipAddress;
            CountryCode = countryCode;
            Location = gpsCoordinates;

            return this;
        }

        /// <summary>
        /// Set unique ID for the device the app is running on.
        /// </summary>
        /// <returns>Modified instance of the CountlyConfiguration</returns>
        public CountlyConfiguration SetDeviceId(string deviceId)
        {
            DeviceId = deviceId;

            return this;
        }

        /// <summary>
        /// Set to prevent parameter tampering.
        /// </summary>
        /// <returns>Modified instance of the CountlyConfiguration</returns>
        public CountlyConfiguration SetParameterTamperingProtectionSalt(string salt)
        {
            Salt = salt;

            return this;
        }

        /// <summary>
        /// Has no effect. Every request is sent as an HTTP POST.
        /// </summary>
        /// <returns>Modified instance of the CountlyConfiguration</returns>
        [Obsolete("EnableForcedHttpPost is deprecated and has no effect. Every request is sent as an HTTP POST.")]
        public CountlyConfiguration EnableForcedHttpPost()
        {
            EnablePost = true;

            return this;
        }

        /// <summary>
        /// Enables Countly internal debugging logs.
        /// </summary>
        /// <returns>Modified instance of the CountlyConfiguration</returns>
        public CountlyConfiguration EnableLogging()
        {
            EnableConsoleLogging = true;

            return this;
        }

        /// <summary>
        /// Sets a listener that receives every log message of the SDK and its level, also when logging is disabled.
        /// The listener is called inside the SDK's own calls, so it should return quickly and must not call the SDK.
        /// </summary>
        /// <param name="logListener">Called with the message and its level</param>
        /// <returns>Modified instance of the CountlyConfiguration</returns>
        public CountlyConfiguration SetLogListener(Action<string, LogLevel> logListener)
        {
            LogListener = logListener;

            return this;
        }

        /// <summary>
        /// Set mode of push notification.
        /// </summary>
        /// <returns>Modified instance of the CountlyConfiguration</returns>
        public CountlyConfiguration SetNotificationMode(TestMode mode)
        {
            NotificationMode = mode;

            return this;
        }

        /// <summary>
        /// Sets the interval for the automatic update calls. Min value 1 (1 second)
        /// </summary>
        /// <returns>Modified instance of the CountlyConfiguration</returns>
        public CountlyConfiguration SetUpdateSessionTimerDelay(int duration)
        {
            SessionDuration = duration;

            return this;
        }

        /// <summary>
        /// Set maximum size of all string keys
        /// </summary>
        /// <returns>Modified instance of the CountlyConfiguration</returns>
        public CountlyConfiguration SetMaxKeyLength(int length)
        {
            MaxKeyLength = length;

            return this;
        }

        /// <summary>
        /// Set maximum size of all values in our key-value pairs
        /// </summary>
        /// <returns>Modified instance of the CountlyConfiguration</returns>
        public CountlyConfiguration SetMaxValueSize(int size)
        {
            MaxValueSize = size;

            return this;
        }

        /// <summary>
        /// Sets the maximum length of the picture URL of the user. A longer one is cut. By default it is 4096.
        /// </summary>
        /// <param name="size">at least 1</param>
        /// <returns>Modified instance of the CountlyConfiguration</returns>
        public CountlyConfiguration SetMaxValueSizePicture(int size)
        {
            MaxValueSizePicture = size;

            return this;
        }

        /// <summary>
        /// Set max amount of custom (dev provided) segmentation in one event
        /// </summary>
        /// <returns>Modified instance of the CountlyConfiguration</returns>
        public CountlyConfiguration SetMaxSegmentationValues(int values)
        {
            MaxSegmentationValues = values;

            return this;
        }

        /// <summary>
        /// Set the limit of how many stack trace lines would be recorded per thread
        /// </summary>
        /// <returns>Modified instance of the CountlyConfiguration</returns>
        public CountlyConfiguration SetMaxStackTraceLinesPerThread(int lines)
        {
            MaxStackTraceLinesPerThread = lines;

            return this;
        }

        /// <summary>
        /// Set the limit of how many characters are allowed per stack trace line, and in the message of a crash report
        /// </summary>
        /// <returns>Modified instance of the CountlyConfiguration</returns>
        public CountlyConfiguration SetMaxStackTraceLineLength(int length)
        {
            MaxStackTraceLineLength = length;

            return this;
        }

        /// <summary>
        /// Set threshold value for the number of events that can be stored locally.
        /// </summary>
        /// <returns>Modified instance of the CountlyConfiguration</returns>
        public CountlyConfiguration SetEventQueueSizeToSend(int threshold)
        {
            EventQueueThreshold = threshold;

            return this;
        }

        /// <summary>
        /// Set limit for the number of requests that can be stored locally.
        /// </summary>
        /// <returns>Modified instance of the CountlyConfiguration</returns>
        public CountlyConfiguration SetMaxRequestQueueSize(int limit)
        {
            StoredRequestLimit = limit;

            return this;
        }

        /// <summary>
        /// Adds HTTP headers to every request to the server, for example for a proxy that asks for a token. Use
        /// "AddCustomNetworkRequestHeaders" of "Countly.Instance" to change them later. A WebGL build can only send them to a server
        /// that allows them (CORS).
        /// </summary>
        /// <param name="headers">the headers by their names</param>
        /// <returns>Modified instance of the CountlyConfiguration</returns>
        public CountlyConfiguration AddCustomNetworkRequestHeaders(Dictionary<string, string> headers)
        {
            foreach (KeyValuePair<string, string> header in headers ?? new Dictionary<string, string>()) {
                CustomNetworkRequestHeaders[header.Key] = header.Value;
            }

            return this;
        }

        /// <summary>
        /// Sets how long a request may wait for the server before it counts as failed. The upload of a large request gets more
        /// time. By default it is 30 seconds.
        /// </summary>
        /// <param name="seconds">at least 1</param>
        /// <returns>Modified instance of the CountlyConfiguration</returns>
        public CountlyConfiguration SetRequestTimeoutDuration(int seconds)
        {
            RequestTimeoutDuration = seconds;

            return this;
        }

        /// <summary>
        /// Sets how long the queued requests wait after one of them failed, before it is tried again. By default it is 60 seconds.
        /// "Countly.Instance.AttemptToSendStoredRequests" tries again right away.
        /// </summary>
        /// <param name="seconds">at least 1</param>
        /// <returns>Modified instance of the CountlyConfiguration</returns>
        public CountlyConfiguration SetFailedRequestCooldown(int seconds)
        {
            FailedRequestCooldown = seconds;

            return this;
        }

        /// <summary>
        /// Drops a stored request that could not be sent for this many hours. By default every request is kept until it is sent.
        /// The SDK Behavior Settings can change this time.
        /// </summary>
        /// <param name="hours">at least 0, which keeps every request</param>
        /// <returns>Modified instance of the CountlyConfiguration</returns>
        public CountlyConfiguration SetRequestDropAgeHours(int hours)
        {
            RequestDropAgeHours = hours;

            return this;
        }

        /// <summary>
        /// Compresses the requests with gzip, which saves mobile data. The SDK does this only for a server that says in its answer
        /// with the SDK Behavior Settings that it reads compressed requests, and only when it makes the request smaller.
        /// </summary>
        /// <returns>Modified instance of the CountlyConfiguration</returns>
        public CountlyConfiguration EnableRequestCompression()
        {
            IsRequestCompressionEnabled = true;

            return this;
        }

        /// <summary>
        /// Lets the SDK go on with the queued requests when the server answers slowly. By default it pauses for a minute then, so
        /// that the server can recover. The server can turn this pause on again.
        /// </summary>
        /// <returns>Modified instance of the CountlyConfiguration</returns>
        public CountlyConfiguration DisableBackoffMechanism()
        {
            IsBackoffMechanismDisabled = true;

            return this;
        }

        /// <summary>
        /// Set the maximum amount of breadcrumbs.
        /// </summary>
        /// <returns>Modified instance of the CountlyConfiguration</returns>
        public CountlyConfiguration SetMaxBreadcrumbCount(int amount)
        {
            TotalBreadcrumbsAllowed = amount;

            return this;
        }

        /// <summary>
        /// Disables uncaught crash reporting.
        /// </summary>
        /// <returns>Modified instance of the CountlyConfiguration</returns>
        public CountlyConfiguration DisableAutomaticCrashReporting()
        {
            EnableAutomaticCrashReporting = false;

            return this;
        }

        /// <summary>
        /// Sets a callback that sees every crash before its report is sent, for example to remove personal data. It can change
        /// the data of the crash, and returns true to drop the crash. It runs on the main thread. When it throws an exception,
        /// the crash is dropped.
        /// </summary>
        /// <param name="callback">returns true for a crash that must not be sent</param>
        /// <returns>Modified instance of the CountlyConfiguration</returns>
        public CountlyConfiguration SetGlobalCrashFilterCallback(GlobalCrashFilterCallback callback)
        {
            CrashFilter = callback;

            return this;
        }

        /// <summary>
        /// Leaves the views stopped when the app comes back from the background. By default the SDK stops the running views when
        /// the app goes to the background, and starts them again as new visits when it comes back. This option is for an app
        /// that starts its views itself then.
        /// </summary>
        /// <returns>Modified instance of the CountlyConfiguration</returns>
        public CountlyConfiguration DisableViewRestartForManualRecording()
        {
            RestartViews = false;

            return this;
        }

        /// <summary>
        /// Lets the SDK record every scene as a view with the name of the scene, from the time it becomes the active scene until
        /// another one does. Calls that start, stop, pause or resume a view are ignored then.
        /// </summary>
        /// <returns>Modified instance of the CountlyConfiguration</returns>
        public CountlyConfiguration EnableAutomaticViewTracking()
        {
            _isAutomaticViewTrackingEnabled = true;

            return this;
        }

        /// <summary>
        /// Sets the scenes that automatic view tracking does not record, for example a loading screen. The view before such a
        /// scene goes on until the next scene that is recorded.
        /// </summary>
        /// <param name="sceneNames">names of the scenes</param>
        /// <returns>Modified instance of the CountlyConfiguration</returns>
        public CountlyConfiguration SetAutomaticViewTrackingExclusions(string[] sceneNames)
        {
            AutomaticViewTrackingExclusions = sceneNames == null ? new string[0] : (string[])sceneNames.Clone();

            return this;
        }

        /// <summary>
        /// Disables the SDK health check. Once after initialization the SDK sends the server a short report about its
        /// own state: how many warnings and errors it logged, the last request the server refused, how often its
        /// session, event, view and crash methods were called, and which known problems occurred. It carries no data
        /// the app recorded, and the server shows it in SDK Manager. With this option the report is not sent; the SDK
        /// keeps counting.
        /// </summary>
        /// <returns>Modified instance of the CountlyConfiguration</returns>
        public CountlyConfiguration DisableHealthCheck()
        {
            HealthCheckEnabled = false;

            return this;
        }

        /// <summary>
        /// Provides the SDK behavior settings that the SDK uses until it has the first answer of the server, for example
        /// when the app starts for the first time without an internet connection. They take precedence over the other
        /// options of this configuration.
        /// </summary>
        /// <param name="sdkBehaviorSettings">the settings as JSON, in the format of the server's answer, for example {"v":2,"t":1742459739383,"c":{"lkl":64}}</param>
        /// <returns>Modified instance of the CountlyConfiguration</returns>
        public CountlyConfiguration SetSDKBehaviorSettings(string sdkBehaviorSettings)
        {
            ProvidedBehaviorSettings = sdkBehaviorSettings ?? "";

            return this;
        }

        /// <summary>
        /// Disables the requests that ask the server for the SDK behavior settings. The settings that are already stored,
        /// or provided with "SetSDKBehaviorSettings", still apply.
        /// </summary>
        /// <returns>Modified instance of the CountlyConfiguration</returns>
        public CountlyConfiguration DisableSDKBehaviorSettingsUpdates()
        {
            AreBehaviorSettingsUpdatesDisabled = true;

            return this;
        }

        /// <summary>
        /// Lets the SDK download all remote config values by itself: at the end of init, when the remote config consent is
        /// given, and after a change of the device ID, the app key or the server URL.
        /// </summary>
        /// <returns>Modified instance of the CountlyConfiguration</returns>
        public CountlyConfiguration EnableRemoteConfigAutomaticTriggers()
        {
            IsRemoteConfigDownloadedAutomatically = true;

            return this;
        }

        /// <summary>
        /// Keeps the remote config values after a change of the device ID, until the next download of all values. Such a value
        /// can belong to the earlier user, which its "IsCurrentUsersData" tells. By default the values are deleted.
        /// </summary>
        /// <returns>Modified instance of the CountlyConfiguration</returns>
        public CountlyConfiguration EnableRemoteConfigValueCaching()
        {
            AreRemoteConfigValuesCached = true;

            return this;
        }

        /// <summary>
        /// Registers a callback for every remote config download, also for the ones the SDK starts by itself. It runs on the
        /// main thread.
        /// </summary>
        /// <param name="callback">gets the result and the values of the download</param>
        /// <returns>Modified instance of the CountlyConfiguration</returns>
        public CountlyConfiguration RemoteConfigRegisterGlobalCallback(RCDownloadCallback callback)
        {
            RemoteConfigCallbacks.Add(callback);

            return this;
        }

        /// <summary>
        /// Lets the user take part in the A/B tests of all remote config values that are downloaded. By default a user takes
        /// part once the app uses a value, see "GetValueAndEnroll" and "EnrollIntoABTestsForKeys" of
        /// "Countly.Instance.RemoteConfigs". Use this only when everyone who downloads the values also sees what is tested.
        /// </summary>
        /// <returns>Modified instance of the CountlyConfiguration</returns>
        public CountlyConfiguration EnrollABOnRCDownload()
        {
            IsABEnrolledOnRCDownload = true;

            return this;
        }

        /// <summary>
        /// Enables requirement of the consent.
        /// </summary>
        /// <returns>Modified instance of the CountlyConfiguration</returns>
        public CountlyConfiguration SetRequiresConsent(bool enable)
        {
            RequiresConsent = enable;

            return this;
        }

        /// <summary>
        /// Lets the SDK record before the user has decided about the consent. Until the consent is given or removed for all
        /// features, the SDK records as with consent, but keeps everything in memory and sends nothing. "GiveConsentAll" stores
        /// and sends what was recorded, "RemoveAllConsent" deletes it. It is lost when the app ends before that. Push, star
        /// rating, feedback and remote config wait for the consent. The decision is not stored, so give or remove the consent
        /// after every init. After a device ID change without merge, the next user has not decided yet. This option has an
        /// effect only while consent is required. With it, consent is given and removed for all features at once only.
        /// </summary>
        /// <returns>Modified instance of the CountlyConfiguration</returns>
        public CountlyConfiguration EnableTempConsentMode()
        {
            IsTempConsentModeEnabled = true;

            return this;
        }

        /// <summary>
        /// Sets user properties that would be sent as soon as possible
        /// </summary>
        /// <returns>Modified instance of the CountlyConfiguration</returns>
        public CountlyConfiguration SetUserProperties(Dictionary<string, object> userProperties)
        {
            providedUserProperties = userProperties;
            return this;
        }

        /// <summary>
        /// Disables automatic sending of user properties on session start
        /// </summary>
        /// <returns>Modified instance of the CountlyConfiguration</returns>
        public CountlyConfiguration DisableAutoSendUserPropertiesOnSessions()
        {
            AutoSendUserPropertiesOnSessions = false;
            return this;
        }
        #endregion
        #region Getters

        /// <summary>
        /// Returns the URL of the Countly server to submit data to.
        /// </summary>
        public string GetServerUrl() { return ServerUrl; }

        /// <summary>
        /// Returns the App key for the application being tracked.
        /// </summary>
        public string GetAppKey() { return AppKey; }

        /// <summary>
        /// Returns the Unique ID for the device the app is running on.
        /// </summary>
        public string GetDeviceId() { return DeviceId; }

        /// <summary>
        /// Returns the parameter that prevents tampering.
        /// </summary>
        public string GetParameterTamperingProtectionSalt() { return Salt; }

        /// <summary>
        /// Returns true if "EnableForcedHttpPost" was called. It has no effect, as every request is sent as an HTTP POST.
        /// </summary>
        [Obsolete("IsForcedHttpPostEnabled is deprecated. Every request is sent as an HTTP POST.")]
        public bool IsForcedHttpPostEnabled() { return EnablePost; }

        /// <summary>
        /// Returns true if it's set to enable countly internal debugging logs.
        /// </summary>
        public bool IsLoggingEnabled() { return EnableConsoleLogging; }

        /// <summary>
        /// Returns the mode of push notification.
        /// </summary>
        public TestMode GetNotificationMode() { return NotificationMode; }

        /// <summary>
        /// Returns the interval for the automatic update calls
        /// </summary>
        public int GetUpdateSessionTimerDelay() { return BehaviorSettings.SessionUpdateInterval ?? SessionDuration; }

        /// <summary>
        /// Returns the maximum size of all string keys
        /// </summary>
        public int GetMaxKeyLength() { return BehaviorSettings.MaxKeyLength ?? MaxKeyLength; }

        /// <summary>
        /// Returns the maximum size of all values in our key-value pairs
        /// </summary>
        public int GetMaxValueSize() { return BehaviorSettings.MaxValueSize ?? MaxValueSize; }

        /// <summary>
        /// Returns the maximum amount of custom (dev provided) segmentation in one event
        /// </summary>
        public int GetMaxSegmentationValues() { return BehaviorSettings.MaxSegmentationValues ?? MaxSegmentationValues; }

        /// <summary>
        /// Returns the limit for how many stack trace lines would be recorded per thread
        /// </summary>
        public int GetMaxStackTraceLinesPerThread() { return BehaviorSettings.MaxStackTraceLinesPerThread ?? MaxStackTraceLinesPerThread; }

        /// <summary>
        /// Returns the limit for how many characters are allowed per stack trace line
        /// </summary>
        public int GetMaxStackTraceLineLength() { return BehaviorSettings.MaxStackTraceLineLength ?? MaxStackTraceLineLength; }

        /// <summary>
        /// Returns the threshold value for the number of events that can be stored locally.
        /// </summary>
        public int GetEventQueueSizeToSend() { return BehaviorSettings.EventQueueSize ?? EventQueueThreshold; }

        /// <summary>
        /// Returns the limit for the number of requests that can be stored locally.
        /// </summary>
        public int GetMaxRequestQueueSize() { return BehaviorSettings.RequestQueueSize ?? StoredRequestLimit; }

        /// <summary>
        /// Returns the age in hours at which a stored request is dropped, 0 to keep every request.
        /// </summary>
        internal int GetRequestDropAgeHours() { return BehaviorSettings.RequestDropAge ?? RequestDropAgeHours; }

        /// <summary>
        /// Returns the maximum amount of breadcrumbs.
        /// </summary>
        public int GetMaxBreadcrumbCount() { return BehaviorSettings.MaxBreadcrumbCount ?? TotalBreadcrumbsAllowed; }

        /// <summary>
        /// Returns true if uncaught crash reporting is enabled.
        /// </summary>
        public bool IsAutomaticCrashReportingEnabled() { return BehaviorSettings.AutomaticCrashReporting ?? EnableAutomaticCrashReporting; }

        /// <summary>
        /// Returns true if consent is required.
        /// </summary>
        public bool IsConsentRequired() { return BehaviorSettings.ConsentRequired ?? RequiresConsent; }

        /// <summary>
        /// Returns true unless the health check was disabled.
        /// </summary>
        public bool IsHealthCheckEnabled() { return HealthCheckEnabled; }

        /// <summary>
        /// Returns provided user properties set.
        /// </summary>
        /// <returns></returns>
        public Dictionary<string, object> GetUserProperties() { return providedUserProperties; }
        #endregion
    }
}
