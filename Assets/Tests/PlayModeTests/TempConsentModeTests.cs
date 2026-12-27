using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.IO;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using iBoxDB.LocalServer;
using Newtonsoft.Json.Linq;
using Notifications;
using NUnit.Framework;
using Plugins.CountlySDK;
using Plugins.CountlySDK.Enums;
using Plugins.CountlySDK.Helpers;
using Plugins.CountlySDK.Models;
using Plugins.CountlySDK.Persistance.Entities;
using Plugins.CountlySDK.Services;
using Plugins.iBoxDB;
using UnityEngine;
using UnityEngine.TestTools;
// Newer Unity versions have a TestMode in UnityEngine.TestTools too.
using TestMode = Plugins.CountlySDK.Enums.TestMode;

namespace Assets.Tests.PlayModeTests
{
    /// <summary>
    /// "EnableTempConsentMode": what the SDK does until the user decides about the consent, and what each decision does with it.
    /// The tests look at the requests that a server gets, and at everything the device has stored.
    /// <para>
    /// A request has a short name here: "begin", "crash broken_shop" with its message, "events[+Shop start, opened_the_shop]"
    /// with "+" for the start of a view, " start" for the first one of a session and "-" for its end, "consent given" and so on.
    /// </para>
    /// </summary>
    public class TempConsentModeTests
    {
        // With this address every request fails at once, so it stays in the database. Nothing leaves the computer
        private const string NoServer = "no-server";
        private const string EndOfTheLine = "/end-of-the-line";
        private static readonly Consents[] AllConsents = Enum.GetValues(typeof(Consents)).Cast<Consents>().ToArray();

        // What "Visit" records, and the words in it that only the user of the visit can have brought in
        private static readonly string[] VisitRequests = { "begin", "events[+Shop start, opened_the_shop]", "user", "crash broken_shop", "location Izmir" };
        private static readonly string[] WordsOfTheVisit = { "Shop", "opened_the_shop", "Ada", "broken_shop", "Izmir" };

        private MockServer _server;
        private int _checkedRequests;
        private string _folder;

        private static Countly Cly => Countly.Instance;

        #region No decision is missing
        /// <summary>
        /// The option is off by default, and its method chains like the others.
        /// </summary>
        [Test]
        public void Option_IsOffByDefault()
        {
            CountlyConfiguration config = ConsentConfig();
            Assert.IsFalse(config.IsTempConsentModeEnabled);
            Assert.AreSame(config, config.EnableTempConsentMode());
            Assert.IsTrue(config.IsTempConsentModeEnabled);
        }

        /// <summary>
        /// Without the option, what the app does before the consent is ignored, and the consent begins a session, as ever.
        /// </summary>
        [UnityTest]
        public IEnumerator WithoutTheOption_CallsBeforeTheConsentAreIgnored()
        {
            Start(ConsentConfig());
            Visit();
            yield return CheckSent("consent refused", "location erased");
            yield return CheckAsked("health check", "settings");

            StartNewCheck();
            GiveAll();
            Record("with_consent");
            Cly.AttemptToSendStoredRequests();
            yield return CheckSent("consent given", "begin", "events[with_consent]");
            yield return CheckAsked();
        }

        /// <summary>
        /// While no decision of the user is missing, the option changes nothing: the same calls lead to the same requests, stored
        /// values and counters of the health check. An app that asks for the consent is told the same at every moment.
        /// </summary>
        [TestCase("no consent is required")]
        [TestCase("the configuration names every feature")]
        [TestCase("the groups of the configuration name every feature")]
        public void NoDecisionIsMissing_TheOptionChangesNothing(string situation)
        {
            string without = RunWithADecision(situation, ConsentConfig(NoServer));
            string with = RunWithADecision(situation, Config(NoServer));

            StringAssert.Contains("opened_the_shop", with);
            Assert.AreEqual(without, with);
        }

        /// <summary>
        /// A test mode run records nothing, also with the option. Only the health check goes out, once the user has decided.
        /// </summary>
        [UnityTest]
        public IEnumerator TestMode_RecordsNothing()
        {
            CountlyConfiguration config = Config();
            config.EnableTestMode = true;
            Start(config);
            Visit();
            yield return CheckAsked();

            GiveAll();
            yield return CheckSent();
            yield return CheckAsked("health check");
        }
        #endregion

        #region Undecided
        /// <summary>
        /// Until the user decides, no request leaves the app, whatever the app calls and whichever timer runs. An app that asks
        /// is told that no feature has consent.
        /// </summary>
        [UnityTest]
        public IEnumerator Undecided_NoRequestLeaves()
        {
            Start(Config());
            Visit();
            UseFeaturesOfTheServer();
            OnAnotherThread(() => TestUtility.ElapseSessionTimer(Cly, 60));
            Pause();
            Resume();
            Cly.AttemptToSendStoredRequests();

            yield return CheckSent();
            yield return CheckAsked();
            CheckConsent(false);
        }

        /// <summary>
        /// Until the user decides, the device stores the device ID, and the two marks that every start leaves. There is nothing
        /// else under any key and in any table, also not when the app closes.
        /// </summary>
        [Test]
        public void Undecided_OnlyTheDeviceIdIsStored()
        {
            Start(Config(NoServer));
            Visit();
            RecordWithoutARequest();
            Cly.CrashReports.SendAutomaticCrashReport("NullReferenceException", "Shop.Update ()");
            OnAnotherThread(() => TestUtility.ElapseSessionTimer(Cly, 60));
            Pause();
            RunAFrame();
            CheckStored("alice");

            Resume();
            Quit();
            CheckStored("alice");
        }

        /// <summary>
        /// A search in the files of the SDK finds what the user did when there was a yes. After a no and without a decision it
        /// finds nothing, also not what is left of a row that was deleted again.
        /// </summary>
        [Test]
        public void Undecided_TheFilesHaveNothingOfTheVisit()
        {
            foreach (string decision in new[] { "a yes", "a no", "no decision" }) {
                EmptyTheDevice();
                Start(Config(NoServer));
                Visit();
                Pause();
                if (decision != "no decision") {
                    Decide(decision == "a yes");
                }
                Quit();

                Assert.AreEqual(decision == "a yes" ? Join(WordsOfTheVisit) : "", Join(WordsInTheFiles()), "words in the files after " + decision);
            }
        }

        /// <summary>
        /// The session timer, the way to the background and back, and the calls that send everything record as with consent.
        /// </summary>
        [UnityTest]
        public IEnumerator Undecided_TimerAndPauseAreRecorded()
        {
            Start(Config());
            Visit();
            yield return new WaitForSecondsRealtime(1.1f);
            OnAnotherThread(() => TestUtility.ElapseSessionTimer(Cly, 60));
            Pause();
            Resume();
            GiveAll();
            Cly.AttemptToSendStoredRequests();

            yield return CheckSent(VisitAnd("update", "events[-Shop]", "end", "begin", "consent given", "events[+Shop start]"));
            Assert.GreaterOrEqual(int.Parse(Sent("update").Single()["session_duration"]), 1);
        }

        /// <summary>
        /// What the configuration brings, and what an app sets once for all views, counts from the start.
        /// </summary>
        [Test]
        public void Undecided_ValuesOfTheConfigurationCount()
        {
            Start(Config(NoServer).SetLocation("DE", "Berlin", "52.5,13.4", "192.0.2.1").SetUserProperties(Values("tier", "gold")));
            Cly.Views.SetGlobalViewSegmentation(Values("theme", "dark"));
            Cly.Views.UpdateGlobalViewSegmentation(Values("size", "big"));
            Cly.Views.StartView("Shop");
            Cly.Location.DisableLocation();
            GiveAll();

            CheckStoredRequests("begin", "user", "location erased", "consent given");
            NameValueCollection begin = StoredRequests().First();
            Assert.AreEqual("DE, Berlin, 52.5,13.4, 192.0.2.1", Join(new[] { "country_code", "city", "location", "ip_address" }.Select(key => begin[key])));
            Assert.AreEqual("gold", (string)JObject.Parse(StoredRequests()[1]["user_details"])["custom"]["tier"]);
            JToken segmentation = StoredEvents().Single()["segmentation"];
            Assert.AreEqual("dark, big", $"{segmentation["theme"]}, {segmentation["size"]}");
        }

        /// <summary>
        /// The settings of the server count as ever: a feature that they turn off records nothing.
        /// </summary>
        [Test]
        public void Undecided_AFeatureTheServerTurnedOffRecordsNothing()
        {
            StoreSettings("{\"cet\":false}");
            Start(Config(NoServer));
            Visit();
            GiveAll();

            CheckStoredRequests("begin", "events[+Shop start]", "user", "crash broken_shop", "location Izmir", "consent given");
        }

        /// <summary>
        /// The older calls for views and user details record too.
        /// </summary>
        [Test]
        public void Undecided_OlderCallsAreRecorded()
        {
            CountlyConfiguration config = Config(NoServer);
            config.DisableAutomaticSessionTracking();
            Start(config);
            _ = Cly.Views.RecordOpenViewAsync("Shop");
            _ = Cly.Views.ReportActionAsync("touch", 1, 2, 3, 4);
            _ = Cly.Views.RecordCloseViewAsync("Shop");
            _ = Cly.UserDetails.SetUserDetailsAsync(new CountlyUserDetailsModel(Values("first", 1)));
            Cly.UserDetails.SetCustomUserDetails(Values("second", 2));
            Cly.UserDetails.Set("third", "3");
            GiveAll();
            _ = Cly.UserDetails.SaveAsync();

            CheckStoredRequests("user", "user", "consent given", "user");
            Assert.AreEqual("first, second, third", Join(StoredRequests().Where(r => r["user_details"] != null)
                .Select(r => ((JObject)JObject.Parse(r["user_details"])["custom"]).Properties().Single().Name)));
            CheckStoredEvents("+Shop", "[CLY]_action", "-Shop");
        }
        #endregion

        #region The user gives the consent
        /// <summary>
        /// A yes sends what the user did, in its order and with its times, as one session. The state of the consent goes behind
        /// it. The settings request and the health check, which waited, go once each.
        /// </summary>
        [UnityTest]
        public IEnumerator GiveAll_SendsTheVisitInItsOrderAndWithItsTimes()
        {
            long started = Now();
            Start(Config());
            Visit();
            yield return CheckSent();
            yield return CheckAsked();

            // The times of many calls in one millisecond run ahead of the clock
            yield return new WaitForSecondsRealtime(0.05f);
            long decided = Now();
            GiveAll();
            yield return CheckSent(VisitAnd("consent given"));
            yield return CheckAsked("health check", "settings");
            CheckConsent(true);

            long[] times = Sent().SelectMany(r => EventsOf(r).Select(e => (long)e["timestamp"]).Concat(new[] { long.Parse(r["timestamp"]) })).ToArray();
            CollectionAssert.IsOrdered(times);
            Assert.GreaterOrEqual(times.First(), started);
            Assert.Less(times[times.Length - 2], decided, "the last request before the decision");
            Assert.GreaterOrEqual(times.Last(), decided, "the state of the consent");
        }

        /// <summary>
        /// The requests of a visit before the yes are the same as the ones of a visit with consent, in every parameter.
        /// </summary>
        [Test]
        public void GiveAll_SendsWhatAVisitWithConsentSends()
        {
            CountlyConfiguration given = ConsentConfig(NoServer);
            given.GiveConsent(AllConsents);
            Start(given);
            Visit();
            string expected = Details(StoredRequests().Where(r => r["consent"] == null));

            EmptyTheDevice();
            Start(Config(NoServer));
            Visit();
            GiveAll();

            Assert.AreEqual(expected, Details(StoredRequests().Where(r => r["consent"] == null)));
        }

        /// <summary>
        /// A user who has decided at an earlier start: the app says yes right after init, and says it again later.
        /// </summary>
        [UnityTest]
        public IEnumerator GiveAll_RightAfterInit()
        {
            Start(Config());
            GiveAll();
            GiveAll();

            yield return CheckSent("begin", "consent given");
            yield return CheckAsked("health check", "settings");
        }

        /// <summary>
        /// A yes interrupts nothing. The session, the view, the timed event and the breadcrumb from before it end up in the
        /// requests after it. The server gets one begin and one end.
        /// </summary>
        [UnityTest]
        public IEnumerator GiveAll_WhatRunsGoesOn()
        {
            Start(Config());
            string view = Cly.Views.StartView("Shop");
            Cly.Events.StartEvent("checkout");
            Cly.CrashReports.AddBreadcrumbs("entered the shop");
            yield return new WaitForSecondsRealtime(1.1f);
            GiveAll();
            Cly.Events.EndEvent("checkout");
            Cly.Views.StopViewWithID(view);
            Crash("broken_shop");
            Pause();

            yield return CheckSent("begin", "consent given", "crash broken_shop", "events[+Shop start, checkout, -Shop]", "end");
            JObject[] events = EventsOf(Sent("events").Single()).ToArray();
            Assert.AreEqual(new[] { view, view }, new[] { (string)events[0]["id"], (string)events[2]["id"] });
            Assert.GreaterOrEqual((double)events[1]["dur"], 1);
            Assert.GreaterOrEqual((double)events[2]["dur"], 1);
            Assert.GreaterOrEqual(int.Parse(Sent("end").Single()["session_duration"]), 1);
            Assert.AreEqual("entered the shop", BreadcrumbsOf(Sent("crash broken_shop").Single()));
        }

