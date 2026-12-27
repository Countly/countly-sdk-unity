using System;
using System.Collections;
using System.Runtime.CompilerServices;
using System.Collections.Generic;
using Notifications;
using Notifications.Impls;
using Plugins.CountlySDK.Helpers;
using Plugins.CountlySDK.Models;
using Plugins.CountlySDK.Persistance.Entities;
using Plugins.CountlySDK.Persistance.Repositories;
using Plugins.CountlySDK.Persistance.Repositories.Impls;
using Plugins.CountlySDK.Services;
using Plugins.iBoxDB;
using UnityEngine;
using Plugins.CountlySDK.Enums;

[assembly: InternalsVisibleTo("PlayModeTests")]
namespace Plugins.CountlySDK
{
    public class Countly : MonoBehaviour
    {
        /// <summary>
        /// Return Countly shared instance.
        /// </summary>
        /// <returns>Countly</returns>
        public static Countly Instance
        {
            get {
                if (_instance == null) {
                    GameObject gameObject = new GameObject("_countly");
                    _instance = gameObject.AddComponent<Countly>();
                }
                return _instance;
            }
            internal set {
                _instance = value;
            }
        }

        /// <summary>
        /// Check if SDK has been initialized.
        /// </summary>
        /// <returns>bool</returns>
        public bool IsSDKInitialized { get; private set; }

        /// <summary>
        /// Check/Update consent for a particular feature.
        /// </summary>
        ///<returns>ConsentCountlyService</returns>
        public ConsentCountlyService Consents { get; private set; }

        /// <summary>
        /// Exposes functionality to record crashes/errors and record breadcrumbs.
        /// </summary>
        /// <returns>CrashReportsCountlyService</returns>
        public CrashReportsCountlyService CrashReports { get; private set; }

        /// <summary>
        /// Exposes functionality to get the current device ID and change id.
        /// </summary>
        /// <returns>DeviceIdCountlyService</returns>
        public DeviceIdCountlyService Device { get; private set; }

        /// <summary>
        /// Exposes functionality to record custom events.
        /// </summary>
        /// <returns>EventCountlyService</returns>
        public EventCountlyService Events { get; private set; }

        /// <summary>
        /// Exposes functionality to set location parameters.
        /// </summary>
        /// <returns>LocationService</returns>
        public Services.LocationService Location { get; private set; }

        /// <summary>
        /// Exposes functionality to download the remote config values and to read the stored ones, and to let the user take part
        /// in A/B tests.
        /// </summary>
        /// <returns>RemoteConfigCountlyService</returns>
        public RemoteConfigCountlyService RemoteConfigs { get; private set; }

        /// <summary>
        /// Exposes functionality to begin, update and end the sessions, for an app that uses "EnableManualSessionControl".
        /// </summary>
        public ISessionModule Sessions => Session;

        /// <summary>
        /// Exposes functionality to report start rating.
        /// </summary>
        /// <returns>StarRatingCountlyService</returns>
        public StarRatingCountlyService StarRating { get; private set; }

        /// <summary>
        /// Exposes functionality to set and change custom user properties and interact with custom property modifiers.
        /// </summary>
        /// <returns>UserDetailsCountlyService</returns>
        [Obsolete("UserDetailsCountlyService is deprecated and will be removed in the future. Please use UserProfile instead.")]
        public UserDetailsCountlyService UserDetails { get; private set; }

        /// <summary>
        /// Exposes functionality for managing view lifecycle with segmentation options. Includes global view segmentation and adding segmentation to ongoing views.
        /// </summary>
        public IViewModule Views { get; private set; }

        /// <summary>
        /// Exposes functionality to set and change custom user properties and interact with custom property modifiers.
        /// </summary>
        public IUserProfileModule UserProfile { get; private set; }

