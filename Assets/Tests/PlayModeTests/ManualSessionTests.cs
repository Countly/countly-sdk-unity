using System;
using System.Collections;
using System.Collections.Specialized;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using Plugins.CountlySDK;
using Plugins.CountlySDK.Enums;
using Plugins.CountlySDK.Models;
using Plugins.CountlySDK.Services;
using UnityEngine;
using UnityEngine.TestTools;

namespace Assets.Tests.PlayModeTests
{
    /// <summary>
    /// The sessions that the app begins, updates and ends itself.
    /// </summary>
    public class ManualSessionTests
    {
        private static Countly InitSDK(Action<CountlyConfiguration> change = null)
        {
            CountlyConfiguration config = TestUtility.CreateBaseConfig().EnableManualSessionControl();
            change?.Invoke(config);
            Countly.Instance.Init(config);
            return Countly.Instance;
        }

        /// <summary>
        /// The kind of every queued request, with the seconds of a session, and with the device ID when it is not the first one.
        /// </summary>
        private static string Requests()
        {
            string[] kinds = { "begin_session", "end_session", "events", "user_details", "consent", "old_device_id", "session_duration" };
            return string.Join(", ", Queued().Select(request => {
                string kind = (kinds.FirstOrDefault(name => request[name] != null) ?? "location").Replace("_session", "").Replace("session_duration", "update");
                return kind + (request["session_duration"] == null ? "" : " " + request["session_duration"]) + (request["device_id"] == "test_user" ? "" : " of " + request["device_id"]);
            }));
        }

        private static NameValueCollection[] Queued()
        {
            return Countly.Instance.RequestHelper._requestRepo.Models.Select(request => CountlyUtils.ParseQueryString(request.RequestData)).ToArray();
        }

        private static void LetTimePass(double seconds)
        {
            Countly.Instance.Session._reportedUntil -= TimeSpan.FromSeconds(seconds);
        }

