using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using Plugins.CountlySDK.Enums;
using Plugins.CountlySDK.Helpers;
using Plugins.CountlySDK.Models;

namespace Plugins.CountlySDK.Services
{
    public class ConsentCountlyService : AbstractBaseService
    {
        private static readonly Consents[] AllFeatures = Enum.GetValues(typeof(Consents)).Cast<Consents>().ToArray();

        /// <summary>
        /// The features that need answers of the server, so they cannot work before the user has decided about the consent.
        /// </summary>
        private static readonly Consents[] FeaturesOfTheServer = { Consents.Push, Consents.StarRating, Consents.Feedback, Consents.RemoteConfig };

        internal bool RequiresConsent => _configuration.IsConsentRequired();
        internal readonly RequestCountlyHelper _requestCountlyHelper;
        private readonly Dictionary<string, Consents[]> _countlyConsentGroups;
        internal readonly ConcurrentDictionary<Consents, bool> CountlyConsents;

        /// <summary>
        /// Whether the app lets the SDK record before the user has decided about the consent.
        /// </summary>
        internal readonly bool IsTempConsentMode;
        private bool _isDecided;
        private readonly Dictionary<string, Action> _actionsAfterDecision = new Dictionary<string, Action>();

        /// <summary>
        /// Whether the user still has to decide about the consent. The SDK records then, but holds everything in memory and sends
        /// nothing of it. Always false without the temporary consent mode.
        /// </summary>
        internal bool IsUndecided => IsTempConsentMode && !_isDecided && RequiresConsent;

        /// <summary>
        /// Goes up when the data of a user is deleted. What a call began to record before that must not be recorded any more.
        /// </summary>
        internal int Visit { get; private set; }

        internal ConsentCountlyService(CountlyConfiguration configuration, CountlyLogHelper logHelper, ConsentCountlyService consentService, RequestCountlyHelper requestCountlyHelper) : base(configuration, logHelper, consentService)
        {
            Log.Debug("[ConsentCountlyService] Initializing.");

            if (configuration.IsConsentRequired()) {
                if (configuration.GivenConsent != null) {
                    Log.Debug("[ConsentCountlyService] Enabling consent: " + string.Format("[{0}]", string.Join(", ", configuration.GivenConsent)));
                }

                foreach (KeyValuePair<string, Consents[]> entry in configuration.ConsentGroups) {
                    Log.Debug("[ConsentCountlyService] Enabling consent group: " + entry.Key + ": " + string.Format("[{0}]", string.Join(", ", entry.Value)));
                }
            }

            _requestCountlyHelper = requestCountlyHelper;
            CountlyConsents = new ConcurrentDictionary<Consents, bool>();
            _countlyConsentGroups = new Dictionary<string, Consents[]>(_configuration.ConsentGroups);

            IsTempConsentMode = _configuration.IsTempConsentModeEnabled;
            if (IsTempConsentMode) {
                _requestCountlyHelper.IsUndecided = () => IsUndecided;
                Consents[] given = FeaturesOf(_configuration.EnabledConsentGroups).Concat(_configuration.GivenConsent ?? new Consents[0]).ToArray();
                _isDecided = NamesEveryFeature(given);
                if (!_isDecided && given.Length > 0 && RequiresConsent) {
                    IgnoreSingleFeatures();
                }
            }

            if (_configuration.EnabledConsentGroups != null) {
                foreach (KeyValuePair<string, Consents[]> entry in _countlyConsentGroups) {
                    if (_configuration.EnabledConsentGroups.Contains(entry.Key)) {
                        SetConsentInternal(entry.Value, true, sendRequest: false, ConsentChangedAction.Initialization);
                    }
                }
            }

            SetConsentInternal(_configuration.GivenConsent, true, sendRequest: false, ConsentChangedAction.Initialization);
        }

        #region Public Methods
        /// <summary>
        /// Check if consent for the specific feature has been given
        /// </summary>
        /// <param name="consent">The consent that should be checked</param>
        /// <returns>Returns "true" if the consent for the checked feature has been provided</returns>
        public bool CheckConsent(Consents consent)
        {
            lock (LockObj) {
                Log.Info($"[ConsentCountlyService] CheckConsent, consent: [{consent}]");
                return IsConsentGiven(consent);
            }
        }