        /// <summary>
        /// Add callbacks to listen to push notification events for when a notification is received and when it is clicked.
        /// </summary>
        /// <returns>NotificationsCallbackService</returns>
        public NotificationsCallbackService Notifications { get; set; }
        public CountlyAuthModel Auth;
        public CountlyConfigModel Config;
        internal SessionCountlyService Session { get; set; }
        internal InitializationCountlyService Initialization { get; private set; }
        internal RequestCountlyHelper RequestHelper;
        internal CountlyUtils Utils;
        internal CountlyConfiguration Configuration;
        internal StorageAndMigrationHelper StorageHelper;
        internal HealthCheckCountlyService HealthCheck { get; private set; }
        internal BehaviorSettingsCountlyService BehaviorSettings { get; private set; }
        internal readonly object lockObj = new object();
        private bool _logSubscribed;
        private readonly List<AbstractBaseService> _listeners = new List<AbstractBaseService>();
        private CountlyLogHelper _logHelper;
        private static Countly _instance;
        private PushCountlyService _push;
        private CountlyMainThreadHandler countlyMainThreadHandler;

        #region SDK limit defaults
        internal const int MaxKeyLengthDefault = 128;
        internal const int MaxValueSizeDefault = 256;
        internal const int MaxValueSizePictureDefault = 4096;
        internal const int MaxSegmentationValuesDefault = 100;
        internal const int MaxBreadcrumbCountDefault = 100;
        internal const int MaxStackTraceLinesPerThreadDefault = 30;
        internal const int MaxStackTraceLineLengthDefault = 200;
        internal const int MaxStackTraceThreadCountDefault = 30;
        #endregion

        /// <summary>
        /// Initialize SDK at the start of your app
        /// </summary>
        private void Awake()
        {
            if (_instance != null && _instance != this && _instance.IsSDKInitialized) {
                // The scene with the prefab was loaded again. The SDK that already works goes on, as it has the database open.
                Destroy(this);
                return;
            }

            DontDestroyOnLoad(gameObject);
            Instance = this;
            countlyMainThreadHandler = CountlyMainThreadHandler.Instance;
            CreateServicesBeforeInit();
            //Auth and Config will not be null in case initializing through countly prefab
            if (Auth != null && Config != null) {
                Init(new CountlyConfiguration(Auth, Config));
            }
        }

        /// <summary>
        /// Creates the services that exist until init, so that an early call does not throw. They have no storage. Nothing has
        /// consent in them, which makes them ignore every call.
        /// </summary>
        private void CreateServicesBeforeInit()
        {
            Configuration = new CountlyConfiguration().SetRequiresConsent(true);
            _logHelper = new CountlyLogHelper(Configuration);
            Init(new RequestBuilder(), null, null, null);
            Configuration.IsBeforeInit = true;
        }

        public void Init(CountlyConfiguration configuration)
        {
            // Check if the current thread is the main thread
            if (countlyMainThreadHandler.IsMainThread()) {
                // If on the main thread, initialize directly
                InitInternal(configuration);
            } else {
                // If not on the main thread, schedule initialization on the main thread
                // This ensures that SDK is initialized on the main thread
                countlyMainThreadHandler.RunOnMainThread(() => { InitInternal(configuration); });

                // Avoid potential issues with SDK initialization on non-main threads
                Debug.LogWarning("[Countly] Init, Initialization process is being moved to the main thread. Ensure this is intended behavior.");
            }
        }

