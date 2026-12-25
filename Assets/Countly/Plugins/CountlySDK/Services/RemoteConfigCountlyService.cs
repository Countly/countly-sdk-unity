using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Plugins.CountlySDK.Enums;
using Plugins.CountlySDK.Helpers;
using Plugins.CountlySDK.Models;
using Plugins.CountlySDK.Persistance.Entities;
using Plugins.iBoxDB;

namespace Plugins.CountlySDK.Services
{
    public class RemoteConfigCountlyService : AbstractBaseService
    {
        private const string OwnerKey = "owner";
        private const string ValuesKey = "values";
        private const string ValueKey = "v";
        private const string IsCurrentKey = "c";

        private readonly CountlyUtils _countlyUtils;
        private readonly Dao<ConfigEntity> _configDao;
        private readonly RequestBuilder _requestBuilder;
        private readonly RequestCountlyHelper _requestCountlyHelper;
        private readonly bool _isDownloadedAutomatically;
        private readonly bool _areValuesCached;
        private readonly bool _isEnrolledOnDownload;
        private readonly List<RCDownloadCallback> _downloadCallbacks;

        /// <summary>
        /// The stored values, or null while there are none. A change replaces the dictionary, so that the app can read a value
        /// at any time without waiting for the SDK.
        /// </summary>
        private volatile Dictionary<string, RCData> _values;
        private volatile Dictionary<string, string[]> _variants = new Dictionary<string, string[]>();
        private volatile Dictionary<string, ExperimentInformation> _experiments = new Dictionary<string, ExperimentInformation>();

        /// <summary>
        /// Goes up with every change of the user, the app or the server. An answer that was asked for before is not used.
        /// </summary>
        private int _changes;

        /// <summary>
        /// Whether an automatic download waits for a merge request to be sent, or for networking.
        /// </summary>
        private bool _isDownloadDue;

        /// <summary>
        /// The app and the user that the values were stored for, or null when none were stored at init.
        /// </summary>
        private string _storedFor;

        /// <summary>
        /// The stored remote config values by their keys, or null while there are none. With value caching these can be values of an
        /// earlier user, which only "GetValues" tells.
        /// </summary>
        public Dictionary<string, object> Configs { private set; get; }

        internal RemoteConfigCountlyService(CountlyConfiguration configuration, CountlyLogHelper logHelper, RequestCountlyHelper requestCountlyHelper, CountlyUtils countlyUtils, Dao<ConfigEntity> configDao, ConsentCountlyService consentService, RequestBuilder requestBuilder) : base(configuration, logHelper, consentService)
        {
            Log.Debug("[RemoteConfigCountlyService] Initializing.");

            _configDao = configDao;
            _countlyUtils = countlyUtils;
            _requestBuilder = requestBuilder;
            _requestCountlyHelper = requestCountlyHelper;
            _requestCountlyHelper.MergeRequestSent += DownloadIfDue;

            _isDownloadedAutomatically = configuration.IsRemoteConfigDownloadedAutomatically;
            _areValuesCached = configuration.AreRemoteConfigValuesCached;
            _isEnrolledOnDownload = configuration.IsABEnrolledOnRCDownload;
            _downloadCallbacks = configuration.RemoteConfigCallbacks.Where(callback => callback != null).ToList();
            if (_downloadCallbacks.Count < configuration.RemoteConfigCallbacks.Count) {
                Log.Warning("[RemoteConfigCountlyService] A remote config callback of the configuration is null, ignoring it.");
                Log.RecordLogCode("w121");
            }

            if (_configDao != null) {
                UseValues(LoadValues());
            }
        }

        #region Remote Config
        /// <summary>
        /// Downloads all remote config values and stores them, like "DownloadAllKeys", for an app that awaits the answer.
        /// </summary>
        /// <returns>the answer of the server, successful when its values are stored</returns>
        public Task<CountlyResponse> Update()
        {
            Log.Info("[RemoteConfigCountlyService] Update");
            return Download(null, null, null);
        }

