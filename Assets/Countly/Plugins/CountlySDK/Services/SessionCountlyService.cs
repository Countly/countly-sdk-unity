using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using System.Timers;
using Newtonsoft.Json;
using Plugins.CountlySDK.Enums;
using Plugins.CountlySDK.Helpers;
using Plugins.CountlySDK.Models;
using UnityEngine;

namespace Plugins.CountlySDK.Services
{
    public class SessionCountlyService : AbstractBaseService, ISessionModule
    {
        internal Timer _sessionTimer;

        /// <summary>
        /// Measures the sessions, as the time of the device can change.
        /// </summary>
        private readonly Stopwatch _clock = Stopwatch.StartNew();

        /// <summary>
        /// Up to when the time of the session is reported.
        /// </summary>
        internal TimeSpan _reportedUntil;

        /// <summary>
        /// Check if session has been initiated.
        /// </summary>
        /// <returns>bool</returns>
        internal bool IsSessionInitiated { get; private set; }

        /// <summary>
        /// Whether a session runs or is about to begin. An automatic session begins by itself as soon as the consent allows it.
        /// </summary>
        internal bool HasSession => IsSessionInitiated
            || ((_waitingBegins > 0 || !_configuration.IsAutomaticSessionTrackingDisabled) && _consentService.CheckConsentInternal(Consents.Sessions));
        private readonly LocationService _locationService;
        private readonly EventCountlyService _eventService;
        internal readonly RequestCountlyHelper _requestCountlyHelper;
        private readonly MonoBehaviour _monoBehaviour;
        bool isInternalTimerStopped;

        /// <summary>
        /// How many begins wait for the main thread.
        /// </summary>
        private int _waitingBegins;

        internal SessionCountlyService(CountlyConfiguration configuration, CountlyLogHelper logHelper, EventCountlyService eventService,
            RequestCountlyHelper requestCountlyHelper, LocationService locationService, ConsentCountlyService consentService, MonoBehaviour monoBehaviour) : base(configuration, logHelper, consentService)
        {
            Log.Debug("[SessionCountlyService] Initializing.");
            if (configuration.IsAutomaticSessionTrackingDisabled) {
                Log.Debug("[SessionCountlyService] Disabling automatic session tracking");
            }

            _eventService = eventService;
            _locationService = locationService;
            _requestCountlyHelper = requestCountlyHelper;
            _monoBehaviour = monoBehaviour;

            if (_configuration.IsAutomaticSessionTrackingDisabled) {
                Log.Verbose("[SessionCountlyService] Automatic session tracking disabled!");
            }
        }

        /// <summary>
        /// Run session startup logic and start timer with the specified interval
        /// </summary>
        internal async Task StartSessionService()
        {
            InitSessionTimer();

            if (_configuration.IsAutomaticSessionTrackingDisabled || !_consentService.CheckConsentInternal(Consents.Sessions)) {
                await SendLocationWithoutSession();
            } else {
                //Start Session
                await BeginSessionAsync();
            }
        }

        /// <summary>
        /// Sends the location as a separate request, as no session starts that carries it.
        /// </summary>
        internal async Task SendLocationWithoutSession()
        {
            if (_locationService.IsLocationDisabled || !_consentService.CheckConsentInternal(Consents.Location)) {
                await _locationService.SendRequestWithEmptyLocation();
            } else {
                await _locationService.SendIndependantLocationRequest();
            }
        }

        /// <summary>
        /// Initializes the timer for extending session with specified interval
        /// </summary>
        private void InitSessionTimer()
        {
#if UNITY_WEBGL
            _monoBehaviour.StartCoroutine(SessionTimerCoroutine());
#else
            _sessionTimer = new Timer { Interval = TimerInterval() };
            _sessionTimer.Elapsed += SessionTimerOnElapsedAsync;
            _sessionTimer.AutoReset = true;
            _sessionTimer.Start();
#endif
        }

        /// <summary>
        /// The session update interval in milliseconds, up to the longest one a timer can have. The timer also fetches the SDK
        /// behavior settings, so it does not run less often than that, and the server can correct a very long interval.
        /// </summary>
        private int TimerInterval()
        {
            long seconds = Math.Min(_configuration.GetUpdateSessionTimerDelay(), _configuration.BehaviorSettings.FetchInterval * 3600L);
            return (int)Math.Min(seconds * 1000, int.MaxValue);
        }