        /// <summary>
        /// Push, star rating, feedback and remote config need the server. Until the yes their calls are ignored as without
        /// consent, and nothing of them follows later. With the yes they start.
        /// </summary>
        [UnityTest]
        public IEnumerator GiveAll_StartsTheFeaturesThatWaited()
        {
            _server.RemoteConfig = "{\"color\":\"red\"}";
            Start(Config());
            FakePush platform = StartPush();
            CheckThatTheFeaturesOfTheServerWait();
            Assert.AreEqual(0, platform.TimesAsked, "how often the push token is asked for");
            yield return CheckAsked();

            GiveAll();
            Assert.AreEqual(1, platform.TimesAsked, "how often the push token is asked for");
            platform.OnToken("token-1");
            Task<CountlyResponse> remoteConfig = UseFeaturesOfTheServer();
            Cly.AttemptToSendStoredRequests();
            yield return CheckSent("begin", "consent given", "token token-1", "events[[CLY]_star_rating, [CLY]_nps]");
            yield return CheckAsked("health check", "remote config", "settings");
            yield return remoteConfig.AsCoroutine();
            Assert.AreEqual("red", Cly.RemoteConfigs.Configs?["color"]);
        }

        /// <summary>
        /// A yes sends no settings request and no health check that the configuration turns off.
        /// </summary>
        [UnityTest]
        public IEnumerator GiveAll_SendsNothingThatIsTurnedOff()
        {
            Start(Config().DisableHealthCheck().DisableSDKBehaviorSettingsUpdates());
            Visit();
            GiveAll();

            yield return CheckSent(VisitAnd("consent given"));
            yield return CheckAsked();
        }

        /// <summary>
        /// A yes stores everything that was recorded, with its times and with the counters of the health check. When the server
        /// cannot be reached and the app dies, the next start sends all of it, each once.
        /// </summary>
        [UnityTest]
        public IEnumerator GiveAll_StoresWhatWasRecorded()
        {
            Start(Config(NoServer));
            Visit();
            Record("not_in_a_request_yet");
            Cly.Consents.GiveConsent(new[] { Consents.Events });
            yield return new WaitForSecondsRealtime(0.05f);
            long decided = Now();
            GiveAll();
            CheckStoredRequests(VisitAnd("consent given"));
            CheckStoredEvents("not_in_a_request_yet");
            Assert.Less((long)StoredEvents().Single()["timestamp"], decided, "time of the event");
            Assert.AreEqual(1, (int?)JObject.Parse(PlayerPrefs.GetString(HealthCheckCountlyService.StorageKey, "{}")).SelectToken("LC.w402"), "stored count of the ignored call");

            Kill();
            Start(Config());
            yield return CheckSent(VisitAnd("consent given", "events[not_in_a_request_yet]"));
        }

        /// <summary>
        /// The stored settings turn networking off, so the SDK sends nothing but the request for new ones, and before the
        /// decision not even this. After a yes that request does not wait for the merge request, as only its answer can let that
        /// one go.
        /// </summary>
        [UnityTest]
        public IEnumerator GiveAll_WithoutNetworking_AsksForTheSettings()
        {
            StoreSettings("{\"networking\":false}");
            _server.BehaviorSettings = Answer("{\"networking\":false}");
            Start(Config());
            _ = Cly.Device.ChangeDeviceIdWithMerge("ada");
            yield return CheckAsked();

            GiveAll();
            yield return Until(() => Asked().Length > 0);
            CheckStoredRequests("begin", "merge", "consent given");
            Assert.AreEqual("settings", Names(Asked()));
            Assert.AreEqual("", Names(Sent()));

            _server.BehaviorSettings = Answer("{}");
            Cly.BehaviorSettings.Fetch();
            yield return CheckSent("begin", "merge", "consent given");
        }

        /// <summary>
        /// The settings turn tracking off while the user is undecided. A yes sends what was recorded before that. The state of
        /// the consent is a new request, and there is none while tracking is off, also not after a no. The health check does not
        /// count the calls that the settings stop, as the user has not given the consent for them.
        /// </summary>
        [Test]
        public void Decision_AfterTheServerTurnedTrackingOff()
        {
            foreach (bool isYes in new[] { true, false }) {
                EmptyTheDevice();
                Start(Config(NoServer));
                Visit();
                ReceiveSettings("{\"tracking\":false}");
                Visit();
                Assert.AreEqual(0, CountedLogCode("w505"), "ignored calls");
                Decide(isYes);

                CheckStoredRequests(isYes ? VisitAnd("events[-Shop]", "end") : new string[0]);
            }
        }
        #endregion

        #region The user refuses the consent
        /// <summary>
        /// A no sends what a run without consent sends, once each, also when the app repeats it. Nothing of the visit is sent or
        /// stored, and nothing of what the app calls after the no.
        /// </summary>
        [UnityTest]
        public IEnumerator RemoveAll_DeletesTheVisitAndSendsOnlyTheRefusal()
        {
            Start(Config());
            Visit();
            RecordWithoutARequest();
            yield return CheckSent();
            yield return CheckAsked();

            RemoveAll();
            Visit();
            RecordWithoutARequest();
            RemoveAll();
            Cly.AttemptToSendStoredRequests();
            Pause();
            Resume();
            yield return CheckSent("consent refused", "location erased");
            yield return CheckAsked("health check", "settings");
            CheckConsent(false);

            Quit();
            string stored = Stored();
            Assert.AreEqual("", Join(WordsOfTheVisit.Where(stored.Contains)), stored);
            CheckStoredRequests();
            CheckStoredEvents();
        }

        /// <summary>
        /// A no erases the location once, also when the configuration has turned the location off, which a yes would report.
        /// </summary>
        [TestCase(true, "location erased, consent given")]
        [TestCase(false, "consent refused, location erased")]
        public void Decision_WithoutALocation(bool isYes, string expected)
        {
            CountlyConfiguration config = Config(NoServer);
            config.DisableLocation();
            config.DisableAutomaticSessionTracking();
            Start(config);
            CheckStoredRequests();

            Decide(isYes);
            CheckStoredRequests(expected);
        }

        /// <summary>
        /// With a no the features forget what they hold, whether the user had not decided before or had said yes. A later yes is
        /// a normal change of the consent: a session begins, and nothing from before the no is in it, no location and no ID of an
        /// event or a view that the server does not know.
        /// </summary>
        [TestCase(false)]
        [TestCase(true)]
        public void RemoveAll_TheFeaturesForgetWhatTheyHold(bool isAfterAYes)
        {
            Start(Config(NoServer).SetLocation("DE", "Berlin", null, null));
            if (isAfterAYes) {
                GiveAll();
            }
            Cly.Views.StartView("Shop");
            Record("opened_the_shop");
            RecordWithoutARequest();
            CheckStoredRequests(isAfterAYes ? "begin, consent given" : "");

            RemoveAll();
            int before = StoredRequests().Length;
            GiveAll();
            UseWhatIsLeft();
            string view = Cly.Views.StartView("Home");
            Record("opened_home");
            Pause();

            NameValueCollection[] requests = StoredRequests().Skip(before).ToArray();
            Assert.AreEqual("consent given, begin, crash of_now, events[+Home start, opened_home, -Home], end", Names(requests));
            Assert.IsNull(requests[1]["city"]);
            Assert.AreEqual("", BreadcrumbsOf(requests[2]));
            CheckFirstEvents(requests[3], view);
        }

        /// <summary>
        /// What the user does after a no is in no request: neither after a later yes, nor for another user who says yes. The next
        /// view is the first one of the user, although no session tells when that is.
        /// </summary>
        [TestCase(false)]
        [TestCase(true)]
        public void RemoveAll_WhatFollowsIsForgottenToo(bool isAnotherUser)
        {
            CountlyConfiguration config = Config(NoServer);
            config.DisableAutomaticSessionTracking();
            Start(config);
            Cly.Views.StartView("Shop");
            CheckStoredRequests();

            RemoveAll();
            Cly.Views.StartView("Shop");
            RecordWithoutARequest();
            if (isAnotherUser) {
                _ = Cly.Device.ChangeDeviceIdWithoutMerge("bob");
            }
            GiveAll();
            UseWhatIsLeft();
            Cly.Views.StartView("Home");

            CheckStoredRequests("consent refused", "location erased", "consent given", "crash of_now");
            Assert.AreEqual("", BreadcrumbsOf(StoredRequests()[3]));
            CheckStoredEvents("+Home");
        }

        /// <summary>
        /// The same exception is reported once per minute. One whose report was deleted does not keep the next one back.
        /// </summary>
        [TestCase(false)]
        [TestCase(true)]
        public void DeletedCrash_IsReportedWhenItComesAgain(bool isAnotherUser)
        {
            Start(Config(NoServer));
            Cly.CrashReports.SendAutomaticCrashReport("broken_shop", "Shop.Update ()");
            CheckStoredRequests();

            if (isAnotherUser) {
                _ = Cly.Device.ChangeDeviceIdWithoutMerge("bob");
            } else {
                RemoveAll();
            }
            GiveAll();
            Cly.CrashReports.SendAutomaticCrashReport("broken_shop", "Shop.Update ()");

            CheckStoredRequests(isAnotherUser ? "begin, consent given, crash broken_shop" : "consent refused, location erased, consent given, begin, crash broken_shop");
        }

        /// <summary>
        /// After a yes, a no is the change of the consent that it is without the option: what was recorded with the consent
        /// stays, the view and the session end, and the refusal goes last.
        /// </summary>
        [Test]
        public void RemoveAll_AfterAYesIsANormalChange()
        {
            Start(Config(NoServer));
            GiveAll();
            Visit();
            RemoveAll();
            Visit();

            CheckStoredRequests("begin", "consent given", "events[+Shop start, opened_the_shop]", "user", "crash broken_shop", "location Izmir", "events[-Shop]", "end", "consent refused", "location erased");
        }
        #endregion

        #region Another start of the app
        /// <summary>
        /// When the app ends without a decision, what was recorded is lost. The next start, here with the same configuration
        /// object, is undecided again, and its yes sends only its own session.
        /// </summary>
        [UnityTest]
        public IEnumerator NewStart_HasNothingOfAnUndecidedRun()
        {
            CountlyConfiguration config = Config();
            Start(config);
            Visit();
            RecordWithoutARequest();
            Quit();

            Start(config);
            yield return CheckSent();
            yield return CheckAsked();
            GiveAll();
            Cly.AttemptToSendStoredRequests();
            yield return CheckSent("begin", "consent given");
        }

        /// <summary>
        /// A yes is not kept for the next start, also not in the configuration object of the app.
        /// </summary>
        [Test]
        public void NewStart_IsUndecidedAgainAfterAYes()
        {
            CountlyConfiguration config = Config(NoServer);
            Start(config);
            GiveAll();
            Quit();

            Start(config);
            CheckConsent(false);
            Visit();
            CheckStoredRequests("begin", "consent given", "end");
        }

        /// <summary>
        /// The requests and events that a run with consent stored are sent as ever while the user is undecided, under the device
        /// ID they belong to. Nothing of the undecided run goes with them. They are also sent when this run records nothing at
        /// all, so that nothing else sends the queue.
        /// </summary>
        [TestCase(true, ExpectedResult = null)]
        [TestCase(false, ExpectedResult = null)]
        [UnityTest]
        public IEnumerator EarlierRun_ItsDataIsSentWhileUndecided(bool isSomethingRecorded)
        {
            RunWithConsent();
            CountlyConfiguration config = Config().SetDeviceId("the_stored_id_counts");
            if (isSomethingRecorded) {
                Start(config);
                Visit();
            } else {
                config.DisableAutomaticSessionTracking();
                Start(config);
            }

            yield return CheckSent(EarlierRunAnd());
            yield return CheckAsked();
            Assert.AreEqual(new[] { "alice" }, Sent().Select(r => r["device_id"]).Distinct().ToArray());
            CheckStoredRequests();
            CheckStoredEvents();
        }

        /// <summary>
        /// An earlier run can have stored more events than fit into a request. All of them are moved into requests before the SDK
        /// holds anything back, at init or when the server starts to require consent. So the events of this run go behind them.
        /// </summary>
        [TestCase(true)]
        [TestCase(false)]
        public void EarlierRun_AllItsEventsGoFirst(bool isRequiredAtInit)
        {
            CountlyConfiguration earlier = GivenConfig(NoServer).SetEventQueueSizeToSend(1000);
            Start(earlier);
            for (int i = 0; i < 250; i++) {
                Record("event " + i);
            }
            Kill();

            Start(Config(NoServer).SetRequiresConsent(isRequiredAtInit));
            if (!isRequiredAtInit) {
                ReceiveSettings("{\"cr\":true}");
            }
            CheckStoredEvents();
            Assert.AreEqual(new[] { 100, 100, 50 }, StoredRequests().Select(r => EventsOf(r).Count()).Where(count => count > 0).ToArray());

            Record("event 250");
            GiveAll();
            Assert.AreEqual(Enumerable.Range(0, 251).Select(i => "event " + i).ToArray(), StoredRequests().SelectMany(EventsOf).Concat(StoredEvents()).Select(e => (string)e["key"]).ToArray());
        }

        /// <summary>
        /// The number of remaining requests, which goes with each request, counts the stored ones only. It does not tell how many
        /// wait for the decision.
        /// </summary>
        [UnityTest]
        public IEnumerator EarlierRun_RemainingRequestsLeaveOutWhatWaits()
        {
            RunWithConsent();
            _server.Hold();
            Start(Config());
            Visit();
            _server.Release();

            yield return CheckSent(EarlierRunAnd());
            Assert.AreEqual(new[] { "3", "2", "1", "0" }, Sent().Select(r => r["rr"]).ToArray());
        }

