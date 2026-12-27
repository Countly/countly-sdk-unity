using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using Plugins.CountlySDK;
using Plugins.CountlySDK.Helpers;
using Plugins.CountlySDK.Models;
using UnityEngine;
using UnityEngine.TestTools;

namespace Assets.Tests.PlayModeTests
{
    /// <summary>
    /// The pause of the request queue after a slow answer of the server.
    /// </summary>
    public class BackoffTests
    {
        private const string Fast = "\"bom_at\":1,\"bom_d\":2";
        private MockServer _server;

        /// <summary>
        /// Initializes the SDK for the local server. An answer is slow after one second, and the pause has two.
        /// </summary>
        private Countly InitSDK(string settings = Fast, Action<CountlyConfiguration> change = null)
        {
            CountlyConfiguration config = new CountlyConfiguration("backoff_app", _server.Url).SetDeviceId("backoff_device").DisableHealthCheck().DisableSDKBehaviorSettingsUpdates()
                .SetSDKBehaviorSettings("{\"v\":2,\"t\":1,\"c\":{" + settings + "}}");
            config.DisableAutomaticSessionTracking();
            change?.Invoke(config);
            Countly.Instance.Init(config);
            return Countly.Instance;
        }

        private static void Queue(int requests)
        {
            for (int request = 0; request < requests; request++) {
                Countly.Instance.RequestHelper.AddToRequestQueue(new Dictionary<string, object> { { "marker", request } });
            }
        }

        private static int Waiting => Countly.Instance.RequestHelper._requestRepo.Count;

        private static string Counters()
        {
            JObject report = Countly.Instance.HealthCheck.Snapshot();
            return $"{report["bom"]} {report["cbom"]} {(int?)report["lc"]["w320"] ?? 0} {(int?)report["lc"]["w321"] ?? 0}";
        }

        /// <summary>
        /// After a slow answer the queue waits, whatever asks it to send, also when the app was in the background before. Other
        /// requests go out. When the pause is over, the queue goes on by itself.
        /// </summary>
        [UnityTest]
        public IEnumerator SlowAnswer_PausesTheQueue()
        {
            Countly cly = InitSDK();
            cly.SendMessage("OnApplicationPause", true);
            cly.SendMessage("OnApplicationPause", false);
            _server.Delay = 1100;
            Queue(3);
            cly.AttemptToSendStoredRequests();
            yield return TestUtility.Until(() => Waiting == 2, "the first answer");
            float paused = Time.realtimeSinceStartup;
            _server.Delay = 0;
            Assert.AreEqual("1 1 1 0", Counters());

            yield return new WaitForSecondsRealtime(0.5f);
            cly.AttemptToSendStoredRequests();
            cly.SendMessage("OnApplicationPause", true);
            cly.SendMessage("OnApplicationPause", false);
            Queue(1);
            _ = cly.RequestHelper.ProcessQueue();
            yield return new WaitForSecondsRealtime(0.3f);
            Assert.AreEqual(1, _server.Count);
            Assert.AreEqual(3, Waiting);
            yield return cly.RemoteConfigs.Update().AsCoroutine();
            Assert.AreEqual(2, _server.Count);

            yield return TestUtility.Until(() => Waiting == 0, "the rest of the queue");
            Assert.That(Time.realtimeSinceStartup - paused, Is.InRange(1.7f, 4f));
            Assert.AreEqual("1 1 1 0", Counters());
        }

        /// <summary>
        /// The queue goes on when the pause is turned off, when the SDK has to catch up with a full queue or an old request, and
        /// when the answer is late only because the app was in the background.
        /// </summary>
        [TestCase("off", "", ExpectedResult = null)]
        [TestCase("off on the server", ",\"bom\":false", ExpectedResult = null)]
        [TestCase("full queue", ",\"bom_rqp\":0.001", ExpectedResult = null)]
        [TestCase("old request", ",\"bom_ra\":2", ExpectedResult = null)]
        [TestCase("background", "", ExpectedResult = null)]
        [TestCase("sent in the background", "", ExpectedResult = null)]
        [UnityTest]
        public IEnumerator SlowAnswer_DoesNotPause(string reason, string settings)
        {
            Countly cly = InitSDK(Fast + settings, config => {
                if (reason == "off") {
                    config.DisableBackoffMechanism();
                }
            });
            _server.Delay = 1100;
            Queue(reason == "full queue" ? 3 : 2);
            if (reason == "old request") {
                CountlyRequestModel first = cly.RequestHelper._requestRepo.Models.First();
                string now = CountlyUtils.ParseQueryString(first.RequestData)["timestamp"];
                first.RequestData = first.RequestData.Replace(now, (long.Parse(now) - 3 * 3600000L).ToString());
            }
            if (reason == "sent in the background") {
                cly.SendMessage("OnApplicationPause", true);
            }
            cly.AttemptToSendStoredRequests();
            yield return TestUtility.Until(() => _server.Count == 1, "the first request");
            if (reason == "background") {
                cly.SendMessage("OnApplicationPause", true);
            }
            cly.SendMessage("OnApplicationPause", false);
            _server.Delay = 0;
            yield return TestUtility.Until(() => _server.Count == 2, "the second request");
            Assert.AreEqual("0 0 0 0", Counters());
        }

