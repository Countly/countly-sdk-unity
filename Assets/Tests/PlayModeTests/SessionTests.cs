using System.Collections.Generic;
using NUnit.Framework;
using Plugins.CountlySDK.Models;
using Plugins.CountlySDK;
using System.Threading.Tasks;
using System.Collections.Specialized;
using Newtonsoft.Json.Linq;
using Plugins.CountlySDK.Enums;
using System.Collections;
using UnityEngine;
using UnityEngine.TestTools;
using System.Linq;
using System;
using System.Reflection;
using System.Threading;
using Plugins.CountlySDK.Helpers;
using Plugins.CountlySDK.Services;

namespace Assets.Tests.PlayModeTests
{
    public class SessionTests
    {
        /// <summary>
        /// Assert session request.
        /// </summary>
        /// <param name="collection"> collection of params</param>
        /// <param name="sessionKey"> session predefined key </param>
        /// <param name="deviceId"> device id </param>
        private void AssertSessionRequest(NameValueCollection collection, string sessionKey, double? duration = null, bool hasMetrics = false)
        {
            if (sessionKey != null) {
                Assert.AreEqual("1", collection.Get(sessionKey));
            }

            if (duration != null) {
                Assert.GreaterOrEqual(duration, Convert.ToDouble(collection.Get("session_duration")));

            }

            if (hasMetrics) {
                Assert.IsNotNull(collection.Get("metrics"));
            } else {
                Assert.IsNull(collection.Get("metrics"));
            }
        }

        private void AssertLocation(NameValueCollection collection, string gpsCoord, string city, string ipAddress, string countryCode)
        {
            Assert.AreEqual(ipAddress, collection.Get("ip_address"));
            Assert.AreEqual(countryCode, collection.Get("country_code"));
            Assert.AreEqual(city, collection.Get("city"));
            Assert.AreEqual(gpsCoord, collection.Get("location"));
        }

        /// <summary>
        /// It checks the working of session service if no 'Session' consent is given.
        /// </summary>
        [UnityTest]
        public IEnumerator SessionConsent()
        {
            Countly.Instance.Init(TestUtility.CreateBaseConfigConsent(null));
            Countly.Instance.CrashReports._requestCountlyHelper._requestRepo.Clear();
            Assert.IsNotNull(Countly.Instance.Session);
            Assert.AreEqual(0, Countly.Instance.Session._requestCountlyHelper._requestRepo.Count);

            yield return Countly.Instance.Session.BeginSessionAsync().AsCoroutine();
            Assert.AreEqual(0, Countly.Instance.CrashReports._requestCountlyHelper._requestRepo.Count);

            yield return Countly.Instance.Session.ExtendSessionAsync().AsCoroutine();
            Assert.AreEqual(0, Countly.Instance.CrashReports._requestCountlyHelper._requestRepo.Count);

            yield return Countly.Instance.Session.EndSessionAsync().AsCoroutine();
            Assert.AreEqual(0, Countly.Instance.CrashReports._requestCountlyHelper._requestRepo.Count);
        }

        /// <summary>
        /// It validates the functionality of 'BeginSessionAsync'.
        /// </summary>
        [Test]
        public void SessionBegin_Default()
        {
            Countly.Instance.Init(TestUtility.CreateBaseConfig());
            Assert.IsNotNull(Countly.Instance.Session);
            Assert.AreEqual(1, Countly.Instance.Session._requestCountlyHelper._requestRepo.Count);

            CountlyRequestModel requestModel = Countly.Instance.Session._requestCountlyHelper._requestRepo.Dequeue();
            NameValueCollection collection = CountlyUtils.ParseQueryString(requestModel.RequestData);

            AssertSessionRequest(collection, "begin_session", hasMetrics: true);
        }


        /// <summary>
        /// It validates the functionality of 'BeginSessionAsync' with auto user props saving
        /// </summary>
        [Test]
        public void SessionBegin_UserPropsSave()
        {
            CountlyConfiguration config = TestUtility.CreateBaseConfig();
            config.DisableAutomaticSessionTracking();
            Countly.Instance.Init(config);

            Countly cly = Countly.Instance;
            cly.UserProfile.SetProperty("a12345", "My Property");
            _ = cly.Session.BeginSessionAsync();

            TestUtility.ValidateRQEQSize(cly, 2, 0);

            CountlyRequestModel up1 = Countly.Instance.Session._requestCountlyHelper._requestRepo.Dequeue();
            NameValueCollection collection1 = CountlyUtils.ParseQueryString(up1.RequestData);
            Assert.AreEqual("{\"custom\":{\"a12345\":\"My Property\"}}", collection1.Get("user_details"));

            CountlyRequestModel requestModel = Countly.Instance.Session._requestCountlyHelper._requestRepo.Dequeue();
            NameValueCollection collection = CountlyUtils.ParseQueryString(requestModel.RequestData);

            AssertSessionRequest(collection, "begin_session", hasMetrics: true);
        }