        /// <summary>
        /// Downloads all remote config values. They replace all stored ones.
        /// </summary>
        /// <param name="callback">gets the result, on the main thread, or null</param>
        public void DownloadAllKeys(RCDownloadCallback callback)
        {
            Log.Info("[RemoteConfigCountlyService] DownloadAllKeys");
            _ = Download(null, null, callback);
        }

        /// <summary>
        /// Downloads only the values of the given keys. The other stored values stay as they are. Without a valid key, all values
        /// are downloaded.
        /// </summary>
        /// <param name="keysToInclude">the keys to download</param>
        /// <param name="callback">gets the result, on the main thread, or null</param>
        public void DownloadSpecificKeys(string[] keysToInclude, RCDownloadCallback callback)
        {
            Log.Info($"[RemoteConfigCountlyService] DownloadSpecificKeys, keysToInclude: [{Join(keysToInclude)}]");
            _ = Download("keys", ValidKeys(nameof(DownloadSpecificKeys), keysToInclude), callback);
        }

        /// <summary>
        /// Downloads the values of all keys except the given ones. The stored values of these stay as they are. Without a valid
        /// key, all values are downloaded.
        /// </summary>
        /// <param name="keysToOmit">the keys not to download</param>
        /// <param name="callback">gets the result, on the main thread, or null</param>
        public void DownloadOmittingKeys(string[] keysToOmit, RCDownloadCallback callback)
        {
            Log.Info($"[RemoteConfigCountlyService] DownloadOmittingKeys, keysToOmit: [{Join(keysToOmit)}]");
            _ = Download("omit_keys", ValidKeys(nameof(DownloadOmittingKeys), keysToOmit), callback);
        }

        /// <summary>
        /// Registers a callback for every download that ends from now on, also for the ones the SDK starts by itself.
        /// </summary>
        /// <param name="callback">gets the result and the values of a download, on the main thread</param>
        public void RegisterDownloadCallback(RCDownloadCallback callback)
        {
            lock (LockObj) {
                Log.Info("[RemoteConfigCountlyService] RegisterDownloadCallback");
                if (WarnBeforeInit(nameof(RegisterDownloadCallback))) {
                    return;
                }

                if (callback == null) {
                    WarnAboutValue(nameof(RegisterDownloadCallback), "the callback is null, ignoring the call");
                    return;
                }
                _downloadCallbacks.Add(callback);
            }
        }

        /// <summary>
        /// Removes a callback that was registered here or in the configuration.
        /// </summary>
        /// <param name="callback">the callback to remove</param>
        public void RemoveDownloadCallback(RCDownloadCallback callback)
        {
            lock (LockObj) {
                Log.Info("[RemoteConfigCountlyService] RemoveDownloadCallback");
                _downloadCallbacks.Remove(callback);
            }
        }

        /// <summary>
        /// Returns all stored values by their keys. It asks nothing from the server.
        /// </summary>
        /// <returns>the values, empty when none are stored</returns>
        public Dictionary<string, RCData> GetValues()
        {
            Log.Info("[RemoteConfigCountlyService] GetValues");
            WarnBeforeInit(nameof(GetValues));
            Dictionary<string, RCData> values = _values;
            return values == null ? new Dictionary<string, RCData>() : new Dictionary<string, RCData>(values);
        }

        /// <summary>
        /// Returns the stored value of a key. It asks nothing from the server.
        /// </summary>
        /// <param name="key">the key of the value</param>
        /// <returns>the value, with null in it when none is stored</returns>
        public RCData GetValue(string key)
        {
            Log.Info($"[RemoteConfigCountlyService] GetValue, key: [{key}]");
            WarnBeforeInit(nameof(GetValue));
            if (string.IsNullOrEmpty(key)) {
                WarnAboutValue(nameof(GetValue), "the key is null or empty");
                return new RCData(null, true);
            }

            Dictionary<string, RCData> values = _values;
            return values != null && values.TryGetValue(key, out RCData value) ? value : new RCData(null, true);
        }