        /// <summary>
        /// Starts the timer again when the server changed the session update interval. A WebGL build reads the interval each time.
        /// </summary>
        internal void UpdateTimerInterval()
        {
#if !UNITY_WEBGL
            if (_sessionTimer != null && !isInternalTimerStopped && (int)_sessionTimer.Interval != TimerInterval()) {
                _sessionTimer.Interval = TimerInterval();
            }
#endif
        }

        private void SendRequestsAndExtendSession()
        {
            Countly.Instance.UserProfile.Save();
            _eventService.AddEventsToRequestQueue();
            _ = _requestCountlyHelper.ProcessQueue();
            Log.HealthCheck?.SaveState(writesToDisk: false);

            if (!_configuration.IsAutomaticSessionTrackingDisabled || _configuration.IsManualSessionUpdatedBySDK) {
                _ = ExtendSessionAsync();
            }

            Countly.Instance.BehaviorSettings.FetchIfDue();
            Countly.Instance.RemoteConfigs.DownloadIfDue();
        }

        /// <summary>
        /// The session timer of WebGL builds, which have no threads for a real timer. It counts the real time, as an app can stop
        /// the game time, for example on its pause menu.
        /// </summary>
        private IEnumerator SessionTimerCoroutine()
        {
            Log.Debug("[SessionCountlyService] SessionTimerCoroutine, Start");

            while (!isInternalTimerStopped) {
                yield return new WaitForSecondsRealtime(TimerInterval() / 1000f);

                if (!isInternalTimerStopped) {
                    SendRequestsAndExtendSession();
                }
            }
        }

        /// <summary>
        /// Stops the timer and unsubscribes from the Elapsed event.
        /// This exists for preventing session extending after tests.
        /// </summary>
        internal void StopSessionTimer()
        {
            isInternalTimerStopped = true;

#if !UNITY_WEBGL
            if (_sessionTimer != null) {
                // Unsubscribe from the Elapsed event
                _sessionTimer.Elapsed -= SessionTimerOnElapsedAsync;

                // Stop and dispose the timer
                _sessionTimer.Stop();
                _sessionTimer.Dispose();
            }
#endif
        }

        /// <summary>
        /// Extends the session after the session duration is elapsed
        /// </summary>
        /// <param name="sender">reference of caller</param>
        /// <param name="elapsedEventArgs"> Provides data for <code>Timer.Elapsed</code>event.</param>
        private async void SessionTimerOnElapsedAsync(object sender, ElapsedEventArgs elapsedEventArgs)
        {
            lock (LockObj) {

                if (isInternalTimerStopped) {
                    return;
                }

                Log.Debug("[SessionCountlyService] SessionTimerOnElapsedAsync");
                SendRequestsAndExtendSession();
            }

            await Task.CompletedTask;
        }

        #region Manual Sessions
        /// <summary>
        /// Begins a session. Works only with "EnableManualSessionControl", and is ignored while a session runs.
        /// </summary>
        public void BeginSession()
        {
            CallManually("begin", false, false, () => _ = BeginSessionAsync(false));
        }

        /// <summary>
        /// Reports the time that passed in the running session. Call it regularly, for example once per minute, as the server only
        /// knows the time that was reported. Works only with "EnableManualSessionControl". With
        /// "EnableManualSessionControlHybridMode" the SDK does this by itself, and the call is ignored.
        /// </summary>
        public void UpdateSession()
        {
            CallManually("update", true, _configuration.IsManualSessionUpdatedBySDK, () => {
                Countly.Instance.UserProfile.Save();
                _ = ExtendSessionAsync(false);
            });
        }

        /// <summary>
        /// Ends the running session. Works only with "EnableManualSessionControl". For a game that closes, call it in
        /// "OnApplicationQuit": in "OnDestroy" the SDK can already be gone.
        /// </summary>
        public void EndSession()
        {
            CallManually("end", true, false, () => _ = EndSessionAsync(false));
        }

        /// <summary>
        /// Does a session call of the app, unless the SDK does the same by itself or the call is out of order.
        /// </summary>
        /// <param name="call">what the call does, "begin", "update" or "end"</param>
        /// <param name="needsSession">whether the call is for a running session</param>
        /// <param name="isDoneBySDK">whether the SDK does this by itself although the app controls the sessions</param>
        /// <param name="action">does the call</param>
        private void CallManually(string call, bool needsSession, bool isDoneBySDK, Action action)
        {
            bool isBeginWaiting;
            lock (LockObj) {
                isBeginWaiting = _waitingBegins > 0;
            }

            if (!needsSession) {
                BeginOnMainThread(() => CheckAndCall(call, needsSession, isDoneBySDK, action));
            } else if (isBeginWaiting) {
                CountlyMainThreadHandler.Instance.RunOnMainThread(() => CheckAndCall(call, needsSession, isDoneBySDK, action));
            } else {
                // Not in the next frame, as the next call of the app can already be for another user
                CheckAndCall(call, needsSession, isDoneBySDK, action);
            }
        }