        /// <summary>
        /// It validates the functionality of 'BeginSessionAsync' with auto user props saving reversed
        /// </summary>
        [Test]
        public void SessionBegin_UserPropsSave_Reversed()
        {
            CountlyConfiguration config = TestUtility.CreateBaseConfig();
            config.DisableAutomaticSessionTracking();
            config.DisableAutoSendUserPropertiesOnSessions();
            Countly.Instance.Init(config);

            Countly cly = Countly.Instance;
            cly.UserProfile.SetProperty("a12345", "My Property");
            _ = cly.Session.BeginSessionAsync();

            TestUtility.ValidateRQEQSize(cly, 1, 0);
            
            CountlyRequestModel requestModel = Countly.Instance.Session._requestCountlyHelper._requestRepo.Dequeue();
            NameValueCollection collection = CountlyUtils.ParseQueryString(requestModel.RequestData);

            AssertSessionRequest(collection, "begin_session", hasMetrics: true);
        }

        /// <summary>
        /// It validates the functionality of 'BeginSessionAsync' with location values.
        /// </summary>
        [Test]
        public void SessionBegin_WithLocation()
        {
            CountlyConfiguration configuration = TestUtility.CreateBaseConfig();
            configuration.SetLocation("PK", "Lahore", "10.0,10.0", "192.168.100.51");
            Countly.Instance.Init(configuration);
            Assert.IsNotNull(Countly.Instance.Session);
            Assert.AreEqual(1, Countly.Instance.Session._requestCountlyHelper._requestRepo.Count);

            CountlyRequestModel requestModel = Countly.Instance.Session._requestCountlyHelper._requestRepo.Dequeue();

            NameValueCollection collection = CountlyUtils.ParseQueryString(requestModel.RequestData);
            AssertLocation(collection, "10.0,10.0", "Lahore", "192.168.100.51", "PK");
            AssertSessionRequest(collection, "begin_session", hasMetrics: true);
        }

        /// <summary>
        /// It validates the functionality of 'BeginSessionAsync' with location disable.
        /// </summary>
        [Test]
        public void SessionBegin_WithLocationDisable()
        {
            CountlyConfiguration configuration = TestUtility.CreateBaseConfig();
            configuration.DisableLocation();
            Countly.Instance.Init(configuration);
            Assert.IsNotNull(Countly.Instance.Session);
            Assert.AreEqual(1, Countly.Instance.Session._requestCountlyHelper._requestRepo.Count);

            CountlyRequestModel requestModel = Countly.Instance.Session._requestCountlyHelper._requestRepo.Dequeue();

            NameValueCollection collection = CountlyUtils.ParseQueryString(requestModel.RequestData);
            Assert.AreEqual(string.Empty, collection.Get("location"));
            AssertSessionRequest(collection, "begin_session", hasMetrics: true);
        }

        /// <summary>
        /// It validates the functionality of 'BeginSessionAsync' when session consent is given after init.
        /// </summary>
        [Test]
        public void SessionBegin_ConsentGivenAfterInit()
        {
            Countly.Instance.Init(TestUtility.CreateBaseConfigConsent(null));
            Assert.IsNotNull(Countly.Instance.Session);
            Assert.AreEqual(2, Countly.Instance.Session._requestCountlyHelper._requestRepo.Count);
            Countly.Instance.Session._requestCountlyHelper._requestRepo.Clear();

            Countly.Instance.Consents.GiveConsent(new Consents[] { Consents.Sessions });
            //RQ will have consent change request and session begin request
            Assert.AreEqual(2, Countly.Instance.Session._requestCountlyHelper._requestRepo.Count);
            Countly.Instance.Session._requestCountlyHelper._requestRepo.Dequeue(); // Remove consent Request
            CountlyRequestModel requestModel = Countly.Instance.Session._requestCountlyHelper._requestRepo.Dequeue();

            NameValueCollection collection = CountlyUtils.ParseQueryString(requestModel.RequestData);
            AssertSessionRequest(collection, "begin_session", hasMetrics: true);
        }