        /// <summary>
        /// Deletes all stored values.
        /// </summary>
        public void ClearAll()
        {
            lock (LockObj) {
                Log.Info("[RemoteConfigCountlyService] ClearAll");
                if (!WarnBeforeInit(nameof(ClearAll))) {
                    StoreValues(null);
                }
            }
        }
        #endregion

        #region A/B Testing
        /// <summary>
        /// Returns all stored values by their keys, and lets the user take part in the A/B tests of these keys. Every call queues
        /// a request, so call it when the app uses the values, and not in every frame.
        /// </summary>
        /// <returns>the values, empty when none are stored</returns>
        public Dictionary<string, RCData> GetAllValuesAndEnroll()
        {
            Dictionary<string, RCData> values = GetValues();
            if (values.Count > 0) {
                EnrollIntoABTestsForKeys(values.Keys.ToArray());
            }
            return values;
        }

        /// <summary>
        /// Returns the stored value of a key, and lets the user take part in the A/B test of this key when there is a value.
        /// Every call queues a request, so call it when the app uses the value, and not in every frame.
        /// </summary>
        /// <param name="key">the key of the value</param>
        /// <returns>the value, with null in it when none is stored</returns>
        public RCData GetValueAndEnroll(string key)
        {
            RCData value = GetValue(key);
            if (value.Value != null) {
                EnrollIntoABTestsForKeys(new[] { key });
            }
            return value;
        }

        /// <summary>
        /// Lets the user take part in the A/B tests of the given keys.
        /// </summary>
        /// <param name="keys">the remote config keys, without a valid one the call is ignored</param>
        public void EnrollIntoABTestsForKeys(string[] keys)
        {
            lock (LockObj) {
                Log.Info($"[RemoteConfigCountlyService] EnrollIntoABTestsForKeys, keys: [{Join(keys)}]");
                string[] validKeys = ValidKeys(nameof(EnrollIntoABTestsForKeys), keys);
                if (validKeys.Length > 0) {
                    // The server knows this method only at its output endpoint
                    QueueRequest(nameof(EnrollIntoABTestsForKeys), new Dictionary<string, object> {
                        { "method", "ab" },
                        { "keys", JsonConvert.SerializeObject(validKeys) },
                        { RequestCountlyHelper.EndpointParam, RequestCountlyHelper.OutputEndpoint }
                    });
                }
            }
        }

        /// <summary>
        /// Takes the user out of the A/B tests of the given keys.
        /// </summary>
        /// <param name="keys">the remote config keys, null or none for all A/B tests</param>
        public void ExitABTestsForKeys(string[] keys)
        {
            lock (LockObj) {
                Log.Info($"[RemoteConfigCountlyService] ExitABTestsForKeys, keys: [{Join(keys)}]");
                Dictionary<string, object> parameters = new Dictionary<string, object> { { "method", "ab_opt_out" } };
                if (keys != null && keys.Length > 0) {
                    string[] validKeys = ValidKeys(nameof(ExitABTestsForKeys), keys);
                    if (validKeys.Length == 0) {
                        // Without keys, the server would take the user out of all A/B tests
                        return;
                    }
                    parameters.Add("keys", JsonConvert.SerializeObject(validKeys));
                }
                QueueRequest(nameof(ExitABTestsForKeys), parameters);
            }
        }

        /// <summary>
        /// Downloads the variants of all A/B tests that run. This is for testing and not for a released app.
        /// </summary>
        /// <param name="completionCallback">gets the result, on the main thread, or null</param>
        public void TestingDownloadVariantInformation(RCVariantCallback completionCallback)
        {
            Log.Info("[RemoteConfigCountlyService] TestingDownloadVariantInformation");
            AskForTesting(null, () => Fetch("ab_fetch_variants"), answer => {
                Dictionary<string, string[]> variants = new Dictionary<string, string[]>();
                foreach (JProperty key in ((JObject)answer).Properties().Where(property => property.Value is JArray)) {
                    variants[key.Name] = key.Value.OfType<JObject>().Select(variant => (string)variant["name"]).Where(name => name != null).ToArray();
                }
                _variants = variants;
            }, completionCallback);
        }

