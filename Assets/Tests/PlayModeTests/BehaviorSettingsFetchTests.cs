using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using NUnit.Framework;
using Plugins.CountlySDK;
using Plugins.CountlySDK.Enums;
using Plugins.CountlySDK.Helpers;
using Plugins.CountlySDK.Models;
using Plugins.CountlySDK.Services;
using UnityEngine;
using UnityEngine.TestTools;

namespace Assets.Tests.PlayModeTests
{
    /// <summary>
    /// When the SDK asks a local server for the SDK behavior settings, and what it does with the answer.
    /// </summary>
    public class BehaviorSettingsFetchTests
    {
        private const string AppKey = "app_key";
        private const string Salt = "salt";
        private MockServer _server;

        /// <summary>
        /// The end of the init asks "/o/sdk" for the settings, with the base parameters and the checksum. The answer is used at
        /// once, and it is there from the beginning of the next start.
        /// </summary>
        [UnityTest]
        public IEnumerator Init_FetchesAndStoresTheSettings()
        {
            _server.BehaviorSettings = Answer("{\"lkl\":10}");
            CountlyConfiguration config = Config().SetParameterTamperingProtectionSalt(Salt);
            Countly.Instance.Init(config);
            yield return Until(() => config.GetMaxKeyLength() == 10);

            NameValueCollection request = Fetches().Single();
            Assert.AreEqual(new[] { AppKey, "alice", Constants.SdkName, Constants.SdkVersion }, new[] { request["app_key"], request["device_id"], request["sdk_name"], request["sdk_version"] });
            Assert.IsNotNull(request["timestamp"]);
            Assert.AreEqual("sc", request["method"]);
            string query = string.Join("&", request.AllKeys.Where(key => key != "checksum256" && !key.StartsWith("__")).Select(key => key + "=" + Uri.EscapeDataString(request[key])));
            Assert.AreEqual(Sha256Hex(query + Salt), request["checksum256"]);

            Restart();
            config = Config();
            _server.BehaviorSettings = null;
            Countly.Instance.Init(config);
            Assert.AreEqual(10, config.GetMaxKeyLength());
        }

        /// <summary>
        /// Without updates, the SDK does not ask, neither at the start nor later. Stored settings apply.
        /// </summary>
        [UnityTest]
        public IEnumerator DisabledUpdates_FetchNothing()
        {
            Store("{\"lkl\":10}");
            CountlyConfiguration config = Config().DisableSDKBehaviorSettingsUpdates();
            Countly.Instance.Init(config);
            yield return Until(() => Countly.Instance.RequestHelper._requestRepo.Count == 0);

            Countly.Instance.BehaviorSettings.FetchIfDue();
            Countly.Instance.ChangeServerUrl(_server.Url + "/");
            _ = Countly.Instance.Device.ChangeDeviceIdWithoutMerge("bob");
            yield return Until(() => _server.Count > 1);
            yield return new WaitForSecondsRealtime(0.3f);

            Assert.AreEqual(10, config.GetMaxKeyLength());
            Assert.IsEmpty(Fetches());
        }

        /// <summary>
        /// The settings need no consent. They can lift the requirement.
        /// </summary>
        [UnityTest]
        public IEnumerator Fetch_NeedsNoConsent()
        {
            _server.BehaviorSettings = Answer("{\"cr\":false}");
            Countly.Instance.Init(Config().SetRequiresConsent(true));

            yield return Until(() => Countly.Instance.Session.IsSessionInitiated);
        }

        /// <summary>
        /// While networking is off, only the request for the settings leaves the app. Once the server turns networking on, the
        /// recorded data follows.
        /// </summary>
        [UnityTest]
        public IEnumerator NetworkingOff_QueuesOnly()
        {
            Store("{\"networking\":false}");
            _server.BehaviorSettings = Answer("{\"networking\":false,\"sui\":1}");
            _server.RemoteConfig = "{\"key\":1}";
            CountlyConfiguration config = new CountlyConfiguration(AppKey, _server.Url).SetDeviceId("alice");
            Countly.Instance.Init(config);
            Countly cly = Countly.Instance;
            yield return Until(() => config.GetUpdateSessionTimerDelay() == 1);

            _ = cly.Events.RecordEventAsync("event");
            Task<CountlyResponse> remoteConfig = cly.RemoteConfigs.Update();
            yield return Until(() => cly.RequestHelper._requestRepo.Count >= 3);
            Assert.IsFalse(remoteConfig.Result.IsSuccess);
            Assert.IsTrue(_server.Requests().All(request => request["method"] == "sc"));

            _server.BehaviorSettings = Answer("{}");
            cly.BehaviorSettings.Fetch();
            yield return Until(() => cly.RequestHelper._requestRepo.Count == 0);
            Assert.AreEqual("1", Received()[0]["begin_session"]);
            Assert.IsTrue(Received().Any(request => request["events"] != null));
            Assert.IsTrue(Received().Any(request => request["session_duration"] != null));
            Assert.IsTrue(Received().All(request => request["hc"] == null));
        }