        public void InitInternal(CountlyConfiguration configuration)
        {
            if (IsSDKInitialized) {
                _logHelper.Warning("[Countly] InitInternal, SDK has already been initialized, 'Init' should not be called a second time!");
                _logHelper.RecordLogCode("w110");
                return;
            }

            Configuration = configuration;
            // The values of the developer are checked first, and the object can come from an earlier init
            configuration.BehaviorSettings = BehaviorSettingsModel.Empty;
            _logHelper = new CountlyLogHelper(Configuration);
            HealthCheck = new HealthCheckCountlyService(_logHelper);
            _logHelper.SetHealthCheck(HealthCheck);
            _logHelper.Info($"[Countly] InitInternal, Initializing Countly, SdkName: [{Constants.SdkName}], SdkVersion: [{Constants.SdkVersion}]");
            configuration.metricHelper = new MetricHelper(configuration.overridenMetrics);

            if (configuration.Parent != null) {
                transform.parent = configuration.Parent.transform;
            }

            if (string.IsNullOrEmpty(configuration.GetServerUrl())) {
                throw new ArgumentNullException(configuration.GetServerUrl(), "Server URL is required.");
            }

            if (string.IsNullOrEmpty(configuration.GetAppKey())) {
                throw new ArgumentNullException(configuration.GetAppKey(), "App Key is required.");
            }

            string serverUrl = configuration.GetServerUrl().Trim();
            if (serverUrl.EndsWith("/", StringComparison.Ordinal)) {
                _logHelper.Warning($"[Countly] InitInternal, The server URL: [{serverUrl}] ends with \"/\", which is removed.");
                serverUrl = serverUrl.TrimEnd('/');
            }
            configuration.ServerUrl = serverUrl;

            if (!CountlyUtils.IsValidServerUrl(serverUrl)) {
                _logHelper.Error($"[Countly] InitInternal, Invalid server URL: [{serverUrl}]. Requests to it can fail, because it is not an absolute \"http\" or \"https\" URL without a query and a fragment.");
            }

            _logHelper.Debug($"[Countly] InitInternal, SDK initialized with the URL: [{configuration.GetServerUrl()}] and the appKey: [{configuration.GetAppKey()}]");

            if (configuration.GetUpdateSessionTimerDelay() < 1) {
                _logHelper.Warning("[Countly] InitInternal, Invalid session duration: less than 1. Setting it to the minimum allowed value of 1.");
                _logHelper.RecordLogCode("w121");
                configuration.SetUpdateSessionTimerDelay(1);
            }
            _logHelper.Debug($"[Countly] InitInternal, Final session duration: [{configuration.GetUpdateSessionTimerDelay()}]");

            if (configuration.GetParameterTamperingProtectionSalt() != null) {
                _logHelper.Debug("[Countly] InitInternal, Parameter Tampering Protection enabled.");
            }

#pragma warning disable CS0618
            if (configuration.IsForcedHttpPostEnabled()) {
#pragma warning restore CS0618
                _logHelper.Warning("[Countly] InitInternal, \"EnableForcedHttpPost\" and \"EnablePost\" are deprecated and have no effect, because every request is sent as an HTTP POST.");
                _logHelper.RecordLogCode("w120");
            }

            if (configuration.GetNotificationMode() != TestMode.None) {
                _logHelper.Debug("[Countly] InitInternal, Push Notifications enabled.");
            }

            if (configuration.EnableTestMode) {
                _logHelper.Warning("[Countly] InitInternal, Test mode enabled.");
            }

            if (configuration.IsAutomaticCrashReportingEnabled()) {
                _logHelper.Debug("[Countly] InitInternal, Automatic Crash Reporting enabled.");
            }

            if (configuration.GetEventQueueSizeToSend() < 1) {
                _logHelper.Warning("[Countly] InitInternal, Invalid Event Queue Size: less than 1. Setting it to the minimum allowed value of 1.");
                _logHelper.RecordLogCode("w121");
                configuration.SetEventQueueSizeToSend(1);
            }
            _logHelper.Debug($"[Countly] InitInternal, Final Event Queue Size: [{configuration.GetEventQueueSizeToSend()}]");

            if (configuration.GetMaxRequestQueueSize() < 1) {
                _logHelper.Warning("[Countly] InitInternal, Invalid Request Queue Size: less than 1. Setting it to the minimum allowed value of 1.");
                _logHelper.RecordLogCode("w121");
                configuration.SetMaxRequestQueueSize(1);
            }
            _logHelper.Debug($"[Countly] InitInternal, Final Request Queue Size: [{configuration.GetMaxRequestQueueSize()}]");

            if (configuration.GetMaxKeyLength() != MaxKeyLengthDefault) {
                if (configuration.GetMaxKeyLength() < 1) {
                    configuration.SetMaxKeyLength(1);
                    _logHelper.Warning("[Countly] InitInternal, 'maxKeyLength' provided is less than 1. Resetting to 1.");
                    _logHelper.RecordLogCode("w121");
                }
                _logHelper.Info($"[Countly] InitInternal, 'maxKeyLength' overridden: [{configuration.GetMaxKeyLength()}]");
            }

            if (configuration.GetMaxValueSize() != MaxValueSizeDefault) {
                if (configuration.GetMaxValueSize() < 1) {
                    configuration.SetMaxValueSize(1);
                    _logHelper.Warning("[Countly] InitInternal, 'maxValueSize' provided is less than 1. Resetting to 1.");
                    _logHelper.RecordLogCode("w121");
                }
                _logHelper.Info($"[Countly] InitInternal, 'maxValueSize' overridden: [{configuration.GetMaxValueSize()}]");
            }

            if (configuration.MaxValueSizePicture < 1) {
                _logHelper.Warning($"[Countly] InitInternal, 'maxValueSizePicture' provided is less than 1: [{configuration.MaxValueSizePicture}]. Using the default: [{MaxValueSizePictureDefault}].");
                _logHelper.RecordLogCode("w121");
                configuration.SetMaxValueSizePicture(MaxValueSizePictureDefault);
            }

            if (configuration.RequestDropAgeHours < 0) {
                _logHelper.Warning($"[Countly] InitInternal, 'requestDropAgeHours' provided is less than 0: [{configuration.RequestDropAgeHours}]. Keeping every request.");
                _logHelper.RecordLogCode("w121");
                configuration.SetRequestDropAgeHours(0);
            }

            if (configuration.GetMaxSegmentationValues() != MaxSegmentationValuesDefault) {
                if (configuration.GetMaxSegmentationValues() < 1) {
                    configuration.SetMaxSegmentationValues(1);
                    _logHelper.Warning("[Countly] InitInternal, 'maxSegmentationValues' provided is less than 1. Resetting to 1.");
                    _logHelper.RecordLogCode("w121");
                }
                _logHelper.Info($"[Countly] InitInternal, 'maxSegmentationValues' overridden: [{configuration.GetMaxSegmentationValues()}]");
            }

            if (configuration.GetMaxBreadcrumbCount() != MaxBreadcrumbCountDefault) {
                if (configuration.GetMaxBreadcrumbCount() < 1) {
                    configuration.SetMaxBreadcrumbCount(1);
                    _logHelper.Warning("[Countly] InitInternal, 'maxBreadcrumbCount' provided is less than 1. Resetting to 1.");
                    _logHelper.RecordLogCode("w121");
                }
                _logHelper.Info($"[Countly] InitInternal, 'maxBreadcrumbCount' overridden: [{configuration.GetMaxBreadcrumbCount()}]");
            }

            if (configuration.GetMaxStackTraceLinesPerThread() != MaxStackTraceLinesPerThreadDefault) {
                if (configuration.GetMaxStackTraceLinesPerThread() < 1) {
                    configuration.SetMaxStackTraceLinesPerThread(1);
                    _logHelper.Warning("[Countly] InitInternal, 'maxStackTraceLinesPerThread' provided is less than 1. Resetting to 1.");
                    _logHelper.RecordLogCode("w121");
                }
                _logHelper.Info($"[Countly] InitInternal, 'maxStackTraceLinesPerThread' overridden: [{configuration.GetMaxStackTraceLinesPerThread()}]");
            }

            if (configuration.GetMaxStackTraceLineLength() != MaxStackTraceLineLengthDefault) {
                if (configuration.GetMaxStackTraceLineLength() < 1) {
                    configuration.SetMaxStackTraceLineLength(1);
                    _logHelper.Warning("[Countly] InitInternal, 'maxStackTraceLineLength' provided is less than 1. Resetting to 1.");
                    _logHelper.RecordLogCode("w121");
                }
                _logHelper.Info($"[Countly] InitInternal, 'maxStackTraceLineLength' overridden: [{configuration.GetMaxStackTraceLineLength()}]");
            }

            if (configuration.SafeEventIDGenerator == null) {
                configuration.SafeEventIDGenerator = new SafeIDGenerator();
            }

            if (configuration.SafeViewIDGenerator == null) {
                configuration.SafeViewIDGenerator = new SafeIDGenerator();
            }

            BehaviorSettingsCountlyService.UseInitialSettings(configuration, _logHelper);
            FirstLaunchAppHelper.Process();
            RequestBuilder requestBuilder = new RequestBuilder();
            StorageHelper = new StorageAndMigrationHelper(_logHelper, requestBuilder);
            StorageHelper.OpenDB();

            IDictionary<string, object> migrationParams = new Dictionary<string, object>
            {
                {StorageAndMigrationHelper.key_from_2_to_3_custom_id_set, configuration.GetDeviceId() != null },
            };

            StorageHelper.RunMigration(migrationParams);
            Init(requestBuilder, StorageHelper.RequestRepo, StorageHelper.EventRepo, StorageHelper.ConfigDao);
            Device.InitDeviceId(configuration.GetDeviceId());
            int refused = RequestHelper.RemoveRequestsWithoutDeviceId();
            if (refused > 0) {
                _logHelper.Warning($"[Countly] InitInternal, removed stored requests without a device ID, as the server refuses them: [{refused}]");
            }
            OnInitialisationComplete();
            _logHelper.Debug("[Countly] InitInternal, Finished Initializing SDK.");
        }