        /// <summary>
        /// Downloads the information about all A/B tests that run. This is for testing and not for a released app.
        /// </summary>
        /// <param name="completionCallback">gets the result, on the main thread, or null</param>
        public void TestingDownloadExperimentInformation(RCVariantCallback completionCallback)
        {
            Log.Info("[RemoteConfigCountlyService] TestingDownloadExperimentInformation");
            AskForTesting(null, () => Fetch("ab_fetch_experiments"), answer => {
                Dictionary<string, ExperimentInformation> experiments = new Dictionary<string, ExperimentInformation>();
                foreach (JObject experiment in ((JArray)answer).OfType<JObject>().Where(experiment => (string)experiment["id"] != null)) {
                    Dictionary<string, Dictionary<string, object>> variants = new Dictionary<string, Dictionary<string, object>>();
                    foreach (JProperty variant in ((JObject)experiment["variants"]).Properties()) {
                        variants[variant.Name] = ((JObject)variant.Value).Properties().ToDictionary(value => value.Name, value => new RCData(value.Value, true).Value);
                    }

                    string id = (string)experiment["id"];
                    experiments[id] = new ExperimentInformation {
                        ExperimentID = id,
                        ExperimentName = (string)experiment["name"],
                        ExperimentDescription = (string)experiment["description"],
                        CurrentVariant = (string)experiment["currentVariant"],
                        Variants = variants
                    };
                }
                _experiments = experiments;
            }, completionCallback);
        }

        /// <summary>
        /// Gives the user a variant of the A/B test of a key. The stored values belong to the earlier variant then, so they are
        /// deleted, or marked with value caching. This is for testing and not for a released app.
        /// </summary>
        /// <param name="keyName">the remote config key of the A/B test</param>
        /// <param name="variantName">name of the variant, see "TestingDownloadVariantInformation"</param>
        /// <param name="completionCallback">gets the result, on the main thread, or null</param>
        public void TestingEnrollIntoVariant(string keyName, string variantName, RCVariantCallback completionCallback)
        {
            Log.Info($"[RemoteConfigCountlyService] TestingEnrollIntoVariant, keyName: [{keyName}], variantName: [{variantName}]");
            string problem = null;
            if (string.IsNullOrEmpty(keyName) || string.IsNullOrEmpty(variantName)) {
                problem = "The key or the variant is null or empty.";
                WarnAboutValue(nameof(TestingEnrollIntoVariant), "the key or the variant is null or empty, ignoring the call");
            } else if (IgnoreWhileTrackingIsOff(nameof(TestingEnrollIntoVariant), Consents.RemoteConfig)) {
                problem = "The SDK behavior settings of the server turn tracking off.";
            }

            AskForTesting(problem, () => _requestCountlyHelper.SendImmediateRequestAsync(new Dictionary<string, object> {
                { "method", "ab_enroll_variant" },
                { "key", keyName },
                { "variant", variantName }
            }), answer => {
                if ((string)answer["result"] != "Success") {
                    throw new InvalidOperationException("the variant was not accepted");
                }

                ForgetValues();
                DownloadAutomatically();
            }, completionCallback);
        }

        /// <summary>
        /// Returns the variants that "TestingDownloadVariantInformation" downloaded.
        /// </summary>
        /// <returns>the names of the variants by the remote config key of their A/B test, empty when nothing was downloaded</returns>
        public Dictionary<string, string[]> TestingGetAllVariants()
        {
            Log.Info("[RemoteConfigCountlyService] TestingGetAllVariants");
            return new Dictionary<string, string[]>(_variants);
        }