        private static void Tick()
        {
            typeof(SessionCountlyService).GetMethod("SendRequestsAndExtendSession", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(Countly.Instance.Session, null);
        }

        private static string Codes()
        {
            JObject report = Countly.Instance.HealthCheck.Snapshot();
            return report["fu"]["sessions"]?.ToString(Newtonsoft.Json.Formatting.None) + report["lc"].ToString(Newtonsoft.Json.Formatting.None);
        }

        /// <summary>
        /// Nothing happens before the app begins a session. The session has the device metrics and the location, each part of it
        /// is reported once, and what the app recorded in the session goes out before its end.
        /// </summary>
        [Test]
        public void Session_HasTheRequestsOfItsCalls()
        {
            Countly cly = InitSDK(config => config.SetLocation("DE", "Berlin", null, null));
            Assert.AreEqual("location", Requests());
            cly.RequestHelper._requestRepo.Clear();

            cly.UserProfile.SetProperty("a", 1);
            cly.Sessions.BeginSession();
            LetTimePass(30);
            cly.UserProfile.SetProperty("b", 2);
            cly.Sessions.UpdateSession();
            _ = cly.Events.RecordEventAsync("event");
            LetTimePass(12);
            cly.UserProfile.SetProperty("c", 3);
            cly.Sessions.EndSession();
            LetTimePass(100);
            cly.Sessions.BeginSession();
            LetTimePass(7);
            cly.Sessions.EndSession();

            Assert.AreEqual("user_details, begin, user_details, update 30, events, user_details, end 12, begin, end 7", Requests());
            NameValueCollection begin = Queued()[1];
            Assert.IsNotNull(JObject.Parse(begin["metrics"])["_app_version"]);
            Assert.AreEqual("DE", begin["country_code"]);
            Assert.AreEqual("{\"begin\":2,\"update\":1,\"end\":2}{}", Codes());
        }

        /// <summary>
        /// An app can update its session as often as it likes. Whole seconds are reported, and no time is lost.
        /// </summary>
        [Test]
        public void UpdateSession_KeepsTheRestOfASecond()
        {
            Countly cly = InitSDK();
            cly.RequestHelper._requestRepo.Clear();
            cly.Sessions.BeginSession();
            for (int update = 0; update < 5; update++) {
                LetTimePass(0.5);
                cly.Sessions.UpdateSession();
            }
            LetTimePass(1.5);
            cly.Sessions.EndSession();
            Assert.AreEqual("begin, update 1, update 1, end 2", Requests());
        }

        /// <summary>
        /// A call that is out of order is ignored and counted for the health check, as the server would begin a session with it.
        /// </summary>
        [Test]
        public void CallsOutOfOrder_AreIgnored()
        {
            Countly cly = InitSDK();
            cly.RequestHelper._requestRepo.Clear();
            cly.Sessions.UpdateSession();
            cly.Sessions.EndSession();
            Assert.IsEmpty(Queued());

            cly.Sessions.BeginSession();
            cly.Sessions.BeginSession();
            LetTimePass(5);
            cly.Sessions.EndSession();
            cly.Sessions.EndSession();
            cly.Sessions.UpdateSession();
            Assert.AreEqual("begin, end 5", Requests());
            Assert.AreEqual("{\"update\":2,\"end\":3,\"begin\":2}{\"w760\":5}", Codes());
        }

        /// <summary>
        /// While the SDK tracks the sessions, the calls of the app are ignored and counted for the health check.
        /// </summary>
        [Test]
        public void AutomaticSessions_IgnoreTheCalls()
        {
            Countly.Instance.Init(TestUtility.CreateBaseConfig().EnableManualSessionControlHybridMode());
            ISessionModule sessions = Countly.Instance.Sessions;
            sessions.BeginSession();
            LetTimePass(5);
            sessions.UpdateSession();
            sessions.EndSession();
            Assert.AreEqual("begin", Requests());
            Assert.AreEqual("{\"begin:a\":1,\"begin\":1,\"update\":1,\"end\":1}{\"w740\":3}", Codes());
        }

        /// <summary>
        /// In the hybrid mode, the timer of the SDK updates the session of the app, and the app does not. Otherwise only the app
        /// does.
        /// </summary>
        [TestCase(true, "begin, update 60, end 7", "{\"begin\":1,\"update:a\":1,\"update\":1,\"end\":1}{\"w740\":1}")]
        [TestCase(false, "begin, update 63, end 4", "{\"begin\":1,\"update\":1,\"end\":1}{}")]
        public void HybridMode_UpdatesTheSession(bool isHybrid, string requests, string codes)
        {
            Countly cly = InitSDK(config => {
                if (isHybrid) {
                    config.EnableManualSessionControlHybridMode();
                }
            });
            cly.RequestHelper._requestRepo.Clear();
            Tick();
            cly.Sessions.BeginSession();
            LetTimePass(60);
            Tick();
            LetTimePass(3);
            cly.Sessions.UpdateSession();
            LetTimePass(4);
            cly.Sessions.EndSession();
            LetTimePass(60);
            Tick();
            Assert.AreEqual(requests, Requests());
            Assert.AreEqual(codes, Codes());
        }

        /// <summary>
        /// The session of the app does not depend on whether the app is visible.
        /// </summary>
        [Test]
        public void PauseAndQuit_LeaveTheSession()
        {
            Countly cly = InitSDK();
            cly.RequestHelper._requestRepo.Clear();
            cly.SendMessage("OnApplicationPause", true);
            cly.SendMessage("OnApplicationPause", false);
            cly.Sessions.BeginSession();
            cly.SendMessage("OnApplicationPause", true);
            cly.SendMessage("OnApplicationPause", false);
            cly.SendMessage("OnApplicationQuit");
            UnityEngine.Object.DestroyImmediate(cly);

            InitSDK();
            Assert.AreEqual("begin", Requests());
        }

        /// <summary>
        /// Without the consent the calls do nothing. A removed consent ends the session, and a given one begins none.
        /// </summary>
        [Test]
        public void Consent_IsNeededForTheCalls()
        {
            Countly cly = InitSDK(config => config.SetRequiresConsent(true));
            cly.RequestHelper._requestRepo.Clear();
            cly.Sessions.BeginSession();
            Assert.IsEmpty(Queued());
            Assert.AreEqual("{}", Codes());

            cly.Consents.GiveConsent(new[] { Consents.Sessions });
            cly.Sessions.BeginSession();
            LetTimePass(5);
            cly.Consents.RemoveConsent(new[] { Consents.Sessions });
            cly.Sessions.UpdateSession();
            cly.Sessions.EndSession();
            cly.Consents.GiveConsent(new[] { Consents.Sessions });
            Assert.AreEqual("consent, begin, end 5, consent, consent", Requests());
        }

        /// <summary>
        /// When the server turns session tracking off, a running session can still end, but no other one begins.
        /// </summary>
        [Test]
        public void SessionTrackingTurnedOff_LetsTheSessionEnd()
        {
            Countly cly = InitSDK();
            cly.RequestHelper._requestRepo.Clear();
            cly.Sessions.BeginSession();
            cly.Configuration.BehaviorSettings = new BehaviorSettingsModel(JObject.Parse("{\"st\":false}"), null);
            LetTimePass(5);
            cly.Sessions.UpdateSession();
            cly.Sessions.EndSession();
            cly.Sessions.BeginSession();
            Assert.AreEqual("begin, end 5", Requests());
        }

        /// <summary>
        /// When the server turns all tracking off, or starts to require a consent that is not given, the app could not end its
        /// session any more. So the SDK ends it with the time until then. Once it is allowed again, the app can begin another one.
        /// </summary>
        [TestCase("{\"tracking\":false}", "begin, end 5, begin")]
        [TestCase("{\"cr\":true}", "begin, end 5, consent, begin")]
        [TestCase("{\"tracking\":false,\"ast\":true}", "begin, end 5, begin")]
        public void SettingsThatStopTheSession_EndIt(string settings, string requests)
        {
            Countly cly = InitSDK();
            cly.RequestHelper._requestRepo.Clear();
            cly.Sessions.BeginSession();
            LetTimePass(5);
            cly.BehaviorSettings.UseAnswer("{\"v\":2,\"t\":1,\"c\":" + settings + "}");
            Assert.IsFalse(cly.Session.IsSessionInitiated);
            cly.Sessions.EndSession();
            cly.Sessions.BeginSession();

            cly.BehaviorSettings.UseAnswer("{\"v\":2,\"t\":2,\"c\":{}}");
            cly.Sessions.BeginSession();
            Assert.AreEqual(requests, Requests().Replace(", location", ""));
        }

        /// <summary>
        /// The server can turn automatic sessions on. The session of the app goes on as one of the SDK then, and ends when the
        /// server turns them off again.
        /// </summary>
        [Test]
        public void AutomaticSessionsTurnedOn_TakeTheSessionOver()
        {
            Countly cly = InitSDK();
            cly.RequestHelper._requestRepo.Clear();
            cly.Sessions.BeginSession();

            cly.BehaviorSettings.UseAnswer("{\"v\":2,\"t\":1,\"c\":{\"ast\":true}}");
            LetTimePass(5);
            cly.Sessions.EndSession();
            Tick();
            LetTimePass(6);
            cly.BehaviorSettings.UseAnswer("{\"v\":2,\"t\":2,\"c\":{}}");
            cly.Sessions.BeginSession();
            Assert.AreEqual("begin, update 5, end 6, begin", Requests());
        }

        /// <summary>
        /// A session belongs to one user. A change without merge ends the running one for the leaving user, and begins one for the
        /// next user when that needs no new consent. After a change with merge it is still the same user.
        /// </summary>
        [TestCase(false, "begin, old_device_id of merged, end 5 of merged, begin of next, end 0 of next")]
        [TestCase(true, "begin, old_device_id of merged, end 5 of merged")]
        public void ChangedUser_GetsAnotherSession(bool isConsentRequired, string requests)
        {
            Countly cly = InitSDK(config => config.SetRequiresConsent(isConsentRequired).GiveConsent(new[] { Consents.Sessions }));
            cly.RequestHelper._requestRepo.Clear();
            cly.Sessions.BeginSession();
            LetTimePass(5);
            _ = cly.Device.ChangeDeviceIdWithMerge("merged");
            _ = cly.Device.ChangeDeviceIdWithoutMerge("next");
            cly.Sessions.EndSession();
            _ = cly.Device.ChangeDeviceIdWithoutMerge("last");
            Assert.AreEqual(requests, Requests());
        }

        /// <summary>
        /// Calls from another thread keep their order, and the session has the metrics that only the main thread can read.
        /// </summary>
        [UnityTest]
        public IEnumerator CallsFromAnotherThread_KeepTheirOrder()
        {
            Countly cly = InitSDK();
            cly.RequestHelper._requestRepo.Clear();
            yield return Task.Factory.StartNew(() => {
                cly.Sessions.BeginSession();
                cly.Sessions.EndSession();
                cly.Sessions.BeginSession();
            }, TaskCreationOptions.LongRunning).AsCoroutine();
            yield return TestUtility.Until(() => Queued().Length == 3, "three requests");
            Assert.AreEqual("begin, end 0, begin", Requests());
            StringAssert.Contains("_resolution", Queued()[2]["metrics"]);
        }

        /// <summary>
        /// Calls before init are ignored, and a warning tells why.
        /// </summary>
        [Test]
        public void CallsBeforeInit_AreIgnored()
        {
            for (int call = 0; call < 3; call++) {
                LogAssert.Expect(LogType.Warning, new Regex("Init\\(\\) has to be called first"));
            }
            Countly.Instance.Sessions.BeginSession();
            Countly.Instance.Sessions.UpdateSession();
            Countly.Instance.Sessions.EndSession();
            InitSDK();
            Assert.IsEmpty(Queued());
            Assert.AreEqual("{}", Codes());
        }

        [SetUp]
        [TearDown]
        public void Cleanup()
        {
            TestUtility.TestCleanup();
        }
    }
}