        /// <summary>
        /// A no deletes what this run recorded, and not what an earlier one stored with consent.
        /// </summary>
        [Test]
        public void EarlierRun_ANoKeepsItsData()
        {
            RunWithConsent();
            Start(Config(NoServer));
            Visit();
            RemoveAll();

            CheckStoredRequests(EarlierRunAnd("consent refused", "location erased"));
        }

        /// <summary>
        /// A stored request is on its way while the user says yes. It arrives once, and what was recorded goes behind the others.
        /// </summary>
        [UnityTest]
        public IEnumerator EarlierRun_ARequestIsOnItsWayDuringTheYes()
        {
            RunWithConsent();
            _server.Hold();
            Start(Config());
            Visit();
            CheckStoredRequests(EarlierRunAnd());
            yield return Until(() => Sent().Length == 1);
            GiveAll();
            _server.Release();

            yield return CheckSent(EarlierRunAnd(VisitAnd("consent given")));
        }

        /// <summary>
        /// The counters of the health check that an earlier run stored stay as they are until the decision, also when the SDK
        /// counts a warning, and go out with it.
        /// </summary>
        [UnityTest]
        public IEnumerator EarlierRun_ItsHealthCountersStay()
        {
            Start(GivenConfig(NoServer));
            Record("of_the_earlier_run");
            Pause();
            Kill();
            string counters = PlayerPrefs.GetString(HealthCheckCountlyService.StorageKey);
            Assert.AreEqual(1, (int?)JObject.Parse(counters).SelectToken("MU.events.record"), "events of the earlier run");

            Start(Config());
            Visit();
            Cly.ChangeAppKey("app_key");
            OnAnotherThread(() => TestUtility.ElapseSessionTimer(Cly, 60));
            Pause();
            RunAFrame();
            Assert.AreEqual(counters, PlayerPrefs.GetString(HealthCheckCountlyService.StorageKey));

            GiveAll();
            yield return Until(() => Asked("health check").Length > 0);
            Assert.AreEqual(1, (int?)HealthCheck().SelectToken("fu.events.record"), "events of the earlier run");
        }

        /// <summary>
        /// A merge request that an earlier run could not send holds the settings request and the health check back at every
        /// start, until it is sent. So it does here, whether it is sent before the yes or after it.
        /// </summary>
        [TestCase(true, ExpectedResult = null)]
        [TestCase(false, ExpectedResult = null)]
        [UnityTest]
        public IEnumerator EarlierRun_ItsMergeRequestGoesFirst(bool isSentBeforeTheYes)
        {
            Start(GivenConfig(NoServer));
            _ = Cly.Device.ChangeDeviceIdWithMerge("ada");
            Kill();

            if (isSentBeforeTheYes) {
                Start(Config());
                yield return CheckSent("consent given", "begin", "merge");
                yield return CheckAsked();
                GiveAll();
            } else {
                _server.Hold();
                Start(Config());
                GiveAll();
                _server.Release();
            }
            yield return CheckSent("consent given", "begin", "merge", "begin", "consent given");
            yield return CheckAsked("health check", "settings");
            CheckThatTheMergeWentFirst();
        }
        #endregion

        #region The limit
        /// <summary>
        /// The memory holds as many requests as the queue may have. When there are more, the oldest ones go, and the health check
        /// counts them. After the yes, the state of the consent takes the place of one more, as in a stored queue that is full. A
        /// lower limit can also come when more is recorded already.
        /// </summary>
        [TestCase("the configuration", 7)]
        [TestCase("the stored settings", 7)]
        [TestCase("an answer of the server", 0)]
        public void Limit_TheNewestRequestsStay(string source, int droppedBefore)
        {
            CountlyConfiguration config = Config(NoServer).SetMaxRequestQueueSize(source == "the configuration" ? 5 : 1000);
            config.DisableAutomaticSessionTracking();
            if (source == "the stored settings") {
                StoreSettings("{\"rqs\":5}");
            }
            Start(config);
            for (int i = 0; i < 12; i++) {
                Crash("number " + i);
            }
            if (source == "an answer of the server") {
                ReceiveSettings("{\"rqs\":5}");
            }
            Assert.AreEqual(droppedBefore, CountedLogCode("w310"), "dropped requests before the decision");

            GiveAll();
            CheckStoredRequests("crash number 8", "crash number 9", "crash number 10", "crash number 11", "consent given");
            Assert.AreEqual(8, CountedLogCode("w310"), "dropped requests");
        }

        /// <summary>
        /// A yes puts what was recorded behind the stored requests, and so does the server when it lifts the requirement. When
        /// they do not fit together, the oldest ones go.
        /// </summary>
        [TestCase(true, "crash number 3, crash number 4, crash number 5, crash number 6, consent given", 3)]
        [TestCase(false, "crash number 2, crash number 3, crash number 4, crash number 5, crash number 6", 2)]
        public void Limit_TheOldestStoredRequestsGoFirst(bool isYes, string expected, int dropped)
        {
            CountlyConfiguration earlier = GivenConfig(NoServer);
            earlier.DisableAutomaticSessionTracking();
            Start(earlier);
            Crash("number 1");
            Crash("number 2");
            Kill();

            CountlyConfiguration config = Config(NoServer).SetMaxRequestQueueSize(5);
            config.DisableAutomaticSessionTracking();
            Start(config);
            for (int i = 3; i < 7; i++) {
                Crash("number " + i);
            }
            CheckStoredRequests("consent given", "crash number 1", "crash number 2");

            if (isYes) {
                GiveAll();
            } else {
                ReceiveSettings("{\"cr\":false}");
            }
            CheckStoredRequests(expected);
            Assert.AreEqual(dropped, CountedLogCode("w310"), "dropped requests");
        }

        /// <summary>
        /// The app can still change its configuration object after init. A limit below 1 throws nothing, and the newest request
        /// stays.
        /// </summary>
        [TestCase(0)]
        [TestCase(-1)]
        public void Limit_BelowOneKeepsTheNewestRequest(int limit)
        {
            CountlyConfiguration config = Config(NoServer);
            Start(config);
            config.SetMaxRequestQueueSize(limit);
            Task[] calls = Enumerable.Range(0, 3).Select(i => Cly.CrashReports.SendCrashReportAsync("number " + i, "Shop.Open ()")).ToArray();
            GiveAll();

            Assert.IsFalse(calls.Any(call => call.IsFaulted), "a call threw an exception");
            CheckStoredRequests("consent given");
        }
        #endregion

        #region What is a decision
        /// <summary>
        /// A call for single features or for a group of them decides nothing. Each one is ignored with a warning, and counted.
        /// </summary>
        [UnityTest]
        public IEnumerator SingleFeatures_CallsDecideNothing()
        {
            List<string> warnings = new List<string>();
            CountlyConfiguration config = Config().SetLogListener((message, level) => {
                if (level == LogLevel.Warning && message.Contains("[ConsentCountlyService]")) {
                    warnings.Add(message);
                }
            });
            config.CreateConsentGroup("activity", new[] { Consents.Sessions, Consents.Events, Consents.Views });
            Start(config);
            Visit();
            Cly.Consents.GiveConsent(new[] { Consents.Events });
            Cly.Consents.RemoveConsent(new[] { Consents.Views, Consents.Sessions });
            Cly.Consents.GiveConsentToGroup(new[] { "activity" });
            Cly.Consents.RemoveConsentOfGroup(new[] { "activity" });
            CheckConsent(false);
            Assert.AreEqual(4, warnings.Count, "warnings: " + Join(warnings));

            GiveAll();
            yield return CheckSent(VisitAnd("consent given"));
            yield return CheckAsked("health check", "settings");
            Assert.AreEqual(4, (int?)HealthCheck().SelectToken("lc.w402"), "ignored calls");
        }

        /// <summary>
        /// A configuration that gives the consent for single features, or for a group of them, decides nothing either.
        /// </summary>
        [TestCase(false)]
        [TestCase(true)]
        public void SingleFeatures_OfTheConfigurationDecideNothing(bool isGroup)
        {
            CountlyConfiguration config = Config(NoServer);
            Consents[] features = { Consents.Events, Consents.Sessions };
            if (isGroup) {
                config.CreateConsentGroup("activity", features);
                config.GiveConsentToGroup(new[] { "activity" });
            } else {
                config.GiveConsent(features);
            }
            Start(config);
            Visit();
            CheckConsent(false);
            Assert.AreEqual(1, CountedLogCode("w402"), "ignored lists");
            CheckStoredRequests();

            GiveAll();
            CheckStoredRequests(VisitAnd("consent given"));
        }

        /// <summary>
        /// Also after the decision, by a call or by the configuration, a call for single features is ignored and counted.
        /// </summary>
        [TestCase("yes")]
        [TestCase("no")]
        [TestCase("yes of the configuration")]
        public void SingleFeatures_CallsAreIgnoredAfterTheDecision(string decision)
        {
            CountlyConfiguration config = Config(NoServer);
            if (decision == "yes of the configuration") {
                config.GiveConsent(AllConsents);
            }
            Start(config);
            if (decision != "yes of the configuration") {
                Decide(decision == "yes");
            }
            string before = Names(StoredRequests());

            Cly.Consents.GiveConsent(new[] { Consents.Events });
            Cly.Consents.RemoveConsent(new[] { Consents.Events });
            CheckConsent(decision != "no");
            CheckStoredRequests(before);
            Assert.AreEqual(2, CountedLogCode("w402"), "ignored calls");
        }

        /// <summary>
        /// What names every feature is a decision, whatever the order: a call, a group, or the groups of one call together.
        /// </summary>
        [TestCase("a call")]
        [TestCase("a group")]
        [TestCase("two groups")]
        public void EveryFeature_NamedAtOnceIsADecision(string how)
        {
            foreach (bool isYes in new[] { true, false }) {
                EmptyTheDevice();
                CountlyConfiguration config = Config(NoServer);
                config.CreateConsentGroup("all", AllConsents.Reverse().ToArray());
                config.CreateConsentGroup("some", AllConsents.Skip(4).ToArray());
                config.CreateConsentGroup("others", AllConsents.Take(5).ToArray());
                Start(config);
                string[] groups = how == "a group" ? new[] { "all" } : new[] { "some", "others" };
                if (how == "a call") {
                    Decide(isYes, AllConsents.Reverse().ToArray());
                } else if (isYes) {
                    Cly.Consents.GiveConsentToGroup(groups);
                } else {
                    Cly.Consents.RemoveConsentOfGroup(groups);
                }

                CheckStoredRequests(isYes ? "begin, consent given" : "consent refused, location erased");
                CheckConsent(isYes);
                Assert.AreEqual(0, CountedLogCode("w402"), "ignored calls");
            }
        }

        /// <summary>
        /// A yes before init is ignored as ever, so the user has not decided after it.
        /// </summary>
        [UnityTest]
        public IEnumerator Decision_BeforeInitDoesNotCount()
        {
            Cly.Consents.GiveConsentAll();
            Start(Config());

            CheckConsent(false);
            yield return CheckSent();
            yield return CheckAsked();
        }

        /// <summary>
        /// The consent dialog can answer on another thread. Everything goes out as on the main thread, also the health check with
        /// the version of the app, which goes with the consent for sessions. A yes that comes later asks for nothing again.
        /// </summary>
        [TestCase(true, ExpectedResult = null)]
        [TestCase(false, ExpectedResult = null)]
        [UnityTest]
        public IEnumerator Decision_OnAnotherThread(bool isYes)
        {
            Start(Config());
            Visit();
            yield return CheckSent();
            yield return CheckAsked();

            OnAnotherThread(() => Decide(isYes));
            yield return CheckSent(isYes ? VisitAnd("consent given") : new[] { "consent refused", "location erased" });
            yield return CheckAsked("health check", "settings");
            Assert.AreEqual(isYes, Asked("health check").Single()["metrics"] != null, "the health check has the version of the app");

            StartNewCheck();
            OnAnotherThread(GiveAll);
            yield return CheckSent(isYes ? new string[0] : new[] { "consent given", "begin" });
            yield return CheckAsked();
        }
        #endregion

        #region The device ID changes
        /// <summary>
        /// With a merge the user stays the same, so the recorded data stays, and the merge request waits behind it. The device ID
        /// is stored as ever, here one that the SDK made and the one of a login. The settings request and the health check go
        /// when the server knows the new device ID.
        /// </summary>
        [UnityTest]
        public IEnumerator WithMerge_TheVisitStays()
        {
            Start(Config().SetDeviceId(null));
            string generated = Cly.Device.DeviceId;
            Visit();
            CheckStored(generated, DeviceIdType.SDKGenerated);
            Cly.Device.SetId("ada");
            Crash("after_the_login");
            CheckStored("ada");
            yield return CheckSent();

            GiveAll();
            yield return CheckSent(VisitAnd("merge", "crash after_the_login", "consent given"));
            yield return CheckAsked("health check", "settings");
            Assert.AreEqual(generated, Sent("merge").Single()["old_device_id"]);
            Assert.AreEqual(VisitRequests.Select(_ => generated + " 1").Concat(new[] { "ada 0", "ada 0", "ada 0" }).ToArray(), Sent().Select(r => $"{r["device_id"]} {r["t"]}").ToArray());
            Assert.AreEqual(new[] { "ada 0", "ada 0" }, Asked().Select(r => $"{r["device_id"]} {r["t"]}").ToArray());
            CheckThatTheMergeWentFirst();
        }