        /// <summary>
        /// An internal function to check if a feature can work: its consent has been given, and the server's settings allow it
        /// </summary>
        /// <param name="consent">The consent of the feature that should be checked</param>
        /// <returns>Returns "true" if the feature can work</returns>
        internal bool CheckConsentInternal(Consents consent)
        {
            bool isAllowed = _configuration.BehaviorSettings.Allows(consent);
            bool result = HasConsent(consent) && isAllowed;
            Log.Verbose($"[ConsentCountlyService] CheckConsentInternal, consent: [{consent}], allowed by the server's settings: [{isAllowed}], result: [{result}]");
            return result;
        }

        /// <summary>
        /// An internal function to check if a feature may work, whatever the server's settings allow: its consent has been given,
        /// or the user has not decided yet and the feature only records
        /// </summary>
        /// <param name="consent">The consent that should be checked</param>
        /// <returns>Returns "true" if the consent for the checked feature does not keep it from working</returns>
        internal bool HasConsent(Consents consent)
        {
            if (_configuration.IsBeforeInit) {
                Log.Warning($"[ConsentCountlyService] HasConsent, Countly.Instance.Init() has to be called first. A call that needs the consent [{consent}] is ignored.");
                return false;
            }

            if (IsUndecided) {
                return !FeaturesOfTheServer.Contains(consent);
            }

            return !RequiresConsent || CheckConsentRawValue(consent);
        }

        /// <summary>
        /// An internal function to check if the user has given the consent for the specific feature, or none is required
        /// </summary>
        /// <param name="consent">The consent that should be checked</param>
        /// <returns>Returns "true" if the consent for the checked feature has been provided</returns>
        internal bool IsConsentGiven(Consents consent)
        {
            return !IsUndecided && HasConsent(consent);
        }

        /// <summary>
        /// Forgets the given consents while none is required. The server can require consent later, and what one user agreed to
        /// does not count for the next one.
        /// </summary>
        internal void ForgetConsents()
        {
            CountlyConsents.Clear();
        }

        /// <summary>
        /// Returns the raw consent value as it is stored internally. A crash on another thread asks for it without the SDK lock
        /// </summary>
        /// <param name="consent"></param>
        /// <returns></returns>
        internal bool CheckConsentRawValue(Consents consent)
        {
            return CountlyConsents.TryGetValue(consent, out bool isGiven) && isGiven;
        }

        /// <summary>
        /// Check if consent for any feature has been given
        /// </summary>
        /// <returns>Returns "true" if consent is given for any of the possible features</returns>
        internal bool AnyConsentGiven()
        {
            bool result = !RequiresConsent;

            if (result) {
                Log.Verbose("[ConsentCountlyService] AnyConsentGiven, consentGiven: [true]");
                return result;
            }

            foreach (KeyValuePair<Consents, bool> entry in CountlyConsents) {
                if (entry.Value) {
                    result = true;
                    break;
                }
            }

            Log.Verbose($"[ConsentCountlyService] AnyConsentGiven, consentGiven: [{result}]");

            return result;
        }

        /// <summary>
        /// Give consent to the provided features
        /// </summary>
        /// <param name="consents">array of consents for which consent should be given</param>
        /// <returns></returns>
        public void GiveConsent(Consents[] consents)
        {
            lock (LockObj) {
                Log.Info($"[ConsentCountlyService] GiveConsent, consents: [{consents != null}]");

                if (!RequiresConsent) {
                    Log.Debug("[ConsentCountlyService] GiveConsent, Please set consent to be required before calling this!");
                    return;
                }

                ChangeConsents(consents, true);
            }
        }

        /// <summary>
        /// Give consent to all features
        /// </summary>
        /// <returns></returns>
        public void GiveConsentAll()
        {
            lock (LockObj) {
                Log.Info("[ConsentCountlyService] GiveConsentAll");

                if (!RequiresConsent) {
                    Log.Debug("[ConsentCountlyService] GiveConsentAll, Please set consent to be required before calling this!");
                    return;
                }

                ChangeConsents(AllFeatures, true);
            }
        }

