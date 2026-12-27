using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Plugins.CountlySDK.Enums;
using Plugins.CountlySDK.Helpers;
using Plugins.CountlySDK.Models;
using UnityEngine;

namespace Plugins.CountlySDK.Services
{
    /// <summary>
    /// The SDK behavior settings, with which the operator of the server controls the SDK. They are fetched from the server,
    /// stored for the next start, and take precedence over the configuration of the developer. The configuration reads the
    /// settings in use from <c>CountlyConfiguration.BehaviorSettings</c>.
    /// </summary>
    internal class BehaviorSettingsCountlyService : AbstractBaseService
    {
        internal const string StorageKey = "Countly.BehaviorSettings";

        /// <summary>
        /// When the settings were asked for the last time.
        /// </summary>
        internal DateTime LastFetchTime;
        private readonly Countly _cly;
        private readonly RequestBuilder _requestBuilder;
        private int _latestFetch;
        private bool _waitsForMerge;

        internal BehaviorSettingsCountlyService(Countly countly, CountlyConfiguration configuration, CountlyLogHelper logHelper, RequestBuilder requestBuilder, ConsentCountlyService consentService) : base(configuration, logHelper, consentService)
        {
            Log.Debug("[BehaviorSettingsCountlyService] Initializing.");

            _cly = countly;
            _requestBuilder = requestBuilder;
        }

        /// <summary>
        /// Puts the stored settings into use, or the ones the developer provides while none are stored. Call on the main thread,
        /// before the services read the configuration.
        /// </summary>
        internal static void UseInitialSettings(CountlyConfiguration configuration, CountlyLogHelper log)
        {
            JObject answer = null;
            string stored = PlayerPrefs.GetString(StorageKey, "");
            if (stored.Length > 0) {
                answer = BehaviorSettingsModel.ParseAnswer(stored);
                if (answer == null) {
                    log.Error("[BehaviorSettingsCountlyService] UseInitialSettings, the stored settings cannot be read and are reset.");
                    log.RecordLogCode("e503");
                    PlayerPrefs.DeleteKey(StorageKey);
                }
            }

            if (answer == null && configuration.ProvidedBehaviorSettings != null) {
                answer = BehaviorSettingsModel.ParseAnswer(configuration.ProvidedBehaviorSettings);
                if (answer == null) {
                    log.Warning("[BehaviorSettingsCountlyService] UseInitialSettings, the provided settings are not a JSON object with a number \"v\", a number \"t\" and an object \"c\", ignoring them.");
                    log.RecordLogCode("w121");
                }
            }

            if (answer != null) {
                log.Info($"[BehaviorSettingsCountlyService] UseInitialSettings, starting with the settings: [{answer.ToString(Formatting.None)}]");
                configuration.BehaviorSettings = new BehaviorSettingsModel((JObject)answer["c"], log);
            }
        }

        /// <summary>
        /// Asks the server for the settings, outside the request queue. Neither the settings nor the consent stop this, as the
        /// server could not turn networking on again otherwise. It only waits while the user has not decided about the consent.
        /// </summary>
        internal void Fetch()
        {
            if (_configuration.AreBehaviorSettingsUpdatesDisabled || _configuration.EnableTestMode) {
                Log.Debug("[BehaviorSettingsCountlyService] Fetch, the updates are disabled.");
                return;
            }

            if (_consentService.RunAfterDecision("settings", Fetch)) {
                Log.Debug("[BehaviorSettingsCountlyService] Fetch, waiting until the user has decided about the consent.");
                return;
            }

            _ = FetchAsync();
        }

        /// <summary>
        /// Asks the server for the settings when the time between two fetches has passed. A clock that was set back counts as
        /// passed time.
        /// </summary>
        internal void FetchIfDue()
        {
            TimeSpan sinceLastFetch = DateTime.UtcNow - LastFetchTime;
            if (_waitsForMerge || sinceLastFetch < TimeSpan.Zero || sinceLastFetch.TotalHours >= _configuration.BehaviorSettings.FetchInterval) {
                Fetch();
            }
        }