        /// <summary>
        /// Returns the variants of one key that "TestingDownloadVariantInformation" downloaded.
        /// </summary>
        /// <param name="key">the remote config key of the A/B test</param>
        /// <returns>the names of the variants, or null when there are none for the key</returns>
        public string[] TestingGetVariantsForKey(string key)
        {
            Log.Info($"[RemoteConfigCountlyService] TestingGetVariantsForKey, key: [{key}]");
            return key != null && _variants.TryGetValue(key, out string[] variants) ? variants : null;
        }

        /// <summary>
        /// Returns the information that "TestingDownloadExperimentInformation" downloaded.
        /// </summary>
        /// <returns>the A/B tests by their IDs, empty when nothing was downloaded</returns>
        public Dictionary<string, ExperimentInformation> TestingGetAllExperimentInfo()
        {
            Log.Info("[RemoteConfigCountlyService] TestingGetAllExperimentInfo");
            return new Dictionary<string, ExperimentInformation>(_experiments);
        }
        #endregion

        #region Internal Methods
        /// <summary>
        /// Deletes the stored values, as they do not belong to the user or the app any more. With value caching they stay, marked
        /// as values of an earlier user.
        /// </summary>
        internal void ForgetValues()
        {
            _changes++;
            if (_values != null) {
                StoreValues(_areValuesCached ? _values.ToDictionary(value => value.Key, value => new RCData(value.Value.Value, false)) : null);
            }
        }

        /// <summary>
        /// Downloads the values of another server or app, when the SDK downloads by itself.
        /// </summary>
        internal void ServerChanged()
        {
            _changes++;
            DownloadAutomatically();
        }

        /// <summary>
        /// Makes up for an automatic download that had to wait, once nothing is in its way any more.
        /// </summary>
        internal void DownloadIfDue()
        {
            lock (LockObj) {
                if (_isDownloadDue && !_requestCountlyHelper.IsNetworkingOff) {
                    DownloadAutomatically();
                }
            }
        }
        #endregion

        /// <summary>
        /// Downloads all values if the configuration asks for automatic downloads. Call inside the SDK lock.
        /// </summary>
        private void DownloadAutomatically()
        {
            if (!_isDownloadedAutomatically || _configuration.EnableTestMode || !_consentService.CheckConsentInternal(Consents.RemoteConfig)) {
                return;
            }

            // The server creates a user for a device ID it does not know, and could not move the data of the old ID to it then
            bool waitsForMerge = _requestCountlyHelper.HasMergeRequest();
            _isDownloadDue = waitsForMerge || _requestCountlyHelper.IsNetworkingOff;
            Log.Debug($"[RemoteConfigCountlyService] DownloadAutomatically, waits until the merge request was sent: [{waitsForMerge}]");
            if (!waitsForMerge) {
                _ = Download(null, null, null);
            }
        }