        /// <summary>
        /// Remove consent from the provided features
        /// </summary>
        /// <param name="consents">array of consents for which consent should be removed</param>
        /// <returns></returns>
        public void RemoveConsent(Consents[] consents)
        {
            lock (LockObj) {
                Log.Info($"[ConsentCountlyService] RemoveConsent, consents: [{consents != null}]");

                if (!RequiresConsent) {
                    Log.Debug("[ConsentCountlyService] RemoveConsent, Please set consent to be required before calling this!");
                    return;
                }

                if (consents == null) {
                    Log.Debug("[ConsentCountlyService] RemoveConsent, Calling with null consents list!");
                    return;
                }

                // Remove duplicate entries
                consents = consents.Distinct().ToArray();
                ChangeConsents(consents, false);
            }
        }

        /// <summary>
        /// Remove consent from all features
        /// </summary>
        /// <returns></returns>
        public void RemoveAllConsent()
        {
            lock (LockObj) {
                Log.Info("[ConsentCountlyService] RemoveAllConsent");

                if (!RequiresConsent) {
                    Log.Debug("[ConsentCountlyService] RemoveAllConsent, Please set consent to be required before calling this!");
                    return;
                }

                ChangeConsents(IsTempConsentMode ? AllFeatures : CountlyConsents.Keys.ToArray(), false);
            }
        }

        /// <summary>
        /// Give consent to the provided feature groups
        /// </summary>
        /// <param name="groupName">array of consent group for which consent should be given</param>
        /// <returns></returns>
        public void GiveConsentToGroup(string[] groupName)
        {
            lock (LockObj) {
                Log.Info($"[ConsentCountlyService] GiveConsentToGroup, groupName: [{groupName != null}]");

                if (!RequiresConsent) {
                    Log.Debug("[ConsentCountlyService] GiveConsentToGroup, Please set consent to be required before calling this!");
                    return;
                }

                if (groupName == null) {
                    Log.Debug("[ConsentCountlyService] GiveConsentToGroup, Calling with null groupName!");
                    return;
                }

                if (IsTempConsentMode) {
                    ChangeConsents(FeaturesOf(groupName), true);
                    return;
                }

                foreach (string name in groupName) {
                    if (_countlyConsentGroups.ContainsKey(name)) {
                        Consents[] consents = _countlyConsentGroups[name];
                        SetConsentInternal(consents, true, sendRequest: true);
                    }
                }
            }
        }

        /// <summary>
        /// Remove consent from the provided feature groups
        /// </summary>
        /// <param name="groupName">An array of consent group names for which consent should be removed</param>
        /// <returns></returns>
        public void RemoveConsentOfGroup(string[] groupName)
        {
            lock (LockObj) {
                Log.Info($"[ConsentCountlyService] RemoveConsentOfGroup, groupName: [{groupName != null}]");

                if (!RequiresConsent) {
                    Log.Debug("[ConsentCountlyService] RemoveConsentOfGroup, Please set consent to be required before calling this!");
                    return;
                }

                if (groupName == null) {
                    Log.Debug("[ConsentCountlyService] RemoveConsentOfGroup, Calling with null groupName!");
                    return;
                }

                if (IsTempConsentMode) {
                    ChangeConsents(FeaturesOf(groupName), false);
                    return;
                }

                foreach (string name in groupName) {
                    if (_countlyConsentGroups.ContainsKey(name)) {
                        Consents[] consents = _countlyConsentGroups[name];
                        SetConsentInternal(consents, false, sendRequest: true);
                    }
                }
            }
        }
        #endregion

        #region Internal Methods
        /// <summary>
        /// Internal method that send consent changes to server.
        /// </summary>
        /// <param name="consents">List of consent</param>
        /// <param name="value">value to be set</param>
        internal async Task SendConsentChanges()
        {
            if (!RequiresConsent || _requestCountlyHelper == null) {
                return;
            }

            if (IsUndecided) {
                // There is nothing to tell the server yet, but the requests of an earlier run can go
                await _requestCountlyHelper.ProcessQueue();
                return;
            }

            JObject jObj = new JObject();
            Consents[] consents = System.Enum.GetValues(typeof(Consents)).Cast<Consents>().ToArray();
            foreach (Consents consent in consents) {
                jObj.Add(GetConsentKey(consent), CheckConsentRawValue(consent));
            }

            Dictionary<string, object> requestParams =
                new Dictionary<string, object> { { "consent", jObj } };

            _requestCountlyHelper.AddToRequestQueue(requestParams);
            await _requestCountlyHelper.ProcessQueue();
        }