        private void Init(RequestBuilder requestBuilder, RequestRepository requestRepo,
            NonViewEventRepository nonViewEventRepo, Dao<ConfigEntity> configDao)
        {
            CountlyUtils countlyUtils = new CountlyUtils(this);
            Utils = countlyUtils;
            RequestHelper = new RequestCountlyHelper(Configuration, _logHelper, countlyUtils, requestBuilder, requestRepo, this);
            Consents = new ConsentCountlyService(Configuration, _logHelper, Consents, RequestHelper);
            Events = new EventCountlyService(Configuration, _logHelper, RequestHelper, nonViewEventRepo, Consents, countlyUtils);
            Location = new Services.LocationService(Configuration, _logHelper, RequestHelper, Consents);
            Notifications = new NotificationsCallbackService(Configuration, _logHelper);
            ProxyNotificationsService notificationsService = new ProxyNotificationsService(transform, Configuration, _logHelper, InternalStartCoroutine, Events);
            _push = new PushCountlyService(Configuration, _logHelper, RequestHelper, notificationsService, Notifications, Consents);
            Session = new SessionCountlyService(Configuration, _logHelper, Events, RequestHelper, Location, Consents, this);
            CrashReports = new CrashReportsCountlyService(Configuration, _logHelper, RequestHelper, Consents);
            Initialization = new InitializationCountlyService(Configuration, _logHelper, Location, Session, Consents);
            RemoteConfigs = new RemoteConfigCountlyService(Configuration, _logHelper, RequestHelper, countlyUtils, configDao, Consents, requestBuilder);
            StarRating = new StarRatingCountlyService(Configuration, _logHelper, Consents, Events);
            UserDetails = new UserDetailsCountlyService(Configuration, _logHelper, RequestHelper, countlyUtils, Consents);
            UserProfile = new UserProfile(this, Configuration, _logHelper, RequestHelper, countlyUtils, Consents, Events);
            Views = new ViewCountlyService(this, countlyUtils, Configuration, _logHelper, Events, Consents);
            Device = new DeviceIdCountlyService(Configuration, _logHelper, Session, RequestHelper, Events, countlyUtils, Consents);
            BehaviorSettings = new BehaviorSettingsCountlyService(this, Configuration, _logHelper, requestBuilder, Consents);
            RequestHelper.MergeRequestSent += BehaviorSettings.FetchAfterMerge;
            HealthCheck?.SetConsentProvider(consent => Consents.IsConsentGiven(consent), () => Consents.IsUndecided);

            CreateListOfIBaseService();
            RegisterListenersToServices();
        }