        /// <summary>
        /// A no deletes the merge request with the visit, so nothing waits for it.
        /// </summary>
        [UnityTest]
        public IEnumerator WithMerge_ANoDeletesTheMergeRequest()
        {
            Start(Config());
            Visit();
            _ = Cly.Device.ChangeDeviceIdWithMerge("ada");
            RemoveAll();

            yield return CheckSent("consent refused", "location erased");
            yield return CheckAsked("health check", "settings");
            Assert.AreEqual(new[] { "ada" }, Arrived().Select(r => r["device_id"]).Distinct().ToArray());
        }

        /// <summary>
        /// After a yes, the settings request and the health check wait for the merge request. When the app removes that one from
        /// the queue, they go.
        /// </summary>
        [UnityTest]
        public IEnumerator WithMerge_FlushedAwayHoldsNothingBack()
        {
            _server.Hold();
            Start(Config());
            _ = Cly.Device.ChangeDeviceIdWithMerge("ada");
            CheckStoredRequests();
            GiveAll();
            Cly.FlushQueues();
            _server.Release();

            yield return CheckAsked("health check", "settings");
        }

        /// <summary>
        /// Without a merge another user comes. What the one before did is deleted, and the next one is undecided too. A session
        /// begins for them, and their yes sends only what they did.
        /// </summary>
        [UnityTest]
        public IEnumerator WithoutMerge_DeletesTheVisitOfTheUserBefore()
        {
            Start(Config());
            Visit();
            RecordWithoutARequest();
            _ = Cly.Device.ChangeDeviceIdWithoutMerge("bob");
            yield return CheckSent();
            yield return CheckAsked();
            CheckConsent(false);
            CheckStored("bob");

            UseWhatIsLeft();
            string view = Cly.Views.StartView("Home");
            Record("opened_home");
            GiveAll();
            Cly.AttemptToSendStoredRequests();
            yield return CheckSent("begin", "crash of_now", "consent given", "events[+Home start, opened_home]");
            yield return CheckAsked("health check", "settings");
            Assert.AreEqual(new[] { "bob" }, Arrived().Select(r => r["device_id"]).Distinct().ToArray());
            Assert.IsNull(Sent("begin").Single()["city"]);
            Assert.AreEqual("", BreadcrumbsOf(Sent("crash of_now").Single()));
            CheckFirstEvents(Sent("events[+Home").Single(), view);
        }

        /// <summary>
        /// After a yes, everything of the user is sent as ever when the next one comes: the pending changes, and the ends of the
        /// view and the session, all under the old device ID. The next user is undecided, so nothing of them leaves before their
        /// own yes. The settings request for them waits too. The health check of this start does not go again.
        /// </summary>
        [TestCase(false, ExpectedResult = null)]
        [TestCase(true, ExpectedResult = null)]
        [UnityTest]
        public IEnumerator WithoutMerge_AfterAYesTheNextUserIsUndecided(bool isYesOfTheConfiguration)
        {
            CountlyConfiguration config = Config();
            if (isYesOfTheConfiguration) {
                config.GiveConsent(AllConsents);
            }
            Start(config);
            GiveAll();
            yield return CheckAsked("health check", "settings");
            yield return Settle();

            StartNewCheck();
            Cly.Views.StartView("Shop");
            Record("opened_the_shop");
            Cly.UserProfile.SetProperty("name", "Ada");
            Cly.UserDetails.Set("size", "L");
            _ = Cly.Device.ChangeDeviceIdWithoutMerge("bob");
            CheckConsent(false);
            CheckThatTheFeaturesOfTheServerWait();
            string view = Cly.Views.StartView("Home");
            Record("opened_home");
            yield return CheckSent("events[+Shop start, opened_the_shop]", "user", "user", "events[-Shop]", "end");
            yield return CheckAsked();
            Assert.AreEqual(new[] { "alice" }, Arrived().Select(r => r["device_id"]).Distinct().ToArray());

            StartNewCheck();
            GiveAll();
            Cly.AttemptToSendStoredRequests();
            yield return CheckSent("begin", "consent given", "events[+Home start, opened_home]");
            yield return CheckAsked("settings");
            Assert.AreEqual(new[] { "bob" }, Arrived().Select(r => r["device_id"]).Distinct().ToArray());
            CheckFirstEvents(Sent("events[+Home").Single(), view);
        }

        /// <summary>
        /// A no counts for one user only. The next one is undecided, and the SDK records again.
        /// </summary>
        [Test]
        public void WithoutMerge_AfterANoTheNextUserIsUndecided()
        {
            Start(Config(NoServer));
            RemoveAll();
            Visit();
            _ = Cly.Device.ChangeDeviceIdWithoutMerge("bob");
            Record("of_bob");
            CheckConsent(false);
            CheckStoredRequests("consent refused", "location erased");

            GiveAll();
            CheckStoredRequests("consent refused", "location erased", "begin", "consent given");
            Assert.AreEqual(new[] { "alice", "alice", "bob", "bob" }, StoredRequests().Select(r => r["device_id"]).ToArray());
            CheckStoredEvents("of_bob");
        }

        /// <summary>
        /// The app dies right after another user came, here from another thread, as after a login. What the user before did with
        /// consent goes out under their own device ID, and nothing under the new one. The health check has the calls of the user
        /// before, and not the ones after, also when no session ended with the change.
        /// </summary>
        [TestCase(true, "begin, consent given, events[of_alice], end", ExpectedResult = null)]
        [TestCase(false, "consent given, events[of_alice]", ExpectedResult = null)]
        [UnityTest]
        public IEnumerator WithoutMerge_TheAppDiesRightAfterIt(bool hasSession, string expected)
        {
            CountlyConfiguration config = Config(NoServer);
            if (!hasSession) {
                config.DisableAutomaticSessionTracking();
            }
            Start(config);
            GiveAll();
            Record("of_alice");
            OnAnotherThread(() => _ = Cly.Device.ChangeDeviceIdWithoutMerge("bob"));
            Record("of_bob");
            RunAFrame();
            Kill();

            Start(Config());
            Assert.AreEqual("bob", Cly.Device.DeviceId);
            yield return CheckSent(expected);
            Assert.AreEqual(new[] { "alice" }, Sent().Select(r => r["device_id"]).Distinct().ToArray());

            GiveAll();
            yield return Until(() => Asked("health check").Length > 0);
            Assert.AreEqual(1, (int?)HealthCheck().SelectToken("fu.events.record"), "events of alice");
        }

        /// <summary>
        /// A login often answers on another thread, and so can the consent dialog. The session of the next user begins on the
        /// main thread later, with the consent of that moment: once after a yes, and not at all after a no.
        /// </summary>
        [TestCase(true, "consent given, begin")]
        [TestCase(false, "consent refused, location erased")]
        public void WithoutMerge_OnAnotherThreadWithADecision(bool isYes, string expected)
        {
            Start(Config(NoServer));
            Visit();
            OnAnotherThread(() => {
                _ = Cly.Device.ChangeDeviceIdWithoutMerge("bob");
                Decide(isYes);
            });
            RunAFrame();

            CheckStoredRequests(expected);
            Assert.AreEqual(new[] { "bob" }, StoredRequests().Select(r => r["device_id"]).Distinct().ToArray());
        }

        /// <summary>
        /// An error that another thread reports is recorded on the main thread later. When its user is gone until then, or has
        /// refused the consent, it is dropped. The yes that follows does not send it.
        /// </summary>
        [TestCase("nothing", "begin, crash broken_shop, consent given")]
        [TestCase("a yes", "begin, consent given, crash broken_shop")]
        [TestCase("a no", "consent refused, location erased, consent given, begin")]
        [TestCase("another user", "begin, consent given")]
        [TestCase("a yes and another user", "begin, consent given, end, begin, consent given")]
        public void CrashOfAnotherThread_BelongsToItsUser(string meanwhile, string expected)
        {
            CheckCrashOfAnotherThread(() => Crash("broken_shop"), meanwhile, expected);
        }

        /// <summary>
        /// The same for an exception that Unity logs on another thread.
        /// </summary>
        [TestCase("nothing", "begin, crash broken_shop, consent given")]
        [TestCase("a yes", "begin, consent given, crash broken_shop")]
        [TestCase("a no", "consent refused, location erased, consent given, begin")]
        [TestCase("another user", "begin, consent given")]
        [TestCase("a yes and another user", "begin, consent given, end, begin, consent given")]
        public void ExceptionOfAnotherThread_BelongsToItsUser(string meanwhile, string expected)
        {
            CheckCrashOfAnotherThread(() => Cly.CrashReports.SendAutomaticCrashReport("broken_shop", "Shop.Update ()"), meanwhile, expected);
        }

        private void CheckCrashOfAnotherThread(Action crash, string meanwhile, string expected)
        {
            Start(Config(NoServer));
            OnAnotherThread(crash);
            if (meanwhile.StartsWith("a yes", StringComparison.Ordinal)) {
                GiveAll();
            }
            if (meanwhile == "a no") {
                RemoveAll();
                GiveAll();
            }
            if (meanwhile.EndsWith("another user", StringComparison.Ordinal)) {
                _ = Cly.Device.ChangeDeviceIdWithoutMerge("bob");
            }
            RunAFrame();
            if (meanwhile != "a yes" && meanwhile != "a no") {
                GiveAll();
            }

            CheckStoredRequests(expected);
        }

        /// <summary>
        /// An error or an exception of another thread after a no is dropped, also when the user says yes before the main thread
        /// gets to it.
        /// </summary>
        [Test]
        public void CrashOfAnotherThread_AfterANoIsDropped()
        {
            Start(Config(NoServer));
            RemoveAll();
            OnAnotherThread(() => Crash("broken_shop"));
            OnAnotherThread(() => Cly.CrashReports.SendAutomaticCrashReport("broken_shop", "Shop.Update ()"));
            GiveAll();
            RunAFrame();

            CheckStoredRequests("consent refused", "location erased", "consent given", "begin");
        }
        #endregion

        #region The server decides whether consent is required
        /// <summary>
        /// The server starts to require consent during a run. What was recorded before goes out as ever, with the changes of the
        /// profile that were not saved yet. From then on the user is undecided. The session, the view and the timed event go on,
        /// the features that need the server stop, and no refusal is sent. A yes sends the rest, and asks for nothing again.
        /// </summary>
        [UnityTest]
        public IEnumerator ServerRequiresConsent_TheRunGoesOnUndecided()
        {
            Start(Config().SetRequiresConsent(false));
            Cly.Events.StartEvent("checkout");
            Record("before");
            Cly.Views.StartView("Shop");
            Cly.UserProfile.SetProperty("name", "Ada");
            Cly.UserDetails.Set("size", "L");
            yield return CheckSent("begin");
            yield return CheckAsked("health check", "settings");

            StartNewCheck();
            _server.BehaviorSettings = Answer("{\"cr\":true}");
            Cly.BehaviorSettings.Fetch();
            yield return Until(() => Cly.Configuration.IsConsentRequired());
            yield return CheckSent("events[before, +Shop start]", "user", "user");
            CheckConsent(false);

            string stored = Stored();
            StartNewCheck();
            CheckThatTheFeaturesOfTheServerWait();
            Record("after");
            Cly.Events.EndEvent("checkout");
            Crash("broken_shop");
            Cly.AttemptToSendStoredRequests();
            yield return CheckSent();
            Assert.AreEqual(stored, Stored());

            GiveAll();
            Pause();
            yield return CheckSent("crash broken_shop", "events[after, checkout]", "consent given", "events[-Shop]", "end");
            yield return CheckAsked();
        }

        /// <summary>
        /// A no after the server started to require consent sends the refusal once. What was recorded before stays, and the
        /// session that began before is forgotten, so its end does not follow.
        /// </summary>
        [UnityTest]
        public IEnumerator ServerRequiresConsent_ANoSendsOnlyTheRefusal()
        {
            Start(Config().SetRequiresConsent(false));
            Record("before");
            yield return CheckAsked("health check", "settings");
            ReceiveSettings("{\"cr\":true}");
            Record("after");
            yield return CheckSent("begin", "events[before]");

            StartNewCheck();
            RemoveAll();
            Pause();
            yield return CheckSent("consent refused", "location erased");
            yield return CheckAsked();
        }

        /// <summary>
        /// A requirement that the settings of an earlier run brought counts from the start.
        /// </summary>
        [Test]
        public void ServerRequiresConsent_InTheStoredSettings()
        {
            StoreSettings("{\"cr\":true}");
            string settings = $"{BehaviorSettingsCountlyService.StorageKey} = {Answer("{\"cr\":true}")}";
            Start(Config(NoServer).SetRequiresConsent(false));
            Visit();
            CheckStored("alice", DeviceIdType.DeveloperProvided, settings);

            GiveAll();
            CheckStoredRequests(VisitAnd("consent given"));
        }

        /// <summary>
        /// The answer that starts the requirement can also turn a feature off. Its end was recorded without one, so it goes out
        /// as ever, and the feature records nothing from then on.
        /// </summary>
        [Test]
        public void ServerRequiresConsent_AndTurnsSessionsOff()
        {
            Start(Config(NoServer).SetRequiresConsent(false));
            ReceiveSettings("{\"cr\":true,\"st\":false}");
            Record("after");
            CheckStoredRequests("begin", "end");

            GiveAll();
            CheckStoredRequests("begin", "end", "consent given");
            CheckStoredEvents("after");
        }