        /// <summary>
        /// It validates the working of session service when automatic session tracking is disabled.
        /// </summary>
        [Test]
        public void SessionService_WithDisableTracking()
        {
            CountlyConfiguration configuration = TestUtility.CreateBaseConfig();
            configuration.DisableAutomaticSessionTracking();
            Countly.Instance.Init(configuration);
            Assert.IsNotNull(Countly.Instance.Session);
            Assert.AreEqual(0, Countly.Instance.Session._requestCountlyHelper._requestRepo.Count);
        }

        /// <summary>
        /// It validates if 'BeginSessionAsync' does call when session consent is given after init and automatic session tracking is disabled.
        /// </summary>
        [Test]
        public void SessionBegin_ConsentGivenAfterInitWithDisableTracking()
        {
            CountlyConfiguration configuration = TestUtility.CreateBaseConfigConsent(null);
            configuration.DisableAutomaticSessionTracking();
            Countly.Instance.Init(configuration);
            Assert.IsNotNull(Countly.Instance.Session);
            Assert.AreEqual(2, Countly.Instance.Session._requestCountlyHelper._requestRepo.Count);
            Countly.Instance.Session._requestCountlyHelper._requestRepo.Clear();

            Countly.Instance.Consents.GiveConsent(new Consents[] { Consents.Sessions });
            //RQ will have consent change request
            Assert.AreEqual(1, Countly.Instance.Session._requestCountlyHelper._requestRepo.Count);
        }

        /// <summary>
        /// It validates if 'BeginSessionAsync' does call when session consent is given after init and session had begun before.
        /// </summary>
        [Test]
        public void SessionBegin_ConsentGivenAfterSessionBegin()
        {
            Countly.Instance.Init(TestUtility.CreateBaseConfigConsent(null));
            Assert.IsNotNull(Countly.Instance.Session);
            // RQ will have empty location request and consent reqeust
            Assert.AreEqual(2, Countly.Instance.Session._requestCountlyHelper._requestRepo.Count);
            Countly.Instance.Session._requestCountlyHelper._requestRepo.Clear();

            Countly.Instance.Consents.GiveConsent(new Consents[] { Consents.Sessions });
            // RQ will have Consent change request and Session begin request
            Assert.AreEqual(2, Countly.Instance.Session._requestCountlyHelper._requestRepo.Count);
            Countly.Instance.Session._requestCountlyHelper._requestRepo.Clear();

            Countly.Instance.Consents.RemoveConsent(new Consents[] { Consents.Sessions });
            //RQ will have session end request and consent change request
            Assert.AreEqual(2, Countly.Instance.Session._requestCountlyHelper._requestRepo.Count);

            Countly.Instance.Session._requestCountlyHelper._requestRepo.Clear();
            // RQ will have Consent change request and Session begin request
            Countly.Instance.Consents.GiveConsent(new Consents[] { Consents.Sessions });
            Assert.AreEqual(2, Countly.Instance.Session._requestCountlyHelper._requestRepo.Count);
        }

        /// <summary>
        /// Removing the 'Sessions' consent while a session is running ends that session.
        /// Exactly one 'end_session' request with the session duration is queued, before the consent request
        /// that carries the removed consent, and the session is no longer extended afterwards.
        /// </summary>
        [Test]
        public void SessionEnd_SessionsConsentRemoved()
        {
            Countly.Instance.Init(TestUtility.CreateBaseConfigConsent(new Consents[] { Consents.Sessions }));
            Countly cly = Countly.Instance;
            Assert.IsTrue(cly.Session.IsSessionInitiated);
            cly.RequestHelper._requestRepo.Clear();
            cly.Session._reportedUntil -= TimeSpan.FromSeconds(2);

            cly.Consents.RemoveConsent(new Consents[] { Consents.Sessions });

            Assert.IsFalse(cly.Session.IsSessionInitiated);
            TestUtility.ValidateRQEQSize(cly, 2, 0);

            NameValueCollection endSession = CountlyUtils.ParseQueryString(cly.RequestHelper._requestRepo.Dequeue().RequestData);
            AssertSessionRequest(endSession, "end_session");
            Assert.AreEqual("2", endSession.Get("session_duration"));
            Assert.IsNull(endSession.Get("consent"));

            NameValueCollection consent = CountlyUtils.ParseQueryString(cly.RequestHelper._requestRepo.Dequeue().RequestData);
            Assert.IsNull(consent.Get("end_session"));
            Assert.IsFalse(JObject.Parse(consent.Get("consent")).Value<bool>("sessions"));
        }

