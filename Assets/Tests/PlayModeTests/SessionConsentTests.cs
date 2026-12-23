using System;
using System.Collections;
using System.Collections.Specialized;
using System.Linq;
using System.Threading.Tasks;
using NUnit.Framework;
using Plugins.CountlySDK;
using Plugins.CountlySDK.Enums;
using Plugins.CountlySDK.Models;
using UnityEngine;
using UnityEngine.TestTools;

namespace Assets.Tests.PlayModeTests
{
    /// <summary>
    /// A session runs while its consent is given.
    /// </summary>
    public class SessionConsentTests
    {
        private MockServer _server;

        /// <summary>
        /// The time until the consent is removed was recorded with it, so the session ends with that time. A new session begins
        /// when the consent comes back.
        /// </summary>
        [UnityTest]
        public IEnumerator RemovedConsent_EndsTheSession()
        {
            _server.Hold();
            Countly cly = InitSDK(Consents.Sessions, Consents.Events);
            _ = cly.Events.RecordEventAsync("purchase");
            yield return new WaitForSecondsRealtime(1.1f);

            cly.Consents.RemoveConsent(new[] { Consents.Sessions });
            Assert.AreEqual(new[] { "consent", "begin", "events", "end", "consent" }, Requests(cly, "alice"));
            Assert.GreaterOrEqual(int.Parse(Queries(cly).Single(q => q["end_session"] != null)["session_duration"]), 1);

            cly.Consents.GiveConsent(new[] { Consents.Sessions });
            Assert.AreEqual(new[] { "consent", "begin", "events", "end", "consent", "consent", "begin" }, Requests(cly, "alice"));
        }

        /// <summary>
        /// What was recorded with the consents goes out before the session ends, and the server hears of the removal last. Only a
        /// profile change that was not saved is dropped.
        /// </summary>
        [Test]
        public void RemoveAllConsent_SendsTheRecordedDataFirst()
        {
            _server.Hold();
            Countly cly = InitSDK(Consents.Sessions, Consents.Views, Consents.Users);
            cly.UserProfile.SetProperty("name", "Alice");
            cly.UserProfile.Save();
            cly.Views.StartView("map");
            cly.UserProfile.SetProperty("email", "alice@example.com");

            cly.Consents.RemoveAllConsent();

            Assert.AreEqual(new[] { "consent", "begin", "user_details", "events", "end", "consent" }, Requests(cly, "alice"));
        }

        /// <summary>
        /// A consent dialog or a login often answers on a background thread. The session begins with the details of the device,
        /// which Unity gives to the main thread only.
        /// </summary>
        [UnityTest]
        public IEnumerator ConsentFromABackgroundThread_BeginsTheSessionWithTheDeviceDetails()
        {
            _server.Hold();
            Countly cly = InitSDK();

            Task.Factory.StartNew(() => cly.Consents.GiveConsent(new[] { Consents.Sessions }), TaskCreationOptions.LongRunning).Wait();
            yield return null;
            yield return null;

            Assert.AreEqual(new[] { "consent", "consent", "begin" }, Requests(cly, "alice"));
            StringAssert.Contains("_resolution", Queries(cly).Last()["metrics"]);
        }

        /// <summary>
        /// Another consent that is removed does not touch the session.
        /// </summary>
        [Test]
        public void OtherRemovedConsent_KeepsTheSession()
        {
            _server.Hold();
            Countly cly = InitSDK(Consents.Sessions, Consents.Events);

            cly.Consents.RemoveConsent(new[] { Consents.Events });

            Assert.AreEqual(new[] { "consent", "begin", "consent" }, Requests(cly, "alice"));
        }

        /// <summary>
        /// A device ID change without merge ends the session of the leaving user, and removes the consent for the next one. The
        /// session ends once.
        /// </summary>
        [Test]
        public void ChangeWithoutMerge_EndsTheSessionOnce()
        {
            _server.Hold();
            Countly cly = InitSDK(Consents.Sessions, Consents.Events);

            _ = cly.Device.ChangeDeviceIdWithoutMerge("bob");

            Assert.AreEqual(new[] { "consent", "begin", "end" }, Requests(cly, "alice"));
            Assert.AreEqual(new string[0], Requests(cly, "bob"));
        }

        /// <summary>
        /// The session begins when the consent is given, and does not wait until the server has answered the consent request.
        /// </summary>
        [UnityTest]
        public IEnumerator GivenConsent_BeginsTheSessionAtOnce()
        {
            Countly cly = InitSDK();
            DateTime timeout = DateTime.UtcNow.AddSeconds(20);
            while (cly.RequestHelper._requestRepo.Count > 0 && DateTime.UtcNow < timeout) {
                yield return null;
            }

            _server.Hold();
            cly.Consents.GiveConsent(new[] { Consents.Sessions });

            Assert.AreEqual(new[] { "consent", "begin" }, Requests(cly, "alice"));
        }

        /// <summary>
        /// Initializes the SDK for the user "alice" with the given consents.
        /// </summary>
        private Countly InitSDK(params Consents[] consents)
        {
            CountlyConfiguration config = new CountlyConfiguration("app_key", _server.Url).SetDeviceId("alice").SetRequiresConsent(true).DisableHealthCheck().DisableSDKBehaviorSettingsUpdates();
            config.GiveConsent(consents);
            Countly.Instance.Init(config);
            return Countly.Instance;
        }

        /// <summary>
        /// The kind of every queued request of a user, without the location request of the start.
        /// </summary>
        private string[] Requests(Countly cly, string deviceID)
        {
            string[] kinds = { "begin_session", "end_session", "events", "user_details", "consent" };
            return Queries(cly).Where(q => q["device_id"] == deviceID).Select(q => kinds.FirstOrDefault(k => q[k] != null)?.Replace("_session", "")).Where(k => k != null).ToArray();
        }

        private NameValueCollection[] Queries(Countly cly)
        {
            return cly.RequestHelper._requestRepo.Models.Select(r => CountlyUtils.ParseQueryString(r.RequestData)).ToArray();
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