        /// <summary>
        /// The answer turns networking off, and other features too. Their end is recorded, but it does not leave the app.
        /// </summary>
        [TestCase("{\"networking\":false,\"st\":false}", ExpectedResult = null)]
        [TestCase("{\"networking\":false,\"tracking\":false}", ExpectedResult = null)]
        [UnityTest]
        public IEnumerator NetworkingTurnedOff_KeepsTheEndOfTheSession(string settings)
        {
            _server.BehaviorSettings = Answer("{}");
            Countly.Instance.Init(Config());
            Countly cly = Countly.Instance;
            yield return Until(() => Stored() != "" && cly.RequestHelper._requestRepo.Count == 0);
            _ = cly.Events.RecordEventAsync("event");
            int before = Received().Length;

            _server.BehaviorSettings = Answer(settings);
            cly.BehaviorSettings.Fetch();
            yield return Until(() => cly.RequestHelper.IsNetworkingOff);
            yield return new WaitForSecondsRealtime(0.5f);

            Assert.AreEqual(before, Received().Length);
            Assert.AreEqual(2, cly.RequestHelper._requestRepo.Count);
        }

        /// <summary>
        /// The answer turns networking off while the queue is sent. The requests behind the one on its way stay in the queue.
        /// </summary>
        [UnityTest]
        public IEnumerator NetworkingTurnedOff_StopsTheQueue()
        {
            Countly.Instance.Init(Config().DisableSDKBehaviorSettingsUpdates());
            Countly cly = Countly.Instance;
            yield return Until(() => cly.RequestHelper._requestRepo.Count == 0);
            int before = Received().Length;
            for (int i = 0; i < 3; i++) {
                cly.RequestHelper.AddRequestToQueue(new CountlyRequestModel(null, "app_key=a&n=" + i));
            }

            _server.Hold();
            _ = cly.RequestHelper.ProcessQueue();
            yield return Until(() => Received().Length == before + 1);
            Assert.IsTrue(cly.BehaviorSettings.UseAnswer(Answer("{\"networking\":false}")));
            _server.Release();
            yield return Until(() => cly.RequestHelper._requestRepo.Count == 2);
            yield return new WaitForSecondsRealtime(0.5f);

            Assert.AreEqual(before + 1, Received().Length);
            Assert.AreEqual(2, cly.RequestHelper._requestRepo.Count);
        }

        /// <summary>
        /// The health check is no tracking. It goes out while tracking is off, with the version of the app.
        /// </summary>
        [UnityTest]
        public IEnumerator TrackingOff_StillSendsTheHealthCheck()
        {
            Store("{\"tracking\":false}");
            _server.BehaviorSettings = Answer("{\"tracking\":false}");
            Countly.Instance.Init(new CountlyConfiguration(AppKey, _server.Url).SetDeviceId("alice"));

            yield return Until(() => Received().Any(request => request["hc"] != null) && Fetches().Length > 0);

            StringAssert.Contains("_app_version", Received().Single()["metrics"]);
        }

        /// <summary>
        /// Without a valid answer, the settings in use stay.
        /// </summary>
        [UnityTest]
        public IEnumerator FailedFetch_KeepsTheSettings()
        {
            Store("{\"lkl\":10}");
            CountlyConfiguration config = Config();
            Countly.Instance.Init(config);

            string[] answers = { null, "", "<html></html>", "{\"result\":\"Success\"}", "{\"v\":2,\"t\":1,\"c\":[]}" };
            foreach (string answer in answers) {
                _server.BehaviorSettings = answer;
                yield return FetchAndWait();
            }
            _server.BehaviorSettings = Answer("{\"lkl\":20}");
            _server.Down = true;
            yield return FetchAndWait();
            Assert.AreEqual(10, config.GetMaxKeyLength());

            _server.Down = false;
            Countly.Instance.BehaviorSettings.Fetch();
            yield return Until(() => config.GetMaxKeyLength() == 20);
        }