        private async void OnInitialisationComplete()
        {
            lock (lockObj) {
                Consents.StoreEarlierEvents();
                IsSDKInitialized = true;
                _ = Initialization.OnInitialisationComplete();
                foreach (AbstractBaseService listener in _listeners) {
                    listener.OnInitializationCompleted();
                }
            }

            await HealthCheck.SendHealthCheckAsync(Configuration, RequestHelper, Consents);
        }

        private void CreateListOfIBaseService()
        {
            _listeners.Clear();

            _listeners.Add(_push);
            // Before the services that record something when a consent is removed, as every event saves the pending profile first
            _listeners.Add((UserProfile)UserProfile);
            _listeners.Add((ViewCountlyService)Views);
            _listeners.Add(Events);
            _listeners.Add(Device);
            _listeners.Add(Session);
            _listeners.Add(Location);
            _listeners.Add(Consents);
            _listeners.Add(StarRating);
            _listeners.Add(UserDetails);
            _listeners.Add(CrashReports);
            _listeners.Add(RemoteConfigs);
            _listeners.Add(Initialization);
            _listeners.Add(BehaviorSettings);
        }

        private void RegisterListenersToServices()
        {
            Device.Listeners = _listeners;
            Consents.Listeners = _listeners;
            BehaviorSettings.Listeners = _listeners;

            foreach (AbstractBaseService listener in _listeners) {
                listener.LockObj = lockObj;
            }
        }

