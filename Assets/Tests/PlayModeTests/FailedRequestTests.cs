using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using Plugins.CountlySDK;
using Plugins.CountlySDK.Models;
using Plugins.CountlySDK.Services;
using UnityEngine;
using UnityEngine.TestTools;

namespace Assets.Tests.PlayModeTests
{
    /// <summary>
    /// The pause of the request queue after a failed request.
    /// </summary>
    public class FailedRequestTests
    {
        private MockServer _server;

        private Countly InitSDK(int? cooldown)
        {
            CountlyConfiguration config = new CountlyConfiguration("retry_app", _server.Url).SetDeviceId("retry_device").DisableHealthCheck().DisableSDKBehaviorSettingsUpdates();
            config.DisableAutomaticSessionTracking();
            if (cooldown != null) {
                config.SetFailedRequestCooldown(cooldown.Value);
            }
            Countly.Instance.Init(config);
            return Countly.Instance;
        }

        /// <summary>
        /// Queues a request the way the services of the SDK do.
        /// </summary>
        private static void Queue(string marker)
        {
            Countly.Instance.RequestHelper.AddToRequestQueue(new Dictionary<string, object> { { "marker", marker } });
            _ = Countly.Instance.RequestHelper.ProcessQueue();
        }

        private string[] Received()
        {
            return _server.Requests().Select(request => request["marker"]).Where(marker => marker != null).ToArray();
        }

        /// <summary>
        /// After a failure, neither a new request nor the timer tries again. When the time is over, the same request is tried
        /// first, without a call of the app. A request outside the queue does not wait.
        /// </summary>
        [UnityTest]
        public IEnumerator FailedRequest_IsTriedAgainAfterTheCooldown()
        {
            Countly cly = InitSDK(2);
            _server.Down = true;
            Queue("first");
            yield return TestUtility.Until(() => Received().Length == 1, "the first try");
            yield return new WaitForSecondsRealtime(0.2f);
            float failed = Time.realtimeSinceStartup;
            _server.Down = false;

            Queue("second");
            typeof(SessionCountlyService).GetMethod("SendRequestsAndExtendSession", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(cly.Session, null);
            yield return new WaitForSecondsRealtime(0.8f);
            Assert.AreEqual(new[] { "first" }, Received());
            _server.RemoteConfig = "{}";
            yield return cly.RemoteConfigs.Update().AsCoroutine();
            Assert.AreEqual(2, _server.Count);

            yield return TestUtility.Until(() => cly.RequestHelper._requestRepo.Count == 0, "the second try");
            Assert.That(Time.realtimeSinceStartup - failed, Is.InRange(1.4f, 4f));
            Assert.AreEqual(new[] { "first", "first", "second" }, Received());
        }

        /// <summary>
        /// The queue does not wait for the rest of the time when the app asks for it, when the app goes to the background, from
        /// where it may not come back, and with another server.
        /// </summary>
        [TestCase("the app asks", ExpectedResult = null)]
        [TestCase("the app goes to the background", ExpectedResult = null)]
        [TestCase("another server", ExpectedResult = null)]
        [UnityTest]
        public IEnumerator Cooldown_EndsEarlier(string reason)
        {
            Countly cly = InitSDK(600);
            _server.Down = true;
            Queue("first");
            yield return TestUtility.Until(() => Received().Length == 1, "the first try");
            yield return new WaitForSecondsRealtime(0.2f);
            _server.Down = false;

            using (MockServer other = new MockServer()) {
                if (reason == "the app asks") {
                    cly.AttemptToSendStoredRequests();
                } else if (reason == "another server") {
                    cly.ChangeServerUrl(other.Url);
                } else {
                    cly.SendMessage("OnApplicationPause", true);
                }
                yield return TestUtility.Until(() => cly.RequestHelper._requestRepo.Count == 0, "the second try");
                Assert.AreEqual(reason == "another server" ? 1 : 2, Received().Length);
            }
        }

        /// <summary>
        /// The pause ends with the app. The next start sends the queue at once.
        /// </summary>
        [UnityTest]
        public IEnumerator Cooldown_IsNotStored()
        {
            Countly cly = InitSDK(600);
            _server.Down = true;
            Queue("first");
            yield return TestUtility.Until(() => Received().Length == 1, "the first try");
            yield return new WaitForSecondsRealtime(0.2f);
            _server.Down = false;
            UnityEngine.Object.DestroyImmediate(cly);

            InitSDK(600);
            Queue("second");
            yield return TestUtility.Until(() => Countly.Instance.RequestHelper._requestRepo.Count == 0, "the second try");
            Assert.AreEqual(new[] { "first", "first", "second" }, Received());
        }

        /// <summary>
        /// The default is 60 seconds. Less than one second is ignored with a warning.
        /// </summary>
        [TestCase(null, 60, 0)]
        [TestCase(1, 1, 0)]
        [TestCase(0, 60, 1)]
        [TestCase(-5, 60, 1)]
        public void Cooldown_HasADefault(int? cooldown, int expected, int warnings)
        {
            Countly cly = InitSDK(cooldown);
            Assert.AreEqual(expected, cly.RequestHelper._cooldownSeconds);
            Assert.AreEqual(warnings, (int?)cly.HealthCheck.Snapshot()["lc"]["w121"] ?? 0);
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