        /// <summary>
        /// Removing the 'Sessions' consent with an empty queue sends both the end of the session and the consent request
        /// right away. The second one is queued while the first one is still on its way to the server.
        /// </summary>
        [UnityTest]
        public IEnumerator SessionEnd_SessionsConsentRemoved_SentAtOnce()
        {
            using (MockServer server = new MockServer()) {
                CountlyConfiguration configuration = new CountlyConfiguration("app_key", server.Url).SetDeviceId("device_id").DisableHealthCheck().DisableSDKBehaviorSettingsUpdates();
                configuration.SetRequiresConsent(true);
                configuration.GiveConsent(new Consents[] { Consents.Sessions });
                Countly.Instance.Init(configuration);
                Countly cly = Countly.Instance;

                yield return WaitUntilSent(cly);
                int sentAtInit = server.Count;

                cly.Consents.RemoveConsent(new Consents[] { Consents.Sessions });
                yield return WaitUntilSent(cly);

                List<NameValueCollection> sent = server.Requests().Skip(sentAtInit).ToList();
                Assert.AreEqual(2, sent.Count);
                AssertSessionRequest(sent[0], "end_session");
                Assert.IsFalse(JObject.Parse(sent[1].Get("consent")).Value<bool>("sessions"));
            }
        }

        /// <summary>
        /// Giving the 'Sessions' consent begins the session at once, also while the server has not answered yet.
        /// Removing and giving it again in the meantime ends that session and begins another one.
        /// </summary>
        [UnityTest]
        public IEnumerator SessionBegin_SessionsConsentGiven_ServerIsSlow()
        {
            using (MockServer server = new MockServer()) {
                CountlyConfiguration configuration = new CountlyConfiguration("app_key", server.Url).SetDeviceId("device_id").DisableHealthCheck().DisableSDKBehaviorSettingsUpdates();
                configuration.SetRequiresConsent(true);
                Countly.Instance.Init(configuration);
                Countly cly = Countly.Instance;
                yield return WaitUntilSent(cly);
                int sentAtInit = server.Count;

                server.Hold();
                cly.Consents.GiveConsent(new Consents[] { Consents.Sessions });
                Assert.IsTrue(cly.Session.IsSessionInitiated);
                cly.Consents.RemoveConsent(new Consents[] { Consents.Sessions });
                Assert.IsFalse(cly.Session.IsSessionInitiated);
                cly.Consents.GiveConsent(new Consents[] { Consents.Sessions });
                Assert.IsTrue(cly.Session.IsSessionInitiated);
                server.Release();
                yield return WaitUntilSent(cly);

                string[] sent = server.Requests().Skip(sentAtInit)
                    .Select(r => r.Get("begin_session") != null ? "begin" : r.Get("end_session") != null ? "end" : r.Get("consent") != null ? "consent" : "other").ToArray();
                Assert.AreEqual(new[] { "consent", "begin", "end", "consent", "consent", "begin" }, sent);
            }
        }

        /// <summary>
        /// Waits until the server accepted every queued request. The time is well under the 60 seconds of the session timer,
        /// which sends the queue too.
        /// </summary>
        private IEnumerator WaitUntilSent(Countly cly)
        {
            float end = Time.realtimeSinceStartup + 20f;
            while (cly.RequestHelper._requestRepo.Count > 0 && Time.realtimeSinceStartup < end) {
                yield return null;
            }
            Assert.AreEqual(0, cly.RequestHelper._requestRepo.Count, "requests that were not sent");
        }

        /// <summary>
        /// Removing the 'Sessions' consent while no session is running sends only the consent request.
        /// </summary>
        [Test]
        public void SessionEnd_SessionsConsentRemoved_NoSession()
        {
            CountlyConfiguration configuration = TestUtility.CreateBaseConfigConsent(new Consents[] { Consents.Sessions });
            configuration.DisableAutomaticSessionTracking();
            Countly.Instance.Init(configuration);
            Countly cly = Countly.Instance;
            Assert.IsFalse(cly.Session.IsSessionInitiated);
            cly.RequestHelper._requestRepo.Clear();

            cly.Consents.RemoveConsent(new Consents[] { Consents.Sessions });

            TestUtility.ValidateRQEQSize(cly, 1, 0);
            NameValueCollection consent = CountlyUtils.ParseQueryString(cly.RequestHelper._requestRepo.Dequeue().RequestData);
            Assert.IsNull(consent.Get("end_session"));
            Assert.IsFalse(JObject.Parse(consent.Get("consent")).Value<bool>("sessions"));
        }