        /// <summary>
        /// The server turned tracking off, and requires consent with a later answer, which turns tracking on again or not. An
        /// event from before that waits for a request is moved into one. So it does not go out for the next user.
        /// </summary>
        [TestCase("{\"cr\":true}", "events[of_alice] alice, consent given bob")]
        [TestCase("{\"cr\":true,\"tracking\":false}", "events[of_alice] alice")]
        public void ServerRequiresConsent_AfterItTurnedTrackingOff(string settings, string expected)
        {
            CountlyConfiguration config = Config(NoServer).SetRequiresConsent(false);
            config.DisableAutomaticSessionTracking();
            Start(config);
            Record("of_alice");
            ReceiveSettings("{\"tracking\":false}");
            CheckStoredEvents("of_alice");

            ReceiveSettings(settings);
            CheckStoredEvents();
            _ = Cly.Device.ChangeDeviceIdWithoutMerge("bob");
            GiveAll();
            Assert.AreEqual(expected, Join(StoredRequests().Select(r => $"{Name(r)} {r["device_id"]}")));
        }

        /// <summary>
        /// What the health check counted before the server started to require consent stays for the next start, also when the app
        /// ends without a decision. The calls after it do not count.
        /// </summary>
        [Test]
        public void ServerRequiresConsent_TheHealthCountersStay()
        {
            Start(Config(NoServer).SetRequiresConsent(false));
            Record("before");
            ReceiveSettings("{\"cr\":true}");
            Record("after");
            CheckStoredRequests("begin", "events[before]");

            Quit();
            JObject counters = JObject.Parse(PlayerPrefs.GetString(HealthCheckCountlyService.StorageKey, "{}"));
            Assert.AreEqual(1, (int?)counters.SelectToken("MU.events.record"), "counted events");
        }

        /// <summary>
        /// A yes or a no while consent is not required is ignored and not remembered. So is a configuration that names only some
        /// features. Once consent is required, the user is undecided.
        /// </summary>
        [TestCase("a yes")]
        [TestCase("a no")]
        [TestCase("some features of the configuration")]
        public void ServerRequiresConsent_WhatCameBeforeIsNoDecision(string before)
        {
            CountlyConfiguration config = Config(NoServer).SetRequiresConsent(false);
            if (before == "some features of the configuration") {
                config.GiveConsent(new[] { Consents.Events });
            }
            Start(config);
            if (before == "a yes") {
                GiveAll();
            } else if (before == "a no") {
                RemoveAll();
            }
            ReceiveSettings("{\"cr\":true}");
            Record("after");
            CheckConsent(false);
            Assert.AreEqual(0, CountedLogCode("w402"), "ignored calls");
            CheckStoredRequests("begin");
            CheckStoredEvents();

            GiveAll();
            CheckStoredRequests("begin", "consent given");
            CheckStoredEvents("after");
        }

        /// <summary>
        /// A configuration that gives all consents has decided, also when the server requires consent only later, or again. So it
        /// has with a call. The option changes nothing then.
        /// </summary>
        [TestCase("a yes of the configuration")]
        [TestCase("a yes")]
        [TestCase("a no")]
        public void ServerRequiresConsent_TheDecisionStays(string decision)
        {
            List<string> runs = new List<string>();
            foreach (CountlyConfiguration config in new[] { ConsentConfig(NoServer), Config(NoServer) }) {
                EmptyTheDevice();
                if (decision == "a yes of the configuration") {
                    config.GiveConsent(AllConsents);
                    Start(config.SetRequiresConsent(false));
                } else {
                    // Without the option, a no needs a yes before it to be sent
                    Start(config);
                    GiveAll();
                    if (decision == "a no") {
                        RemoveAll();
                    }
                    ReceiveSettings("{\"cr\":false}");
                }
                int before = StoredRequests().Length;
                Record("while_not_required");
                ReceiveSettings("{\"cr\":true}");
                Record("while_required");
                CheckConsent(decision != "a no");
                runs.Add(Names(StoredRequests().Skip(before)) + "; " + Join(EventNames(StoredEvents())));
            }

            Assert.AreEqual(runs[0], runs[1]);
        }

        /// <summary>
        /// The configuration gives all consents while none is required. That counts for one user only: the next one is undecided,
        /// whether the server requires the consent before or after the change.
        /// </summary>
        [TestCase(true)]
        [TestCase(false)]
        public void ServerRequiresConsent_TheYesOfTheConfigurationIsForOneUser(bool isRequiredFirst)
        {
            CountlyConfiguration config = Config(NoServer).SetRequiresConsent(false);
            config.GiveConsent(AllConsents);
            Start(config);
            if (isRequiredFirst) {
                ReceiveSettings("{\"cr\":true}");
            }
            _ = Cly.Device.ChangeDeviceIdWithoutMerge("bob");
            if (!isRequiredFirst) {
                ReceiveSettings("{\"cr\":true}");
            }
            string before = Names(StoredRequests());
            Record("of_bob");
            Pause();
            CheckConsent(false);
            CheckStoredRequests(before);

            GiveAll();
            StringAssert.EndsWith("events[of_bob], end, consent given", Names(StoredRequests()));
        }

        /// <summary>
        /// The server lifts the requirement while the user is undecided. What waited is stored and sent, and the waiting features
        /// and requests start. There is no consent to report. When consent is required again, the user is undecided again, and
        /// nothing that was sent is sent a second time.
        /// </summary>
        [UnityTest]
        public IEnumerator ServerLiftsTheRequirement_WhatWaitedIsSent()
        {
            _server.BehaviorSettings = Answer("{\"cr\":false}");
            Start(Config());
            FakePush platform = StartPush();
            Visit();
            yield return CheckSent();
            yield return CheckAsked();

            ReceiveSettings("{\"cr\":false}");
            yield return CheckSent(VisitRequests);
            yield return CheckAsked("health check", "settings");
            CheckConsent(true);
            Assert.AreEqual(1, platform.TimesAsked, "how often the push token is asked for");

            StartNewCheck();
            ReceiveSettings("{\"cr\":true}");
            Record("after");
            CheckConsent(false);
            GiveAll();
            Cly.AttemptToSendStoredRequests();
            yield return CheckSent("consent given", "events[after]");
            yield return CheckAsked();
        }

        /// <summary>
        /// Settings that were asked for before the next user came can arrive while that user is undecided. They are used and
        /// stored as ever. The limit in them counts for what waits.
        /// </summary>
        [UnityTest]
        public IEnumerator SettingsOnTheirWay_AreUsedWhileUndecided()
        {
            Start(Config());
            _server.BehaviorSettings = Answer("{\"rqs\":3}");
            _server.Hold();
            GiveAll();
            _ = Cly.Device.ChangeDeviceIdWithoutMerge("bob");
            _server.Release();
            yield return Until(() => Cly.Configuration.GetMaxRequestQueueSize() == 3);
            Assert.AreEqual(Answer("{\"rqs\":3}"), PlayerPrefs.GetString(BehaviorSettingsCountlyService.StorageKey));
            yield return CheckSent("begin", "consent given", "end");

            StartNewCheck();
            for (int i = 0; i < 5; i++) {
                Crash("number " + i);
            }
            yield return CheckSent();
            Assert.AreEqual(3, CountedLogCode("w310"), "the begin of the session and two crashes");
        }

        /// <summary>
        /// A late answer of another server or for another app does not count, as ever, also when the new request for the settings
        /// waits for the decision.
        /// </summary>
        [TestCase(true, ExpectedResult = null)]
        [TestCase(false, ExpectedResult = null)]
        [UnityTest]
        public IEnumerator SettingsOnTheirWay_OfAnotherServerOrAppDoNotCount(bool isServer)
        {
            using (MockServer newServer = new MockServer { BehaviorSettings = Answer("{}") }) {
                Start(Config());
                _server.BehaviorSettings = Answer("{\"cr\":false}");
                _server.Hold();
                GiveAll();
                _ = Cly.Device.ChangeDeviceIdWithoutMerge("bob");
                if (isServer) {
                    Cly.ChangeServerUrl(newServer.Url);
                } else {
                    Cly.ChangeAppKey("another_app");
                }
                _server.Release();
                yield return Until(() => Asked("settings").Length > 0);
                yield return Settle();

                Assert.AreEqual("alice app_key", Join(Asked("settings").Select(r => $"{r["device_id"]} {r["app_key"]}")));
                Assert.IsTrue(Cly.Configuration.IsConsentRequired(), "the late answer counts");
                Assert.AreEqual("", Names(newServer.Requests().Where(r => r["device_id"] == "bob")), "requests of the next user at the new server");
            }
        }

        /// <summary>
        /// The time to ask for new settings comes while the user is undecided. The request waits, and goes once with the
        /// decision.
        /// </summary>
        [UnityTest]
        public IEnumerator SettingsRequest_WaitsForTheDecision()
        {
            Start(Config().SetRequiresConsent(false));
            yield return CheckAsked("health check", "settings");
            ReceiveSettings("{\"cr\":true}");
            yield return Settle();

            StartNewCheck();
            Cly.BehaviorSettings.LastFetchTime = DateTime.UtcNow.AddHours(-5);
            Pause();
            Resume();
            OnAnotherThread(() => TestUtility.ElapseSessionTimer(Cly, 60));
            yield return CheckAsked();

            GiveAll();
            yield return CheckAsked("settings");
        }
        #endregion

        #region A crash
        /// <summary>
        /// The app dies after an exception, before the user has decided. The device has nothing of it, also not a count, and the
        /// next start knows nothing of it.
        /// </summary>
        [UnityTest]
        public IEnumerator Crash_BeforeTheDecisionLeavesNothing()
        {
            Start(Config(NoServer));
            Visit();
            Cly.CrashReports.SendAutomaticCrashReport("NullReferenceException", "Shop.Update ()");
            Kill();
            CheckStored("alice");

            Start(Config());
            GiveAll();
            yield return CheckSent("begin", "consent given");
            yield return CheckAsked("health check", "settings");
            Assert.AreEqual("{}", HealthCheck()["fu"].ToString());
        }

        /// <summary>
        /// The game goes on after an exception, so the report waits with everything else. A yes sends it with its breadcrumbs.
        /// </summary>
        [Test]
        public void Crash_ThatTheGameSurvivesIsSentWithAYes()
        {
            Start(Config(NoServer));
            Cly.CrashReports.AddBreadcrumbs("entered the shop");
            Cly.CrashReports.SendAutomaticCrashReport("NullReferenceException", "Shop.Update ()");
            CheckStoredRequests();

            GiveAll();
            CheckStoredRequests("begin", "crash NullReferenceException", "consent given");
            JObject crash = JObject.Parse(StoredRequests()[1]["crash"]);
            Assert.AreEqual("Shop.Update (), entered the shop, True", $"{crash["_error"]}, {crash["_logs"]}, {crash["_nonfatal"]}");
        }
        #endregion

        #region Calls for the queues, the server and the app
        /// <summary>
        /// "FlushQueues" also empties what waits for the decision. The user stays undecided, and the session goes on.
        /// </summary>
        [Test]
        public void FlushQueues_EmptiesWhatWaits()
        {
            Start(Config(NoServer));
            Visit();
            Record("not_in_a_request_yet");
            Cly.FlushQueues();
            Record("after_the_flush");
            CheckConsent(false);

            GiveAll();
            Pause();
            CheckStoredRequests("consent given", "events[after_the_flush, -Shop]", "end");
        }

        /// <summary>
        /// An app key change before the decision sends nothing. The requests keep the app key they were recorded with, and the
        /// settings request and the health check go once, for the new app.
        /// </summary>
        [UnityTest]
        public IEnumerator ChangeAppKey_WhatWaitsKeepsItsKey()
        {
            Start(Config());
            Record("of_the_old_app");
            Cly.ChangeAppKey("new_app");
            yield return CheckSent();
            yield return CheckAsked();
            CheckConsent(false);

            GiveAll();
            yield return CheckSent("begin", "events[of_the_old_app]", "end", "begin", "consent given");
            yield return CheckAsked("health check", "settings");
            Assert.AreEqual(new[] { "app_key", "app_key", "app_key", "new_app", "new_app" }, Sent().Select(r => r["app_key"]).ToArray());
            Assert.AreEqual(new[] { "new_app" }, Asked().Select(r => r["app_key"]).Distinct().ToArray());
        }

        /// <summary>
        /// The calls that give the queued requests the new app key, or remove the ones of another app, do the same with what
        /// waits.
        /// </summary>
        [TestCase(true, "begin new_app, events[of_the_old_app] new_app, end new_app, begin new_app, consent given new_app")]
        [TestCase(false, "begin new_app, consent given new_app")]
        public void AppKeysInTheQueue_WhatWaitsIsInIt(bool isReplaced, string expected)
        {
            Start(Config(NoServer));
            Record("of_the_old_app");
            Cly.ChangeAppKey("new_app");
            if (isReplaced) {
                Cly.ReplaceAllAppKeysInQueueWithCurrentAppKey();
            } else {
                Cly.RemoveDifferentAppKeysFromQueue();
            }
            CheckStoredRequests();
            GiveAll();

            Assert.AreEqual(expected, Join(StoredRequests().Select(r => $"{Name(r)} {r["app_key"]}")));
        }

        /// <summary>
        /// A server change before the decision sends nothing, to neither server. A yes sends everything to the new one, once.
        /// </summary>
        [UnityTest]
        public IEnumerator ChangeServerUrl_SendsNothingBeforeTheDecision()
        {
            using (MockServer oldServer = new MockServer { BehaviorSettings = Answer("{}") }) {
                Start(Config(oldServer.Url));
                Visit();
                Cly.ChangeServerUrl(_server.Url);
                yield return CheckSent();
                yield return CheckAsked();

                GiveAll();
                yield return CheckSent(VisitAnd("consent given"));
                yield return CheckAsked("health check", "settings");
                Assert.AreEqual(0, oldServer.Count);
            }
        }
        #endregion