        /// <summary>
        /// Downloads values and stores them.
        /// </summary>
        /// <param name="keysParam">the parameter that takes the keys, or null</param>
        /// <param name="keys">the keys, null or none to download all values</param>
        /// <param name="callback">gets the result after the registered callbacks, or null</param>
        /// <returns>the answer of the server, successful when its values are stored</returns>
        private Task<CountlyResponse> Download(string keysParam, string[] keys, RCDownloadCallback callback)
        {
            bool isFull = keys == null || keys.Length == 0;
            Dictionary<string, RCData> downloaded = new Dictionary<string, RCData>();
            TaskCompletionSource<CountlyResponse> download = new TaskCompletionSource<CountlyResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
            CountlyMainThreadHandler mainThread = CountlyMainThreadHandler.Instance;

            Ask(null, () => {
                Dictionary<string, object> parameters = new Dictionary<string, object>();
                if (_consentService.HasConsent(Consents.Sessions)) {
                    // Unity lets the SDK read the device metrics on the main thread only
                    parameters.Add("metrics", _configuration.metricHelper.buildMetricJSON());
                }
                if (!isFull) {
                    parameters.Add(keysParam, JsonConvert.SerializeObject(keys));
                }
                if (_isEnrolledOnDownload && _configuration.BehaviorSettings.Tracking != false) {
                    parameters.Add("oi", 1);
                }
                return Fetch("rc", parameters);
            }, answer => {
                downloaded = ((JObject)answer).Properties().ToDictionary(value => value.Name, value => new RCData(value.Value, true));
                Dictionary<string, RCData> values = isFull || _values == null ? new Dictionary<string, RCData>() : new Dictionary<string, RCData>(_values);
                foreach (KeyValuePair<string, RCData> value in downloaded) {
                    values[value.Key] = value.Value;
                }
                StoreValues(values);
            }, (result, response) => {
                void Tell(RCDownloadCallback current) => current(result, response.ErrorMessage, isFull, new Dictionary<string, RCData>(downloaded));

                List<RCDownloadCallback> registeredCallbacks;
                lock (LockObj) {
                    registeredCallbacks = _downloadCallbacks.ToList();
                }
                foreach (RCDownloadCallback registered in registeredCallbacks) {
                    mainThread.RunInNextFrame(() => {
                        if (IsRegistered(registered)) {
                            Tell(registered);
                        }
                    });
                }
                if (callback != null) {
                    mainThread.RunInNextFrame(() => Tell(callback));
                }
                download.SetResult(response);
            });

            return download.Task;
        }

        private bool IsRegistered(RCDownloadCallback callback)
        {
            lock (LockObj) {
                return _downloadCallbacks.Contains(callback);
            }
        }

        /// <summary>
        /// Makes a request for testing A/B tests.
        /// </summary>
        /// <param name="problem">why the request must not be sent, or null</param>
        /// <param name="send">sends the request</param>
        /// <param name="use">uses the answer, and throws when it is not the expected one</param>
        /// <param name="callback">gets the result, or null</param>
        private void AskForTesting(string problem, Func<Task<CountlyResponse>> send, Action<JToken> use, RCVariantCallback callback)
        {
            CountlyMainThreadHandler mainThread = CountlyMainThreadHandler.Instance;
            Ask(problem, send, use, (result, response) => {
                if (callback != null) {
                    // The server says in its answer what is wrong, for example that it does not know the variant
                    string error = result == RequestResult.Success ? null : $"{response.ErrorMessage} {response.Data}".Trim();
                    mainThread.RunInNextFrame(() => callback(result, error));
                }
            });
        }

        /// <summary>
        /// Asks the server right away, outside the request queue, and works with the answer on the main thread.
        /// </summary>
        /// <param name="problem">why the request must not be sent, or null</param>
        /// <param name="send">sends the request, on the main thread and inside the SDK lock</param>
        /// <param name="use">uses the JSON of a successful answer, inside the SDK lock, and throws when it is not the expected one</param>
        /// <param name="finish">gets how the request ended, also when it was not sent. It must not call the app, as the SDK can hold its lock</param>
        private void Ask(string problem, Func<Task<CountlyResponse>> send, Action<JToken> use, Action<RequestResult, CountlyResponse> finish)
        {
            CountlyMainThreadHandler mainThread = CountlyMainThreadHandler.Instance;
            mainThread.RunOnMainThread(() => { _ = AskAsync(mainThread, problem, send, use, finish); });
        }