        /// <summary>
        /// Giving the 'Sessions' consent again after it was removed begins a new session,
        /// after the consent request.
        /// </summary>
        [Test]
        public void SessionBegin_SessionsConsentGivenAgain()
        {
            Countly.Instance.Init(TestUtility.CreateBaseConfigConsent(new Consents[] { Consents.Sessions }));
            Countly cly = Countly.Instance;
            cly.Consents.RemoveConsent(new Consents[] { Consents.Sessions });
            Assert.IsFalse(cly.Session.IsSessionInitiated);
            cly.RequestHelper._requestRepo.Clear();

            cly.Consents.GiveConsent(new Consents[] { Consents.Sessions });

            Assert.IsTrue(cly.Session.IsSessionInitiated);
            TestUtility.ValidateRQEQSize(cly, 2, 0);

            NameValueCollection consent = CountlyUtils.ParseQueryString(cly.RequestHelper._requestRepo.Dequeue().RequestData);
            Assert.IsTrue(JObject.Parse(consent.Get("consent")).Value<bool>("sessions"));

            NameValueCollection beginSession = CountlyUtils.ParseQueryString(cly.RequestHelper._requestRepo.Dequeue().RequestData);
            AssertSessionRequest(beginSession, "begin_session", hasMetrics: true);
        }

        /// <summary>
        /// It validates the request of 'ExtendSessionAsync'.
        /// </summary>
        [UnityTest]
        public IEnumerator SessionExtend()
        {
            System.DateTime sessionStartTime = System.DateTime.Now;

            Countly.Instance.Init(TestUtility.CreateBaseConfig());
            Assert.IsNotNull(Countly.Instance.Session);
            Assert.AreEqual(1, Countly.Instance.Session._requestCountlyHelper._requestRepo.Count);

            CountlyRequestModel requestModel = Countly.Instance.Session._requestCountlyHelper._requestRepo.Dequeue();

            NameValueCollection collection = CountlyUtils.ParseQueryString(requestModel.RequestData);
            AssertSessionRequest(collection, "begin_session", hasMetrics: true);

            System.DateTime startTime = System.DateTime.UtcNow;
            do {
                yield return null;
            }
            while ((System.DateTime.UtcNow - startTime).TotalSeconds < 2.0);

            Countly.Instance.Session.ExtendSessionAsync();
            double duration = (System.DateTime.Now - sessionStartTime).TotalSeconds;

            startTime = System.DateTime.UtcNow;
            do {
                yield return null;
            }
            while ((System.DateTime.UtcNow - startTime).TotalSeconds < 0.4);

            Assert.AreEqual(1, Countly.Instance.Session._requestCountlyHelper._requestRepo.Count);

            requestModel = Countly.Instance.Session._requestCountlyHelper._requestRepo.Dequeue();

            collection = CountlyUtils.ParseQueryString(requestModel.RequestData);
            AssertSessionRequest(collection, null, duration);
        }

        /// <summary>
        /// It validates the request of 'EndSessionAsync'.
        /// </summary>
        [UnityTest]
        public IEnumerator SessionEnd()
        {
            System.DateTime sessionStartTime = System.DateTime.Now;

            Countly.Instance.Init(TestUtility.CreateBaseConfig());
            Assert.IsNotNull(Countly.Instance.Session);
            Assert.AreEqual(1, Countly.Instance.Session._requestCountlyHelper._requestRepo.Count);
            Countly.Instance.Session._requestCountlyHelper._requestRepo.Clear();

            System.DateTime startTime = System.DateTime.UtcNow;
            do {
                yield return null;
            }
            while ((System.DateTime.UtcNow - startTime).TotalSeconds < 2.0);

            Countly.Instance.Session.EndSessionAsync();

            double duration = (System.DateTime.Now - sessionStartTime).TotalSeconds;

            startTime = System.DateTime.UtcNow;
            do {
                yield return null;
            }
            while ((System.DateTime.UtcNow - startTime).TotalSeconds < 0.4);

            Assert.AreEqual(1, Countly.Instance.Session._requestCountlyHelper._requestRepo.Count);

            CountlyRequestModel requestModel = Countly.Instance.Session._requestCountlyHelper._requestRepo.Dequeue();

            NameValueCollection collection = CountlyUtils.ParseQueryString(requestModel.RequestData);
            AssertSessionRequest(collection, "end_session", duration);
        }