        private void CheckAndCall(string call, bool needsSession, bool isDoneBySDK, Action action)
        {
            lock (LockObj) {
                Log.Info($"[SessionCountlyService] CheckAndCall, call: [{call}]");
                Log.RecordUsage(HealthCheckCountlyService.AreaSessions, call);

                if (_configuration.IsBeforeInit) {
                    Log.Warning($"[SessionCountlyService] CheckAndCall, Countly.Instance.Init() has to be called first, ignoring the call: [{call}]");
                } else if (isDoneBySDK || !_configuration.IsAutomaticSessionTrackingDisabled) {
                    Log.Warning($"[SessionCountlyService] CheckAndCall, the SDK does this by itself, ignoring the call: [{call}]");
                    Log.RecordLogCode("w740", HealthCheckCountlyService.AreaSessions);
                } else if (!IgnoreWhileTrackingIsOff(call, Consents.Sessions)) {
                    if (IsSessionInitiated == needsSession) {
                        action();
                    } else {
                        Log.Warning($"[SessionCountlyService] CheckAndCall, a session is running: [{IsSessionInitiated}], ignoring the call: [{call}]");
                        Log.RecordLogCode("w760", HealthCheckCountlyService.AreaSessions);
                    }
                }
            }
        }
        #endregion

        /// <summary>
        /// Begins a session on the main thread: begin_session reads device metrics, which Unity allows only there.
        /// </summary>
        /// <param name="begin">begins the session, inside the SDK lock</param>
        internal void BeginOnMainThread(Action begin)
        {
            lock (LockObj) {
                _waitingBegins++;
            }

            CountlyMainThreadHandler.Instance.RunOnMainThread(() => {
                lock (LockObj) {
                    _waitingBegins--;
                    begin();
                }
            });
        }

        /// <summary>
        /// Queues a request with the device metrics and no session. While consent is required, it needs the one for sessions.
        /// </summary>
        /// <param name="metricOverride">the metrics that win over the others in this request, or null</param>
        internal void RecordMetrics(Dictionary<string, string> metricOverride)
        {
            Dictionary<string, string> metrics = (metricOverride ?? new Dictionary<string, string>())
                .Where(metric => !string.IsNullOrEmpty(metric.Key) && !string.IsNullOrEmpty(metric.Value)).ToDictionary(metric => metric.Key, metric => metric.Value);
            if (metricOverride != null && metrics.Count < metricOverride.Count) {
                Log.Warning("[SessionCountlyService] RecordMetrics, ignoring the metrics without a name or a value.");
                Log.RecordLogCode("w700");
            }

            // Unity lets the SDK read the device metrics on the main thread only
            CountlyMainThreadHandler.Instance.RunOnMainThread(() => {
                lock (LockObj) {
                    if (!_consentService.HasConsent(Consents.Sessions)) {
                        return;
                    }

                    _requestCountlyHelper.AddToRequestQueue(new Dictionary<string, object> { { "metrics", _configuration.metricHelper.BuildMetricJSON(metrics) } });
                    _ = _requestCountlyHelper.ProcessQueue();
                }
            });
        }

        /// <summary>
        /// Returns the whole seconds of the session that are not reported yet. The rest of a second is reported with the next ones.
        /// </summary>
        private int TakeUnreportedSeconds()
        {
            int seconds = (int)(_clock.Elapsed - _reportedUntil).TotalSeconds;
            _reportedUntil += TimeSpan.FromSeconds(seconds);
            return seconds;
        }