        private async Task AskAsync(CountlyMainThreadHandler mainThread, string problem, Func<Task<CountlyResponse>> send, Action<JToken> use, Action<RequestResult, CountlyResponse> finish)
        {
            CountlyResponse response = new CountlyResponse();
            Task<CountlyResponse> request = null;
            int changes = 0;
            try {
                lock (LockObj) {
                    changes = _changes;
                    response.ErrorMessage = problem ?? WhyNothingIsSent();
                    if (response.ErrorMessage == null) {
                        request = send();
                    }
                }
                if (request != null) {
                    response = await request;
                }
            } catch (Exception ex) {
                Log.Error($"[RemoteConfigCountlyService] AskAsync, the request could not be sent: [{ex}]");
                Log.RecordLogCode("e901");
                response.ErrorMessage = ex.Message;
            }

            mainThread.RunOnMainThread(() => {
                if (response.IsSuccess) {
                    lock (LockObj) {
                        response.ErrorMessage = UseAnswer(response.Data, changes, use);
                    }
                    response.IsSuccess = response.ErrorMessage == null;
                }

                RequestResult result = RequestResult.Success;
                if (!response.IsSuccess) {
                    result = request != null && response.StatusCode == 0 ? RequestResult.NetworkIssue : RequestResult.Error;
                    Log.Debug($"[RemoteConfigCountlyService] AskAsync, the request failed: [{response.ErrorMessage}]");
                }
                finish(result, response);
            });
        }

        /// <summary>
        /// Uses a successful answer.
        /// </summary>
        /// <param name="answer">the answer as text</param>
        /// <param name="changes">the number of changes when the server was asked</param>
        /// <param name="use">uses the JSON of the answer</param>
        /// <returns>why the answer was not used, or null</returns>
        private string UseAnswer(string answer, int changes, Action<JToken> use)
        {
            if (changes != _changes) {
                return "The device ID, the app key or the server URL changed before the answer arrived.";
            }

            try {
                use(Parse(answer));
                return null;
            } catch (Exception ex) {
                return $"The answer of the server is not the expected one: {ex.Message}";
            }
        }

        /// <summary>
        /// Returns why the SDK does not ask the server now, or null when it can.
        /// </summary>
        private string WhyNothingIsSent()
        {
            if (!_consentService.CheckConsentInternal(Consents.RemoteConfig)) {
                return _configuration.IsBeforeInit ? "Countly.Instance.Init() has to be called first." : "The remote config consent is not given.";
            }
            return _requestCountlyHelper.IsNetworkingOff ? "The SDK behavior settings of the server turn networking off." : null;
        }

        private Task<CountlyResponse> Fetch(string method, Dictionary<string, object> parameters = null)
        {
            Dictionary<string, object> requestParams = _countlyUtils.GetBaseParams();
            requestParams.Add("method", method);
            foreach (KeyValuePair<string, object> parameter in parameters ?? new Dictionary<string, object>()) {
                requestParams.Add(parameter.Key, parameter.Value);
            }
            return _requestCountlyHelper.FetchAsync(_requestBuilder.BuildQueryString(requestParams));
        }

        /// <summary>
        /// Queues a request if the remote config consent allows it, and starts sending the queue.
        /// </summary>
        private void QueueRequest(string call, Dictionary<string, object> parameters)
        {
            if (!IgnoreWhileTrackingIsOff(call, Consents.RemoteConfig) && _consentService.CheckConsentInternal(Consents.RemoteConfig)) {
                _requestCountlyHelper.AddToRequestQueue(parameters);
                _ = _requestCountlyHelper.ProcessQueue();
            }
        }

        private void UseValues(Dictionary<string, RCData> values)
        {
            _values = values;
            Configs = values?.ToDictionary(value => value.Key, value => value.Value.Value);
        }

        /// <summary>
        /// The app and the user that values are for.
        /// </summary>
        private string Owner()
        {
            return $"{_countlyUtils.AppKey} {Countly.Instance.Device.DeviceId}";
        }

        /// <summary>
        /// Replaces the values in memory and in the database.
        /// </summary>
        /// <param name="values">the new values, or null to delete all</param>
        private void StoreValues(Dictionary<string, RCData> values)
        {
            UseValues(values);
            _configDao.RemoveAll();
            if (values != null) {
                JObject entries = new JObject();
                foreach (KeyValuePair<string, RCData> value in values) {
                    entries[value.Key] = new JObject {
                        [ValueKey] = value.Value.Value as JToken ?? new JValue(value.Value.Value),
                        [IsCurrentKey] = value.Value.IsCurrentUsersData ? 1 : 0
                    };
                }
                JObject json = new JObject { [OwnerKey] = Owner(), [ValuesKey] = entries };
                _configDao.Save(new ConfigEntity { Id = _configDao.GenerateNewId(), Json = json.ToString(Formatting.None) });
            }
        }

