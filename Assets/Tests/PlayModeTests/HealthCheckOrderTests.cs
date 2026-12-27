using System;
using System.Collections;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using NUnit.Framework;
using Plugins.CountlySDK;
using Plugins.CountlySDK.Helpers;
using Plugins.CountlySDK.Models;
using Plugins.CountlySDK.Services;
using UnityEngine;
using UnityEngine.TestTools;

namespace Assets.Tests.PlayModeTests
{
    /// <summary>
    /// Tests the moment of the health check, next to the requests of an earlier start, and of its answer.
    /// </summary>
    public class HealthCheckOrderTests
    {
        private MockServer _server;
        private int _healthChecks;
        private Task<CountlyResponse> _healthCheckAnswer;

        /// <summary>
        /// Starts the server, and counts the health checks at the moment when the SDK sends them.
        /// </summary>
        [SetUp]
        public void SetUp()
        {
            TestUtility.TestCleanup();
            PlayerPrefs.DeleteAll();
            _server = new MockServer();
            _healthChecks = 0;
            _healthCheckAnswer = Task.FromResult(new CountlyResponse { StatusCode = 200, IsSuccess = true, Data = "{\"result\":\"Success\"}" });
            RequestCountlyHelper.ImmediateRequestSender = data => {
                _healthChecks++;
                return _healthCheckAnswer;
            };
        }

        /// <summary>
        /// Leaves no data and no server.
        /// </summary>
        [TearDown]
        public void TearDown()
        {
            RequestCountlyHelper.ImmediateRequestSender = null;
            _server.Dispose();
            TestUtility.TestCleanup();
            PlayerPrefs.DeleteAll();
        }

        /// <summary>
        /// The app can end after the server got a request and before the answer. The server refuses the same request at the next
        /// start, but only as long as no other one came after it. So the health check waits until the oldest stored request was
        /// tried, also when the server refuses this request or the SDK drops it.
        /// </summary>
        [TestCase("accepted", ExpectedResult = null)]
        [TestCase("refused", ExpectedResult = null)]
        [TestCase("too old", ExpectedResult = null)]
        [UnityTest]
        public IEnumerator HealthCheck_LetsTheRequestOfAnEarlierStartGoFirst(string stored)
        {
            // No server has the address of the earlier start, so nothing of it is on its way to the server of the new one
            Countly cly = Start("http://127.0.0.1:1");
            _ = cly.Events.RecordEventAsync("last event");
            End(cly, stored == "too old");
            _healthChecks = 0;

            _server.Down = stored == "refused";
            _server.Hold();
            Start();
            yield return TestUtility.Until(() => _server.Count > 0, "a request of the new start");
            Assert.AreEqual(0, _healthChecks);

            _server.Release();
            yield return TestUtility.Until(() => _healthChecks > 0, "the health check");
            Assert.AreEqual(1, _healthChecks);
        }

        /// <summary>
        /// Without a request of an earlier start, the health check waits for nothing.
        /// </summary>
        [Test]
        public void HealthCheck_WaitsForNoRequestOfThisStart()
        {
            _server.Hold();
            Start();
            Assert.Greater(Countly.Instance.RequestHelper._requestRepo.Count, 0);
            Assert.AreEqual(1, _healthChecks);
        }

        /// <summary>
        /// An answer that comes after the end of the SDK stores no counters. In the editor, this would also leave an object in the
        /// scene.
        /// </summary>
        [TestCase(true, ExpectedResult = null)]
        [TestCase(false, ExpectedResult = null)]
        [UnityTest]
        public IEnumerator HealthCheck_AnswerAfterTheEndChangesNothing(bool isAppClosed)
        {
            TaskCompletionSource<CountlyResponse> answer = new TaskCompletionSource<CountlyResponse>();
            CountlyResponse accepted = _healthCheckAnswer.Result;
            _healthCheckAnswer = answer.Task;
            Countly cly = Start();
            if (isAppClosed) {
                End(cly);
            } else {
                UnityEngine.Object.DestroyImmediate(cly);
            }
            PlayerPrefs.DeleteKey(HealthCheckCountlyService.StorageKey);

            answer.SetResult(accepted);
            yield return null;
            yield return null;
            Assert.IsFalse(PlayerPrefs.HasKey(HealthCheckCountlyService.StorageKey));

            // Only an SDK that runs can delete its data
            Start();
        }

        /// <summary>
        /// Starts the SDK.
        /// </summary>
        /// <param name="url">another address than the one of the server</param>
        private Countly Start(string url = null)
        {
            Countly.Instance.Init(new CountlyConfiguration("app_key", url ?? _server.Url).SetDeviceId("alice").DisableSDKBehaviorSettingsUpdates().SetRequestDropAgeHours(1));
            return Countly.Instance;
        }

        /// <summary>
        /// Closes the app. The requests that it could not send stay stored.
        /// </summary>
        /// <param name="longAgo">whether the next start is so late that it drops these requests</param>
        private static void End(Countly cly, bool longAgo = false)
        {
            cly.SendMessage("OnApplicationQuit");
            foreach (CountlyRequestModel request in cly.RequestHelper._requestRepo.Snapshot()) {
                request.RequestData = longAgo ? Regex.Replace(request.RequestData, "&timestamp=\\d+", "&timestamp=1") : request.RequestData;
                cly.RequestHelper._requestRepo.Update(request);
            }
            UnityEngine.Object.DestroyImmediate(cly);
        }
    }
}
