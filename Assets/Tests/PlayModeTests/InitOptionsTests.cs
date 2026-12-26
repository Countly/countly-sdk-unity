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
using Plugins.CountlySDK.Models;
using UnityEngine.TestTools;

namespace Assets.Tests.PlayModeTests
{
    /// <summary>
    /// The age limit of the stored requests, the length limit of the picture URL and the metrics that are sent without a session.
    /// </summary>
    public class InitOptionsTests
    {
        /// <summary>
        /// A stored request that is older than the limit is dropped in place of sent. A request without a time is kept.
        /// </summary>
        [UnityTest]
        public IEnumerator RequestDropAge_DropsTheOldRequests()
        {
            using (MockServer server = new MockServer()) {
                CountlyConfiguration config = new CountlyConfiguration("options_app", server.Url).SetDeviceId("options_device")
                    .DisableHealthCheck().DisableSDKBehaviorSettingsUpdates().SetRequestDropAgeHours(2);
                config.DisableAutomaticSessionTracking();
                Countly cly = InitSDK(config);
                foreach (CountlyRequestModel request in new[] { new CountlyRequestModel(null, "app_key=a&n=0"), Request(1, 1.9), Request(2, 2.1), Request(3, 50), Request(4, -1) }) {
                    cly.RequestHelper.AddRequestToQueue(request);
                }

                _ = cly.RequestHelper.ProcessQueue();
                yield return TestUtility.Until(() => cly.RequestHelper._requestRepo.Count == 0, "an empty queue");

                Assert.AreEqual(new[] { "0", "1", "4" }, server.Requests().Select(request => request["n"]).ToArray());
                Assert.AreEqual(2, LogCode(cly, "w330"));
            }
        }

        /// <summary>
        /// A full queue drops the requests that are older than the limit first.
        /// </summary>
        [Test]
        public void RequestDropAge_MakesRoomInAFullQueue()
        {
            Countly cly = InitSDK(Config().SetRequestDropAgeHours(2).SetMaxRequestQueueSize(3));

            for (int n = 0; n < 3; n++) {
                cly.RequestHelper.AddRequestToQueue(Request(n, n == 1 ? 3 : 1));
            }
            cly.RequestHelper.AddRequestToQueue(Request(3, 0));

            Assert.AreEqual(new[] { "0", "2", "3" }, Queries(cly).Select(query => query["n"]).ToArray());
            Assert.AreEqual(1, LogCode(cly, "w330"));
        }

        /// <summary>
        /// Without the option every request is kept. The limit of the server's settings wins over the one of the app, also a 0,
        /// which keeps every request. An invalid one does not.
        /// </summary>
        [TestCase(null, null, 0)]
        [TestCase(5, null, 5)]
        [TestCase(5, "{\"dort\":7}", 7)]
        [TestCase(5, "{\"dort\":0}", 0)]
        [TestCase(5, "{\"dort\":-1}", 5)]
        [TestCase(null, "{\"dort\":7}", 7)]
        public void RequestDropAge_OfTheServerWins(int? hours, string settings, int expected)
        {
            CountlyConfiguration config = Config();
            if (hours != null) {
                config.SetRequestDropAgeHours(hours.Value);
            }
            if (settings != null) {
                config.SetSDKBehaviorSettings("{\"v\":2,\"t\":1,\"c\":" + settings + "}");
            }

            InitSDK(config);

            Assert.AreEqual(expected, config.GetRequestDropAgeHours());
        }

        /// <summary>
        /// The picture URL has its own length limit, 4096 by default. The limit of the other values does not change it.
        /// </summary>
        [TestCase(null, 4096)]
        [TestCase(20, 20)]
        [TestCase(5000, 5000)]
        public void MaxValueSizePicture_CutsThePictureOnly(int? size, int expected)
        {
            CountlyConfiguration config = Config().SetMaxValueSize(6);
            if (size != null) {
                config.SetMaxValueSizePicture(size.Value);
            }
            Countly cly = InitSDK(config);
            string picture = "https://count.ly/" + new string('p', 6000) + ".png";

            cly.UserProfile.SetProperties(new Dictionary<string, object> { { "picture", picture }, { "name", "A long name" } });
            cly.UserProfile.Save();
            _ = cly.UserDetails.SetUserDetailsAsync(new CountlyUserDetailsModel("A long name", null, null, null, null, picture, null, null, null));

            JObject[] sent = Queries(cly).Select(query => JObject.Parse(query["user_details"])).ToArray();
            Assert.AreEqual(2, sent.Length);
            foreach (JObject details in sent) {
                Assert.AreEqual(picture.Substring(0, expected), (string)details["picture"]);
                Assert.AreEqual("A long", (string)details["name"]);
            }
        }

        /// <summary>
        /// A value outside its range is ignored with a warning.
        /// </summary>
        [Test]
        public void InvalidValues_AreIgnoredWithAWarning()
        {
            CountlyConfiguration config = Config().SetRequestDropAgeHours(-1).SetMaxValueSizePicture(0);

            Countly cly = InitSDK(config);

            Assert.AreEqual(0, config.GetRequestDropAgeHours());
            Assert.AreEqual(4096, config.MaxValueSizePicture);
            Assert.AreEqual(2, LogCode(cly, "w121"));
        }