        #region The health check
        /// <summary>
        /// The calls that an app makes before the decision are made without a consent, so the health check does not count them,
        /// nor the log codes of these calls. It counts warnings and the log codes that belong to no feature. After a yes, calls
        /// count.
        /// </summary>
        [UnityTest]
        public IEnumerator HealthCheck_DoesNotCountTheCallsBeforeTheDecision()
        {
            Start(Config());
            Visit();
            Cly.Events.EndEvent("never_started");
            Cly.Consents.GiveConsent(new[] { Consents.Events });
            yield return CheckAsked();

            GiveAll();
            yield return CheckAsked("health check", "settings");
            Assert.AreEqual("{}", HealthCheck()["fu"].ToString());
            Assert.AreEqual("{\"w402\":1}", Regex.Replace(HealthCheck()["lc"].ToString(), "\\s", ""));
            Assert.AreEqual(2, (int)HealthCheck()["wl"], "warnings");

            Record("with_consent");
            Assert.AreEqual(1, (int?)Cly.HealthCheck.Snapshot().SelectToken("fu.events.record"), "events with consent");
        }
        #endregion

        #region The push token
        /// <summary>
        /// The platform hands the push token over before or after the server started to require consent. Nothing about it is sent
        /// while the user is undecided. A yes sends it, or sends it again. A no takes it away from the user, once, next to the
        /// location, but only when the server has it.
        /// </summary>
        [TestCase(true, true, "begin, token token-1, token token-1, consent given")]
        [TestCase(true, false, "begin, token token-1, consent refused, token cleared, location erased")]
        [TestCase(false, true, "begin, token token-1, consent given")]
        [TestCase(false, false, "begin, consent refused, location erased")]
        public void PushToken_FollowsTheDecision(bool isSentBefore, bool isYes, string expected)
        {
            Start(Config(NoServer).SetRequiresConsent(false));
            FakePush platform = StartPush();
            if (isSentBefore) {
                platform.OnToken("token-1");
            }
            ReceiveSettings("{\"cr\":true}");
            platform.OnToken("token-1");
            CheckStoredRequests(isSentBefore ? "begin, token token-1" : "begin");

            Decide(isYes);
            CheckStoredRequests(expected);
        }

        /// <summary>
        /// The user changes before the decision. The server still has the token for the user who got it, also when the merge with
        /// the new device ID is deleted. The next no takes it away from that one, under the old device ID and with its type. The
        /// next yes moves it to the new user, as the server keeps a token for one user only.
        /// </summary>
        [TestCase(false, false, "token cleared alice 1")]
        [TestCase(false, true, "token token-1 bob 0")]
        [TestCase(true, false, "token cleared alice 1")]
        [TestCase(true, true, "token token-1 bob 0")]
        public void PushToken_AfterAnotherDeviceId(bool isMerge, bool isYes, string expected)
        {
            Start(Config(NoServer).SetDeviceId(null).SetRequiresConsent(false));
            string alice = Cly.Device.DeviceId;
            StartPush().OnToken("token-1");
            ReceiveSettings("{\"cr\":true}");
            _ = isMerge ? Cly.Device.ChangeDeviceIdWithMerge("bob") : Cly.Device.ChangeDeviceIdWithoutMerge("bob");
            CheckStoredRequests("begin", "token token-1");

            Decide(isYes);
            IEnumerable<NameValueCollection> tokens = StoredRequests().Skip(2).Where(r => r["token_session"] != null);
            Assert.AreEqual(expected, Join(tokens.Select(r => $"{Name(r)} {r["device_id"].Replace(alice, "alice")} {r["t"]}")));
        }

        /// <summary>
        /// After a yes, a change of the user takes the token away as ever. The next user has none until their yes, and their no
        /// has nothing to take away.
        /// </summary>
        [TestCase(true, "begin, token token-1, consent given")]
        [TestCase(false, "consent refused, location erased")]
        public void PushToken_AfterAYesAndAnotherUser(bool isYes, string expected)
        {
            Start(Config(NoServer));
            FakePush platform = StartPush();
            GiveAll();
            platform.OnToken("token-1");
            _ = Cly.Device.ChangeDeviceIdWithoutMerge("bob");
            CheckStoredRequests("begin", "consent given", "token token-1", "token cleared", "end");

            Decide(isYes);
            Assert.AreEqual(expected, Names(StoredRequests().Skip(5)));
        }

        /// <summary>
        /// The app key changes before the decision. The old app still has the token, so a no takes it away there.
        /// </summary>
        [Test]
        public void PushToken_AfterAnotherAppKey()
        {
            Start(Config(NoServer).SetRequiresConsent(false));
            StartPush().OnToken("token-1");
            ReceiveSettings("{\"cr\":true}");
            Cly.ChangeAppKey("new_app");
            RemoveAll();

            CheckStoredRequests("begin", "token token-1", "consent refused", "token cleared", "location erased");
            Assert.AreEqual("app_key, app_key, new_app, app_key, new_app", Join(StoredRequests().Select(r => r["app_key"])));
        }

        /// <summary>
        /// After a yes, a merge moves the token to the new device ID, so a later no takes it away from that one.
        /// </summary>
        [Test]
        public void PushToken_AfterAMergeWithConsent()
        {
            Start(Config(NoServer));
            FakePush platform = StartPush();
            CheckStoredRequests();
            GiveAll();
            platform.OnToken("token-1");
            _ = Cly.Device.ChangeDeviceIdWithMerge("bob");
            RemoveAll();

            Assert.AreEqual("token token-1 alice, token cleared bob", Join(StoredRequests().Where(r => r["token_session"] != null).Select(r => $"{Name(r)} {r["device_id"]}")));
        }
        #endregion

        #region Other threads
        /// <summary>
        /// The calls that record. Each one brings the word "late" into a request, some of them only with what "UseWhatIsLeft"
        /// does.
        /// </summary>
        private static readonly Dictionary<string, Action> RecordingCalls = new Dictionary<string, Action> {
            { "RecordEventAsync", () => Record("late") },
            { "StartEvent", () => Cly.Events.StartEvent("late") },
            { "StartView", () => Cly.Views.StartView("late") },
            { "RecordOpenViewAsync", () => _ = Cly.Views.RecordOpenViewAsync("late") },
            { "ReportActionAsync", () => _ = Cly.Views.ReportActionAsync("late", 1, 2, 3, 4) },
            { "SendCrashReportAsync", () => Crash("late") },
            { "an exception that Unity caught", () => Cly.CrashReports.SendAutomaticCrashReport("late", "Shop.Update ()") },
            { "AddBreadcrumbs", () => Cly.CrashReports.AddBreadcrumbs("late") },
            { "SetLocation", () => Cly.Location.SetLocation("TR", "late", null, null) },
            { "SetProperty", () => Cly.UserProfile.SetProperty("late", 1) },
            { "SetUserDetailsAsync", () => _ = Cly.UserDetails.SetUserDetailsAsync(new CountlyUserDetailsModel(Values("late", 1))) },
            { "SetCustomUserDetails", () => Cly.UserDetails.SetCustomUserDetails(Values("late", 1)) },
            { "Set", () => Cly.UserDetails.Set("late", "1") },
            { "SetOnce", () => Cly.UserDetails.SetOnce("late", "1") },
            { "Increment", () => Cly.UserDetails.Increment("late") },
            { "IncrementBy", () => Cly.UserDetails.IncrementBy("late", 2) },
            { "Multiply", () => Cly.UserDetails.Multiply("late", 2) },
            { "Max", () => Cly.UserDetails.Max("late", 2) },
            { "Min", () => Cly.UserDetails.Min("late", 2) },
            { "Push", () => Cly.UserDetails.Push("late", new[] { "1" }) },
            { "PushUnique", () => Cly.UserDetails.PushUnique("late", new[] { "1" }) },
            { "Pull", () => Cly.UserDetails.Pull("late", new[] { "1" }) }
        };

        /// <summary>
        /// A no, or another user, comes from another thread in the middle of a call that records, right when the call has found
        /// that it may record. It counts for this call too: what the call was about to record is not in any request, also not
        /// after a later yes. When the other thread does nothing, it is.
        /// </summary>
        [Test]
        public void OtherThread_DeletesInTheMiddleOfACall()
        {
            foreach (string deletion in new[] { "nothing", "a no", "another user" }) {
                List<string> sent = new List<string>();
                foreach (KeyValuePair<string, Action> call in RecordingCalls) {
                    EmptyTheDevice();
                    Start(Config(NoServer));
                    Interrupt(call.Value, "CheckConsentInternal", () => {
                        if (deletion == "a no") {
                            RemoveAll();
                        } else if (deletion == "another user") {
                            _ = Cly.Device.ChangeDeviceIdWithoutMerge("bob");
                        }
                    });
                    GiveAll();
                    UseWhatIsLeft();
                    if ((Details(StoredRequests()) + EventsAsText()).Contains("late")) {
                        sent.Add(call.Key);
                    }
                }

                Assert.AreEqual(deletion == "nothing" ? Join(RecordingCalls.Keys) : "", Join(sent), "calls whose data is sent after " + deletion);
            }
        }

        /// <summary>
        /// Another user comes from another thread in the middle of a decision, when it makes its first request. The decision
        /// counts for the user of its start: all of its requests have their device ID.
        /// </summary>
        [TestCase(true, "begin alice, consent given alice, end alice")]
        [TestCase(false, "consent refused alice, location erased alice")]
        public void OtherThread_ChangesTheUserInTheMiddleOfADecision(bool isYes, string expected)
        {
            Start(Config(NoServer));
            CheckStoredRequests();

            Interrupt(() => Decide(isYes), "AddRequestToQueue", () => _ = Cly.Device.ChangeDeviceIdWithoutMerge("bob"));
            Assert.AreEqual(expected, Join(StoredRequests().Select(r => $"{Name(r)} {r["device_id"]}")));
            Assert.AreEqual("bob", Cly.Device.DeviceId);
            CheckConsent(false);
        }

        /// <summary>
        /// When another user or another app comes from another thread, the session begins on the main thread later. A no in the
        /// middle of that deletes the begin too.
        /// </summary>
        [TestCase("another user")]
        [TestCase("another app")]
        public void OtherThread_RefusesWhileASessionBegins(string change)
        {
            Start(Config(NoServer));
            OnAnotherThread(() => {
                if (change == "another user") {
                    _ = Cly.Device.ChangeDeviceIdWithoutMerge("bob");
                } else {
                    Cly.ChangeAppKey("new_app");
                }
            });
            CheckStoredRequests();

            Interrupt(RunAFrame, "CheckConsentInternal", RemoveAll);
            CheckStoredRequests("consent refused", "location erased");
        }

        /// <summary>
        /// The user decides while several threads record without a pause. After a yes every event is there once, in the order of
        /// its thread. After a no there is none.
        /// </summary>
        [TestCase(true)]
        [TestCase(false)]
        public void OtherThreads_RecordDuringTheDecision(bool isYes)
        {
            const int Threads = 4;
            const int PerThread = 100;
            Start(Config(NoServer).SetEventQueueSizeToSend(7));
            int recorded = 0;
            Task[] threads = Enumerable.Range(0, Threads).Select(thread => Task.Factory.StartNew(() => {
                for (int i = 0; i < PerThread; i++) {
                    Record($"{thread} {i}");
                    Interlocked.Increment(ref recorded);
                }
            }, TaskCreationOptions.LongRunning)).ToArray();
            SpinWait.SpinUntil(() => Volatile.Read(ref recorded) > Threads * PerThread / 4, 20000);
            string storedBefore = Names(StoredRequests());
            Decide(isYes);
            Task.WaitAll(threads);

            Assert.AreEqual("", storedBefore, "stored requests before the decision");
            string[] events = StoredRequests().SelectMany(EventsOf).Concat(StoredEvents()).Select(e => (string)e["key"]).ToArray();
            for (int thread = 0; thread < Threads; thread++) {
                string[] expected = isYes ? Enumerable.Range(0, PerThread).Select(i => $"{thread} {i}").ToArray() : new string[0];
                Assert.AreEqual(expected, events.Where(e => e.StartsWith(thread + " ", StringComparison.Ordinal)).ToArray());
            }
        }
        #endregion

        #region Random runs
        /// <summary>
        /// Random calls, with decisions, other users, new device IDs, new requirements of the server and new starts of the app
        /// between them. After each call the device has stored what was recorded with a consent, or while none was required, and
        /// nothing else: each event and crash once, in its order and for its user. The number of a run decides its calls, so one
        /// that failed can be played again.
        /// </summary>
        [Test]
        public void RandomCalls_AreStoredOnlyWithAConsent()
        {
            for (int run = 1; run <= 25; run++) {
                EmptyTheDevice();
                PlayRandomCalls(new System.Random(run), "run " + run);
            }
        }