        /// <summary>
        /// The timer of the session asks again when the interval of the settings has passed, or when the clock was set back. The
        /// answer is used on the main thread, as the end of a session and the storage need it.
        /// </summary>
        [UnityTest]
        public IEnumerator Fetch_IsRepeated()
        {
            _server.BehaviorSettings = Answer("{\"scui\":3}");
            Countly.Instance.Init(Config().SetUpdateSessionTimerDelay(1));
            Countly cly = Countly.Instance;
            yield return Until(() => cly.Configuration.BehaviorSettings.FetchInterval == 3);

            cly.BehaviorSettings.LastFetchTime = DateTime.UtcNow.AddHours(-2.9);
            yield return new WaitForSecondsRealtime(2.5f);
            Assert.AreEqual(1, Fetches().Length);

            _server.BehaviorSettings = Answer("{\"st\":false}");
            cly.BehaviorSettings.LastFetchTime = DateTime.UtcNow.AddHours(-3.1);
            yield return Until(() => Stored() == Answer("{\"st\":false}"));
            Assert.IsFalse(cly.Session.IsSessionInitiated);
            Assert.AreEqual(2, Fetches().Length);

            cly.BehaviorSettings.LastFetchTime = DateTime.UtcNow.AddHours(1);
            yield return Until(() => Fetches().Length == 3);
        }

        /// <summary>
        /// An app that comes back to the foreground asks again only when the interval has passed.
        /// </summary>
        [UnityTest]
        public IEnumerator Fetch_WhenTheAppComesBack()
        {
            _server.BehaviorSettings = Answer("{}");
            Countly.Instance.Init(Config());
            Countly cly = Countly.Instance;
            yield return Until(() => Stored() != "");

            Resume(cly);
            yield return Until(() => Received().Any(request => request["end_session"] != null));
            yield return new WaitForSecondsRealtime(0.3f);
            Assert.AreEqual(1, Fetches().Length);

            cly.BehaviorSettings.LastFetchTime = DateTime.UtcNow.AddHours(-4.1);
            Resume(cly);
            yield return Until(() => Fetches().Length == 2);
        }

        /// <summary>
        /// A new user can have other settings, so a change without merge asks at once.
        /// </summary>
        [UnityTest]
        public IEnumerator Fetch_AfterAChangeWithoutMerge()
        {
            _server.BehaviorSettings = Answer("{}");
            Countly.Instance.Init(Config());
            yield return Until(() => Fetches().Length == 1);

            _ = Countly.Instance.Device.ChangeDeviceIdWithoutMerge("bob");
            yield return Until(() => Fetches().Length == 2);

            Assert.AreEqual(new[] { "alice", "bob" }, Fetches().Select(request => request["device_id"]).ToArray());
        }

        /// <summary>
        /// After a change with merge, the server must hear of the merge first. Until then, no other reason starts a fetch.
        /// </summary>
        [UnityTest]
        public IEnumerator Fetch_WaitsForTheMerge()
        {
            _server.BehaviorSettings = Answer("{}");
            Countly.Instance.Init(Config());
            Countly cly = Countly.Instance;
            yield return Until(() => Stored() != "" && cly.RequestHelper._requestRepo.Count == 0);

            _server.Down = true;
            _ = cly.Device.ChangeDeviceIdWithMerge("bob");
            cly.BehaviorSettings.LastFetchTime = DateTime.MinValue;
            cly.BehaviorSettings.FetchIfDue();
            yield return Until(() => Received().Any(request => request["old_device_id"] != null));
            yield return new WaitForSecondsRealtime(0.5f);
            Assert.AreEqual(1, Fetches().Length);

            _server.Down = false;
            cly.AttemptToSendStoredRequests();
            yield return Until(() => Fetches().Length == 2);
            Assert.AreEqual("bob", Fetches()[1]["device_id"]);
            Assert.AreEqual(0, cly.RequestHelper._requestRepo.Count);
        }

        /// <summary>
        /// A merge that the last run could not send has to go first too, before the settings and the health check.
        /// </summary>
        [UnityTest]
        public IEnumerator Fetch_WaitsForAMergeOfTheLastStart()
        {
            _server.Down = true;
            CountlyConfiguration config = new CountlyConfiguration(AppKey, _server.Url).SetDeviceId("alice");
            Countly.Instance.Init(config);
            yield return Until(() => Fetches().Length == 1);
            _ = Countly.Instance.Device.ChangeDeviceIdWithMerge("bob");
            Restart();

            _server.Down = false;
            _server.BehaviorSettings = Answer("{}");
            Countly.Instance.Init(config);
            // The health check of the first start, for "alice", can still be on its way.
            Func<NameValueCollection[]> requests = () => _server.Requests().Where(request => request["device_id"] == "bob").ToArray();
            yield return Until(() => Stored() != "" && requests().Any(request => request["hc"] != null));

            string[] order = requests().Select(request => request["method"] ?? (request["old_device_id"] != null ? "merge" : request["hc"] != null ? "hc" : "other")).ToArray();
            Assert.Less(Array.IndexOf(order, "merge"), Array.IndexOf(order, "sc"));
            Assert.Less(Array.IndexOf(order, "merge"), Array.IndexOf(order, "hc"));
            Assert.AreEqual(1, order.Count(kind => kind == "hc"));
        }