        /// <summary>
        /// The metrics are sent without a session. A value of the call wins over the one of the configuration, only for this call.
        /// An entry without a name or a value is ignored with a warning.
        /// </summary>
        [Test]
        public void RecordMetrics_SendsTheMetricsWithoutASession()
        {
            CountlyConfiguration config = Config();
            config.SetMetricOverride(new Dictionary<string, string> { { "_device", "Config device" }, { "_app_version", "1.0" }, { "store", "config" } });
            Countly cly = InitSDK(config);

            cly.RecordMetrics(new Dictionary<string, string> { { "_app_version", "2.0" }, { "store", "call" }, { "theme", "dark" }, { "", "no name" }, { "_os", "" }, { "_locale", null } });
            cly.RecordMetrics();

            NameValueCollection[] requests = Queries(cly);
            Assert.AreEqual(2, requests.Length);
            JObject[] metrics = requests.Select(request => JObject.Parse(request["metrics"])).ToArray();
            Assert.AreEqual(new[] { "2.0", "1.0" }, metrics.Select(values => (string)values["_app_version"]).ToArray());
            Assert.AreEqual(new[] { "call", "config" }, metrics.Select(values => (string)values["store"]).ToArray());
            Assert.AreEqual(new[] { "dark", null }, metrics.Select(values => (string)values["theme"]).ToArray());
            foreach (JObject values in metrics) {
                Assert.AreEqual("Config device", (string)values["_device"]);
                Assert.AreEqual(config.metricHelper.OS, (string)values["_os"]);
                Assert.AreEqual(config.metricHelper.Locale, (string)values["_locale"]);
                Assert.IsNull(values[""]);
            }
            foreach (NameValueCollection request in requests) {
                Assert.IsNull(request["begin_session"]);
                Assert.IsNotEmpty(request["device_id"]);
                Assert.IsNotEmpty(request["timestamp"]);
            }
            Assert.IsFalse(cly.Session.IsSessionInitiated);
            Assert.AreEqual(1, LogCode(cly, "w700"));
        }

        /// <summary>
        /// The metrics belong to the "Sessions" consent.
        /// </summary>
        [TestCase(Consents.Sessions, 1)]
        [TestCase(Consents.Events, 0)]
        public void RecordMetrics_NeedsTheSessionsConsent(Consents given, int expected)
        {
            CountlyConfiguration config = Config().SetRequiresConsent(true);
            config.GiveConsent(new[] { given });
            Countly cly = InitSDK(config);

            cly.RecordMetrics();

            Assert.AreEqual(expected, Queries(cly).Count(query => query["metrics"] != null));
        }

        /// <summary>
        /// The server's settings stop the metrics together with all tracking, and not together with the sessions.
        /// </summary>
        [TestCase("{\"tracking\":false}", 0)]
        [TestCase("{\"st\":false}", 1)]
        public void RecordMetrics_StopsWithAllTracking(string settings, int expected)
        {
            Countly cly = InitSDK(Config().SetSDKBehaviorSettings("{\"v\":2,\"t\":1,\"c\":" + settings + "}"));

            cly.RecordMetrics();

            Assert.AreEqual(expected, Queries(cly).Count(query => query["metrics"] != null));
        }

        /// <summary>
        /// A call from another thread sends the metrics it was called with, whatever the app does with its values afterwards.
        /// </summary>
        [UnityTest]
        public IEnumerator RecordMetrics_WorksOnAnyThread()
        {
            Countly cly = InitSDK(Config());
            Dictionary<string, string> values = new Dictionary<string, string> { { "theme", "dark" } };

            yield return Task.Run(() => {
                cly.RecordMetrics(values);
                values["theme"] = "changed after the call";
            }).AsCoroutine();
            yield return TestUtility.Until(() => Queries(cly).Length > 0, "the request with the metrics");

            Assert.AreEqual("dark", (string)JObject.Parse(Queries(cly).Single()["metrics"])["theme"]);
        }

        /// <summary>
        /// A call before the init is ignored.
        /// </summary>
        [Test]
        public void RecordMetrics_BeforeInitIsIgnored()
        {
            Countly.Instance.RecordMetrics(new Dictionary<string, string> { { "theme", "dark" } });

            Assert.IsEmpty(Queries(InitSDK(Config())));
        }

        /// <summary>
        /// A configuration without automatic sessions, so that no other request is in the queue.
        /// </summary>
        private static CountlyConfiguration Config()
        {
            CountlyConfiguration config = TestUtility.CreateBaseConfig();
            config.DisableAutomaticSessionTracking();
            return config;
        }

        private static Countly InitSDK(CountlyConfiguration config)
        {
            Countly.Instance.Init(config);
            return Countly.Instance;
        }

        private static CountlyRequestModel Request(int number, double hoursAgo)
        {
            long timestamp = DateTimeOffset.UtcNow.AddHours(-hoursAgo).ToUnixTimeMilliseconds();
            return new CountlyRequestModel(null, "app_key=a&n=" + number + "&timestamp=" + timestamp);
        }

        private static NameValueCollection[] Queries(Countly cly)
        {
            return cly.RequestHelper._requestRepo.Models.Select(request => CountlyUtils.ParseQueryString(request.RequestData)).ToArray();
        }

        private static int LogCode(Countly cly, string code)
        {
            return (int?)cly.HealthCheck.Snapshot()["lc"][code] ?? 0;
        }

        [SetUp]
        [TearDown]
        public void Cleanup()
        {
            TestUtility.TestCleanup();
            UnityEngine.PlayerPrefs.DeleteAll();
        }
    }
}