        /// <summary>
        /// A desktop app gets no pause before it closes. The session ends then, and its request is there for the next start:
        /// after the events of the session, and before the next session.
        /// </summary>
        [Test]
        public void ApplicationQuit_EndsTheSession()
        {
            Countly cly = Countly.Instance;
            cly.Init(TestUtility.CreateBaseConfig());
            cly.RequestHelper._requestRepo.Clear();
            _ = cly.Events.RecordEventAsync("last_event");
            cly.Session._reportedUntil -= TimeSpan.FromSeconds(7);

            NameValueCollection[] requests = QuitAndRestart(cly);

            Assert.AreEqual(3, requests.Length);
            StringAssert.Contains("last_event", requests[0]["events"]);
            Assert.AreEqual("1", requests[1]["end_session"]);
            Assert.AreEqual("7", requests[1]["session_duration"]);
            Assert.AreEqual("1", requests[2]["begin_session"]);
        }

        /// <summary>
        /// The user can change while the app is paused, for example with an answer of the game's server. The next user gets a
        /// session when the app is back.
        /// </summary>
        [Test]
        public void ChangedUserWhilePaused_BeginsTheSessionLater()
        {
            Countly cly = Countly.Instance;
            cly.Init(TestUtility.CreateBaseConfig());
            cly.SendMessage("OnApplicationPause", true);
            cly.RequestHelper._requestRepo.Clear();

            _ = cly.Device.ChangeDeviceIdWithoutMerge("next");
            Assert.AreEqual(0, cly.RequestHelper._requestRepo.Count);

            cly.SendMessage("OnApplicationPause", false);
            NameValueCollection request = CountlyUtils.ParseQueryString(cly.RequestHelper._requestRepo.Dequeue().RequestData);
            Assert.AreEqual("1", request["begin_session"]);
            Assert.AreEqual("next", request["device_id"]);
        }

        /// <summary>
        /// A mobile app is paused before it closes, which already ends the session.
        /// </summary>
        [Test]
        public void ApplicationQuit_AfterAPauseEndsNoSession()
        {
            Countly cly = Countly.Instance;
            cly.Init(TestUtility.CreateBaseConfig());

            cly.SendMessage("OnApplicationPause", true);
            NameValueCollection[] requests = QuitAndRestart(cly);

            Assert.AreEqual(1, requests.Count(r => r["end_session"] == "1"));
        }

        /// <summary>
        /// The answer to a request cannot be stored after the database closed, so the next start would send the same request once
        /// more. What is left when the app closes goes out at the next start only.
        /// </summary>
        [UnityTest]
        public IEnumerator ApplicationQuit_LeavesTheRestToTheNextStart()
        {
            using (MockServer server = new MockServer()) {
                Countly cly = Countly.Instance;
                cly.Init(new CountlyConfiguration("app_key", server.Url).SetDeviceId("alice").DisableHealthCheck().DisableSDKBehaviorSettingsUpdates());
                yield return UntilReceived(server, 1);
                _ = cly.Events.RecordEventAsync("last_event");

                cly.SendMessage("OnApplicationQuit");
                yield return new UnityEngine.WaitForSecondsRealtime(0.5f);
                Assert.AreEqual(1, server.Count);

                UnityEngine.Object.DestroyImmediate(cly);
                Countly.Instance.Init(new CountlyConfiguration("app_key", server.Url).SetDeviceId("alice").DisableHealthCheck().DisableSDKBehaviorSettingsUpdates());
                yield return UntilReceived(server, 4);
                string[] kinds = { "begin_session", "events", "end_session" };
                Assert.AreEqual(new[] { "begin_session", "events", "end_session", "begin_session" }, server.Requests().Select(r => kinds.First(k => r[k] != null)).ToArray());
            }
        }

        /// <summary>
        /// The first answer can take long, or never come. The session goes on meanwhile.
        /// </summary>
        [UnityTest]
        public IEnumerator SessionTimer_DoesNotWaitForTheFirstAnswer()
        {
            using (MockServer server = new MockServer()) {
                server.Hold();
                Countly cly = Countly.Instance;
                cly.Init(new CountlyConfiguration("app_key", server.Url).SetDeviceId("alice").SetUpdateSessionTimerDelay(1).DisableHealthCheck().DisableSDKBehaviorSettingsUpdates());

                yield return new UnityEngine.WaitForSecondsRealtime(2.5f);

                Assert.IsTrue(cly.RequestHelper._requestRepo.Models.Any(r => r.RequestData.Contains("&session_duration=")));
            }
        }