        /// <summary>
        /// A merge that cannot be sent as networking is off does not keep the server from turning it on.
        /// </summary>
        [UnityTest]
        public IEnumerator Fetch_DoesNotWaitWhileNetworkingIsOff()
        {
            Store("{\"networking\":false}");
            _server.BehaviorSettings = Answer("{\"networking\":false}");
            Countly.Instance.Init(Config());
            yield return Until(() => Fetches().Length == 1);

            _ = Countly.Instance.Device.ChangeDeviceIdWithMerge("bob");
            yield return Until(() => Fetches().Length == 2);
        }

        /// <summary>
        /// A dropped merge request does not hold the fetch back for ever.
        /// </summary>
        [UnityTest]
        public IEnumerator Fetch_GoesOnWithoutTheMerge()
        {
            _server.BehaviorSettings = Answer("{}");
            Countly.Instance.Init(Config());
            Countly cly = Countly.Instance;
            yield return Until(() => Stored() != "" && cly.RequestHelper._requestRepo.Count == 0);
            _server.Down = true;
            _ = cly.Device.ChangeDeviceIdWithMerge("bob");

            cly.FlushQueues();
            cly.BehaviorSettings.FetchIfDue();

            yield return Until(() => Fetches().Length == 2);
        }

        /// <summary>
        /// A new server is asked at once. A late answer of the old one does not count.
        /// </summary>
        [UnityTest]
        public IEnumerator Fetch_AfterAServerChange()
        {
            using (MockServer newServer = new MockServer()) {
                _server.BehaviorSettings = Answer("{\"lkl\":10}");
                newServer.BehaviorSettings = Answer("{\"lkl\":20}");
                _server.Hold();
                CountlyConfiguration config = Config();
                Countly.Instance.Init(config);
                yield return Until(() => _server.Count > 0);

                Countly.Instance.ChangeServerUrl(newServer.Url);
                yield return Until(() => config.GetMaxKeyLength() == 20);
                _server.Release();
                yield return Until(() => Fetches().Length == 1);
                yield return new WaitForSecondsRealtime(0.5f);

                Assert.AreEqual(20, config.GetMaxKeyLength());
            }
        }

        /// <summary>
        /// Another app has its own settings, so a late answer for the old one does not count.
        /// </summary>
        [UnityTest]
        public IEnumerator Fetch_AfterAnAppKeyChange()
        {
            int used = 0;
            CountlyConfiguration config = Config().SetLogListener((message, _) => used += message.Contains("UseAnswer, the settings of the server") ? 1 : 0);
            config.DisableAutomaticSessionTracking();
            _server.BehaviorSettings = Answer("{}");
            _server.Hold();
            Countly.Instance.Init(config);
            yield return Until(() => Fetches().Length == 1);

            Countly.Instance.ChangeAppKey("another_app");
            _server.Release();
            yield return Until(() => Fetches().Length == 2 && Stored() != "");
            yield return new WaitForSecondsRealtime(0.3f);

            Assert.AreEqual(new[] { AppKey, "another_app" }, Fetches().Select(request => request["app_key"]).ToArray());
            Assert.AreEqual(1, used);
        }

        /// <summary>
        /// The app closes, or its SDK object is destroyed, while the answer is on its way. It does not reach the storage any more.
        /// </summary>
        [TestCase(true, ExpectedResult = null)]
        [TestCase(false, ExpectedResult = null)]
        [UnityTest]
        public IEnumerator Quit_IgnoresTheAnswer(bool appCloses)
        {
            _server.BehaviorSettings = Answer("{\"st\":false}");
            _server.Hold();
            Countly.Instance.Init(Config());
            Countly cly = Countly.Instance;
            yield return Until(() => _server.Count > 0);

            // The next test uses the same database
            cly.RequestHelper._requestRepo.Clear();
            if (appCloses) {
                cly.SendMessage("OnApplicationQuit");
            } else {
                cly.CloseDBConnection();
                UnityEngine.Object.DestroyImmediate(cly);
            }
            _server.Release();
            yield return Until(() => Fetches().Length == 1);
            yield return new WaitForSecondsRealtime(0.5f);

            Assert.AreEqual("", Stored());
        }