        /// <summary>
        /// Moves the events that an earlier run stored into stored requests. Call it before this run records anything, as its
        /// events could not go behind them otherwise.
        /// </summary>
        internal void StoreEarlierEvents()
        {
            if (!IsUndecided) {
                return;
            }

            _isDecided = true;
            Countly.Instance.Events.AddEventsToRequestQueue(all: true);
            _isDecided = false;
        }

        /// <summary>
        /// Stores what was recorded while the user was undecided, and does what waited for that. Call it when the user has given
        /// the consent, or when none is required any more.
        /// </summary>
        internal void StoreHeldData()
        {
            _requestCountlyHelper.StoreHeldRequests();
            Countly.Instance.Events.StoreHeldEvents();
            Log.HealthCheck?.SaveState();
            RunWaitingActions();
        }

        /// <summary>
        /// Forgets the decision of the user before, after the device ID changed without a merge.
        /// </summary>
        internal void ForgetDecision()
        {
            if (IsTempConsentMode && RequiresConsent) {
                // While the next user is undecided, the counters are not stored any more
                Log.HealthCheck?.SaveState();
                DeleteVisit();
            }
            _isDecided = false;
        }

        /// <summary>
        /// Lets something that sends a request past the queue wait until the user has decided about the consent.
        /// </summary>
        /// <param name="name">name of the action. One with the same name replaces it, so that it runs only once</param>
        /// <param name="action">what to do after the decision</param>
        /// <returns>false when the user has decided, so that it can be done now</returns>
        internal bool RunAfterDecision(string name, Action action)
        {
            if (!IsTempConsentMode) {
                return false;
            }

            lock (LockObj) {
                if (IsUndecided) {
                    _actionsAfterDecision[name] = action;
                }
                return IsUndecided;
            }
        }
        #endregion

        #region Helper Methods
        /// <summary>
        /// Changes the consent of features on a call of the app. With the temporary consent mode, only a call that names every
        /// feature has an effect. The first one of a user stores or deletes what was recorded before it.
        /// </summary>
        /// <param name="consents">the features that the app names</param>
        /// <param name="value">whether they have consent now</param>
        private void ChangeConsents(Consents[] consents, bool value)
        {
            if (!IsTempConsentMode) {
                SetConsentInternal(consents, value, sendRequest: true);
            } else if (!NamesEveryFeature(consents)) {
                IgnoreSingleFeatures();
            } else if (IsUndecided) {
                Decide(value);
            } else {
                SetConsentInternal(consents, value, sendRequest: true);
                if (!value) {
                    DeleteVisit();
                }
            }
        }

        /// <summary>
        /// Ends the time in which the user was undecided.
        /// </summary>
        /// <param name="isGiven">whether all features have consent now, or none</param>
        private void Decide(bool isGiven)
        {
            Log.Debug($"[ConsentCountlyService] Decide, consent of all features: [{isGiven}]");

            if (!isGiven) {
                // The last words of the features are still held, so they are deleted with the rest
                foreach (AbstractBaseService listener in Listeners) {
                    listener.ConsentWillChange(AllFeatures.ToList(), false);
                }
                DeleteVisit();
            }

            foreach (Consents feature in AllFeatures) {
                CountlyConsents[feature] = isGiven;
            }
            _isDecided = true;

            if (isGiven) {
                StoreHeldData();
                // The other features work already
                NotifyListeners(FeaturesOfTheServer.ToList(), true, ConsentChangedAction.ConsentUpdated);
                _ = SendConsentChanges();
            } else {
                RunWaitingActions();
                _ = SendConsentChanges();
                NotifyListeners(AllFeatures.ToList(), false, ConsentChangedAction.ConsentUpdated);
            }
        }

        /// <summary>
        /// Deletes what was recorded without a decision, and lets the features forget what they hold of the user.
        /// </summary>
        private void DeleteVisit()
        {
            Visit++;
            _requestCountlyHelper.DropHeldRequests();
            foreach (AbstractBaseService listener in Listeners) {
                listener.ForgetUser();
            }
        }

        /// <summary>
        /// Does what waited for the decision of the user.
        /// </summary>
        private void RunWaitingActions()
        {
            foreach (Action action in _actionsAfterDecision.Values.ToArray()) {
                action();
            }
            _actionsAfterDecision.Clear();
        }

