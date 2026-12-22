using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Linq;
using System.Threading.Tasks;
using NUnit.Framework;
using Notifications;
using Notifications.Impls.Android;
using Notifications.Impls.iOs;
using Plugins.CountlySDK;
using Plugins.CountlySDK.Enums;
using Plugins.CountlySDK.Helpers;
using Plugins.CountlySDK.Models;
using Plugins.CountlySDK.Services;
using UnityEngine;

namespace Assets.Tests.PlayModeTests
{
    /// <summary>
    /// The token request and the tap event of push notifications, with the parameters the server reads.
    /// </summary>
    public class PushTests
    {
        private const string MessageId = "598e7e0f4d8c000001000001";
        private const string Token = "push-token-1";

        /// <summary>
        /// Stands in for the native push service of a platform.
        /// </summary>
        private sealed class FakeNotificationsService : INotificationsService
        {
            internal Action<string> OnToken;
            public bool IsInitializedWithoutError { get; set; }
            public void GetToken(Action<string> result) { OnToken = result; }
            public void OnNotificationClicked(Action<string, int> result) { /* the taps are tested with the real services */ }
            public void OnNotificationReceived(Action<string> result) { /* not tested here */ }
            public Task<CountlyResponse> ReportPushActionAsync() { return Task.FromResult(default(CountlyResponse)); }
        }

        /// <summary>
        /// The config of a test, with a server that cannot be reached, so that every request stays queued.
        /// </summary>
        private CountlyConfiguration Config()
        {
            return new CountlyConfiguration("772c091355076ead703f987fee94490", "https://push.example").SetDeviceId("push_device").DisableHealthCheck();
        }

        /// <summary>
        /// Initializes the SDK without a session, so that only push requests are in the request queue.
        /// </summary>
        private Countly InitSDK(CountlyConfiguration config = null)
        {
            config = config ?? Config();
            config.DisableAutomaticSessionTracking();
            Countly.Instance.Init(config);
            TestUtility.ClearSDKQueues(Countly.Instance);
            return Countly.Instance;
        }

        /// <summary>
        /// Adds a push part on top of a fake native service to the SDK, enabled for the production mode.
        /// </summary>
        private void StartPush(Countly cly, FakeNotificationsService native)
        {
            cly.Configuration.SetNotificationMode(TestMode.ProductionToken);
            PushCountlyService push = new PushCountlyService(cly.Configuration, TestUtility.CreateLogHelper(), cly.RequestHelper, native, cly.Notifications, cly.Consents);
            cly.Device.Listeners.Add(push);
            push.OnInitializationCompleted();
        }

        /// <summary>
        /// The queued token requests, oldest first.
        /// </summary>
        private List<NameValueCollection> TokenRequests(Countly cly)
        {
            return cly.RequestHelper._requestRepo.Models.Select(r => CountlyUtils.ParseQueryString(r.RequestData)).Where(r => r["token_session"] == "1").ToList();
        }

        /// <summary>
        /// A Firebase token goes with its provider. The server knows no test mode for it.
        /// </summary>
        [Test]
        public void TokenParams_Android()
        {
            Dictionary<string, object> parameters = PushCountlyService.TokenParams(RuntimePlatform.Android, TestMode.AndroidTestToken, Token);

            Assert.AreEqual(new Dictionary<string, object> { { "token_session", 1 }, { "token_provider", "FCM" }, { "android_token", Token } }, parameters);
        }

        /// <summary>
        /// A token of Apple's push service goes with the environment it belongs to, also for production.
        /// </summary>
        [TestCase(TestMode.ProductionToken, 0)]
        [TestCase(TestMode.iOSTestToken, 1)]
        [TestCase(TestMode.iOSAdHocToken, 2)]
        public void TokenParams_iOS(TestMode mode, int environment)
        {
            Dictionary<string, object> parameters = PushCountlyService.TokenParams(RuntimePlatform.IPhonePlayer, mode, Token);

            Assert.AreEqual(new Dictionary<string, object> { { "token_session", 1 }, { "test_mode", environment }, { "ios_token", Token } }, parameters);
        }

        /// <summary>
        /// The token is sent once, also when the native service hands it over again, and again when it changes. An
        /// overridden "_os" metric does not change the name of its parameter.
        /// </summary>
        [Test]
        public void Token_IsSentOnceUntilItChanges()
        {
            CountlyConfiguration config = Config();
            config.SetMetricOverride(new Dictionary<string, string> { { "_os", "MyOS" } });
            Countly cly = InitSDK(config);
            FakeNotificationsService native = new FakeNotificationsService();
            StartPush(cly, native);

            native.OnToken(Token);
            native.OnToken(Token);
            Assert.AreEqual(Token, TokenRequests(cly).Single()["android_token"]);

            native.OnToken("push-token-2");
            Assert.AreEqual(new[] { Token, "push-token-2" }, TokenRequests(cly).Select(r => r["android_token"]).ToArray());
        }