        /// <summary>
        /// Does the fetch that waited until the server knew the new device ID of the user.
        /// </summary>
        internal void FetchAfterMerge()
        {
            lock (LockObj) {
                if (_waitsForMerge) {
                    Fetch();
                }
            }
        }

        /// <summary>
        /// Ignores the answer that is still on its way.
        /// </summary>
        internal void CancelFetch()
        {
            _latestFetch++;
        }

        private async Task FetchAsync()
        {
            int fetch = ++_latestFetch;

            // The server creates a user for a device ID it does not know, and could not move the data of the old ID to it then
            _waitsForMerge = _configuration.BehaviorSettings.Networking != false && _cly.RequestHelper.HasMergeRequest();
            if (_waitsForMerge) {
                Log.Debug("[BehaviorSettingsCountlyService] FetchAsync, waiting until the merge request was sent.");
                return;
            }

            LastFetchTime = DateTime.UtcNow;
            CountlyMainThreadHandler mainThread = CountlyMainThreadHandler.Instance;
            string serverUrl = _cly.Utils.ServerUrl;
            CountlyResponse response;
            try {
                Dictionary<string, object> requestParams = _cly.Utils.GetBaseParams();
                requestParams.Add("method", "sc");
                if (_configuration.IsRequestCompressionEnabled) {
                    // Asks whether the server reads compressed requests
                    requestParams.Add("gzip", 1);
                }
                response = await _cly.RequestHelper.FetchAsync(_requestBuilder.BuildQueryString(requestParams));
            } catch (Exception ex) {
                Log.Debug($"[BehaviorSettingsCountlyService] FetchAsync, the settings in use stay, the request failed: [{ex.Message}]");
                return;
            }

            if (!response.IsSuccess) {
                Log.Debug($"[BehaviorSettingsCountlyService] FetchAsync, the settings in use stay, the server did not send new ones: [{response}]");
                return;
            }

            JToken gzip = (JToken.Parse(response.Data) as JObject)?["gzip"];
            _cly.RequestHelper.UseCompressionFor(gzip != null && gzip.Type == JTokenType.Boolean && (bool)gzip ? serverUrl : null);

            mainThread.RunOnMainThread(() => {
                lock (LockObj) {
                    // The answer to an earlier fetch can come from another server or app
                    if (fetch == _latestFetch) {
                        UseAnswer(response.Data);
                    }
                }
            });
        }

        /// <summary>
        /// Puts the settings of an answer into use and stores them. They replace the previous ones completely. An invalid answer
        /// changes nothing. Call on the main thread, inside the SDK lock.
        /// </summary>
        /// <param name="text">the answer of the server</param>
        /// <returns>whether the answer is valid</returns>
        internal bool UseAnswer(string text)
        {
            JObject answer = BehaviorSettingsModel.ParseAnswer(text);
            if (answer == null) {
                Log.Warning($"[BehaviorSettingsCountlyService] UseAnswer, the settings in use stay, the answer is not valid: [{text}]");
                return false;
            }

            string valid = answer.ToString(Formatting.None);
            Log.Info($"[BehaviorSettingsCountlyService] UseAnswer, the settings of the server: [{valid}]");
            try {
                Use(new BehaviorSettingsModel((JObject)answer["c"], Log));
            } finally {
                PlayerPrefs.SetString(StorageKey, valid);
                PlayerPrefs.Save();
            }
            return true;
        }