        /// <summary>
        /// The features of the given consent groups.
        /// </summary>
        private Consents[] FeaturesOf(string[] groupNames)
        {
            return _countlyConsentGroups.Where(group => groupNames != null && groupNames.Contains(group.Key)).SelectMany(group => group.Value ?? new Consents[0]).ToArray();
        }

        /// <summary>
        /// Whether a list of the app has all features in it.
        /// </summary>
        private static bool NamesEveryFeature(Consents[] consents)
        {
            return consents != null && !AllFeatures.Except(consents).Any();
        }

        /// <summary>
        /// Warns that consent for single features has no effect with the temporary consent mode.
        /// </summary>
        private void IgnoreSingleFeatures()
        {
            Log.Warning("[ConsentCountlyService] IgnoreSingleFeatures, with the temporary consent mode, consent is given or removed for all features at once only. The consent for single features is ignored.");
            Log.RecordLogCode("w402");
        }

        /// <summary>
        /// Private method that returns consent key.
        /// </summary>
        /// <param name="consent">a consent</param>
        ///<returns>string</returns>
        private string GetConsentKey(Consents consent)
        {
            string key = "";
            switch (consent) {
                case Consents.Clicks:
                    key = "clicks";
                    break;
                case Consents.Crashes:
                    key = "crashes";
                    break;
                case Consents.Events:
                    key = "events";
                    break;
                case Consents.Location:
                    key = "location";
                    break;
                case Consents.Push:
                    key = "push";
                    break;
                case Consents.RemoteConfig:
                    key = "remote-config";
                    break;
                case Consents.Sessions:
                    key = "sessions";
                    break;
                case Consents.StarRating:
                    key = "star-rating";
                    break;
                case Consents.Users:
                    key = "users";
                    break;
                case Consents.Views:
                    key = "views";
                    break;
                case Consents.Feedback:
                    key = "feedback";
                    break;
                default:
                    Log.Debug($"[ConsentCountlyService] GetConsentKey, no key for consent: [{consent}]");
                    break;
            }

            return key;
        }
        /// <summary>
        /// Private method that update selected consents.
        /// </summary>
        /// <param name="consents">List of consent</param>
        /// <param name="value">value to be set</param>
        internal void SetConsentInternal(Consents[] consents, bool value, bool sendRequest = false, ConsentChangedAction action = ConsentChangedAction.ConsentUpdated)
        {
            if (_configuration.IsBeforeInit) {
                Log.Warning("[ConsentCountlyService] SetConsentInternal, Countly.Instance.Init() has to be called first. The change of the consent is ignored.");
                return;
            }

            if (consents == null) {
                Log.Debug("[ConsentCountlyService] SetConsentInternal, consents: [null]");
                return;
            }

            List<Consents> updatedConsents = new List<Consents>(consents.Length);
            foreach (Consents consent in consents.Distinct()) {
                if (CountlyConsents.ContainsKey(consent) && CountlyConsents[consent] == value) {
                    continue;
                }

                if (!CountlyConsents.ContainsKey(consent) && !value) {
                    continue;
                }

                updatedConsents.Add(consent);
            }

            foreach (AbstractBaseService listener in Listeners ?? new List<AbstractBaseService>()) {
                listener.ConsentWillChange(updatedConsents, value);
            }

            foreach (Consents consent in updatedConsents) {
                CountlyConsents[consent] = value;

                Log.Debug($"[ConsentCountlyService] SetConsentInternal, consent: [{consent}], value: [{value}]");
            }

            if (sendRequest && updatedConsents.Count > 0) {
                _ = SendConsentChanges();
            }

            NotifyListeners(updatedConsents, value, action);
        }

        /// <summary>
        /// On consents changed, call <code>ConsentChanged</code> on all listeners.
        /// </summary>
        /// <param name="updatedConsents">List of modified consent</param>
        /// <param name="newConsentValue">Modified Consents's new value</param>
        private void NotifyListeners(List<Consents> updatedConsents, bool newConsentValue, ConsentChangedAction action)
        {
            if (Listeners == null || updatedConsents.Count < 1) {
                return;
            }

            foreach (AbstractBaseService listener in Listeners) {
                listener.ConsentChanged(updatedConsents, newConsentValue, action);
            }
        }
        #endregion

        #region override Methods
        internal override void DeviceIdChanged(string deviceId, bool merged)
        {
            // DeviceIdCountlyService takes the consents away itself when the ID changes without merge
        }
        #endregion
    }
}
