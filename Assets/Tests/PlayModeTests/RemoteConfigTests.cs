using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using Plugins.CountlySDK;
using Plugins.CountlySDK.Enums;
using Plugins.CountlySDK.Helpers;
using Plugins.CountlySDK.Models;
using Plugins.CountlySDK.Persistance.Entities;
using Plugins.CountlySDK.Services;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace Assets.Tests.PlayModeTests
{
    /// <summary>
    /// The remote config downloads and the stored values, against a local server that answers like a Countly server.
    /// </summary>
    public class RemoteConfigTests
    {
        private const string AppKey = "772c091355076ead703f987fee94490";
        private const string DeviceId = "remote_config_device";
        private readonly List<Download> _downloads = new List<Download>();
        private MockServer _server;

        /// <summary>
        /// Initializes the SDK for the local server, without a session, so that it sends nothing by itself.
        /// </summary>
        private Countly InitSDK(bool consentRequired = false, Action<CountlyConfiguration> change = null)
        {
            CountlyConfiguration config = new CountlyConfiguration(AppKey, _server.Url)
                .SetDeviceId(DeviceId)
                .DisableHealthCheck()
                .DisableSDKBehaviorSettingsUpdates()
                .SetRequiresConsent(consentRequired);
            config.DisableAutomaticSessionTracking();
            change?.Invoke(config);

            Countly.Instance.Init(config);
            return Countly.Instance;
        }

        /// <summary>
        /// Ends the SDK the way a closed app does. Its stored data stays.
        /// </summary>
        private static void CloseApp()
        {
            Countly.Instance.CloseDBConnection();
            Object.DestroyImmediate(Countly.Instance);
        }

        /// <summary>
        /// What a download callback was told.
        /// </summary>
        private sealed class Download
        {
            internal RequestResult Result;
            internal string Error;
            internal bool IsFull;
            internal Dictionary<string, RCData> Values;
        }

        /// <summary>
        /// A download callback that keeps what it is told. It has to run on the main thread.
        /// </summary>
        private void Note(RequestResult result, string error, bool isFull, Dictionary<string, RCData> values)
        {
            Assert.IsTrue(CountlyMainThreadHandler.Instance.IsMainThread());
            _downloads.Add(new Download { Result = result, Error = error, IsFull = isFull, Values = values });
        }

        private IEnumerator UntilDownloads(int count)
        {
            yield return TestUtility.Until(() => _downloads.Count >= count, count + " downloads");
            Assert.AreEqual(count, _downloads.Count);
        }

        private NameValueCollection[] ConfigRequests()
        {
            return _server.Requests().Where(request => request["method"] == "rc").ToArray();
        }

        private static void AssertValues(string expected)
        {
            Dictionary<string, RCData> values = Countly.Instance.RemoteConfigs.GetValues();
            Assert.AreEqual(expected, string.Join(" ", values.OrderBy(value => value.Key, StringComparer.Ordinal).Select(value => $"{value.Key}={value.Value.Value}{(value.Value.IsCurrentUsersData ? "" : "?")}")));
            CollectionAssert.AreEquivalent(values.Keys, (Countly.Instance.RemoteConfigs.Configs ?? new Dictionary<string, object>()).Keys);
        }

        /// <summary>
        /// Without stored values there is no config. An update asks "/o/sdk" for the values of this app and device, and
        /// the game reads them with their types.
        /// </summary>
        [UnityTest]
        public IEnumerator Update_ReturnsTheValuesOfTheServer()
        {
            yield return UpdateAndCheckValues();
        }

        /// <summary>
        /// Sets values of every type on the server, updates, and checks the request and the values the game gets.
        /// </summary>
        private IEnumerator UpdateAndCheckValues()
        {
            _server.RemoteConfig = "{\"level_speed\":5,\"welcome\":\"Hello\",\"ads\":false,\"shop\":{\"price\":1.5}}";
            Countly cly = InitSDK();
            Assert.IsNull(cly.RemoteConfigs.Configs);

            Task<CountlyResponse> update = cly.RemoteConfigs.Update();
            yield return update.AsCoroutine();

            Assert.IsTrue(update.Result.IsSuccess);
            Assert.AreEqual(4, cly.RemoteConfigs.Configs.Count);
            Assert.AreEqual(5, cly.RemoteConfigs.Configs["level_speed"]);
            Assert.AreEqual("Hello", cly.RemoteConfigs.Configs["welcome"]);
            Assert.AreEqual(false, cly.RemoteConfigs.Configs["ads"]);
            Assert.AreEqual(1.5, (double)((JObject)cly.RemoteConfigs.Configs["shop"])["price"]);

            NameValueCollection request = _server.Requests().Single();
            Assert.AreEqual("POST", request[MockServer.MethodKey]);
            Assert.AreEqual("", request[MockServer.QueryKey]);
            Assert.AreEqual("/o/sdk", request[MockServer.PathKey]);
            Assert.AreEqual("rc", request["method"]);
            Assert.AreEqual(AppKey, request["app_key"]);
            Assert.AreEqual(DeviceId, request["device_id"]);
            Assert.AreEqual(Application.version, (string)JObject.Parse(request["metrics"])["_app_version"]);
            Assert.IsNull(request["keys"]);
            Assert.IsNull(request["omit_keys"]);
            Assert.IsNull(request["oi"]);
        }

        /// <summary>
        /// The values are there at the next start, before any request and without a connection.
        /// </summary>
        [UnityTest]
        public IEnumerator Update_KeepsTheValuesForTheNextStart()
        {
            _server.RemoteConfig = "{\"level_speed\":5}";
            yield return InitSDK().RemoteConfigs.Update().AsCoroutine();

            CloseApp();
            _server.Down = true;

            Assert.AreEqual(5, InitSDK().RemoteConfigs.Configs["level_speed"]);
        }

        /// <summary>
        /// An update replaces every earlier value, also when the server has no value for this user any more.
        /// </summary>
        [UnityTest]
        public IEnumerator Update_ReplacesTheEarlierValues()
        {
            _server.RemoteConfig = "{\"level_speed\":5,\"welcome\":\"Hello\"}";
            Countly cly = InitSDK();
            yield return cly.RemoteConfigs.Update().AsCoroutine();

            _server.RemoteConfig = "{\"level_speed\":7}";
            yield return cly.RemoteConfigs.Update().AsCoroutine();
            Assert.AreEqual(7, cly.RemoteConfigs.Configs.Single().Value);

            _server.RemoteConfig = "{}";
            Task<CountlyResponse> update = cly.RemoteConfigs.Update();
            yield return update.AsCoroutine();
            Assert.IsTrue(update.Result.IsSuccess);
            Assert.IsEmpty(cly.RemoteConfigs.Configs);
        }

        /// <summary>
        /// A refused request, a server that is down and an answer that is not a JSON object leave the values as they are.
        /// An error status is named in the error message.
        /// </summary>
        [UnityTest]
        public IEnumerator Update_FailedRequestKeepsTheValues()
        {
            _server.RemoteConfig = "{\"level_speed\":5}";
            Countly cly = InitSDK();
            yield return cly.RemoteConfigs.Update().AsCoroutine();

            foreach (string answer in new[] { null, "<html>Sign in to the network</html>", "[]" }) {
                _server.RemoteConfig = answer;
                Task<CountlyResponse> update = cly.RemoteConfigs.Update();
                yield return update.AsCoroutine();
                Assert.IsFalse(update.Result.IsSuccess, "answer: " + answer);
                Assert.IsNotEmpty(update.Result.ErrorMessage, "answer: " + answer);
                Assert.AreEqual(5, cly.RemoteConfigs.Configs.Single().Value);
            }

            _server.RemoteConfig = "{\"level_speed\":7}";
            _server.Down = true;
            Task<CountlyResponse> refused = cly.RemoteConfigs.Update();
            yield return refused.AsCoroutine();
            Assert.IsFalse(refused.Result.IsSuccess);
            StringAssert.Contains("(503)", refused.Result.ErrorMessage);
            Assert.AreEqual(5, cly.RemoteConfigs.Configs.Single().Value);
        }

        /// <summary>
        /// Without the remote config consent, nothing is asked from the server.
        /// </summary>
        [UnityTest]
        public IEnumerator Update_WithoutConsent_SendsNothing()
        {
            _server.RemoteConfig = "{\"level_speed\":5}";
            Countly cly = InitSDK(consentRequired: true);

            Task<CountlyResponse> update = cly.RemoteConfigs.Update();
            yield return update.AsCoroutine();

            Assert.IsFalse(update.Result.IsSuccess);
            Assert.IsNull(cly.RemoteConfigs.Configs);
            Assert.IsFalse(_server.Requests().Any(request => request["method"] != null));
        }

        /// <summary>
        /// The request path of WebGL builds, which send through UnityWebRequest, accepts the same answer.
        /// </summary>
        [UnityTest]
        public IEnumerator WebGLRequest_AcceptsTheValuesOfTheServer()
        {
            _server.RemoteConfig = "{\"level_speed\":5}";
            Countly cly = InitSDK();
            CountlyResponse response = default(CountlyResponse);

            yield return cly.RequestHelper.ProcessRequestCoroutine(cly.Utils.ServerOutputUrl,
                "app_key=" + AppKey + "&device_id=" + DeviceId + "&method=rc", answer => response = answer);

            Assert.IsTrue(response.IsSuccess);
            Assert.AreEqual("{\"level_speed\":5}", response.Data);
        }

        /// <summary>
        /// The device metrics go with a download only when the sessions consent allows them, as in the other requests.
        /// </summary>
        [TestCase(false, ExpectedResult = null)]
        [TestCase(true, ExpectedResult = null)]
        [UnityTest]
        public IEnumerator Metrics_NeedTheSessionsConsent(bool isGiven)
        {
            _server.RemoteConfig = "{\"a\":1}";
            Countly cly = InitSDK(consentRequired: true, change: config => config.GiveConsent(isGiven ? new[] { Consents.RemoteConfig, Consents.Sessions } : new[] { Consents.RemoteConfig }));
            yield return cly.RemoteConfigs.Update().AsCoroutine();
            AssertValues("a=1");
            Assert.AreEqual(isGiven, ConfigRequests().Single()["metrics"] != null);
        }

        /// <summary>
        /// A download of all values replaces them. Its callback runs after the call has returned, when the values can be read.
        /// </summary>
        [UnityTest]
        public IEnumerator DownloadAllKeys_ReplacesAllValues()
        {
            Countly cly = InitSDK();
            _server.RemoteConfig = "{\"a\":1,\"b\":2}";
            cly.RemoteConfigs.DownloadAllKeys(Note);
            Assert.IsEmpty(_downloads);
            yield return UntilDownloads(1);
            AssertValues("a=1 b=2");

            _server.RemoteConfig = "{\"b\":3,\"c\":4}";
            cly.RemoteConfigs.DownloadAllKeys(Note);
            yield return UntilDownloads(2);
            AssertValues("b=3 c=4");

            Assert.AreEqual(RequestResult.Success, _downloads[1].Result);
            Assert.IsNull(_downloads[1].Error);
            Assert.IsTrue(_downloads[1].IsFull);
            CollectionAssert.AreEquivalent(new[] { "b", "c" }, _downloads[1].Values.Keys);
            Assert.AreEqual(4, _downloads[1].Values["c"].Value);
        }

        /// <summary>
        /// A download of single keys, or of all keys except some, changes only the values that the server returns. A key that is
        /// not valid is left out of the request.
        /// </summary>
        [TestCase(true, "[\"b\",\"new\",\"unknown\"]", "a=1 b=20 c=3 new=40", ExpectedResult = null)]
        [TestCase(false, "[\"b\",\"new\",\"unknown\"]", "a=10 b=2 c=3", ExpectedResult = null)]
        [UnityTest]
        public IEnumerator DownloadOfSomeKeys_ChangesOnlyTheReturnedValues(bool onlyTheKeys, string sentKeys, string expected)
        {
            Countly cly = InitSDK();
            _server.RemoteConfig = "{\"a\":1,\"b\":2,\"c\":3}";
            cly.RemoteConfigs.DownloadAllKeys(Note);
            yield return UntilDownloads(1);

            _server.RemoteConfig = "{\"a\":10,\"b\":20,\"new\":40}";
            string[] keys = { "b", null, "new", "", "unknown" };
            if (onlyTheKeys) {
                cly.RemoteConfigs.DownloadSpecificKeys(keys, Note);
            } else {
                cly.RemoteConfigs.DownloadOmittingKeys(keys, Note);
            }
            yield return UntilDownloads(2);

            AssertValues(expected);
            Assert.AreEqual(RequestResult.Success, _downloads[1].Result);
            Assert.IsFalse(_downloads[1].IsFull);
            CollectionAssert.AreEquivalent(onlyTheKeys ? new[] { "b", "new" } : new[] { "a" }, _downloads[1].Values.Keys);
            NameValueCollection request = ConfigRequests().Last();
            Assert.AreEqual(sentKeys, request[onlyTheKeys ? "keys" : "omit_keys"]);
            Assert.IsNull(request[onlyTheKeys ? "omit_keys" : "keys"]);
        }

        /// <summary>
        /// Without a valid key, a download of some keys becomes one of all values.
        /// </summary>
        [UnityTest]
        public IEnumerator DownloadOfSomeKeys_WithoutAValidKeyDownloadsAll()
        {
            Countly cly = InitSDK();
            _server.RemoteConfig = "{\"a\":1}";
            foreach (string[] keys in new[] { null, new string[0], new[] { null, "" } }) {
                cly.RemoteConfigs.DownloadSpecificKeys(keys, Note);
                cly.RemoteConfigs.DownloadOmittingKeys(keys, Note);
            }

            yield return UntilDownloads(6);
            Assert.IsTrue(_downloads.All(download => download.IsFull && download.Result == RequestResult.Success));
            Assert.IsTrue(ConfigRequests().All(request => request["keys"] == null && request["omit_keys"] == null));
            Assert.AreEqual(6, (int)cly.HealthCheck.Snapshot()["lc"]["w700"]);
        }

        /// <summary>
        /// A value can have every JSON type and keeps it, also after the next start. A text that looks like a date stays a text.
        /// </summary>
        [UnityTest]
        public IEnumerator GetValue_KeepsTheTypeOfTheValue()
        {
            _server.RemoteConfig = "{\"text\":\"Hello\",\"date\":\"2026-12-25T10:00:00Z\",\"whole\":5,\"fraction\":1.5,\"switch\":true,\"none\":null,\"list\":[1,\"2026-12-25T10:00:00Z\"],\"parts\":{\"v\":{\"c\":0}}}";
            InitSDK().RemoteConfigs.DownloadAllKeys(Note);
            yield return UntilDownloads(1);

            for (int start = 0; start < 2; start++) {
                Dictionary<string, RCData> values = Countly.Instance.RemoteConfigs.GetValues();
                Assert.AreEqual(8, values.Count);
                Assert.IsTrue(values.All(value => value.Value.IsCurrentUsersData));
                Assert.AreEqual("Hello", values["text"].Value);
                Assert.AreEqual("2026-12-25T10:00:00Z", values["date"].Value);
                Assert.AreEqual(5L, values["whole"].Value);
                Assert.AreEqual(1.5d, values["fraction"].Value);
                Assert.AreEqual(true, values["switch"].Value);
                Assert.IsNull(values["none"].Value);
                Assert.AreEqual("[1,\"2026-12-25T10:00:00Z\"]", ((JArray)values["list"].Value).ToString(Newtonsoft.Json.Formatting.None));
                Assert.AreEqual(0, (int)((JObject)Countly.Instance.RemoteConfigs.GetValue("parts").Value)["v"]["c"]);

                CloseApp();
                InitSDK();
            }
        }

        /// <summary>
        /// A key without a value, or no key, gives an empty value and never null.
        /// </summary>
        [UnityTest]
        public IEnumerator GetValue_WithoutAValue()
        {
            Countly cly = InitSDK();
            _server.RemoteConfig = "{\"a\":1}";
            for (int downloads = 0; downloads < 2; downloads++) {
                foreach (string key in new[] { "unknown", "", null }) {
                    RCData value = cly.RemoteConfigs.GetValue(key);
                    Assert.IsNull(value.Value);
                    Assert.IsTrue(value.IsCurrentUsersData);
                }
                yield return cly.RemoteConfigs.Update().AsCoroutine();
            }
        }

        /// <summary>
        /// The app and every callback get copies: what is done with them does not change the stored values, nor what the next
        /// callback gets.
        /// </summary>
        [UnityTest]
        public IEnumerator TheApp_GetsCopiesOfTheValues()
        {
            _server.RemoteConfig = "{\"a\":1,\"shop\":{\"price\":1}}";
            Countly cly = InitSDK(change: config => config.RemoteConfigRegisterGlobalCallback((result, error, isFull, values) => {
                Assert.IsTrue(isFull && result == RequestResult.Success, error);
                ((JObject)values["shop"].Value)["price"] = 5;
                values.Clear();
            }));
            cly.RemoteConfigs.DownloadAllKeys(Note);
            yield return UntilDownloads(1);

            Assert.AreEqual(1, (int)((JObject)_downloads[0].Values["shop"].Value)["price"]);
            ((JObject)cly.RemoteConfigs.GetValue("shop").Value)["price"] = 5;
            cly.RemoteConfigs.GetValues().Clear();
            Assert.AreEqual(1, (int)((JObject)cly.RemoteConfigs.GetValues()["shop"].Value)["price"]);
            Assert.AreEqual(1L, cly.RemoteConfigs.GetValue("a").Value);
        }

        /// <summary>
        /// Deleted values are gone, also after the next start, and without a request.
        /// </summary>
        [UnityTest]
        public IEnumerator ClearAll_DeletesTheValues()
        {
            _server.RemoteConfig = "{\"a\":1}";
            Countly cly = InitSDK(change: config => config.EnableRemoteConfigValueCaching());
            yield return cly.RemoteConfigs.Update().AsCoroutine();

            cly.RemoteConfigs.ClearAll();
            AssertValues("");
            Assert.IsNull(cly.RemoteConfigs.Configs);

            CloseApp();
            InitSDK(change: config => config.EnableRemoteConfigValueCaching());
            AssertValues("");
            Assert.AreEqual(1, _server.Count);
        }

        /// <summary>
        /// The callbacks of the configuration and the ones registered later get every download, before the callback of the call.
        /// Null is ignored, and a removed callback gets nothing any more.
        /// </summary>
        [UnityTest]
        public IEnumerator RegisteredCallbacks_GetEveryDownload()
        {
            List<string> order = new List<string>();
            RCDownloadCallback configured = delegate { order.Add("configured"); };
            RCDownloadCallback registered = delegate { order.Add("registered"); };
            _server.RemoteConfig = "{\"a\":1}";
            Countly cly = InitSDK(change: config => config.RemoteConfigRegisterGlobalCallback(null).RemoteConfigRegisterGlobalCallback(configured));
            cly.RemoteConfigs.RegisterDownloadCallback(null);
            cly.RemoteConfigs.RegisterDownloadCallback(registered);
            JObject codes = (JObject)cly.HealthCheck.Snapshot()["lc"];
            Assert.AreEqual(1, (int)codes["w121"]);
            Assert.AreEqual(1, (int)codes["w700"]);

            cly.RemoteConfigs.DownloadAllKeys(Note);
            yield return UntilDownloads(1);
            CollectionAssert.AreEqual(new[] { "configured", "registered" }, order);

            cly.RemoteConfigs.RemoveDownloadCallback(configured);
            cly.RemoteConfigs.RemoveDownloadCallback(null);
            yield return cly.RemoteConfigs.Update().AsCoroutine();
            yield return TestUtility.Until(() => order.Count == 3, "the registered callback");
            Assert.AreEqual("registered", order[2]);
        }

        /// <summary>
        /// A callback that is removed after the download ended, but before its turn, is not called: its scene can be gone.
        /// </summary>
        [UnityTest]
        public IEnumerator RemovedCallback_IsNotCalledAnyMore()
        {
            int calls = 0;
            RCDownloadCallback callback = delegate { calls++; };
            Countly cly = InitSDK(consentRequired: true, change: config => config.RemoteConfigRegisterGlobalCallback(callback));
            cly.RemoteConfigs.DownloadAllKeys(Note);
            cly.RemoteConfigs.RemoveDownloadCallback(callback);
            yield return UntilDownloads(1);
            Assert.AreEqual(0, calls);
        }

        /// <summary>
        /// Every way a download can fail reaches the callback with its reason, and leaves the values as they are.
        /// </summary>
        [UnityTest]
        public IEnumerator FailedDownload_TellsTheReason()
        {
            Countly.Instance.RemoteConfigs.DownloadAllKeys(Note);
            yield return UntilDownloads(1);
            StringAssert.Contains("Init()", _downloads[0].Error);

            _server.RemoteConfig = "{\"a\":1}";
            Countly cly = InitSDK(consentRequired: true, change: config => config.GiveConsent(new[] { Consents.RemoteConfig }));
            cly.RemoteConfigs.DownloadAllKeys(Note);
            yield return UntilDownloads(2);
            Assert.AreEqual(RequestResult.Success, _downloads[1].Result);

            _server.RemoteConfig = null;
            cly.RemoteConfigs.DownloadAllKeys(Note);
            yield return UntilDownloads(3);
            StringAssert.Contains("(400)", _downloads[2].Error);

            _server.RemoteConfig = "[1]";
            cly.RemoteConfigs.DownloadAllKeys(Note);
            yield return UntilDownloads(4);
            StringAssert.Contains("not the expected one", _downloads[3].Error);

            cly.Configuration.BehaviorSettings = new BehaviorSettingsModel(JObject.Parse("{\"networking\":false}"), null);
            cly.RemoteConfigs.DownloadAllKeys(Note);
            yield return UntilDownloads(5);
            StringAssert.Contains("networking", _downloads[4].Error);
            cly.Configuration.BehaviorSettings = BehaviorSettingsModel.Empty;

            cly.Consents.RemoveConsent(new[] { Consents.RemoteConfig });
            cly.RemoteConfigs.DownloadSpecificKeys(new[] { "a" }, Note);
            yield return UntilDownloads(6);
            StringAssert.Contains("consent", _downloads[5].Error);
            Assert.IsFalse(_downloads[5].IsFull);

            foreach (Download failed in _downloads.Where(download => download != _downloads[1])) {
                Assert.AreEqual(RequestResult.Error, failed.Result, failed.Error);
                Assert.IsEmpty(failed.Values);
            }
            Assert.AreEqual(3, ConfigRequests().Length);
            AssertValues("a=1");
        }

        /// <summary>
        /// A server that cannot be reached is a network issue, and not an error.
        /// </summary>
        [UnityTest]
        public IEnumerator FailedDownload_ServerCannotBeReached()
        {
            InitSDK().ChangeServerUrl("http://127.0.0.1:1");
            Countly.Instance.RemoteConfigs.DownloadAllKeys(Note);
            yield return UntilDownloads(1);
            Assert.AreEqual(RequestResult.NetworkIssue, _downloads[0].Result);
            Assert.IsNotEmpty(_downloads[0].Error);
        }

        /// <summary>
        /// A callback can repeat its failed download. That happens once per frame, so the app goes on.
        /// </summary>
        [UnityTest]
        public IEnumerator FailedDownload_CanBeRepeatedInItsCallback()
        {
            Countly cly = InitSDK(consentRequired: true);
            int calls = 0;
            RCDownloadCallback repeat = null;
            repeat = delegate {
                calls++;
                if (calls < 1000) {
                    cly.RemoteConfigs.DownloadAllKeys(repeat);
                }
            };

            cly.RemoteConfigs.DownloadAllKeys(repeat);
            for (int frame = 0; frame < 5; frame++) {
                yield return null;
            }
            Assert.Greater(calls, 1);
            Assert.Less(calls, 10);
        }

        /// <summary>
        /// The SDK holds no lock while a callback runs, whether the download came from the app or from the SDK: another thread can
        /// use the SDK then. A download can also start on another thread.
        /// </summary>
        [UnityTest]
        public IEnumerator Callback_RunsOutsideTheLockOfTheSDK()
        {
            _server.RemoteConfig = "{\"a\":1}";
            List<bool> free = new List<bool>();
            RCDownloadCallback callback = delegate {
                free.Add(Task.Factory.StartNew(() => Countly.Instance.Consents.CheckConsent(Consents.Events), TaskCreationOptions.LongRunning).Wait(5000));
            };
            Countly cly = InitSDK(consentRequired: true, change: config => config.EnableRemoteConfigAutomaticTriggers().RemoteConfigRegisterGlobalCallback(callback).RemoteConfigRegisterGlobalCallback(Note));
            cly.Configuration.BehaviorSettings = new BehaviorSettingsModel(JObject.Parse("{\"networking\":false}"), null);
            cly.Consents.GiveConsent(new[] { Consents.RemoteConfig });
            yield return UntilDownloads(1);
            cly.Configuration.BehaviorSettings = BehaviorSettingsModel.Empty;

            yield return Task.Factory.StartNew(() => cly.RemoteConfigs.DownloadAllKeys(null), TaskCreationOptions.LongRunning).AsCoroutine();
            yield return UntilDownloads(2);
            Assert.AreEqual(RequestResult.Error, _downloads[0].Result);
            Assert.AreEqual(RequestResult.Success, _downloads[1].Result);
            CollectionAssert.AreEqual(new[] { true, true }, free);
        }

        /// <summary>
        /// By default the SDK downloads nothing by itself, and neither in the test mode.
        /// </summary>
        [TestCase(false, ExpectedResult = null)]
        [TestCase(true, ExpectedResult = null)]
        [UnityTest]
        public IEnumerator AutomaticDownload_IsOffByDefault(bool isTestMode)
        {
            _server.RemoteConfig = "{\"a\":1}";
            Countly cly = InitSDK(change: config => {
                if (isTestMode) {
                    config.EnableRemoteConfigAutomaticTriggers().EnableTestMode = true;
                }
            });
            yield return cly.Device.ChangeDeviceIdWithoutMerge("another").AsCoroutine();
            cly.ChangeAppKey("another_app");
            cly.ChangeServerUrl(_server.Url + "/");
            yield return new WaitForSecondsRealtime(0.3f);
            Assert.IsEmpty(ConfigRequests());
        }

        /// <summary>
        /// The automatic downloads: at the end of init, and after a change of the device ID without merge, of the app key and of the
        /// server URL. The values of an earlier user or app are gone at once.
        /// </summary>
        [UnityTest]
        public IEnumerator AutomaticDownload_AfterInitAndEveryChange()
        {
            _server.RemoteConfig = "{\"device\":\"{device_id}\"}";
            Countly cly = InitSDK(change: config => config.EnableRemoteConfigAutomaticTriggers().RemoteConfigRegisterGlobalCallback(Note));
            yield return UntilDownloads(1);
            AssertValues("device=" + DeviceId);

            _ = cly.Device.ChangeDeviceIdWithoutMerge("another");
            AssertValues("");
            yield return UntilDownloads(2);
            AssertValues("device=another");

            cly.ChangeAppKey("another_app");
            AssertValues("");
            yield return UntilDownloads(3);
            Assert.AreEqual("another_app", ConfigRequests().Last()["app_key"]);

            using (MockServer another = new MockServer { RemoteConfig = "{\"a\":2}" }) {
                cly.ChangeServerUrl(another.Url);
                AssertValues("device=another");
                yield return UntilDownloads(4);
                AssertValues("a=2");
            }
            Assert.IsTrue(_downloads.All(download => download.IsFull && download.Result == RequestResult.Success));
        }

        /// <summary>
        /// The download for a new device ID waits until the server knows from the merge request that it is the same user, also in
        /// the next run of the app.
        /// </summary>
        [UnityTest]
        public IEnumerator AutomaticDownload_WaitsForTheMerge()
        {
            _server.RemoteConfig = "{\"device\":\"{device_id}\"}";
            Countly cly = InitSDK(change: config => config.EnableRemoteConfigAutomaticTriggers().RemoteConfigRegisterGlobalCallback(Note));
            yield return UntilDownloads(1);

            _server.Down = true;
            _ = cly.Device.ChangeDeviceIdWithMerge("merged");
            AssertValues("");
            yield return TestUtility.Until(() => _server.Requests().Any(request => request["old_device_id"] != null), "the merge request");
            yield return new WaitForSecondsRealtime(0.3f);
            Assert.AreEqual(1, ConfigRequests().Length);

            CloseApp();
            InitSDK(change: config => config.EnableRemoteConfigAutomaticTriggers().RemoteConfigRegisterGlobalCallback(Note));
            yield return new WaitForSecondsRealtime(0.3f);
            Assert.AreEqual(1, ConfigRequests().Length);

            _server.Down = false;
            Countly.Instance.AttemptToSendStoredRequests();
            yield return UntilDownloads(2);
            Assert.AreEqual("merged", ConfigRequests().Last()["device_id"]);
            AssertValues("device=merged");
        }

        /// <summary>
        /// The merge request can also leave the queue without being sent. The download comes with the next tick of the timer then.
        /// </summary>
        [TestCase(false, ExpectedResult = null)]
        [TestCase(true, ExpectedResult = null)]
        [UnityTest]
        public IEnumerator AutomaticDownload_ComesWhenTheMergeRequestIsDeleted(bool isAnotherApp)
        {
            _server.RemoteConfig = "{\"a\":1}";
            _server.Down = true;
            Countly cly = InitSDK(change: config => config.EnableRemoteConfigAutomaticTriggers().RemoteConfigRegisterGlobalCallback(Note).SetUpdateSessionTimerDelay(1));
            yield return UntilDownloads(1);
            _ = cly.Device.ChangeDeviceIdWithMerge("merged");
            if (isAnotherApp) {
                cly.ChangeAppKey("another_app");
                cly.RemoveDifferentAppKeysFromQueue();
            } else {
                cly.FlushQueues();
            }

            _server.Down = false;
            yield return UntilDownloads(2);
            AssertValues("a=1");
            yield return new WaitForSecondsRealtime(1.5f);
            Assert.AreEqual(2, _downloads.Count);
        }

        /// <summary>
        /// While the server's settings turn networking off, a download fails. The automatic one is made up for once networking is
        /// on again.
        /// </summary>
        [TestCase(1, ExpectedResult = null)]
        [TestCase(60, ExpectedResult = null)]
        [UnityTest]
        public IEnumerator AutomaticDownload_ComesWhenNetworkingIsOnAgain(int timerSeconds)
        {
            _server.RemoteConfig = "{\"a\":1}";
            PlayerPrefs.SetString(BehaviorSettingsCountlyService.StorageKey, "{\"v\":2,\"t\":1,\"c\":{\"networking\":false}}");
            Countly.Instance.Init(new CountlyConfiguration(AppKey, _server.Url).SetDeviceId(DeviceId).DisableHealthCheck().SetUpdateSessionTimerDelay(timerSeconds)
                .EnableRemoteConfigAutomaticTriggers().RemoteConfigRegisterGlobalCallback(Note));
            yield return new WaitForSecondsRealtime(1.5f);
            Assert.AreEqual(1, _downloads.Count);
            Assert.AreEqual(RequestResult.Error, _downloads[0].Result);
            Assert.IsEmpty(ConfigRequests());

            _server.BehaviorSettings = "{\"v\":2,\"t\":1,\"c\":{}}";
            Countly.Instance.BehaviorSettings.Fetch();
            yield return UntilDownloads(2);
            AssertValues("a=1");
        }

        /// <summary>
        /// With consent required, the values come once the remote config consent is given. Without it, the stored values stay and
        /// nothing new is downloaded.
        /// </summary>
        [UnityTest]
        public IEnumerator AutomaticDownload_FollowsTheConsent()
        {
            _server.RemoteConfig = "{\"a\":1}";
            Countly cly = InitSDK(consentRequired: true, change: config => config.EnableRemoteConfigAutomaticTriggers().RemoteConfigRegisterGlobalCallback(Note));
            cly.Consents.GiveConsent(new[] { Consents.Events });
            yield return new WaitForSecondsRealtime(0.3f);
            Assert.IsEmpty(ConfigRequests());

            cly.Consents.GiveConsent(new[] { Consents.RemoteConfig });
            yield return UntilDownloads(1);

            cly.Consents.GiveConsent(new[] { Consents.Views });
            cly.Consents.RemoveConsent(new[] { Consents.RemoteConfig });
            AssertValues("a=1");
            CloseApp();
            InitSDK(consentRequired: true, change: config => config.EnableRemoteConfigAutomaticTriggers());
            AssertValues("a=1");
            yield return new WaitForSecondsRealtime(0.3f);
            Assert.AreEqual(1, ConfigRequests().Length);
        }

        /// <summary>
        /// With value caching the values stay after a change of the user or the app, marked as values of an earlier user, also after
        /// the next start. A download of some keys makes only these values current, and one of all values replaces them all.
        /// </summary>
        [UnityTest]
        public IEnumerator ValueCaching_MarksTheValuesOfAnEarlierUser()
        {
            _server.RemoteConfig = "{\"a\":1,\"b\":2,\"c\":3}";
            Countly cly = InitSDK(change: config => config.EnableRemoteConfigValueCaching());
            yield return cly.RemoteConfigs.Update().AsCoroutine();
            AssertValues("a=1 b=2 c=3");

            _ = cly.Device.ChangeDeviceIdWithoutMerge("another");
            AssertValues("a=1? b=2? c=3?");
            Assert.IsFalse(cly.RemoteConfigs.GetValue("a").IsCurrentUsersData);

            cly.RemoteConfigs.DownloadSpecificKeys(new[] { "b" }, Note);
            yield return UntilDownloads(1);
            AssertValues("a=1? b=2 c=3?");

            CloseApp();
            cly = InitSDK(change: config => config.EnableRemoteConfigValueCaching());
            AssertValues("a=1? b=2 c=3?");

            cly.ChangeAppKey("another_app");
            AssertValues("a=1? b=2? c=3?");
            _server.RemoteConfig = "{\"a\":10}";
            yield return cly.RemoteConfigs.Update().AsCoroutine();
            AssertValues("a=10");
        }

        /// <summary>
        /// The next start can have another user or app than the stored values: the app key of the configuration after
        /// "ChangeAppKey", or a new device ID after the app deleted its "PlayerPrefs". The values do not become this user's then.
        /// </summary>
        [TestCase(true, false, "", ExpectedResult = null)]
        [TestCase(true, true, "a=1?", ExpectedResult = null)]
        [TestCase(false, false, "", ExpectedResult = null)]
        [TestCase(false, true, "a=1?", ExpectedResult = null)]
        [UnityTest]
        public IEnumerator StoredValues_OfAnotherUserOrApp(bool isAnotherApp, bool areCached, string expected)
        {
            Action<CountlyConfiguration> change = config => { if (areCached) { config.EnableRemoteConfigValueCaching(); } };
            _server.RemoteConfig = "{\"a\":1}";
            Countly cly = InitSDK(change: change);
            if (isAnotherApp) {
                cly.ChangeAppKey("another_app");
            } else {
                _ = cly.Device.ChangeDeviceIdWithoutMerge("another");
            }
            yield return cly.RemoteConfigs.Update().AsCoroutine();
            AssertValues("a=1");

            CloseApp();
            if (!isAnotherApp) {
                PlayerPrefs.DeleteAll();
            }
            InitSDK(change: change);
            AssertValues(expected);
        }

        /// <summary>
        /// The answer to a download that started before a change of the user, the app or the server is not used.
        /// </summary>
        [TestCase("user", ExpectedResult = null)]
        [TestCase("merged user", ExpectedResult = null)]
        [TestCase("app", ExpectedResult = null)]
        [TestCase("server", ExpectedResult = null)]
        [UnityTest]
        public IEnumerator Download_IsDroppedWhenItIsForAnother(string change)
        {
            Countly cly = InitSDK();
            _server.RemoteConfig = "{\"a\":1}";
            _server.Hold();
            cly.RemoteConfigs.DownloadAllKeys(Note);
            yield return TestUtility.Until(() => ConfigRequests().Length == 1, "the request");

            if (change == "user") {
                _ = cly.Device.ChangeDeviceIdWithoutMerge("another");
            } else if (change == "merged user") {
                _ = cly.Device.ChangeDeviceIdWithMerge("another");
            } else if (change == "app") {
                cly.ChangeAppKey("another_app");
            } else {
                cly.ChangeServerUrl("http://127.0.0.1:1");
            }
            _server.Release();
            yield return UntilDownloads(1);

            Assert.AreEqual(RequestResult.Error, _downloads[0].Result);
            StringAssert.Contains("changed", _downloads[0].Error);
            Assert.IsEmpty(_downloads[0].Values);
            AssertValues("");
        }

        /// <summary>
        /// Enrolling with every download is an option. It stops while the server turns tracking off, as the user's data would be
        /// missing in the A/B test.
        /// </summary>
        [UnityTest]
        public IEnumerator EnrollABOnRCDownload_AddsTheParameter()
        {
            _server.RemoteConfig = "{\"a\":1}";
            Countly cly = InitSDK(change: config => config.EnrollABOnRCDownload());
            yield return cly.RemoteConfigs.Update().AsCoroutine();
            Assert.AreEqual("1", ConfigRequests().Last()["oi"]);

            cly.Configuration.BehaviorSettings = new BehaviorSettingsModel(JObject.Parse("{\"tracking\":false}"), null);
            Task<CountlyResponse> update = cly.RemoteConfigs.Update();
            yield return update.AsCoroutine();
            Assert.IsTrue(update.Result.IsSuccess);
            Assert.IsNull(ConfigRequests().Last()["oi"]);
        }

        /// <summary>
        /// The versions 21.11.0 to 24.8.2 stored the confirmation of the server in place of values. It does not become a value. A
        /// damaged text is deleted.
        /// </summary>
        [TestCase("{\"result\":\"Success\"}", 0)]
        [TestCase("{\"owner\":\"" + AppKey + " " + DeviceId + "\",\"values\":{\"a\":1,\"b\":{}}}", 0)]
        [TestCase("{\"a\":", 1)]
        [TestCase("[]", 1)]
        public void StoredTextWithoutValues_IsIgnored(string stored, int damaged)
        {
            Countly cly = InitSDK();
            cly.StorageHelper.ConfigDao.Save(new ConfigEntity { Id = 1, Json = stored });
            CloseApp();

            cly = InitSDK();
            AssertValues("");
            Assert.AreEqual(damaged, (int?)cly.HealthCheck.Snapshot()["lc"]["e503"] ?? 0);
            Assert.AreEqual(1 - damaged, cly.StorageHelper.ConfigDao.LoadAll().Count);
        }

        /// <summary>
        /// Calls before init return empty values and throw nothing. A callback that is registered then is not kept.
        /// </summary>
        [UnityTest]
        public IEnumerator BeforeInit_CallsAreIgnored()
        {
            Countly.Instance.RemoteConfigs.RegisterDownloadCallback(Note);
            Countly.Instance.RemoteConfigs.RemoveDownloadCallback(Note);
            Countly.Instance.RemoteConfigs.ClearAll();
            Assert.IsEmpty(Countly.Instance.RemoteConfigs.GetValues());
            Assert.IsNull(Countly.Instance.RemoteConfigs.GetValue("a").Value);
            Task<CountlyResponse> update = Countly.Instance.RemoteConfigs.Update();
            yield return update.AsCoroutine();
            Assert.IsFalse(update.Result.IsSuccess);
            Assert.AreEqual(0, _server.Count);
        }

        [SetUp]
        public void Begin()
        {
            TestUtility.TestCleanup();
            _downloads.Clear();
            _server = new MockServer();
        }

        [TearDown]
        public void End()
        {
            TestUtility.TestCleanup();
            _server.Dispose();
        }
    }
}