        /// <summary>
        /// A WebGL build sees an answer only between two frames. A frame that takes long, for example while the game loads something
        /// or its browser tab is hidden, does not make the server slow.
        /// </summary>
        [UnityTest]
        public IEnumerator WebGLRequest_MeasuresTheServerOnly()
        {
            Countly cly = InitSDK();
            CountlyResponse response = default(CountlyResponse);
            IEnumerator request = cly.RequestHelper.ProcessRequestCoroutine(cly.Utils.ServerInputUrl, "marker=1", answer => response = answer);
            System.Diagnostics.Stopwatch whole = System.Diagnostics.Stopwatch.StartNew();
            request.MoveNext();
            Thread.Sleep(1300);
            yield return request;
            Assert.IsTrue(response.IsSuccess);
            Assert.Less(response.Duration.Value.TotalSeconds, whole.Elapsed.TotalSeconds - 0.9);

            _server.Delay = 1100;
            yield return cly.RequestHelper.ProcessRequestCoroutine(cly.Utils.ServerInputUrl, "marker=2", answer => response = answer);
            Assert.GreaterOrEqual(response.Duration.Value.TotalSeconds, 0.9);
        }

        /// <summary>
        /// The server can turn the pause on when the app turned it off.
        /// </summary>
        [UnityTest]
        public IEnumerator SlowAnswer_TheServerDecides()
        {
            Countly cly = InitSDK(Fast + ",\"bom\":true", config => config.DisableBackoffMechanism());
            _server.Delay = 1100;
            Queue(2);
            cly.AttemptToSendStoredRequests();
            yield return TestUtility.Until(() => Waiting == 1, "the first answer");
            yield return new WaitForSecondsRealtime(0.3f);
            Assert.AreEqual(1, _server.Count);
            Assert.AreEqual("1 1 1 0", Counters());
        }

        /// <summary>
        /// The health check tells how many pauses followed each other. An answer in time ends such a row.
        /// </summary>
        [UnityTest]
        public IEnumerator Pauses_AreCountedInARow()
        {
            Countly cly = InitSDK("\"bom_at\":1,\"bom_d\":1");
            _server.Delay = 1100;
            Queue(3);
            cly.AttemptToSendStoredRequests();
            yield return TestUtility.Until(() => Waiting == 1, "two slow answers");
            _server.Delay = 0;
            Assert.AreEqual("2 2 2 1", Counters());
            yield return TestUtility.Until(() => Waiting == 0, "the fast answer");

            _server.Delay = 1100;
            Queue(1);
            cly.AttemptToSendStoredRequests();
            yield return TestUtility.Until(() => Waiting == 0, "the last slow answer");
            yield return null;
            Assert.AreEqual("3 2 3 1", Counters());
        }

        /// <summary>
        /// The pause is not stored. After the next start the queue is sent at once.
        /// </summary>
        [UnityTest]
        public IEnumerator Pause_EndsWithTheApp()
        {
            Countly cly = InitSDK("\"bom_at\":1,\"bom_d\":600");
            _server.Delay = 1100;
            Queue(2);
            cly.AttemptToSendStoredRequests();
            yield return TestUtility.Until(() => Waiting == 1, "the first answer");
            cly.CloseDBConnection();
            UnityEngine.Object.DestroyImmediate(cly);

            _server.Delay = 0;
            InitSDK();
            Countly.Instance.AttemptToSendStoredRequests();
            yield return TestUtility.Until(() => Waiting == 0, "the rest of the queue");
        }

        [SetUp]
        public void Begin()
        {
            TestUtility.TestCleanup();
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