        /// <summary>
        /// A merge keeps the user. Before another user comes, an empty token takes the token away from the leaving user, or
        /// this device would still get the messages for that user. The new user then gets the token.
        /// </summary>
        [Test]
        public void Token_MovesToAnotherUser()
        {
            Countly cly = InitSDK();
            FakeNotificationsService native = new FakeNotificationsService();
            StartPush(cly, native);
            native.OnToken(Token);

            _ = cly.Device.ChangeDeviceIdWithMerge("merged_user");
            Assert.AreEqual(1, TokenRequests(cly).Count);

            _ = cly.Device.ChangeDeviceIdWithoutMerge("other_user");
            Assert.AreEqual(new[] { Token, "", Token }, TokenRequests(cly).Select(r => r["android_token"]).ToArray());
            Assert.AreEqual(new[] { "push_device", "merged_user", "other_user" }, TokenRequests(cly).Select(r => r["device_id"]).ToArray());
        }

        /// <summary>
        /// Without consent no token is sent, also not for another user. A consent given later sends the token the SDK
        /// already has, and a consent taken back clears it on the server.
        /// </summary>
        [Test]
        public void Token_FollowsTheConsent()
        {
            Countly cly = InitSDK(Config().SetRequiresConsent(true));
            FakeNotificationsService native = new FakeNotificationsService();
            StartPush(cly, native);
            cly.Consents.GiveConsent(new[] { Consents.Push });
            native.OnToken(Token);
            Assert.AreEqual(new[] { Token }, TokenRequests(cly).Select(r => r["android_token"]).ToArray());

            cly.Consents.RemoveConsent(new[] { Consents.Push });
            Assert.AreEqual(new[] { Token, "" }, TokenRequests(cly).Select(r => r["android_token"]).ToArray());

            _ = cly.Device.ChangeDeviceIdWithoutMerge("other_user");
            Assert.AreEqual(2, TokenRequests(cly).Count);

            cly.Consents.GiveConsent(new[] { Consents.Push });
            Assert.AreEqual(new[] { Token, "", Token }, TokenRequests(cly).Select(r => r["android_token"]).ToArray());

            _ = cly.Device.ChangeDeviceIdWithoutMerge("third_user");
            Assert.AreEqual(new[] { Token, "", Token, "" }, TokenRequests(cly).Select(r => r["android_token"]).ToArray());
            Assert.AreEqual(new[] { "push_device", "push_device", "other_user", "other_user" }, TokenRequests(cly).Select(r => r["device_id"]).ToArray());
        }

        /// <summary>
        /// The taps the Android library stored become events with the message ID in "i" and the tapped part as a number
        /// in "b". The server counts no event with other values.
        /// </summary>
        [Test]
        public void AndroidTaps_BecomeEventsTheServerCounts()
        {
            string stored = "[{\"action_index\":\"0\",\"messageId\":\"" + MessageId + "\"},{\"action_index\":\"2\",\"messageId\":\"" + MessageId + "\"}]";

            List<CountlyEventModel> events = AndroidNotificationsService.PushActions(stored).ToList();

            Assert.AreEqual(2, events.Count);
            AssertTap(events[0], 0, "a");
            AssertTap(events[1], 2, "a");
        }

        /// <summary>
        /// A tap the iOS plugin reports is recorded once, also when it started the app. Then the plugin passes only the
        /// Countly part of the message. A message of another sender is not recorded.
        /// </summary>
        [TestCase("{\"aps\":{},\"c\":{\"i\":\"" + MessageId + "\"},\"action_index\":1}", 1, true)]
        [TestCase("{\"i\":\"" + MessageId + "\",\"l\":\"https://push.example/a\"}", 0, true)]
        [TestCase("{\"aps\":{\"alert\":\"Hello\"}}", 0, false)]
        public void IOSTap_BecomesAnEventTheServerCounts(string message, int index, bool recorded)
        {
            Countly cly = InitSDK();
            IOsNotificationsService ios = new IOsNotificationsService(cly.transform, cly.Configuration, TestUtility.CreateLogHelper(), null, cly.Events);
            int tapped = -1;
            ios.OnNotificationClicked((_, i) => tapped = i);

            cly.GetComponentInChildren<IOSBridge>().SendMessage("OnPushNotificationsClicked", message);
            _ = ios.ReportPushActionAsync();
            _ = ios.ReportPushActionAsync();

            Assert.AreEqual(index, tapped);
            Assert.AreEqual(recorded ? 1 : 0, cly.Events._eventRepo.Models.Count());
            if (recorded) {
                AssertTap(cly.Events._eventRepo.Models.Single(), index, "i");
            }
        }

        /// <summary>
        /// Checks the event of a tap.
        /// </summary>
        private void AssertTap(CountlyEventModel tap, int index, string platform)
        {
            Assert.AreEqual("[CLY]_push_action", tap.Key);
            Assert.AreEqual(1, tap.Count);
            Assert.AreEqual(new Dictionary<string, object> { { "i", MessageId }, { "b", index }, { "p", platform } }, tap.Segmentation);
        }

        [SetUp]
        [TearDown]
        public void End()
        {
            TestUtility.TestCleanup();
        }
    }
}