        /// <summary>
        /// Changes the server URL of new and queued requests, in memory only: the next init uses the configured URL.
        /// An invalid URL is ignored.
        /// </summary>
        /// <param name="serverUrl">absolute "http" or "https" URL of the new server, trailing "/" characters are removed</param>
        public void ChangeServerUrl(string serverUrl)
        {
            RunIfInitialized(nameof(ChangeServerUrl), () => {
                _logHelper.Info($"[Countly] ChangeServerUrl, serverUrl: [{serverUrl}]");

                string url = serverUrl?.TrimEnd('/');
                if (!CountlyUtils.IsValidServerUrl(url)) {
                    _logHelper.Error($"[Countly] ChangeServerUrl, Invalid server URL: [{serverUrl}]. The current server URL stays in use.");
                    _logHelper.RecordLogCode("e102");
                    return;
                }

                Utils.SetServerUrl(url);
                RequestHelper.EndCooldown();
                SendCatchUpRequests();
                BehaviorSettings.CancelFetch();
                BehaviorSettings.Fetch();
                RemoteConfigs.ServerChanged();
            });
        }

        /// <summary>
        /// Changes the app key of new requests, in memory only: the next init uses the configured app key.
        /// Before the change, it stops the running views, queues the recorded events and user profile changes and ends the session,
        /// all with the old key. Afterwards it clears the stored remote config values, or marks them with value caching, and begins a
        /// new session if one was running.
        /// Queued requests keep their app key. An invalid or unchanged app key is ignored.
        /// </summary>
        /// <param name="appKey">app key of the new app</param>
        public void ChangeAppKey(string appKey)
        {
            RunIfInitialized(nameof(ChangeAppKey), () => {
                _logHelper.Info($"[Countly] ChangeAppKey, appKey: [{appKey}]");

                if (Utils.IsNullEmptyOrWhitespace(appKey) || appKey == "YOUR_APP_KEY") {
                    _logHelper.Error($"[Countly] ChangeAppKey, Invalid app key: [{appKey}]. The current app key stays in use.");
                    _logHelper.RecordLogCode("e103");
                    return;
                }

                if (appKey == Utils.AppKey) {
                    _logHelper.Warning("[Countly] ChangeAppKey, Same app key provided. Will be ignored.");
                    return;
                }

                bool sessionWasRunning = Session.IsSessionInitiated;
                ((ViewCountlyService)Views).StopAllViewsInternal(null);
                Events.AddEventsToRequestQueue(all: true);
                UserProfile.Save();
                if (sessionWasRunning) {
                    _ = Session.EndSessionAsync();
                }

                Utils.AppKey = appKey;
                RemoteConfigs.ForgetValues();

                if (sessionWasRunning) {
                    Session.BeginOnMainThread(() => _ = Session.BeginSessionAsync());
                }
                ((ViewCountlyService)Views).StartViewOfScene();

                SendCatchUpRequests();
                BehaviorSettings.CancelFetch();
                BehaviorSettings.Fetch();
                RemoteConfigs.ServerChanged();
            });
        }

        /// <summary>
        /// Removes all requests from the request queue and all events from the event queue.
        /// Timed events, running views and pending user profile changes are kept. A request that is already on its way is not stopped.
        /// </summary>
        public void FlushQueues()
        {
            RunIfInitialized(nameof(FlushQueues), () => {
                _logHelper.Info($"[Countly] FlushQueues, requests: [{RequestHelper._requestRepo.Count}], events: [{Events._eventRepo.Count}]");
                RequestHelper._requestRepo.Clear();
                Events._eventRepo.Clear();
                RequestHelper.DropHeldRequests();
                Events.DropHeldEvents();
                if (Consents.IsTempConsentMode && Consents.RequiresConsent) {
                    RequestHelper.ReleaseWaitingForMerge();
                }
            });
        }