        /// <summary>
        /// Replaces the settings in use. A feature they turn off stops as if its consent was removed, and one they turn on starts
        /// as if it was given. What was recorded until now is still sent, once networking allows it.
        /// </summary>
        private void Use(BehaviorSettingsModel settings)
        {
            bool wasUndecided = _consentService.IsUndecided;
            BehaviorSettingsModel previous = _configuration.BehaviorSettings;
            bool wasConsentRequired = _configuration.IsConsentRequired();
            bool wereScenesTracked = _configuration.IsAutomaticViewTrackingEnabled;
            List<Consents> before = WorkingFeatures();
            _configuration.BehaviorSettings = settings;
            List<Consents> after = WorkingFeatures();
            List<Consents> turnedOff = before.Except(after).ToList();
            List<Consents> turnedOn = after.Except(before).ToList();
            bool isProfileAllowed = _consentService.HasConsent(Consents.Users);
            bool isUndecidedNow = _consentService.IsUndecided && !wasUndecided;

            bool canSessionEnd = settings.Tracking != false && _consentService.HasConsent(Consents.Sessions);
            if (_cly.Session.IsSessionInitiated && !canSessionEnd && !turnedOff.Contains(Consents.Sessions)) {
                // The app began this session itself, and could not end it any more
                turnedOff.Add(Consents.Sessions);
            }

            if (turnedOff.Count > 0) {
                // The previous settings still let the features that stop record their end. Nothing leaves without networking
                _configuration.BehaviorSettings = previous.WithNetworking(settings.Networking);
                try {
                    if (turnedOff.Contains(Consents.Users) && isProfileAllowed) {
                        _cly.UserProfile.Save();
                        _ = _cly.UserDetails.SaveAsync();
                    }
                    foreach (AbstractBaseService listener in Listeners) {
                        listener.ConsentWillChange(turnedOff, false);
                    }
                    if (isUndecidedNow) {
                        _cly.StoreRecordedData();
                    }
                } finally {
                    _configuration.BehaviorSettings = settings;
                }
            }

            if (wasUndecided && !_consentService.IsUndecided) {
                _consentService.StoreHeldData();
            }

            bool tracksAgain = previous.Tracking == false && settings.Tracking != false;
            if (tracksAgain) {
                _cly.SendCatchUpRequests();
            } else if (!wasConsentRequired) {
                _ = _consentService.SendConsentChanges();
            }

            if (!settings.Allows(Consents.Location)) {
                // Also a location that waits for its consent
                _cly.Location.ForgetUser();
            }
            NotifyListeners(turnedOff, false);
            NotifyListeners(turnedOn, true);
            if (wereScenesTracked != _configuration.IsAutomaticViewTrackingEnabled && !turnedOn.Contains(Consents.Views)) {
                ((ViewCountlyService)_cly.Views).AutomaticViewTrackingChanged();
            }

            if (tracksAgain && !_cly.Session.IsSessionInitiated) {
                _ = _cly.Session.SendLocationWithoutSession();
            }

            _cly.Session.UpdateTimerInterval();
            _ = _cly.RequestHelper.ProcessQueue();
            _cly.RemoteConfigs.DownloadIfDue();
        }

        /// <summary>
        /// The features that work with the settings in use, the consent, and what the app chose for sessions and the location.
        /// </summary>
        private List<Consents> WorkingFeatures()
        {
            return Enum.GetValues(typeof(Consents)).Cast<Consents>().Where(feature => _consentService.CheckConsentInternal(feature)
                && !(feature == Consents.Sessions && _configuration.IsAutomaticSessionTrackingDisabled)
                && !(feature == Consents.Location && _cly.Location.IsLocationDisabled)).ToList();
        }

        private void NotifyListeners(List<Consents> features, bool isOn)
        {
            if (features.Count == 0) {
                return;
            }

            Log.Debug($"[BehaviorSettingsCountlyService] NotifyListeners, turned {(isOn ? "on" : "off")}: [{string.Join(", ", features)}]");
            foreach (AbstractBaseService listener in Listeners) {
                listener.ConsentChanged(features, isOn, ConsentChangedAction.ConsentUpdated);
            }
        }

        #region override Methods
        internal override void OnInitializationCompleted()
        {
            Fetch();
        }

        internal override void DeviceIdChanged(string deviceId, bool merged)
        {
            Fetch();
        }
        #endregion
    }
}
