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
        /// where it may not come back, when it comes back, and with another server.
        /// </summary>
        [TestCase("the app asks", ExpectedResult = null)]
        [TestCase("the app goes to the background", ExpectedResult = null)]
        [TestCase("the app comes back", ExpectedResult = null)]
        [TestCase("another server", ExpectedResult = null)]
        [UnityTest]
        public IEnumerator Cooldown_EndsEarlier(string reason)
        {
            Countly cly = InitSDK(600);
            if (reason == "the app comes back") {
                cly.SendMessage("OnApplicationPause", true);
            }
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
                    cly.SendMessage("OnApplicationPause", reason == "the app goes to the background");
                }
                yield return TestUtility.Until(() => cly.RequestHelper._requestRepo.Count == 0, "the second try");
                Assert.AreEqual(reason == "another server" ? 1 : 2, Received().Length);
            }
        }

        /// <summary>
        /// The same reasons count while a request is on its way. When it fails after that, it is tried again at once. A request
        /// that a phone stops in the background is one of them: the SDK hears of it when the app is back.
        /// </summary>
        [TestCase("the app asks", ExpectedResult = null)]
        [TestCase("the app was in the background", ExpectedResult = null)]
        [TestCase("another server", ExpectedResult = null)]
        [UnityTest]
        public IEnumerator RequestFromBeforeTheReason_StartsNoCooldown(string reason)
        {
            Countly cly = InitSDK(600);
            _server.Down = true;
            _server.Hold();
            Queue("first");
            yield return TestUtility.Until(() => Received().Length == 1, "the first try");

            using (MockServer other = new MockServer()) {
                if (reason == "the app asks") {
                    cly.AttemptToSendStoredRequests();
                } else if (reason == "another server") {
                    cly.ChangeServerUrl(other.Url);
                } else {
                    cly.SendMessage("OnApplicationPause", true);
                    cly.SendMessage("OnApplicationPause", false);
                }
                _server.Down = false;
                _server.Release();
                yield return TestUtility.Until(() => cly.RequestHelper._requestRepo.Count == 0, "the second try");
                Assert.AreEqual(reason == "another server" ? 1 : 2, Received().Length);
            }
        }

        /// <summary>
        /// The reason counts for one more try only. When that one fails too, the queue waits.
        /// </summary>
        [UnityTest]
        public IEnumerator ServerThatStaysDown_GetsOneMoreTry()
        {
            Countly cly = InitSDK(600);
            _server.Down = true;
            _server.Hold();
            Queue("first");
            yield return TestUtility.Until(() => Received().Length == 1, "the first try");
            cly.AttemptToSendStoredRequests();
            _server.Release();
            yield return TestUtility.Until(() => Received().Length == 2, "the second try");
            yield return new WaitForSecondsRealtime(0.5f);
            Assert.AreEqual(2, Received().Length);
        }

        /// <summary>
        /// Without a network there is no answer at all. The queue waits after that too.
        /// </summary>
        [UnityTest]
        public IEnumerator RequestWithoutAnAnswer_StartsTheCooldown()
        {
            Countly cly = InitSDK(600);
            int failures = 0;
            cly.Configuration.SetLogListener((message, level) => failures += message.Contains("Request failed") ? 1 : 0);
            cly.ChangeServerUrl("http://127.0.0.1:1");
            Queue("first");
            yield return TestUtility.Until(() => failures == 1, "the first try");
            cly.ChangeServerUrl(_server.Url);
            yield return TestUtility.Until(() => cly.RequestHelper._requestRepo.Count == 0, "the second try");
            cly.ChangeServerUrl("http://127.0.0.1:1");

            Queue("second");
            yield return TestUtility.Until(() => failures == 2, "the first try of the second request");
            Queue("third");
            yield return new WaitForSecondsRealtime(3f);
            Assert.AreEqual(2, failures);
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