        /// <summary>
        /// Replaces the app key of all queued requests with the current app key,
        /// so that the requests recorded before an app key change are sent to the current app.
        /// </summary>
        public void ReplaceAllAppKeysInQueueWithCurrentAppKey()
        {
            RunIfInitialized(nameof(ReplaceAllAppKeysInQueueWithCurrentAppKey), () => {
                _logHelper.Info("[Countly] ReplaceAllAppKeysInQueueWithCurrentAppKey");
                RequestHelper.ReplaceAllAppKeysInQueue();
            });
        }

        /// <summary>
        /// Removes the queued requests whose app key differs from the current app key,
        /// so that the requests recorded before an app key change are not sent.
        /// </summary>
        public void RemoveDifferentAppKeysFromQueue()
        {
            RunIfInitialized(nameof(RemoveDifferentAppKeysFromQueue), () => {
                int removed = RequestHelper.RemoveDifferentAppKeysFromQueue();
                _logHelper.Info($"[Countly] RemoveDifferentAppKeysFromQueue, removed requests: [{removed}]");
            });
        }

        /// <summary>
        /// Packs the recorded events into a request and starts sending the queued requests right away, also when the last one failed
        /// a short time ago.
        /// </summary>
        public void AttemptToSendStoredRequests()
        {
            RunIfInitialized(nameof(AttemptToSendStoredRequests), () => {
                _logHelper.Info("[Countly] AttemptToSendStoredRequests");
                Events.AddEventsToRequestQueue();
                RequestHelper.EndCooldown();
                _ = RequestHelper.ProcessQueue();
            });
        }

        /// <summary>
        /// Sends the device metrics without a session, for example after the player changed the language, so that the user profile
        /// on the server has the new values. While consent is required, it needs the "Sessions" consent.
        /// </summary>
        public void RecordMetrics()
        {
            RecordMetrics(null);
        }

        /// <summary>
        /// Sends the device metrics without a session, some of them with the values of the app. While consent is required, it needs
        /// the "Sessions" consent.
        /// </summary>
        /// <param name="metricOverride">metrics that win over the ones of the SDK and of "SetMetricOverride", only for this call. An
        /// entry without a name or a value is ignored.</param>
        public void RecordMetrics(Dictionary<string, string> metricOverride)
        {
            RunIfInitialized(nameof(RecordMetrics), () => {
                _logHelper.Info($"[Countly] RecordMetrics, metricOverride: [{(metricOverride == null ? "null" : string.Join(", ", metricOverride.Keys))}]");
                Session.RecordMetrics(metricOverride);
            });
        }

        /// <summary>
        /// Adds HTTP headers to every request to the server from now on, for example a new token for a proxy. A header with the name
        /// of an earlier one replaces it, and removes it when its value is null.
        /// </summary>
        /// <param name="headers">the headers by their names</param>
        public void AddCustomNetworkRequestHeaders(Dictionary<string, string> headers)
        {
            RunIfInitialized(nameof(AddCustomNetworkRequestHeaders), () => {
                _logHelper.Info($"[Countly] AddCustomNetworkRequestHeaders, headers: [{(headers == null ? "null" : string.Join(", ", headers.Keys))}]");
                RequestHelper.AddCustomHeaders(headers ?? new Dictionary<string, string>(), "w700");
            });
        }

        /// <summary>
        /// Runs the action under the SDK lock, or only logs a warning when the SDK is not initialized yet.
        /// </summary>
        private void RunIfInitialized(string caller, Action action)
        {
            if (!IsSDKInitialized) {
                Debug.LogWarning($"[Countly] {caller}, Countly.Instance.Init() must be called before '{caller}'");
                return;
            }

            lock (lockObj) {
                action();
            }
        }

        /// <summary>
        /// Moves everything that was recorded until now into stored requests, and stores the counters of the health check.
        /// </summary>
        internal void StoreRecordedData()
        {
            UserProfile.Save();
            _ = UserDetails.SaveAsync();
            Events.AddEventsToRequestQueue(all: true);
            HealthCheck.SaveState();
        }

        /// <summary>
        /// Queues the consent state and the push token again, for a new server or app or because tracking is on again, and sends
        /// the queue.
        /// </summary>
        internal void SendCatchUpRequests()
        {
            _ = Consents.SendConsentChanges();
            _push.ResendToken();
            _ = RequestHelper.ProcessQueue();
        }