        private void PlayRandomCalls(System.Random random, string calls)
        {
            // Each one is "[number of the user] [name]"
            List<string> kept = new List<string>();
            List<string> waiting = new List<string>();
            Dictionary<string, int> userOfDevice = new Dictionary<string, int> { { "alice", 0 } };
            int user = 0;
            bool isRequired = true;
            bool? decision = null;
            CountlyConfiguration config = Config(NoServer).SetEventQueueSizeToSend(1 + random.Next(5));
            Start(config);

            for (int id = 0; id < 40; id++) {
                switch (random.Next(16)) {
                    case 0:
                    case 1:
                        bool isYes = random.Next(2) == 0;
                        calls += isYes ? ", yes" : ", no";
                        Decide(isYes);
                        if (isRequired) {
                            decision = isYes;
                        }
                        break;
                    case 2:
                        calls += ", another user";
                        userOfDevice.Add("device " + id, ++user);
                        _ = Cly.Device.ChangeDeviceIdWithoutMerge("device " + id);
                        waiting.Clear();
                        decision = null;
                        break;
                    case 3:
                        calls += ", another device ID";
                        userOfDevice.Add("device " + id, user);
                        _ = Cly.Device.ChangeDeviceIdWithMerge("device " + id);
                        break;
                    case 4:
                    case 5:
                        isRequired = !isRequired;
                        calls += isRequired ? ", required" : ", not required";
                        ReceiveSettings(isRequired ? "{\"cr\":true}" : "{\"cr\":false}");
                        break;
                    case 6:
                        calls += ", start";
                        if (random.Next(2) == 0) {
                            Quit();
                        } else {
                            Kill();
                        }
                        Start(config);
                        waiting.Clear();
                        decision = null;
                        break;
                    case 7:
                        calls += ", pause";
                        Pause();
                        break;
                    case 8:
                        calls += ", resume";
                        Resume();
                        break;
                    case 9:
                        calls += ", send";
                        Cly.AttemptToSendStoredRequests();
                        break;
                    default:
                        bool isEvent = random.Next(3) > 0;
                        string name = (isEvent ? "event " : "crash ") + id;
                        calls += ", " + name;
                        waiting.Add($"{user} {name}");
                        if (isEvent) {
                            Record(name);
                        } else {
                            Crash(name);
                        }
                        break;
                }

                if (!isRequired || decision == true) {
                    kept.AddRange(waiting);
                }
                if (!isRequired || decision != null) {
                    waiting.Clear();
                }
                CheckKept(kept, userOfDevice, user, calls);
            }
        }

        /// <summary>
        /// Compares the stored events and crashes with the ones that have to be kept.
        /// </summary>
        private void CheckKept(List<string> kept, Dictionary<string, int> userOfDevice, int user, string calls)
        {
            NameValueCollection[] requests = StoredRequests();
            IEnumerable<string> events = requests.SelectMany(r => EventsOf(r).Select(e => $"{userOfDevice[r["device_id"]]} {e["key"]}"))
                .Concat(StoredEvents().Select(e => $"{user} {e["key"]}"));
            IEnumerable<string> crashes = requests.Where(r => r["crash"] != null).Select(r => $"{userOfDevice[r["device_id"]]} {JObject.Parse(r["crash"])["_name"]}");
            Assert.AreEqual(Join(kept.OrderBy(name => name.Contains("crash"))), Join(events.Concat(crashes)), calls);
        }
        #endregion

        #region The app under test
        /// <summary>
        /// A configuration that requires consent, without the option.
        /// </summary>
        private CountlyConfiguration ConsentConfig(string url = null)
        {
            CountlyConfiguration config = new CountlyConfiguration("app_key", url ?? _server.Url).SetDeviceId("alice").SetRequiresConsent(true);
            config.SafeEventIDGenerator = new CustomIdProvider();
            config.SafeViewIDGenerator = new CustomIdProvider();
            return config;
        }

        /// <summary>
        /// A configuration that requires consent, with the option.
        /// </summary>
        private CountlyConfiguration Config(string url = null)
        {
            return ConsentConfig(url).EnableTempConsentMode();
        }

        /// <summary>
        /// A configuration that requires and gives all consents.
        /// </summary>
        private CountlyConfiguration GivenConfig(string url = null)
        {
            CountlyConfiguration config = ConsentConfig(url);
            config.GiveConsent(AllConsents);
            return config;
        }

        private static void Start(CountlyConfiguration config)
        {
            Cly.Init(config);
        }

        /// <summary>
        /// Closes the app as Unity does it.
        /// </summary>
        private static void Quit()
        {
            Cly.SendMessage("OnApplicationQuit");
            UnityEngine.Object.DestroyImmediate(Cly);
        }

        /// <summary>
        /// Ends the app without a word to the SDK, as a phone does it with an app in the background.
        /// </summary>
        private static void Kill()
        {
            Cly.RequestHelper.StopSending();
            Cly.CloseDBConnection();
            UnityEngine.Object.DestroyImmediate(Cly);
        }

        private static void Pause()
        {
            Cly.SendMessage("OnApplicationPause", true);
        }

        private static void Resume()
        {
            Cly.SendMessage("OnApplicationPause", false);
        }

        /// <summary>
        /// Runs something on another thread and waits for its end.
        /// </summary>
        private static void OnAnotherThread(Action action)
        {
            Task.Factory.StartNew(action, TaskCreationOptions.LongRunning).Wait();
        }

        /// <summary>
        /// Makes a call, and lets another thread do something in the middle of it, when the SDK logs this message.
        /// </summary>
        private static void Interrupt(Action call, string message, Action other)
        {
            Thread thread = new Thread(() => other()) { IsBackground = true };
            bool isStarted = false;
            Cly.Configuration.SetLogListener((log, _) => {
                if (!isStarted && log.Contains(message)) {
                    isStarted = true;
                    thread.Start();
                    // It has to wait for the end of the call when the call holds the lock of the SDK
                    thread.Join(100);
                }
            });
            call();
            Assert.IsTrue(isStarted, "the call was not interrupted");
            thread.Join();
            RunAFrame();
        }

        /// <summary>
        /// Does what other threads have left for the main thread, as the next frame does it.
        /// </summary>
        private static void RunAFrame()
        {
            CountlyMainThreadHandler.Instance.SendMessage("Update");
        }

        private static void GiveAll()
        {
            Cly.Consents.GiveConsentAll();
        }

        private static void RemoveAll()
        {
            Cly.Consents.RemoveAllConsent();
        }

        /// <summary>
        /// Gives or removes the consent, for all features or for the given ones.
        /// </summary>
        private static void Decide(bool isYes, Consents[] features = null)
        {
            if (features != null) {
                (isYes ? (Action<Consents[]>)Cly.Consents.GiveConsent : Cly.Consents.RemoveConsent)(features);
            } else if (isYes) {
                GiveAll();
            } else {
                RemoveAll();
            }
        }

        private static void Record(string key)
        {
            _ = Cly.Events.RecordEventAsync(key);
        }

        private static void Crash(string message)
        {
            _ = Cly.CrashReports.SendCrashReportAsync(message, "Shop.Open ()");
        }

        /// <summary>
        /// What a user does in the app, one of each kind that is a request of its own.
        /// </summary>
        private static void Visit()
        {
            Cly.Views.StartView("Shop");
            Record("opened_the_shop");
            Cly.UserProfile.SetProperty("name", "Ada");
            Cly.UserProfile.Save();
            Crash("broken_shop");
            Cly.Location.SetLocation("TR", "Izmir", null, null);
        }

        private static string[] VisitAnd(params string[] more)
        {
            return VisitRequests.Concat(more).ToArray();
        }

        /// <summary>
        /// What the SDK keeps for a later request: a timed event, a breadcrumb, and changes of the profile that are not saved.
        /// </summary>
        private static void RecordWithoutARequest()
        {
            Cly.Events.StartEvent("late");
            Cly.CrashReports.AddBreadcrumbs("late");
            Cly.UserProfile.SetProperty("late", 1);
            Cly.UserDetails.Set("late", "1");
        }

        /// <summary>
        /// Makes requests of whatever the SDK still keeps. When it keeps nothing, only the crash is recorded.
        /// </summary>
        private static void UseWhatIsLeft()
        {
            Cly.Events.EndEvent("late");
            Cly.Views.StopViewWithName("Shop");
            Cly.UserProfile.Save();
            _ = Cly.UserDetails.SaveAsync();
            Crash("of_now");
        }

        /// <summary>
        /// Uses the features that need the server.
        /// </summary>
        /// <returns>the request for the remote config values</returns>
        private static Task<CountlyResponse> UseFeaturesOfTheServer()
        {
            _ = Cly.StarRating.ReportStarRatingAsync("android", "1.0", 5);
            _ = Cly.Events.RecordEventAsync("[CLY]_nps", Values("rating", 9));
            return Cly.RemoteConfigs.Update();
        }

        /// <summary>
        /// An earlier run of the app with consent. It cannot reach the server, and dies with an event that is in no request yet.
        /// </summary>
        private void RunWithConsent()
        {
            Start(GivenConfig(NoServer));
            Crash("of_the_earlier_run");
            Record("of_the_earlier_run");
            Kill();
        }

        private static string[] EarlierRunAnd(params string[] more)
        {
            return new[] { "consent given", "begin", "crash of_the_earlier_run", "events[of_the_earlier_run]" }.Concat(more).ToArray();
        }

        /// <summary>
        /// A run in which the user does not have to decide, from init until the app closes.
        /// </summary>
        /// <returns>the requests with all parameters, everything the device has stored, and what the app is told about the consent
        /// at each step of the SDK, without repetitions</returns>
        private string RunWithADecision(string situation, CountlyConfiguration config)
        {
            EmptyTheDevice();
            bool isConsentRequired = situation != "no consent is required";
            config.SetRequiresConsent(isConsentRequired);
            if (situation == "the configuration names every feature") {
                config.GiveConsent(AllConsents.Reverse().ToArray());
            } else if (isConsentRequired) {
                config.CreateConsentGroup("some", AllConsents.Skip(4).ToArray());
                config.CreateConsentGroup("others", AllConsents.Take(5).ToArray());
                config.GiveConsentToGroup(new[] { "some", "others" });
            }

            Countly cly = Cly;
            List<string> answers = new List<string>();
            bool isAsking = false;
            config.SetLogListener(delegate {
                if (!isAsking && CountlyMainThreadHandler.Instance.IsMainThread()) {
                    isAsking = true;
                    string answer = cly.Consents.CheckConsent(Consents.Events) ? "yes" : "no";
                    if (answers.LastOrDefault() != answer) {
                        answers.Add(answer);
                    }
                    isAsking = false;
                }
            });

            Start(config);
            CheckConsent(true);
            Visit();
            RecordWithoutARequest();
            TestUtility.ElapseSessionTimer(Cly, 60);
            Pause();
            Resume();
            _ = Cly.Device.ChangeDeviceIdWithMerge("ada");
            if (!isConsentRequired) {
                Cly.Consents.RemoveConsent(new[] { Consents.Events });
                RemoveAll();
                RecordWithoutARequest();
                _ = Cly.Device.ChangeDeviceIdWithoutMerge("bob");
                Visit();
            }
            UseWhatIsLeft();
            string requests = Details(StoredRequests());
            Quit();
            return $"{requests}\n{WithoutTimes(Stored())}\n{Join(answers)}";
        }

        /// <summary>
        /// Stands in for the push service of the platform. The test hands the token over.
        /// </summary>
        private sealed class FakePush : INotificationsService
        {
            internal int TimesAsked;
            internal Action<string> OnToken;
            public bool IsInitializedWithoutError { get; set; }

            public void GetToken(Action<string> result)
            {
                TimesAsked++;
                OnToken = result;
            }

            public void OnNotificationClicked(Action<string, int> result) { /* not tested here */ }
            public void OnNotificationReceived(Action<string> result) { /* not tested here */ }
            public Task<CountlyResponse> ReportPushActionAsync() { return Task.FromResult(default(CountlyResponse)); }
        }