        /// <summary>
        /// Waits until the server has a number of requests and the SDK has its answers.
        /// </summary>
        private IEnumerator UntilReceived(MockServer server, int count)
        {
            DateTime timeout = DateTime.UtcNow.AddSeconds(20);
            while ((server.Count < count || Countly.Instance.RequestHelper._requestRepo.Count > 0) && DateTime.UtcNow < timeout) {
                yield return null;
            }
        }

        /// <summary>
        /// Another thread can use the SDK while the app closes. The end of the session waits for that call, as both change the
        /// queues.
        /// </summary>
        [Test]
        public void ApplicationQuit_WaitsForACallOnAnotherThread()
        {
            Countly cly = Countly.Instance;
            cly.Init(TestUtility.CreateBaseConfig());
            cly.RequestHelper._requestRepo.Clear();
            ManualResetEventSlim locked = new ManualResetEventSlim();

            Task<int> call = Task.Factory.StartNew(() => {
                lock (cly.lockObj) {
                    locked.Set();
                    SpinWait.SpinUntil(() => cly.RequestHelper._requestRepo.Count > 0, 1000);
                    return cly.RequestHelper._requestRepo.Count;
                }
            }, TaskCreationOptions.LongRunning);
            locked.Wait();
            NameValueCollection[] requests = QuitAndRestart(cly);

            Assert.AreEqual(0, call.Result);
            Assert.AreEqual("1", requests[0]["end_session"]);
        }

        /// <summary>
        /// The timer runs on a thread of its own, so it would go on after the SDK object is gone.
        /// </summary>
        [Test]
        public void DestroyedSDK_StopsItsTimer()
        {
            Countly cly = Countly.Instance;
            CountlyConfiguration config = TestUtility.CreateBaseConfig();
            config.DisableAutomaticSessionTracking();
            cly.Init(config);
            System.Timers.Timer timer = cly.Session._sessionTimer;
            Assert.IsTrue(timer.Enabled);

            cly.CloseDBConnection();
            UnityEngine.Object.DestroyImmediate(cly);

            Assert.IsFalse(timer.Enabled);
        }

        /// <summary>
        /// Closes the app and starts it again.
        /// </summary>
        /// <returns>the request queue after the start</returns>
        private NameValueCollection[] QuitAndRestart(Countly cly)
        {
            cly.SendMessage("OnApplicationQuit");
            UnityEngine.Object.DestroyImmediate(cly);
            Countly.Instance.Init(TestUtility.CreateBaseConfig());
            return Countly.Instance.RequestHelper._requestRepo.Models.Select(r => CountlyUtils.ParseQueryString(r.RequestData)).ToArray();
        }

        /// <summary>
        /// WebGL builds have a coroutine instead of a timer. It goes on while no session is running, for example with manual
        /// sessions or after a pause, and sends the recorded events each time.
        /// </summary>
        [UnityTest]
        public IEnumerator WebGLTimer_GoesOnWithoutASession()
        {
            yield return WebGLTimerSendsEachInterval();
        }

        /// <summary>
        /// An app can stop the game time on its pause menu. The coroutine counts the real time.
        /// </summary>
        [UnityTest]
        public IEnumerator WebGLTimer_GoesOnWhileTheGameTimeStands()
        {
            UnityEngine.Time.timeScale = 0;
            yield return WebGLTimerSendsEachInterval();
        }

        /// <summary>
        /// Runs the coroutine of WebGL builds in place of the timer, and waits for the request of an event in three intervals.
        /// </summary>
        private IEnumerator WebGLTimerSendsEachInterval()
        {
            CountlyConfiguration config = TestUtility.CreateBaseConfig().SetUpdateSessionTimerDelay(1);
            config.DisableAutomaticSessionTracking();
            Countly cly = Countly.Instance;
            cly.Init(config);
            cly.RequestHelper._requestRepo.Clear();
            cly.Session._sessionTimer.Stop();
            MethodInfo coroutine = typeof(SessionCountlyService).GetMethod("SessionTimerCoroutine", BindingFlags.NonPublic | BindingFlags.Instance);
            cly.StartCoroutine((IEnumerator)coroutine.Invoke(cly.Session, null));

            for (int interval = 1; interval <= 3; interval++) {
                _ = cly.Events.RecordEventAsync("event_" + interval);
                DateTime timeout = DateTime.UtcNow.AddSeconds(5);
                while (cly.RequestHelper._requestRepo.Count < interval && DateTime.UtcNow < timeout) {
                    yield return null;
                }
                Assert.AreEqual(interval, cly.RequestHelper._requestRepo.Count);
            }
        }