        /// <summary>
        /// End session on application close/quit
        /// </summary>
        private void OnApplicationQuit()
        {
            if (!IsSDKInitialized) {
                return;
            }

            lock (lockObj) {
                _logHelper.Debug("[Countly] OnApplicationQuit");
                // The answer to a request could not be stored after the database closed, and the next start would send it again
                RequestHelper.StopSending();
                BehaviorSettings.CancelFetch();
                ((ViewCountlyService)Views).StopViewsForBackground();
                if (!Configuration.IsAutomaticSessionTrackingDisabled) {
                    _ = Session?.EndSessionAsync();
                }
                QueueRecordedData();
                HealthCheck?.SaveState();
                Session?._sessionTimer?.Dispose();
            }
        }

        /// <summary>
        /// Queues what the app recorded, also without a session that ends. The system can end an app in the background at any time.
        /// </summary>
        private void QueueRecordedData()
        {
            UserProfile.Save();
            Events.AddEventsToRequestQueue();
            _ = RequestHelper.ProcessQueue();
        }

        internal void CloseDBConnection()
        {
            StorageHelper?.CloseDB();
        }

        internal void ClearStorage()
        {
            if (!IsSDKInitialized) {
                return;
            }

            _logHelper.Debug("[Countly] ClearStorage");
            PlayerPrefs.DeleteAll();
            StorageHelper?.ClearDBData();
            StorageHelper?.CloseDB();
        }

        private void OnApplicationFocus(bool hasFocus)
        {
            if (IsSDKInitialized) {
                _logHelper?.Debug($"[Countly] OnApplicationFocus, Application focus state changed: [{hasFocus}]");
            }
        }

        private void OnApplicationPause(bool pauseStatus)
        {
            lock (lockObj) {
                if (!IsSDKInitialized) {
                    return;
                }

                _logHelper?.Debug($"[Countly] OnApplicationPause, Application pause status: [{pauseStatus}]");

                if (CrashReports != null) {
                    CrashReports.IsApplicationInBackground = pauseStatus;
                }

                RequestHelper.BackgroundChanged(pauseStatus);
                if (pauseStatus) {
                    ((ViewCountlyService)Views).StopViewsForBackground();
                    HealthCheck?.SaveState();
                    if (!Configuration.IsAutomaticSessionTrackingDisabled) {
                        _ = Session?.EndSessionAsync();
                    }
                    QueueRecordedData();
                } else {
                    if (!Configuration.IsAutomaticSessionTrackingDisabled) {
                        _ = Session?.BeginSessionAsync();
                    }
                    ((ViewCountlyService)Views).StartStoppedViews();
                    BehaviorSettings.FetchIfDue();
                }
            }
        }

        // Whenever app is enabled
        private void OnEnable()
        {
            SubscribeAppLog();
        }

        // Whenever app is disabled
        private void OnDisable()
        {
            UnsubscribeAppLog();
        }

        // The timer runs on a thread of its own and would go on. The database closes only here, as the app can still record
        // something in its own OnApplicationQuit
        private void OnDestroy()
        {
            Session?.StopSessionTimer();
            RequestHelper?.StopSending();
            StorageHelper?.CloseDB();
            BehaviorSettings?.CancelFetch();
            ((ViewCountlyService)Views)?.StopWatchingScenes();
        }

        /// <summary>
        /// Gets every message that Unity logs, on the thread that logs it.
        /// </summary>
        private void LogCallback(string condition, string stackTrace, LogType type)
        {
            if (type == LogType.Exception && IsSDKInitialized) {
                CrashReports?.SendAutomaticCrashReport(condition, stackTrace);
            }
        }

        private void SubscribeAppLog()
        {
            if (_logSubscribed) {
                return;
            }

            Application.logMessageReceivedThreaded += LogCallback;
            _logSubscribed = true;
        }

        private void UnsubscribeAppLog()
        {
            if (!_logSubscribed) {
                return;
            }

            Application.logMessageReceivedThreaded -= LogCallback;
            _logSubscribed = false;
        }

        private void InternalStartCoroutine(IEnumerator enumerator)
        {
            StartCoroutine(enumerator);
        }
    }
}