        /// <summary>
        /// Turns push notifications on, with a stand-in for the platform.
        /// </summary>
        private static FakePush StartPush()
        {
            FakePush platform = new FakePush();
            Cly.Configuration.SetNotificationMode(TestMode.ProductionToken);
            PushCountlyService push = new PushCountlyService(Cly.Configuration, new CountlyLogHelper(Cly.Configuration), Cly.RequestHelper, platform, Cly.Notifications, Cly.Consents);
            // It takes the place of the service that the SDK made for the platform of the test
            Cly.Device.Listeners[0] = push;
            typeof(Countly).GetField("_push", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(Cly, push);
            push.OnInitializationCompleted();
            return platform;
        }

        private static string Answer(string settings)
        {
            return "{\"v\":2,\"t\":1742459739383,\"c\":" + settings + "}";
        }

        /// <summary>
        /// Leaves the settings of the server on the device, as an earlier run does.
        /// </summary>
        private static void StoreSettings(string settings)
        {
            PlayerPrefs.SetString(BehaviorSettingsCountlyService.StorageKey, Answer(settings));
        }

        /// <summary>
        /// Hands the SDK an answer with settings of the server.
        /// </summary>
        private static void ReceiveSettings(string settings)
        {
            Assert.IsTrue(Cly.BehaviorSettings.UseAnswer(Answer(settings)));
        }

        private static Dictionary<string, object> Values(string key, object value)
        {
            return new Dictionary<string, object> { { key, value } };
        }

        private static long Now()
        {
            return DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        }

        /// <summary>
        /// The times of many calls in one millisecond run ahead of the clock. This waits until the clock has passed the ones that
        /// the tests before took.
        /// </summary>
        private static void WaitForTheClock()
        {
            long next = TimeMetricModel.GetUniqueMilliSecTimeStamp(Now());
            Thread.Sleep((int)Math.Max(0, next - Now()) + 1);
        }
        #endregion

        #region What the server gets
        /// <summary>
        /// The requests that arrived since the last "StartNewCheck".
        /// </summary>
        private NameValueCollection[] Arrived()
        {
            return _server.Requests().Skip(_checkedRequests).Where(r => r[MockServer.PathKey] != EndOfTheLine).ToArray();
        }

        /// <summary>
        /// The requests that came from the request queue, in their order, all or the ones whose name starts like this. Only these
        /// have the number of the remaining requests.
        /// </summary>
        private NameValueCollection[] Sent(string name = "")
        {
            return Arrived().Where(r => r["rr"] != null && Name(r).StartsWith(name, StringComparison.Ordinal)).ToArray();
        }

        /// <summary>
        /// The requests that go past the queue, by their names, all or the ones with this name.
        /// </summary>
        private NameValueCollection[] Asked(string name = "")
        {
            return Arrived().Where(r => r["rr"] == null && Name(r).StartsWith(name, StringComparison.Ordinal)).OrderBy(Name, StringComparer.Ordinal).ToArray();
        }

        /// <summary>
        /// Lets the next checks leave out the requests that have arrived until now.
        /// </summary>
        private void StartNewCheck()
        {
            _checkedRequests = _server.Count;
        }

        /// <summary>
        /// Waits until the SDK has sent what it can send, and checks the requests from the queue.
        /// </summary>
        private IEnumerator CheckSent(params string[] expected)
        {
            yield return Settle();
            Assert.AreEqual(Join(expected), Names(Sent()), "requests from the queue");
        }

        /// <summary>
        /// Waits until the SDK has sent what it can send, and checks the requests that go past the queue.
        /// </summary>
        private IEnumerator CheckAsked(params string[] expected)
        {
            DateTime timeout = DateTime.UtcNow.AddSeconds(20);
            do {
                yield return Settle();
            } while (Asked().Length < expected.Length && DateTime.UtcNow < timeout);
            Assert.AreEqual(Join(expected), Names(Asked()), "requests past the queue");
        }

        /// <summary>
        /// Waits until the queue is empty and nothing is on its way to the server any more. A request of the test stands behind
        /// the ones of the SDK each time, so a slow computer only takes longer for it.
        /// </summary>
        private IEnumerator Settle()
        {
            DateTime timeout = DateTime.UtcNow.AddSeconds(20);
            int quietRounds = 0;
            while (quietRounds < 2 && DateTime.UtcNow < timeout) {
                int before = Arrived().Length;
                yield return null;
                yield return null;
                yield return Task.Run(() => WebRequest.Create(_server.Url + EndOfTheLine).GetResponse().Close()).AsCoroutine();
                bool isBusy = (Cly.RequestHelper._requestRepo?.Count ?? 0) > 0 || Arrived().Length > before;
                quietRounds = isBusy ? 0 : quietRounds + 1;
            }
        }

        private static IEnumerator Until(Func<bool> condition)
        {
            DateTime timeout = DateTime.UtcNow.AddSeconds(20);
            while (!condition() && DateTime.UtcNow < timeout) {
                yield return null;
            }
            Assert.IsTrue(condition(), "timed out");
        }

        /// <summary>
        /// The counters in the health check that arrived.
        /// </summary>
        private JObject HealthCheck()
        {
            return JObject.Parse(Asked("health check").Single()["hc"]);
        }

        /// <summary>
        /// Checks what the app is told about the consent of each feature: all have it, or none.
        /// </summary>
        private static void CheckConsent(bool isGiven)
        {
            string given = Join(AllConsents.Where(Cly.Consents.CheckConsent).Select(feature => feature.ToString()));
            Assert.AreEqual(isGiven ? Join(AllConsents.Select(feature => feature.ToString())) : "", given, "features with consent");
        }

        /// <summary>
        /// Checks that the settings request and the health check, which can make a user of a device ID the server does not know,
        /// arrived behind the merge request.
        /// </summary>
        private void CheckThatTheMergeWentFirst()
        {
            string[] order = Arrived().Select(Name).ToArray();
            Assert.Less(Array.IndexOf(order, "merge"), Array.IndexOf(order, "settings"), "the settings request");
            Assert.Less(Array.IndexOf(order, "merge"), Array.IndexOf(order, "health check"), "the health check");
        }

        /// <summary>
        /// Checks that a request with the first view and the first event of a user names no view and no event from before, which
        /// the server does not know or knows from somebody else.
        /// </summary>
        private static void CheckFirstEvents(NameValueCollection request, string view)
        {
            JObject[] events = EventsOf(request).ToArray();
            Assert.AreEqual("", (string)events[0]["pvid"], "the view before the first one");
            Assert.AreEqual(view, (string)events[1]["cvid"], "the view of the first event");
            Assert.AreEqual("", (string)events[1]["peid"], "the event before the first one");
        }

        /// <summary>
        /// Uses the features that need the server, and checks that the call for the remote config values is refused at once. What
        /// the others record must not be in a request later.
        /// </summary>
        private static void CheckThatTheFeaturesOfTheServerWait()
        {
            Task<CountlyResponse> remoteConfig = UseFeaturesOfTheServer();
            Assert.IsTrue(remoteConfig.IsCompleted, "the server is asked for the remote config values");
            Assert.IsFalse(remoteConfig.Result.IsSuccess, "there are remote config values");
        }

        private static int CountedLogCode(string code)
        {
            return (int?)Cly.HealthCheck.Snapshot()["lc"][code] ?? 0;
        }
        #endregion

        #region What the device has stored
        /// <summary>
        /// Checks that the device has stored the device ID, the marks that every start leaves, the given lines, and nothing else.
        /// </summary>
        private void CheckStored(string deviceId, DeviceIdType type = DeviceIdType.DeveloperProvided, params string[] more)
        {
            string[] expected = { "Countly.FirstAppLaunch = 1", "Countly.SchemaVersion = 3", "DeviceID = " + deviceId, "DeviceIDType = " + (int)type };
            Assert.AreEqual(string.Join("; ", expected.Concat(more).OrderBy(line => line, StringComparer.Ordinal)), Stored(), "what the device has stored");
        }

        /// <summary>
        /// Everything the device has stored: the value of each key in the PlayerPrefs, and the rows of each table in the
        /// database. Unity does not list the keys, so this tries every text constant of the SDK, which is where it has its keys.
        /// </summary>
        private string Stored()
        {
            IEnumerable<string> constants = typeof(Countly).Assembly.GetTypes()
                .SelectMany(type => type.GetFields(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                .Where(field => field.IsLiteral && field.FieldType == typeof(string)).Select(field => (string)field.GetValue(null))
                .Where(text => !string.IsNullOrEmpty(text)).Distinct();
            List<string> stored = constants.Where(PlayerPrefs.HasKey).Select(key => $"{key} = {StoredValue(key)}").ToList();

            UseDatabase(database => {
                // The database also lists a table of its own, which has no rows and cannot be read
                foreach (string table in database.GetDatabase().GetSchemata().Keys.Where(name => !name.StartsWith("__", StringComparison.Ordinal))) {
                    long rows = database.SelectCount("from " + table);
                    if (rows > 0) {
                        stored.Add($"{rows} rows in {table}");
                    }
                }
            });
            return string.Join("; ", stored.OrderBy(line => line, StringComparer.Ordinal));
        }

        private static string StoredValue(string key)
        {
            // Unity gives no text for a number
            string text = PlayerPrefs.GetString(key, "");
            return text.Length > 0 ? text : PlayerPrefs.GetInt(key).ToString();
        }

        /// <summary>
        /// Checks the requests in the database by their names, the oldest first.
        /// </summary>
        private void CheckStoredRequests(params string[] expected)
        {
            Assert.AreEqual(Join(expected), Names(StoredRequests()), "stored requests");
        }

        /// <summary>
        /// Checks the events in the database that are in no request yet by their names, the oldest first.
        /// </summary>
        private void CheckStoredEvents(params string[] expected)
        {
            Assert.AreEqual(Join(expected), Join(EventNames(StoredEvents())), "stored events");
        }

        /// <summary>
        /// The requests in the database, the oldest first.
        /// </summary>
        private NameValueCollection[] StoredRequests()
        {
            NameValueCollection[] requests = null;
            UseDatabase(database => requests = database.Select<RequestEntity>("from Requests order by Id asc")
                .Select(row => CountlyUtils.ParseQueryString((string)JObject.Parse(row.Json)["RequestData"])).ToArray());
            return requests;
        }

        /// <summary>
        /// The events in the database that are in no request yet, the oldest first.
        /// </summary>
        private JObject[] StoredEvents()
        {
            JObject[] events = null;
            UseDatabase(database => events = database.Select<EventEntity>("from NonViewEvents order by Id asc").Select(row => JObject.Parse(row.Json)).ToArray());
            return events;
        }

        /// <summary>
        /// Hands over the database that the SDK has open, or opens the file while the app is closed.
        /// </summary>
        private void UseDatabase(Action<AutoBox> use)
        {
            if (Cly.IsSDKInitialized) {
                use((AutoBox)typeof(Dao<RequestEntity>).GetField("Auto", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(Cly.StorageHelper.RequestDao));
                return;
            }

            DB.Root(_folder);
            DB file = new DB(3);
            try {
                use(file.Open());
            } finally {
                file.Close();
            }
        }

        /// <summary>
        /// The words of the visit that are in a file of the SDK, in one of the encodings a text can have there.
        /// </summary>
        private string[] WordsInTheFiles()
        {
            string[] files = Directory.GetFiles(_folder).Select(File.ReadAllBytes)
                .SelectMany(bytes => new[] { Encoding.UTF8.GetString(bytes), Encoding.Unicode.GetString(bytes) }).ToArray();
            return WordsOfTheVisit.Where(word => files.Any(text => text.Contains(word))).ToArray();
        }
        #endregion

        #region Names
        private static string Join(IEnumerable<string> names)
        {
            return string.Join(", ", names);
        }

        private static string Names(IEnumerable<NameValueCollection> requests)
        {
            return Join(requests.Select(Name));
        }

        /// <summary>
        /// The short name of a request, or all of its parameters when it is of no known kind.
        /// </summary>
        private static string Name(NameValueCollection request)
        {
            if (request["events"] != null) {
                return "events[" + Join(EventNames(EventsOf(request))) + "]";
            }
            if (request["consent"] != null) {
                bool[] values = JObject.Parse(request["consent"]).Properties().Select(consent => (bool)consent.Value).ToArray();
                return values.Length != AllConsents.Length || values.Distinct().Count() > 1 ? "consent for some" : values[0] ? "consent given" : "consent refused";
            }
            if (request["crash"] != null) {
                return "crash " + JObject.Parse(request["crash"])["_name"];
            }
            if (request["token_session"] != null) {
                string token = TestUtility.PushToken(request);
                return token == "" ? "token cleared" : "token " + token;
            }

            string[] kinds = {
                "begin_session", "begin", "end_session", "end", "session_duration", "update", "old_device_id", "merge", "user_details", "user", "hc", "health check"
            };
            for (int i = 0; i < kinds.Length; i += 2) {
                if (request[kinds[i]] != null) {
                    return kinds[i + 1];
                }
            }
            if (request["city"] != null || request["location"] == "") {
                return request["city"] != null ? "location " + request["city"] : "location erased";
            }
            return request["method"] == "sc" ? "settings" : request["method"] == "rc" ? "remote config" : Details(new[] { request });
        }

        private static IEnumerable<JObject> EventsOf(NameValueCollection request)
        {
            return request["events"] == null ? new JObject[0] : JArray.Parse(request["events"]).Cast<JObject>();
        }

        private static IEnumerable<string> EventNames(IEnumerable<JObject> events)
        {
            foreach (JObject e in events) {
                JToken segmentation = e["segmentation"];
                bool isView = (string)e["key"] == "[CLY]_view";
                yield return !isView ? (string)e["key"]
                    : segmentation["visit"] == null ? "-" + segmentation["name"]
                    : "+" + segmentation["name"] + (segmentation["start"] == null ? "" : " start");
            }
        }

        private string EventsAsText()
        {
            return string.Join("\n", StoredEvents().Select(e => e.ToString()));
        }

        /// <summary>
        /// The parameters of requests, without the times, which are different in every run.
        /// </summary>
        private static string Details(IEnumerable<NameValueCollection> requests)
        {
            return string.Join("\n", requests.Select(r => WithoutTimes(string.Join("&", r.AllKeys.Where(key => key != null).OrderBy(key => key, StringComparer.Ordinal).Select(key => key + "=" + r[key])))));
        }

        private static string WithoutTimes(string text)
        {
            return Regex.Replace(text, "(timestamp|hour|dow|session_duration|dur|_run)(\"?\\s*[=:]\\s*\"?)[0-9.,E+-]+", "$1$2*");
        }

        private static string BreadcrumbsOf(NameValueCollection request)
        {
            return (string)JObject.Parse(request["crash"])["_logs"];
        }
        #endregion

        /// <summary>
        /// Ends the run and deletes everything the device has stored.
        /// </summary>
        private void EmptyTheDevice()
        {
            TestUtility.TestCleanup();
            PlayerPrefs.DeleteAll();
            DeleteFolder();
            _folder = Path.Combine(Path.GetTempPath(), "countly_temp_consent_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_folder);
            StorageAndMigrationHelper.DatabaseFolder = _folder;
        }

        private void DeleteFolder()
        {
            if (_folder != null) {
                Directory.Delete(_folder, true);
                _folder = null;
            }
        }

        [SetUp]
        public void Begin()
        {
            EmptyTheDevice();
            WaitForTheClock();
            _checkedRequests = 0;
            _server = new MockServer { BehaviorSettings = Answer("{}") };
        }

        [TearDown]
        public void End()
        {
            TestUtility.TestCleanup();
            PlayerPrefs.DeleteAll();
            StorageAndMigrationHelper.DatabaseFolder = null;
            DeleteFolder();
            _server.Dispose();
        }
    }
}