        /// <summary>
        /// A request that is older than the server wants is dropped instead of sent. One without a time is sent.
        /// </summary>
        [UnityTest]
        public IEnumerator OldRequests_AreDroppedInsteadOfSent()
        {
            Store("{\"dort\":2,\"ast\":false}");
            _server.BehaviorSettings = Answer("{\"dort\":2,\"ast\":false}");
            Countly.Instance.Init(Config());
            Countly cly = Countly.Instance;
            DateTimeOffset now = DateTimeOffset.UtcNow;
            cly.RequestHelper.AddRequestToQueue(new CountlyRequestModel(null, "app_key=a&n=1&timestamp=" + now.AddHours(-3).ToUnixTimeMilliseconds()));
            cly.RequestHelper.AddRequestToQueue(new CountlyRequestModel(null, "app_key=a&n=2&timestamp=" + now.AddHours(-1).ToUnixTimeMilliseconds()));
            cly.RequestHelper.AddRequestToQueue(new CountlyRequestModel(null, "app_key=a&n=3&timestamp=" + now.AddHours(-300).ToUnixTimeMilliseconds()));
            cly.RequestHelper.AddRequestToQueue(new CountlyRequestModel(null, "app_key=a&n=4"));

            _ = cly.RequestHelper.ProcessQueue();
            yield return Until(() => cly.RequestHelper._requestRepo.Count == 0);

            Assert.AreEqual(new[] { "2", "4" }, Received().Select(request => request["n"]).ToArray());
            Assert.AreEqual(2, (int)cly.HealthCheck.Snapshot()["lc"]["w330"]);
        }

        private CountlyConfiguration Config()
        {
            return new CountlyConfiguration(AppKey, _server.Url).SetDeviceId("alice").DisableHealthCheck();
        }

        /// <summary>
        /// Asks for the settings and waits until the SDK has the answer.
        /// </summary>
        private IEnumerator FetchAndWait()
        {
            int before = Fetches().Length;
            Countly.Instance.BehaviorSettings.Fetch();
            yield return Until(() => Fetches().Length > before);
            yield return new WaitForSecondsRealtime(0.3f);
        }

        private static void Restart()
        {
            Countly.Instance.SendMessage("OnApplicationQuit");
            UnityEngine.Object.DestroyImmediate(Countly.Instance);
        }

        private static void Resume(Countly cly)
        {
            cly.SendMessage("OnApplicationPause", true);
            cly.SendMessage("OnApplicationPause", false);
        }

        private static IEnumerator Until(Func<bool> condition)
        {
            DateTime timeout = DateTime.UtcNow.AddSeconds(20);
            while (!condition() && DateTime.UtcNow < timeout) {
                yield return null;
            }
            Assert.IsTrue(condition(), "timed out");
        }

        private NameValueCollection[] Fetches()
        {
            return _server.Requests().Where(request => request[MockServer.PathKey] == "/o/sdk" && request["method"] == "sc").ToArray();
        }

        /// <summary>
        /// The requests that came from the queue.
        /// </summary>
        private NameValueCollection[] Received()
        {
            return _server.Requests().Where(request => request[MockServer.PathKey] == "/i").ToArray();
        }

        private static string Answer(string settings)
        {
            return "{\"v\":2,\"t\":1742459739383,\"c\":" + settings + "}";
        }

        private static void Store(string settings)
        {
            PlayerPrefs.SetString(BehaviorSettingsCountlyService.StorageKey, Answer(settings));
        }

        private static string Stored()
        {
            return PlayerPrefs.GetString(BehaviorSettingsCountlyService.StorageKey, "");
        }

        private static string Sha256Hex(string text)
        {
            using (SHA256 sha256 = SHA256.Create()) {
                return string.Concat(sha256.ComputeHash(Encoding.UTF8.GetBytes(text)).Select(b => b.ToString("x2")));
            }
        }

        [SetUp]
        public void Begin()
        {
            TestUtility.TestCleanup();
            PlayerPrefs.DeleteAll();
            _server = new MockServer();
        }

        [TearDown]
        public void End()
        {
            TestUtility.TestCleanup();
            PlayerPrefs.DeleteAll();
            _server.Dispose();
        }
    }
}
