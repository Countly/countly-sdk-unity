using System;
using System.Collections;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Timers;
using Newtonsoft.Json;
using Plugins.CountlySDK.Enums;
using Plugins.CountlySDK.Helpers;
using Plugins.CountlySDK.Models;
using UnityEngine;

namespace Plugins.CountlySDK.Services
{
    public class SessionCountlyService : AbstractBaseService
    {
        internal Timer _sessionTimer;
        internal DateTime _lastSessionRequestTime;

        /// <summary>
        /// Check if session has been initiated.
        /// </summary>
        /// <returns>bool</returns>
        internal bool IsSessionInitiated { get; private set; }
        private readonly LocationService _locationService;
        private readonly EventCountlyService _eventService;
        internal readonly RequestCountlyHelper _requestCountlyHelper;
        private readonly MonoBehaviour _monoBehaviour;
        bool isInternalTimerStopped;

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
            Log.HealthCheck?.SaveState();

            if (!_configuration.IsAutomaticSessionTrackingDisabled) {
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

        /// <summary>
        /// Initiates a session
        /// </summary>
        internal async Task BeginSessionAsync()
        {
            Log.Debug("[SessionCountlyService] BeginSessionAsync");

            if (!_consentService.CheckConsentInternal(Consents.Sessions)) {
                return;
            }

            if (IsSessionInitiated) {
                Log.Debug("[SessionCountlyService] BeginSessionAsync, Session has already started!");
                return;
            }

            _lastSessionRequestTime = DateTime.Now;
            if(_configuration.AutoSendUserPropertiesOnSessions) {
                Countly.Instance.UserProfile.Save();
            }
            //Session initiated
            IsSessionInitiated = true;
            Log.RecordUsage(HealthCheckCountlyService.AreaSessions, "begin:a");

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
        /// Ends a session
        /// </summary>
        internal async Task EndSessionAsync()
        {
            Log.Debug("[SessionCountlyService] EndSessionAsync");

            if (!_consentService.CheckConsentInternal(Consents.Sessions)) {
                return;
            }

            if (!IsSessionInitiated) {
                Log.Debug("[SessionCountlyService] EndSessionAsync, Session isn't started yet!");
                return;
            }

            IsSessionInitiated = false;
            ((ViewCountlyService)Countly.Instance.Views).SessionEnded();
            Log.RecordUsage(HealthCheckCountlyService.AreaSessions, "end:a");
            _eventService.AddEventsToRequestQueue();
            Countly.Instance.UserProfile.Save();
            Dictionary<string, object> requestParams = new Dictionary<string, object>
                {
                    {"end_session", 1},
                    {"session_duration",  Convert.ToInt32((DateTime.Now - _lastSessionRequestTime).TotalSeconds)}
                };

            _requestCountlyHelper.AddToRequestQueue(requestParams);
            Log.HealthCheck?.SaveState();
            await _requestCountlyHelper.ProcessQueue();
        }

        /// <summary>
        /// Extends a session by another session duration provided in configuration. By default session duration is 60 seconds.
        /// </summary>
        internal async Task ExtendSessionAsync()
        {
            Log.Debug("[SessionCountlyService] ExtendSessionAsync");

            if (!_consentService.CheckConsentInternal(Consents.Sessions)) {
                return;
            }

            if (!IsSessionInitiated) {
                Log.Debug("[SessionCountlyService] ExtendSessionAsync, Session isn't started yet!");
                return;
            }

            Dictionary<string, object> requestParams = new Dictionary<string, object>
                {
                    {
                        "session_duration",  Convert.ToInt32((DateTime.Now - _lastSessionRequestTime).TotalSeconds)
                    }
                };

            _lastSessionRequestTime = DateTime.Now;
            Log.RecordUsage(HealthCheckCountlyService.AreaSessions, "update:a");

            _requestCountlyHelper.AddToRequestQueue(requestParams);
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
            if (updatedConsents.Contains(Consents.Sessions) && newConsentValue) {
                if (!_configuration.IsAutomaticSessionTrackingDisabled) {
                    // begin_session reads device metrics, which Unity allows only on the main thread
                    CountlyMainThreadHandler.Instance.RunOnMainThread(() => {
                        lock (LockObj) {
                            _ = BeginSessionAsync();
                        }
                    });
                }
            }
        }
        #endregion
    }
}