        // Validates the accuracy of the metrics within a request
        // Parses the metrics within the request and compares with 'MetricHelper' in configuration object
        // Metrics within the parsed object should be equal to the expected values.
        [Test]
        public void SessionMetrics()
        {
            CountlyConfiguration config = TestUtility.CreateBaseConfig();
            Countly.Instance.Init(config);
            Assert.IsNotNull(Countly.Instance.Session);
            Assert.AreEqual(1, Countly.Instance.Session._requestCountlyHelper._requestRepo.Count);

            CountlyRequestModel requestModel = Countly.Instance.Session._requestCountlyHelper._requestRepo.Dequeue();

            string[] kvp = requestModel.RequestData.Split('&');
            string metricsKeyValue = kvp.FirstOrDefault(kv => kv.StartsWith("metrics="));
            string metricsJsonString = Uri.UnescapeDataString(metricsKeyValue.Substring("metrics=".Length));

            JObject metricsObject = JObject.Parse(metricsJsonString);

            Assert.AreEqual(metricsObject["_os"].ToString(), config.metricHelper.OS);
            Assert.AreEqual(metricsObject["_os_version"].ToString(), config.metricHelper.OSVersion);
            Assert.AreEqual(metricsObject["_device"].ToString(), config.metricHelper.Device);
            Assert.AreEqual(metricsObject["_resolution"].ToString(), config.metricHelper.Resolution);
            Assert.AreEqual(metricsObject["_app_version"].ToString(), config.metricHelper.AppVersion);
            Assert.AreEqual(metricsObject["_density"].ToString(), config.metricHelper.Density);
            Assert.AreEqual(metricsObject["_locale"].ToString(), config.metricHelper.Locale);
        }

        // Validates the metric override and custom metric functionalities
        // Overrides metrics in configuration object and compares them with metrics within the request
        // Metrics within configuration object should be equal to parsed session metrics and overridden ones
        [Test]
        public void SessionMetricOverride()
        {
            CountlyConfiguration config = TestUtility.CreateBaseConfig();
            Dictionary<string, string> overrides = new Dictionary<string, string>
            {
                { "_os", "New OS" },
                { "_os_version", "First One" },
                { "_device", "Smart Fridge"},
                { "_resolution", "1080p"},
                { "_app_version","0" },
                { "_density", "High"},
                { "_locale", "한국인"},
                { "UserMetric", "user metric"}
            };
            config.SetMetricOverride(overrides);

            Countly.Instance.Init(config);
            Assert.IsNotNull(Countly.Instance.Session);
            Assert.AreEqual(1, Countly.Instance.Session._requestCountlyHelper._requestRepo.Count);

            CountlyRequestModel requestModel = Countly.Instance.Session._requestCountlyHelper._requestRepo.Dequeue();
            string[] kvp = requestModel.RequestData.Split('&');
            string metricsKeyValue = kvp.FirstOrDefault(kv => kv.StartsWith("metrics="));
            string metricsJsonString = Uri.UnescapeDataString(metricsKeyValue.Substring("metrics=".Length));
            JObject metricsObject = JObject.Parse(metricsJsonString);

            Dictionary<string, object> configMetrics = Converter.ConvertJsonToDictionary(config.metricHelper.buildMetricJSON(), null);

            Assert.AreEqual(metricsObject["_os"].ToString(), configMetrics["_os"], "New OS");
            Assert.AreEqual(metricsObject["_os_version"].ToString(), configMetrics["_os_version"], "First One");
            Assert.AreEqual(metricsObject["_device"].ToString(), configMetrics["_device"], "Smart Fridge");
            Assert.AreEqual(metricsObject["_resolution"].ToString(), configMetrics["_resolution"], "1080p");
            Assert.AreEqual(metricsObject["_app_version"].ToString(), configMetrics["_app_version"], "0");
            Assert.AreEqual(metricsObject["_density"].ToString(), configMetrics["_density"], "High");
            Assert.AreEqual(metricsObject["_locale"].ToString(), configMetrics["_locale"], "한국인");
            Assert.AreEqual(metricsObject["UserMetric"].ToString(), configMetrics["UserMetric"], "user metric");
        }

        [SetUp]
        [TearDown]
        public void End()
        {
            UnityEngine.Time.timeScale = 1;
            TestUtility.TestCleanup();
        }
    }
}