        /// <summary>
        /// Reads the values from the database. A text without values is ignored: the versions 21.11.0 to 24.8.2 stored only the
        /// confirmation of the server.
        /// </summary>
        /// <returns>the values, or null when none are stored</returns>
        private Dictionary<string, RCData> LoadValues()
        {
            string stored = _configDao.LoadAll().FirstOrDefault()?.Json;
            if (stored == null) {
                return null;
            }

            JObject json = null;
            try {
                json = Parse(stored) as JObject;
            } catch (JsonException ex) {
                Log.Debug($"[RemoteConfigCountlyService] LoadValues, the stored text is not JSON: [{ex.Message}]");
            }
            if (json == null) {
                Log.Error("[RemoteConfigCountlyService] LoadValues, the stored values cannot be read and are reset.");
                Log.RecordLogCode("e503");
                _configDao.RemoveAll();
                return null;
            }

            if (!(json[ValuesKey] is JObject entries)) {
                return null;
            }

            _storedFor = json[OwnerKey]?.ToString();
            return entries.Properties().Where(entry => entry.Value is JObject value && value.ContainsKey(ValueKey) && value.ContainsKey(IsCurrentKey))
                .ToDictionary(entry => entry.Name, entry => new RCData(entry.Value[ValueKey], entry.Value[IsCurrentKey].ToString() != "0"));
        }

        /// <summary>
        /// Reads JSON. A text that looks like a date stays a text.
        /// </summary>
        private static JToken Parse(string json)
        {
            using (JsonTextReader reader = new JsonTextReader(new StringReader(json ?? "")) { DateParseHandling = DateParseHandling.None }) {
                return JToken.Load(reader);
            }
        }

        /// <summary>
        /// Returns the keys that are neither null nor empty, and warns when others were given, or none.
        /// </summary>
        private string[] ValidKeys(string call, string[] keys)
        {
            string[] validKeys = keys == null ? new string[0] : keys.Where(key => !string.IsNullOrEmpty(key)).ToArray();
            if (validKeys.Length == 0) {
                WarnAboutValue(call, "no valid key was given");
            } else if (validKeys.Length < keys.Length) {
                WarnAboutValue(call, "the keys that are null or empty are ignored");
            }
            return validKeys;
        }

        private static string Join(string[] keys)
        {
            return keys == null ? "null" : string.Join(", ", keys);
        }

        private void WarnAboutValue(string call, string problem)
        {
            Log.Warning($"[RemoteConfigCountlyService] {call}, {problem}.");
            Log.RecordLogCode("w700");
        }

        /// <summary>
        /// Warns when a call comes before init. The SDK has no values then, and forgets a callback at init.
        /// </summary>
        /// <returns>whether the call came before init</returns>
        private bool WarnBeforeInit(string call)
        {
            if (_configuration.IsBeforeInit) {
                Log.Warning($"[RemoteConfigCountlyService] {call}, Countly.Instance.Init() has to be called first.");
            }
            return _configuration.IsBeforeInit;
        }

        #region override Methods
        internal override void OnInitializationCompleted()
        {
            if (_storedFor != Owner()) {
                // The app changed its app key in the last run, or deleted the device ID with its "PlayerPrefs"
                ForgetValues();
            }
            DownloadAutomatically();
        }

        internal override void DeviceIdChanged(string deviceId, bool merged)
        {
            ForgetValues();
            DownloadAutomatically();
        }

        internal override void ConsentChanged(List<Consents> updatedConsents, bool newConsentValue, ConsentChangedAction action)
        {
            if (updatedConsents.Contains(Consents.RemoteConfig) && newConsentValue) {
                DownloadAutomatically();
            }
        }
        #endregion
    }
}