        /// <summary>
        /// Initiates a session
        /// </summary>
        /// <param name="isBySDK">whether the SDK does it by itself, for the health check</param>
        internal async Task BeginSessionAsync(bool isBySDK = true)
        {
            Log.Debug("[SessionCountlyService] BeginSessionAsync");

            if (!_consentService.CheckConsentInternal(Consents.Sessions)) {
                return;
            }

            if (IsSessionInitiated) {
                Log.Debug("[SessionCountlyService] BeginSessionAsync, Session has already started!");
                return;
            }

            _reportedUntil = _clock.Elapsed;
            if(_configuration.AutoSendUserPropertiesOnSessions) {
                Countly.Instance.UserProfile.Save();
            }
            //Session initiated
            IsSessionInitiated = true;
            if (isBySDK) {
                Log.RecordUsage(HealthCheckCountlyService.AreaSessions, "begin:a");
            }

            Dictionary<string, object> requestParams = new Dictionary<string, object>();
            requestParams.Add("begin_session", 1);

            /* If location is disabled or no location consent is given,
            the SDK adds an empty location entry to every "begin_session" request. */
            if (_locationService.IsLocationDisabled || !_consentService.CheckConsentInternal(Consents.Location)) {
                requestParams.Add("location", string.Empty);
            } else {
                if (!string.IsNullOrEmpty(_locationService.IPAddress)) {
                    requestParams.Add("ip_address", _locationService.IPAddress);
                }

                if (!string.IsNullOrEmpty(_locationService.CountryCode)) {
                    requestParams.Add("country_code", _locationService.CountryCode);
                }

                if (!string.IsNullOrEmpty(_locationService.City)) {
                    requestParams.Add("city", _locationService.City);
                }

                if (!string.IsNullOrEmpty(_locationService.Location)) {
                    requestParams.Add("location", _locationService.Location);
                }
            }

            string metricsJSON = _configuration.metricHelper.buildMetricJSON();
            requestParams.Add("metrics", metricsJSON);

            _requestCountlyHelper.AddToRequestQueue(requestParams);
            await _requestCountlyHelper.ProcessQueue();
        }

        /// <summary>
        /// Ends a session, also one that runs when the server's settings turn session tracking off
        /// </summary>
        /// <param name="isBySDK">whether the SDK does it by itself, for the health check</param>
        internal async Task EndSessionAsync(bool isBySDK = true)
        {
            Log.Debug("[SessionCountlyService] EndSessionAsync");

            if (!_consentService.HasConsent(Consents.Sessions)) {
                return;
            }

            if (!IsSessionInitiated) {
                Log.Debug("[SessionCountlyService] EndSessionAsync, Session isn't started yet!");
                return;
            }

            IsSessionInitiated = false;
            ((ViewCountlyService)Countly.Instance.Views).SessionEnded();
            if (isBySDK) {
                Log.RecordUsage(HealthCheckCountlyService.AreaSessions, "end:a");
            }
            _eventService.AddEventsToRequestQueue();
            Countly.Instance.UserProfile.Save();
            Dictionary<string, object> requestParams = new Dictionary<string, object>
                {
                    {"end_session", 1},
                    {"session_duration", TakeUnreportedSeconds()}
                };

            _requestCountlyHelper.AddToRequestQueue(requestParams);
            Log.HealthCheck?.SaveState();
            await _requestCountlyHelper.ProcessQueue();
        }

        /// <summary>
        /// Extends a session by another session duration provided in configuration. By default session duration is 60 seconds.
        /// </summary>
        /// <param name="isBySDK">whether the SDK does it by itself, for the health check</param>
        internal async Task ExtendSessionAsync(bool isBySDK = true)
        {
            Log.Debug("[SessionCountlyService] ExtendSessionAsync");

            if (!_consentService.CheckConsentInternal(Consents.Sessions)) {
                return;
            }

            if (!IsSessionInitiated) {
                Log.Debug("[SessionCountlyService] ExtendSessionAsync, Session isn't started yet!");
                return;
            }

            if (isBySDK) {
                Log.RecordUsage(HealthCheckCountlyService.AreaSessions, "update:a");
            }

            int seconds = TakeUnreportedSeconds();
            if (seconds == 0) {
                Log.Debug("[SessionCountlyService] ExtendSessionAsync, less than a second passed, it is reported later");
                return;
            }

            _requestCountlyHelper.AddToRequestQueue(new Dictionary<string, object> { { "session_duration", seconds } });
            await _requestCountlyHelper.ProcessQueue();
        }

        #region override Methods
        internal override void ConsentWillChange(List<Consents> updatedConsents, bool newConsentValue)
        {
            if (updatedConsents.Contains(Consents.Sessions) && !newConsentValue) {
                _ = EndSessionAsync();
            }
        }

        internal override void ConsentChanged(List<Consents> updatedConsents, bool newConsentValue, ConsentChangedAction action)
        {
            if (!newConsentValue) {
                return;
            }

            // A session that is about to begin has the location in its request
            bool needsLocationRequest = updatedConsents.Contains(Consents.Location) && (IsSessionInitiated || !HasSession);
            if (updatedConsents.Contains(Consents.Sessions) && !_configuration.IsAutomaticSessionTrackingDisabled) {
                BeginOnMainThread(() => _ = BeginSessionAsync());
            }
            if (needsLocationRequest) {
                _ = _locationService.SendIndependantLocationRequest();
            }
        }
        #endregion
    }
}