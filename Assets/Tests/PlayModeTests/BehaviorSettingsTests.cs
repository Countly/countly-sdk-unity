using System.Collections;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using Plugins.CountlySDK;
using Plugins.CountlySDK.Enums;
using Plugins.CountlySDK.Models;
using Plugins.CountlySDK.Persistance.Repositories;
using Plugins.CountlySDK.Services;
using UnityEngine;
using UnityEngine.TestTools;
// Newer Unity versions have a TestMode in UnityEngine.TestTools too.
using TestMode = Plugins.CountlySDK.Enums.TestMode;

namespace Assets.Tests.PlayModeTests
{
    /// <summary>
    /// The SDK behavior settings of the server decide which features work and which limits apply, before the developer does.
    /// </summary>
    public class BehaviorSettingsTests
    {
        /// <summary>
        /// The provided settings stand in for the answer of the server only. Once there is one, a setting it does not have comes
        /// from the developer, also at the next start.
        /// </summary>
        [Test]
        public void Layers_ServerThenProvidedThenDeveloper()
        {
            CountlyConfiguration config = TestUtility.CreateBaseConfig().SetMaxKeyLength(50).SetMaxValueSize(60).SetSDKBehaviorSettings(Answer("{\"lkl\":40}"));
            Countly cly = InitSDK(config);
            Assert.AreEqual(40, config.GetMaxKeyLength());
            Assert.AreEqual(60, config.GetMaxValueSize());

            Receive(cly, "{\"lvs\":30}");
            Assert.AreEqual(50, config.GetMaxKeyLength());
            Assert.AreEqual(30, config.GetMaxValueSize());

            Quit(cly);
            InitSDK(config);
            Assert.AreEqual(50, config.GetMaxKeyLength());
            Assert.AreEqual(30, config.GetMaxValueSize());
        }

        /// <summary>
        /// Every setting with a counterpart in the configuration takes its place. An answer without settings is valid and gives
        /// all of them back to the developer.
        /// </summary>
        [Test]
        public void Settings_TakeThePlaceOfTheConfiguration()
        {
            CountlyConfiguration config = TestUtility.CreateBaseConfig().DisableAutomaticCrashReporting().SetUpdateSessionTimerDelay(70).SetRequestDropAgeHours(80);
            config.DisableAutomaticSessionTracking();
            Countly cly = InitSDK(config);
            object[] developer = Values(config);

            Receive(cly, "{\"lkl\":1,\"lvs\":2,\"lsv\":3,\"lbc\":4,\"ltlpt\":5,\"ltl\":6,\"eqs\":7,\"rqs\":8,\"dort\":9,\"sui\":10,\"acr\":true,\"ast\":true,\"cr\":true}");
            Assert.AreEqual(new object[] { 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, true, false, true }, Values(config));

            Receive(cly, "{}");
            Assert.AreEqual(new object[] { 128, 256, 100, 100, 30, 200, 100, 1000, 80, 70, false, true, false }, Values(config));
            Assert.AreEqual(developer, Values(config));
        }

        /// <summary>
        /// An answer replaces the one before it completely.
        /// </summary>
        [Test]
        public void Answers_AreNotMerged()
        {
            CountlyConfiguration config = TestUtility.CreateBaseConfig();
            Countly cly = InitSDK(config);

            Receive(cly, "{\"lkl\":10,\"lvs\":20,\"eb\":[\"a\"]}");
            Receive(cly, "{\"lkl\":15}");

            Assert.AreEqual(15, config.GetMaxKeyLength());
            Assert.AreEqual(256, config.GetMaxValueSize());
            Assert.IsTrue(config.BehaviorSettings.AllowsEvent("a"));
            Assert.AreEqual(Answer("{\"lkl\":15}"), Stored());
        }

        /// <summary>
        /// Most answers change nothing for the features. The SDK sends no request then, also while consent is required.
        /// </summary>
        [Test]
        public void Answers_WithoutAChange_SendNothing()
        {
            Countly cly = InitSDK(TestUtility.CreateBaseConfigConsent(new[] { Consents.Sessions }));
            string[] requests = Requests(cly);

            Receive(cly, "{\"tracking\":true,\"st\":true,\"lt\":true,\"cr\":true,\"lkl\":10}");
            Receive(cly, "{}");

            Assert.AreEqual(requests, Requests(cly));
        }

        /// <summary>
        /// Only a JSON object with a number "v", a number "t" and an object "c" is an answer.
        /// </summary>
        [TestCase("")]
        [TestCase("<html></html>")]
        [TestCase("null")]
        [TestCase("[]")]
        [TestCase("{\"result\":\"Success\"}")]
        [TestCase("{\"t\":1,\"c\":{}}")]
        [TestCase("{\"v\":2,\"c\":{}}")]
        [TestCase("{\"v\":2,\"t\":1}")]
        [TestCase("{\"v\":\"2\",\"t\":1,\"c\":{}}")]
        [TestCase("{\"v\":2,\"t\":\"1\",\"c\":{}}")]
        [TestCase("{\"v\":2,\"t\":1,\"c\":[]}")]
        [TestCase("{\"v\":2,\"t\":1,\"c\":null}")]
        [TestCase("{\"v\":2,\"t\":1,\"c\":{\"lkl\":5}")]
        public void InvalidAnswers_ChangeNothing(string answer)
        {
            CountlyConfiguration config = TestUtility.CreateBaseConfig();
            Countly cly = InitSDK(config);
            Receive(cly, "{\"lkl\":10}");

            Assert.IsFalse(cly.BehaviorSettings.UseAnswer(answer));

            Assert.AreEqual(10, config.GetMaxKeyLength());
            Assert.AreEqual(Answer("{\"lkl\":10}"), Stored());
        }

        /// <summary>
        /// A value of a wrong type or outside its range counts as missing, with a warning. The other settings of the answer
        /// apply.
        /// </summary>
        [Test]
        public void InvalidValues_CountAsMissing()
        {
            CountlyConfiguration config = TestUtility.CreateBaseConfig();
            Countly cly = InitSDK(config);
            object[] developer = Values(config);

            string[] invalid = {
                "\"tracking\":0", "\"networking\":null", "\"st\":\"false\"", "\"ast\":0", "\"vt\":[]", "\"cet\":{}", "\"crt\":\"\"", "\"acr\":0", "\"lt\":0", "\"cr\":1",
                "\"lkl\":0", "\"lvs\":-1", "\"lsv\":1.5", "\"lbc\":\"10\"", "\"ltlpt\":true", "\"ltl\":null", "\"eqs\":0", "\"rqs\":999999999999999999999999", "\"sui\":[5]",
                "\"scui\":0", "\"dort\":-1", "\"upcl\":0", "\"eb\":\"event\"", "\"ew\":{}", "\"upb\":1", "\"upw\":null", "\"sb\":true", "\"sw\":\"a\"", "\"esb\":[]", "\"esw\":{\"event\":\"a\"}",
                "\"bom\":1", "\"bom_at\":0", "\"bom_rqp\":0", "\"bom_ra\":0.5", "\"bom_d\":\"60\""
            };
            Receive(cly, "{" + string.Join(",", invalid) + ",\"unknown\":0}");

            BehaviorSettingsModel settings = config.BehaviorSettings;
            Assert.AreEqual(developer, Values(config));
            Assert.AreEqual(new object[] { null, null, null, null, null, null }, new object[] { settings.Tracking, settings.Networking, settings.SessionTracking, settings.ViewTracking, settings.CustomEventTracking, settings.CrashTracking });
            Assert.AreEqual(new int?[] { 4, null, 100 }, new[] { settings.FetchInterval, settings.RequestDropAge, settings.UserPropertyCacheLimit });
            Assert.IsTrue(settings.AllowsEvent("event") && settings.AllowsUserProperty("event"));
            Assert.AreEqual(1, settings.FilterSegmentation("event", new Dictionary<string, object> { { "a", 1 } }).Count);
            Assert.AreEqual(new object[] { null, 10, 0.5, 24, 60 }, new object[] { settings.BackoffMechanism, settings.BackoffAcceptedTimeout, settings.BackoffQueueShare, settings.BackoffRequestAge, settings.BackoffDuration });
            Assert.AreEqual(invalid.Length, LogCode(cly, "w121"));

            Receive(cly, "{\"lkl\":\"long\",\"lvs\":12,\"bom_rqp\":1.01}");
            Assert.AreEqual(128, config.GetMaxKeyLength());
            Assert.AreEqual(12, config.GetMaxValueSize());
            Assert.AreEqual(0.5, config.BehaviorSettings.BackoffQueueShare);
        }

        /// <summary>
        /// The settings are kept as they came, as a newer SDK can know more of them. What stands next to them in the answer
        /// belongs to other features and to the current user.
        /// </summary>
        [Test]
        public void UnknownKeys_DoNotMatter()
        {
            Countly cly = InitSDK(TestUtility.CreateBaseConfig());

            Assert.IsTrue(cly.BehaviorSettings.UseAnswer("{\"lg\":{\"e\":1},\"v\":2,\"t\":1742459739383,\"c\":{\"new\":[1],\"lkl\":10},\"gzip\":true}"));

            Assert.AreEqual(Answer("{\"new\":[1],\"lkl\":10}"), Stored());
            Assert.AreEqual(0, LogCode(cly, "w121"));
        }

        /// <summary>
        /// Stored settings that cannot be read are removed, and the start goes on with the provided ones.
        /// </summary>
        [Test]
        public void StoredSettings_ThatCannotBeRead_AreReset()
        {
            PlayerPrefs.SetString(BehaviorSettingsCountlyService.StorageKey, "{\"v\":2,\"t\":17424");
            CountlyConfiguration config = TestUtility.CreateBaseConfig().SetSDKBehaviorSettings(Answer("{\"lkl\":40}"));

            Countly cly = InitSDK(config);

            Assert.AreEqual(40, config.GetMaxKeyLength());
            Assert.AreEqual("", Stored());
            Assert.AreEqual(1, LogCode(cly, "e503"));
        }

        /// <summary>
        /// Provided settings that are not valid are ignored with a warning.
        /// </summary>
        [TestCase(null)]
        [TestCase("")]
        [TestCase("{\"lkl\":40}")]
        [TestCase("lkl=40")]
        public void ProvidedSettings_ThatAreInvalid_AreIgnored(string provided)
        {
            CountlyConfiguration config = TestUtility.CreateBaseConfig().SetSDKBehaviorSettings(provided);

            Countly cly = InitSDK(config);

            Assert.IsTrue(cly.IsSDKInitialized);
            Assert.AreEqual(128, config.GetMaxKeyLength());
            Assert.AreEqual(1, LogCode(cly, "w121"));
        }

        /// <summary>
        /// The developer's own invalid values are repaired, although the settings hide them at first.
        /// </summary>
        [Test]
        public void InvalidConfiguration_IsRepairedBelowTheSettings()
        {
            Store("{\"eqs\":5,\"sui\":5}");
            CountlyConfiguration config = TestUtility.CreateBaseConfig().SetEventQueueSizeToSend(0).SetUpdateSessionTimerDelay(-3);
            Countly cly = InitSDK(config);
            Assert.AreEqual(5, config.GetEventQueueSizeToSend());

            Receive(cly, "{}");

            Assert.AreEqual(1, config.GetEventQueueSizeToSend());
            Assert.AreEqual(1, config.GetUpdateSessionTimerDelay());
        }

        /// <summary>
        /// A number that is larger than the SDK can use means "as large as possible".
        /// </summary>
        [Test]
        public void HugeNumbers_DoNotBreakTheSDK()
        {
            Store("{\"rqs\":99999999999,\"sui\":99999999999,\"scui\":99999999999,\"dort\":99999999999,\"ast\":false}");
            CountlyConfiguration config = TestUtility.CreateBaseConfig();

            Countly cly = InitSDK(config);
            cly.BehaviorSettings.FetchIfDue();
            cly.RequestHelper.AddRequestToQueue(Request(1, hoursAgo: 1000));
            _ = cly.RequestHelper.ProcessQueue();

            Assert.AreEqual(int.MaxValue, config.GetMaxRequestQueueSize());
            Assert.AreEqual(int.MaxValue, cly.Session._sessionTimer.Interval);
            Assert.AreEqual(1, Queries(cly).Length);
        }

        /// <summary>
        /// While tracking is off, no call records anything, and each one is counted for the health check.
        /// </summary>
        [Test]
        public void TrackingOff_RecordsNothing()
        {
            Store("{\"tracking\":false}");
            Countly cly = InitSDK(TestUtility.CreateBaseConfig());
            Assert.IsEmpty(Requests(cly));
            Assert.AreEqual(0, LogCode(cly, "w505"));

            _ = cly.Events.RecordEventAsync("event");
            _ = cly.Events.RecordEventAsync(PushCountlyService.PushActionEvent("message", 0, "a"));
            cly.Events.StartEvent("timed");
            cly.Events.EndEvent("timed");
            Assert.IsNull(cly.Views.StartView("view"));
            _ = cly.CrashReports.SendCrashReportAsync("message", "stack");
            cly.CrashReports.AddBreadcrumbs("breadcrumb");
            _ = cly.StarRating.ReportStarRatingAsync("ios", "1.0", 5);
            cly.UserProfile.SetProperty("a", 1);
            cly.UserProfile.SetProperties(new Dictionary<string, object> { { "b", 1 } });
            cly.UserProfile.Increment("c");
            cly.UserDetails.SetCustomUserDetails(new Dictionary<string, object> { { "d", 1 } });
            cly.UserDetails.Increment("e");
            _ = cly.UserDetails.SetUserDetailsAsync(new CountlyUserDetailsModel(new Dictionary<string, object> { { "f", 1 } }));
            Assert.AreEqual(14, LogCode(cly, "w505"));
            cly.Location.SetLocation("DE", "Berlin", null, null);

            cly.CrashReports.SendAutomaticCrashReport("exception", "stack");
            cly.UserProfile.Save();
            _ = cly.UserDetails.SaveAsync();
            cly.Events.AddEventsToRequestQueue(true);
            _ = cly.Session.ExtendSessionAsync();

            Assert.AreEqual(14, LogCode(cly, "w505"));
            Assert.IsEmpty(Requests(cly));
            Assert.AreEqual(0, cly.Events._eventRepo.Count);
        }

        /// <summary>
        /// A call without consent is not counted, and neither are the requests of the SDK itself.
        /// </summary>
        [Test]
        public void TrackingOff_CountsOnlyCallsWithConsent()
        {
            Store("{\"tracking\":false}");
            Countly cly = InitSDK(TestUtility.CreateBaseConfigConsent(new[] { Consents.Events }));

            cly.Views.StartView("view");
            _ = cly.CrashReports.SendCrashReportAsync("message", "stack");
            cly.UserProfile.SetProperty("a", 1);
            Assert.AreEqual(0, LogCode(cly, "w505"));

            _ = cly.Events.RecordEventAsync("event");
            Assert.AreEqual(1, LogCode(cly, "w505"));
        }

        /// <summary>
        /// An exception can come on every frame. While crashes are not recorded, it does not write a warning each time.
        /// </summary>
        [Test]
        public void TrackingOff_DoesNotWarnOnEveryException()
        {
            Store("{\"tracking\":false}");
            Countly cly = InitSDK(TestUtility.CreateBaseConfig());
            int warnings = (int)cly.HealthCheck.Snapshot()["wl"];

            for (int i = 0; i < 10; i++) {
                cly.CrashReports.SendAutomaticCrashReport("exception", "stack");
            }

            Assert.AreEqual(warnings, (int)cly.HealthCheck.Snapshot()["wl"]);
        }

        /// <summary>
        /// What was recorded before tracking went off is still sent, with the end of the open view and of the session. The values
        /// on the server stay as they are, so nothing takes the push token or the location away.
        /// </summary>
        [Test]
        public void TrackingTurnedOff_EndsWhatRuns()
        {
            Countly cly = InitSDK(TestUtility.CreateBaseConfig());
            _ = cly.Events.RecordEventAsync("event");
            cly.Views.StartView("view");
            cly.UserProfile.SetProperty("a", 1);
            cly.UserDetails.Set("b", "2");

            Receive(cly, "{\"tracking\":false}");

            Assert.AreEqual(new[] { "begin", "events", "user_details", "user_details", "events", "end" }, Requests(cly));
            Assert.AreEqual(new[] { "event", "[CLY]_view", "[CLY]_view" }, EventKeys(cly));
            Assert.IsFalse(cly.Session.IsSessionInitiated);

            Receive(cly, "{}");
            _ = cly.Events.RecordEventAsync("later");
            Assert.AreEqual(new[] { "begin", "events", "user_details", "user_details", "events", "end", "begin" }, Requests(cly));
            Assert.AreEqual(1, cly.Events._eventRepo.Count);
        }

        /// <summary>
        /// Without a session that ends, the recorded events wait for the next time the SDK sends. They still go out then.
        /// </summary>
        [Test]
        public void TrackingTurnedOff_KeepsTheRecordedEvents()
        {
            CountlyConfiguration config = TestUtility.CreateBaseConfig();
            config.DisableAutomaticSessionTracking();
            Countly cly = InitSDK(config);
            _ = cly.Events.RecordEventAsync("event");

            Receive(cly, "{\"tracking\":false}");
            cly.AttemptToSendStoredRequests();

            Assert.AreEqual(new[] { "events" }, Requests(cly));
        }

        /// <summary>
        /// A push token that came while tracking was off reaches the server afterwards.
        /// </summary>
        [Test]
        public void TrackingTurnedOn_SendsThePushToken()
        {
            Store("{\"tracking\":false}");
            Countly cly = InitSDK(TestUtility.CreateBaseConfig());
            object push = typeof(Countly).GetField("_push", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(cly);
            push.GetType().GetField("_token", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(push, "token");
            push.GetType().GetField("_mode", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(push, (TestMode?)TestMode.ProductionToken);

            Receive(cly, "{}");

            Assert.AreEqual(1, Queries(cly).Count(q => q["token_session"] == "1"));
        }

        /// <summary>
        /// The server did not hear of the consents and the location while tracking was off, so it gets them afterwards.
        /// </summary>
        [Test]
        public void TrackingTurnedOn_SendsTheConsentsAndTheLocation()
        {
            Store("{\"tracking\":false}");
            Countly cly = InitSDK(TestUtility.CreateNoConsentConfig());
            cly.Consents.GiveConsent(new[] { Consents.Location, Consents.Events });
            cly.Location.SetLocation("DE", "Berlin", null, null);
            Assert.IsEmpty(Requests(cly));

            Receive(cly, "{}");

            Assert.AreEqual(new[] { "consent", "location" }, Requests(cly));
            Assert.AreEqual("Berlin", Queries(cly)[1]["city"]);
            Assert.IsTrue((bool)JObject.Parse(Queries(cly)[0]["consent"])["location"]);
        }

        /// <summary>
        /// Without session tracking, the running session ends and no other one begins. The location travels alone then.
        /// </summary>
        [Test]
        public void SessionTracking_TurnedOffAndOn()
        {
            Countly cly = InitSDK(TestUtility.CreateBaseConfig());

            Receive(cly, "{\"st\":false}");
            _ = cly.Session.BeginSessionAsync();
            cly.Location.SetLocation("DE", "Berlin", null, null);
            Assert.AreEqual(new[] { "begin", "end", "location" }, Requests(cly));

            Receive(cly, "{\"st\":true}");
            Assert.AreEqual(new[] { "begin", "end", "location", "begin" }, Requests(cly));
        }

        /// <summary>
        /// Automatic sessions start and stop as if the developer had configured them that way.
        /// </summary>
        [Test]
        public void AutomaticSessions_TheServerDecides()
        {
            CountlyConfiguration config = TestUtility.CreateBaseConfig();
            config.DisableAutomaticSessionTracking();
            Countly cly = InitSDK(config);
            Assert.IsEmpty(Requests(cly));

            Receive(cly, "{\"ast\":true}");
            Assert.AreEqual(new[] { "begin" }, Requests(cly));

            Receive(cly, "{}");
            Assert.AreEqual(new[] { "begin", "end" }, Requests(cly));
        }

        /// <summary>
        /// Stored settings already apply to the first session.
        /// </summary>
        [TestCase("{\"ast\":false}")]
        [TestCase("{\"st\":false}")]
        public void StoredSettings_KeepTheFirstSessionFromStarting(string settings)
        {
            Store(settings);
            CountlyConfiguration config = TestUtility.CreateBaseConfig().SetLocation("DE", "Berlin", null, null);

            Assert.AreEqual(new[] { "location" }, Requests(InitSDK(config)));
        }

        /// <summary>
        /// Without view tracking, the open views end and no other one starts. Events are not affected.
        /// </summary>
        [Test]
        public void ViewTracking_TurnedOffAndOn()
        {
            Countly cly = InitSDK(TestUtility.CreateBaseConfig());
            cly.Views.StartView("first");

            Receive(cly, "{\"vt\":false}");
            Assert.IsNull(cly.Views.StartView("second"));
            _ = cly.Events.RecordEventAsync("event");
            Receive(cly, "{}");
            Assert.IsNotNull(cly.Views.StartView("third"));

            Assert.AreEqual(new[] { "first", "first", null, "third" }, cly.Events._eventRepo.Models.Select(e => e.Segmentation != null && e.Segmentation.ContainsKey("name") ? (string)e.Segmentation["name"] : null).ToArray());
        }

        /// <summary>
        /// An app sets the segmentation of all views once, at its start. It is there when the server allows views later.
        /// </summary>
        [TestCase("{\"vt\":false}")]
        [TestCase("{\"tracking\":false}")]
        public void ViewTracking_TurnedOn_KeepsTheGlobalSegmentation(string settings)
        {
            Store(settings);
            Countly cly = InitSDK(TestUtility.CreateBaseConfig());
            cly.Views.SetGlobalViewSegmentation(new Dictionary<string, object> { { "theme", "dark" } });
            cly.Views.UpdateGlobalViewSegmentation(new Dictionary<string, object> { { "language", "de" } });

            Receive(cly, "{}");
            cly.Views.StartView("view");

            SegmentModel segmentation = cly.Events._eventRepo.Models.Single().Segmentation;
            Assert.AreEqual(new[] { "dark", "de" }, new[] { segmentation["theme"], segmentation["language"] });
        }

        /// <summary>
        /// Without custom events, the events of the SDK itself go on. A timed event that ran does not end later.
        /// </summary>
        [Test]
        public void CustomEventTracking_TurnedOffAndOn()
        {
            Countly cly = InitSDK(TestUtility.CreateBaseConfig());
            cly.Events.StartEvent("timed");

            Receive(cly, "{\"cet\":false}");
            _ = cly.Events.RecordEventAsync("event");
            cly.Views.StartView("view");
            _ = cly.StarRating.ReportStarRatingAsync("ios", "1.0", 5);
            Receive(cly, "{}");
            cly.Events.EndEvent("timed");
            _ = cly.Events.RecordEventAsync("later");

            Assert.AreEqual(new[] { "[CLY]_view", "[CLY]_star_rating", "later" }, EventKeys(cly));
        }

        /// <summary>
        /// Without crash tracking, neither the app nor the SDK reports a crash, and the breadcrumbs are gone.
        /// </summary>
        [Test]
        public void CrashTracking_TurnedOffAndOn()
        {
            Countly cly = InitSDK(TestUtility.CreateBaseConfig());
            cly.CrashReports.AddBreadcrumbs("first");

            Receive(cly, "{\"crt\":false}");
            cly.CrashReports.AddBreadcrumbs("second");
            _ = cly.CrashReports.SendCrashReportAsync("message", "stack");
            cly.CrashReports.SendAutomaticCrashReport("exception", "stack");
            Assert.AreEqual(new[] { "begin" }, Requests(cly));

            Receive(cly, "{}");
            cly.CrashReports.SendAutomaticCrashReport("exception", "stack");
            Assert.AreEqual(new[] { "begin", "crash" }, Requests(cly));
            Assert.AreEqual("", (string)JObject.Parse(Queries(cly)[1]["crash"])["_logs"]);
        }

        /// <summary>
        /// The server decides whether the SDK reports exceptions by itself. A crash the app reports is not affected.
        /// </summary>
        [TestCase(true)]
        [TestCase(false)]
        public void AutomaticCrashReporting_TheServerDecides(bool isOnForDeveloper)
        {
            CountlyConfiguration config = TestUtility.CreateBaseConfig();
            if (!isOnForDeveloper) {
                config.DisableAutomaticCrashReporting();
            }
            Countly cly = InitSDK(config);

            Receive(cly, isOnForDeveloper ? "{\"acr\":false}" : "{\"acr\":true}");
            cly.CrashReports.SendAutomaticCrashReport("exception", "stack");
            Assert.AreEqual(isOnForDeveloper ? 0 : 1, Requests(cly).Count(kind => kind == "crash"));

            _ = cly.CrashReports.SendCrashReportAsync("message", "stack");
            Assert.AreEqual(isOnForDeveloper ? 1 : 2, Requests(cly).Count(kind => kind == "crash"));
        }

        /// <summary>
        /// The server turns the location off: the values are cleared and erased, and every session has the empty location. When
        /// the server allows it again, the app does not have to do anything, but the cleared values do not come back.
        /// </summary>
        [Test]
        public void Location_TurnedOffByTheServer()
        {
            Countly cly = InitSDK(TestUtility.CreateBaseConfig().SetLocation("DE", "Berlin", null, null));

            Receive(cly, "{\"lt\":false}");
            cly.Location.SetLocation("FR", "Paris", null, null);
            RestartSession(cly);
            Assert.AreEqual(new[] { "begin", "location", "end", "begin" }, Requests(cly));
            Assert.AreEqual(new[] { "Berlin", null, null }, new[] { Queries(cly)[0]["city"], Queries(cly)[1]["city"], Queries(cly)[3]["city"] });
            Assert.AreEqual(new[] { null, "", "" }, new[] { Queries(cly)[0]["location"], Queries(cly)[1]["location"], Queries(cly)[3]["location"] });

            Receive(cly, "{}");
            RestartSession(cly);
            Assert.AreEqual(new[] { "begin", "location", "end", "begin", "end", "begin" }, Requests(cly));
            Assert.IsNull(Queries(cly)[5]["location"]);
            Assert.IsNull(Queries(cly)[5]["city"]);
        }

        /// <summary>
        /// The request that erases the location can fail for any reason. It stays in the queue then, and no exception reaches the
        /// app, which would fail this test.
        /// </summary>
        [UnityTest]
        public IEnumerator Location_TurnedOffByTheServer_HidesAFailedRequest()
        {
            Countly cly = InitSDK(TestUtility.CreateBaseConfig());
            yield return new WaitForSecondsRealtime(0.3f);

            Receive(cly, "{\"lt\":false}");
            yield return new WaitForSecondsRealtime(0.3f);

            Assert.AreEqual(new[] { "begin", "location" }, Requests(cly));
        }

        /// <summary>
        /// The server turns the location on, although the app turned it off. The choice of the app applies again when the setting
        /// is gone.
        /// </summary>
        [Test]
        public void Location_TurnedOnByTheServer()
        {
            CountlyConfiguration config = TestUtility.CreateBaseConfig();
            config.DisableLocation();
            Countly cly = InitSDK(config);
            Assert.AreEqual("", Queries(cly).Single()["location"]);

            Receive(cly, "{\"lt\":true}");
            RestartSession(cly);
            Assert.AreEqual(new[] { "begin", "end", "begin" }, Requests(cly));
            Assert.IsNull(Queries(cly)[2]["location"]);

            Receive(cly, "{}");
            RestartSession(cly);
            Assert.AreEqual(new[] { "begin", "end", "begin", "location", "end", "begin" }, Requests(cly));
            Assert.AreEqual(new[] { "", "" }, new[] { Queries(cly)[3]["location"], Queries(cly)[5]["location"] });
        }

        /// <summary>
        /// While the server keeps the location on, "DisableLocation" only clears the values. Without the setting, the last call of
        /// the app counts.
        /// </summary>
        [TestCase(false)]
        [TestCase(true)]
        public void Location_TheAppChangesItsChoiceMeanwhile(bool turnsItOnAgain)
        {
            Store("{\"lt\":true}");
            Countly cly = InitSDK(TestUtility.CreateBaseConfig().SetLocation("DE", "Berlin", null, null));

            cly.Location.DisableLocation();
            Assert.IsNull(cly.Location.City);
            Assert.AreEqual(new[] { "begin" }, Requests(cly));

            if (turnsItOnAgain) {
                cly.Location.SetLocation("FR", "Paris", null, null);
            }
            int before = Requests(cly).Length;
            Receive(cly, "{}");

            Assert.AreEqual(turnsItOnAgain ? new string[0] : new[] { "location" }, Requests(cly).Skip(before).ToArray());
            Assert.AreEqual(!turnsItOnAgain, cly.Location.IsLocationDisabled);
        }

        /// <summary>
        /// The app turns the location off while the server does so too. Its choice is still there when the setting is gone.
        /// </summary>
        [Test]
        public void Location_TheAppTurnsItOffToo()
        {
            Store("{\"lt\":false}");
            Countly cly = InitSDK(TestUtility.CreateBaseConfig());

            cly.Location.DisableLocation();
            Receive(cly, "{}");
            RestartSession(cly);

            Assert.AreEqual("", Queries(cly).Last()["location"]);
        }

        /// <summary>
        /// A configuration that turns the location off has no location values, also when the server turns the location on.
        /// </summary>
        [Test]
        public void Location_TheConfigurationHasValuesAndTurnsItOff()
        {
            Store("{\"lt\":true}");
            CountlyConfiguration config = TestUtility.CreateBaseConfig().SetLocation("DE", "Berlin", null, null);
            config.DisableLocation();

            NameValueCollection begin = Queries(InitSDK(config)).Single();

            Assert.IsNull(begin["city"]);
            Assert.IsNull(begin["location"]);
        }

        /// <summary>
        /// The location still needs its consent when the server turns it on.
        /// </summary>
        [Test]
        public void Location_NeedsItsConsentToo()
        {
            Store("{\"lt\":true}");
            Countly cly = InitSDK(TestUtility.CreateBaseConfigConsent(new[] { Consents.Sessions }));

            cly.Location.SetLocation("DE", "Berlin", null, null);

            Assert.AreEqual(new[] { "consent", "begin" }, Requests(cly));
            Assert.AreEqual("", Queries(cly)[1]["location"]);
        }

        /// <summary>
        /// The server turns the location off while the one of the configuration waits for its consent, or did so before the start.
        /// The SDK forgets it then, so it does not come back when the server allows the location again.
        /// </summary>
        [TestCase(true)]
        [TestCase(false)]
        public void Location_TurnedOffByTheServer_WhileItWaitsForItsConsent(bool isBeforeTheStart)
        {
            if (isBeforeTheStart) {
                Store("{\"lt\":false}");
            }
            Countly cly = InitSDK(TestUtility.CreateBaseConfigConsent(new[] { Consents.Sessions }).SetLocation("DE", "Berlin", null, null));
            if (!isBeforeTheStart) {
                Receive(cly, "{\"lt\":false}");
            }
            Receive(cly, "{}");
            cly.Consents.GiveConsent(new[] { Consents.Location });

            Assert.AreEqual(new[] { "consent", "begin", "consent" }, Requests(cly));
        }

        /// <summary>
        /// When the server starts to require consent, every feature without one stops as if its consent was removed. What was
        /// recorded before is sent, but not a user property that was not saved. A consent the app gave at the start counts.
        /// </summary>
        [Test]
        public void ConsentRequirement_TurnedOnByTheServer()
        {
            CountlyConfiguration config = TestUtility.CreateBaseConfig();
            config.GiveConsent(new[] { Consents.Events });
            Countly cly = InitSDK(config);
            cly.UserProfile.SetProperty("a", 1);
            cly.Views.StartView("view");
            cly.UserProfile.SetProperty("b", 1);

            Receive(cly, "{\"cr\":true}");
            Assert.AreEqual(new[] { "begin", "user_details", "events", "end", "consent", "location" }, Requests(cly));
            Assert.AreEqual("{\"custom\":{\"a\":1}}", JObject.Parse(Queries(cly)[1]["user_details"]).ToString(Formatting.None));
            Assert.AreEqual(new[] { "events" }, JObject.Parse(Queries(cly)[4]["consent"]).Properties().Where(p => (bool)p.Value).Select(p => p.Name).ToArray());

            _ = cly.Events.RecordEventAsync("event");
            Assert.IsNull(cly.Views.StartView("view"));
            Assert.AreEqual(1, cly.Events._eventRepo.Count);
            cly.Consents.GiveConsent(new[] { Consents.Sessions });
            Assert.AreEqual(new[] { "consent", "begin" }, Requests(cly).Skip(6).ToArray());
        }

        /// <summary>
        /// When the server lifts the requirement, every feature works as if it had its consent. A consent the app gives then is
        /// not kept, so all of them are missing when the requirement of the developer applies again.
        /// </summary>
        [Test]
        public void ConsentRequirement_LiftedByTheServer()
        {
            Countly cly = InitSDK(TestUtility.CreateNoConsentConfig());
            Assert.AreEqual(new[] { "consent", "location" }, Requests(cly));

            Receive(cly, "{\"cr\":false}");
            cly.Consents.GiveConsent(new[] { Consents.Events });
            _ = cly.Events.RecordEventAsync("event");
            Assert.AreEqual(new[] { "consent", "location", "begin" }, Requests(cly));
            Assert.IsTrue(cly.Consents.CheckConsent(Consents.Views));

            Receive(cly, "{}");
            _ = cly.Events.RecordEventAsync("later");
            Assert.AreEqual(new[] { "consent", "location", "begin", "events", "end", "consent", "location" }, Requests(cly));
            Assert.AreEqual(new[] { "event" }, EventKeys(cly));
            Assert.IsFalse(cly.Consents.CheckConsent(Consents.Views));
        }

        /// <summary>
        /// What one user agreed to does not count for the next one, also when the server requires consent only later.
        /// </summary>
        [Test]
        public void ConsentRequirement_StartsWithoutTheConsentsOfAnotherUser()
        {
            CountlyConfiguration config = TestUtility.CreateBaseConfig();
            config.GiveConsent(new[] { Consents.Events });
            Countly cly = InitSDK(config);

            _ = cly.Device.ChangeDeviceIdWithoutMerge("another_user");
            Receive(cly, "{\"cr\":true}");
            _ = cly.Events.RecordEventAsync("event");

            Assert.AreEqual(0, cly.Events._eventRepo.Count);
        }

        /// <summary>
        /// "CheckConsent" tells what the user agreed to, not what the server allows.
        /// </summary>
        [Test]
        public void CheckConsent_DoesNotDependOnTheSettings()
        {
            Store("{\"tracking\":false,\"st\":false,\"vt\":false,\"cet\":false,\"crt\":false,\"lt\":false}");
            Countly cly = InitSDK(TestUtility.CreateBaseConfigConsent(new[] { Consents.Sessions, Consents.Location }));

            Assert.IsTrue(cly.Consents.CheckConsent(Consents.Sessions));
            Assert.IsTrue(cly.Consents.CheckConsent(Consents.Location));
            Assert.IsFalse(cly.Consents.CheckConsent(Consents.Events));
        }

        /// <summary>
        /// New limits apply to what is recorded from then on, and a full list of breadcrumbs shrinks to the new limit.
        /// </summary>
        [Test]
        public void Limits_ApplyFromThenOn()
        {
            Countly cly = InitSDK(TestUtility.CreateBaseConfig());
            Dictionary<string, object> segmentation = new Dictionary<string, object> { { "first", "value" }, { "second", "value" } };
            _ = cly.Events.RecordEventAsync("event", segmentation);
            for (int i = 0; i < 5; i++) {
                cly.CrashReports.AddBreadcrumbs("breadcrumb " + i);
            }

            Receive(cly, "{\"lkl\":3,\"lvs\":4,\"lsv\":1,\"lbc\":2}");
            _ = cly.Events.RecordEventAsync("event", segmentation);
            cly.CrashReports.AddBreadcrumbs("last");

            CountlyEventModel[] events = cly.Events._eventRepo.Models.ToArray();
            Assert.AreEqual(new[] { "event", "eve" }, events.Select(e => e.Key).ToArray());
            Assert.AreEqual(new Dictionary<string, object> { { "fir", "valu" } }, events[1].Segmentation);
            Assert.AreEqual(new[] { "brea", "last" }, cly.CrashReports._crashBreadcrumbs.Select(b => b.Substring(0, 4)).ToArray());
        }

        /// <summary>
        /// The smallest limits do not touch the names that the SDK itself uses, as the server needs them. The values of the app
        /// follow the limits.
        /// </summary>
        [Test]
        public void Limits_KeepTheNamesOfTheSDK()
        {
            Store("{\"lkl\":4,\"lsv\":1,\"lvs\":3}");
            Countly cly = InitSDK(TestUtility.CreateBaseConfig());

            cly.Views.StartView("main_menu", new Dictionary<string, object> { { "level", 1 }, { "world", 2 } });
            _ = cly.Events.RecordEventAsync("[CLY]_nps", new Dictionary<string, object> { { "comment", "great" }, { "rating", 9 } });

            CountlyEventModel[] events = cly.Events._eventRepo.Models.ToArray();
            Assert.AreEqual(new[] { "[CLY]_view", "[CLY]_nps" }, events.Select(e => e.Key).ToArray());
            Assert.AreEqual(new[] { "leve", "name", "segment", "start", "visit" }, events[0].Segmentation.Keys.OrderBy(k => k).ToArray());
            Assert.AreEqual(new[] { "main", cly.Configuration.metricHelper.OS }, new[] { events[0].Segmentation["name"], events[0].Segmentation["segment"] });
            Assert.AreEqual("{\"comment\":\"gre\",\"rating\":9}", JsonConvert.SerializeObject(events[1].Segmentation));
        }

        /// <summary>
        /// The names of the predefined user properties do not follow the key length limit, and the picture has a limit of its own.
        /// </summary>
        [TestCase("{\"lkl\":1}")]
        [TestCase("{\"lkl\":8,\"lvs\":50}")]
        [TestCase("{}")]
        public void Limits_KeepThePredefinedUserProperties(string settings)
        {
            Store(settings);
            CountlyConfiguration config = TestUtility.CreateBaseConfig();
            config.DisableAutomaticSessionTracking();
            Countly cly = InitSDK(config);
            string picture = "https://example.com/" + new string('a', 300) + ".png";

            cly.UserProfile.SetProperties(new Dictionary<string, object> { { "name", "a" }, { "username", "b" }, { "email", "c" }, { "organization", "d" }, { "phone", "e" }, { "picture", picture }, { "gender", "f" }, { "byear", 1990 } });
            cly.UserProfile.Save();

            JObject details = JObject.Parse(Queries(cly).Single()["user_details"]);
            Assert.AreEqual("byear,email,gender,name,organization,phone,picture,username", string.Join(",", details.Properties().Select(p => p.Name).OrderBy(name => name, System.StringComparer.Ordinal)));
            Assert.AreEqual(picture, (string)details["picture"]);
        }

        /// <summary>
        /// A view is found by the name the app gave it, also when this name is too long, or when the limit changed in the meantime.
        /// </summary>
        [TestCase("{}", "{\"lkl\":10}", "inventory_screen")]
        [TestCase("{\"lkl\":10}", "{}", "inventory_")]
        [TestCase("{\"lkl\":10}", "{\"lkl\":10}", "inventory_")]
        public void Limits_DoNotHideAnOpenView(string first, string next, string recordedName)
        {
            Store(first);
            Countly cly = InitSDK(TestUtility.CreateBaseConfig());
            cly.Views.StartView("inventory_screen");

            Receive(cly, next);
            cly.Views.AddSegmentationToViewWithName("inventory_screen", new Dictionary<string, object> { { "sword", 1 } });
            cly.Views.StopViewWithName("inventory_screen");
            cly.Views.StopViewWithName("inventory_screen");

            CountlyEventModel[] events = cly.Events._eventRepo.Models.ToArray();
            Assert.AreEqual(2, events.Length);
            Assert.AreEqual(new object[] { recordedName, 1 }, new[] { events[1].Segmentation["name"], events[1].Segmentation["sword"] });
        }

        /// <summary>
        /// The event queue holds up to 1000 events, whatever the server sets, so that a request stays small enough.
        /// </summary>
        [Test]
        public void EventQueueSize_HasAnUpperLimit()
        {
            Store("{\"eqs\":100000,\"ast\":false}");
            Countly cly = InitSDK(TestUtility.CreateBaseConfig());

            for (int i = 0; i < 1001; i++) {
                _ = cly.Events.RecordEventAsync("event");
            }

            Assert.AreEqual(1000, JArray.Parse(Queries(cly).Single()["events"]).Count);
            Assert.AreEqual(1, cly.Events._eventRepo.Count);
        }

        /// <summary>
        /// New queue sizes apply to the next event and request.
        /// </summary>
        [Test]
        public void QueueSizes_ApplyFromThenOn()
        {
            Countly cly = InitSDK(TestUtility.CreateBaseConfig());
            _ = cly.Events.RecordEventAsync("first");
            Assert.AreEqual(new[] { "begin" }, Requests(cly));

            Receive(cly, "{\"eqs\":2,\"rqs\":1}");
            _ = cly.Events.RecordEventAsync("second");

            Assert.AreEqual(new[] { "events" }, Requests(cly));
        }

        /// <summary>
        /// The timer of the session starts again when its interval changes.
        /// </summary>
        [Test]
        public void SessionUpdateInterval_ChangesTheTimer()
        {
            CountlyConfiguration config = TestUtility.CreateBaseConfig().SetUpdateSessionTimerDelay(20);
            config.DisableAutomaticSessionTracking();
            Countly cly = InitSDK(config);

            Receive(cly, "{\"sui\":5}");
            Assert.AreEqual(5000, cly.Session._sessionTimer.Interval);

            Receive(cly, "{}");
            Assert.AreEqual(20000, cly.Session._sessionTimer.Interval);

            // The timer also fetches the settings, once an hour here
            Receive(cly, "{\"sui\":36000,\"scui\":1}");
            Assert.AreEqual(3600000, cly.Session._sessionTimer.Interval);
        }

        /// <summary>
        /// A full queue drops the requests that are too old first. One without a time stays.
        /// </summary>
        [Test]
        public void FullQueue_DropsTheOldRequestsFirst()
        {
            Store("{\"dort\":2,\"rqs\":4}");
            Countly cly = InitSDK(TestUtility.CreateBaseConfig());
            cly.RequestHelper._requestRepo.Clear();
            cly.RequestHelper.AddRequestToQueue(new CountlyRequestModel(null, "app_key=a&n=0"));
            cly.RequestHelper.AddRequestToQueue(Request(1, hoursAgo: 1.9));
            cly.RequestHelper.AddRequestToQueue(Request(2, hoursAgo: 2.1));
            cly.RequestHelper.AddRequestToQueue(Request(3, hoursAgo: 50));

            cly.RequestHelper.AddRequestToQueue(Request(4, hoursAgo: -1));
            Assert.AreEqual(new[] { "0", "1", "4" }, Queries(cly).Select(q => q["n"]).ToArray());
            Assert.AreEqual(2, LogCode(cly, "w330"));

            cly.RequestHelper.AddRequestToQueue(Request(5, hoursAgo: 0));
            cly.RequestHelper.AddRequestToQueue(Request(6, hoursAgo: 0));
            Assert.AreEqual(new[] { "1", "4", "5", "6" }, Queries(cly).Select(q => q["n"]).ToArray());
        }

        /// <summary>
        /// The user property changes are saved together when there are as many as the server allows. Each change of a list counts.
        /// </summary>
        [Test]
        public void UserPropertyCacheLimit_SavesThePendingChanges()
        {
            Store("{\"upcl\":4,\"ast\":false}");
            Countly cly = InitSDK(TestUtility.CreateBaseConfig());

            cly.UserProfile.SetProperties(new Dictionary<string, object> { { "name", "Alice" }, { "level", 7 } });
            cly.UserProfile.Push("bag", "sword");
            Assert.IsEmpty(Requests(cly));
            cly.UserProfile.Push("bag", "bow");
            Assert.AreEqual(new[] { "user_details" }, Requests(cly));
            Assert.AreEqual("{\"name\":\"Alice\",\"custom\":{\"level\":7,\"bag\":{\"$push\":[\"sword\",\"bow\"]}}}", JObject.Parse(Queries(cly)[0]["user_details"]).ToString(Formatting.None));

            cly.UserProfile.Increment("coins");
            Assert.AreEqual(1, Requests(cly).Length);
        }

        /// <summary>
        /// Without the setting, the limit is 100. More properties than fit into one request are all sent, however many of them one
        /// call has.
        /// </summary>
        [TestCase("{\"ast\":false}", 1, 100)]
        [TestCase("{\"ast\":false}", 60, 100)]
        [TestCase("{\"ast\":false}", 250, 100)]
        [TestCase("{\"ast\":false,\"lsv\":10}", 1, 10)]
        [TestCase("{\"ast\":false,\"upcl\":1000}", 125, 100)]
        public void UserPropertyCacheLimit_LosesNoProperty(string settings, int perCall, int perRequest)
        {
            Store(settings);
            Countly cly = InitSDK(TestUtility.CreateBaseConfig());

            for (int i = 0; i < 250; i += perCall) {
                cly.UserProfile.SetProperties(Enumerable.Range(i, System.Math.Min(perCall, 250 - i)).ToDictionary(n => "property " + n, n => (object)n));
            }
            cly.UserProfile.Save();

            int[][] sent = Queries(cly).Select(q => ((JObject)JObject.Parse(q["user_details"])["custom"]).Properties().Select(p => (int)p.Value).ToArray()).ToArray();
            Assert.AreEqual(Enumerable.Range(0, 250), sent.SelectMany(values => values));
            Assert.LessOrEqual(sent.Max(values => values.Length), perRequest);
        }

        /// <summary>
        /// A part of the SDK that fails while a feature stops does not keep the settings of the server from being used and stored.
        /// </summary>
        [Test]
        public void Settings_AreUsedAfterAnError()
        {
            CountlyConfiguration config = TestUtility.CreateBaseConfig();
            Countly cly = InitSDK(config);
            cly.BehaviorSettings.Listeners.Insert(0, new FailingService(config));

            Assert.Throws<System.InvalidOperationException>(() => cly.BehaviorSettings.UseAnswer(Answer("{\"st\":false,\"lkl\":10}")));

            Assert.AreEqual(10, config.GetMaxKeyLength());
            Assert.AreEqual(Answer("{\"st\":false,\"lkl\":10}"), Stored());
        }

        private sealed class FailingService : AbstractBaseService
        {
            internal FailingService(CountlyConfiguration config) : base(config, new CountlyLogHelper(config), null) { }

            internal override void ConsentWillChange(List<Consents> updatedConsents, bool newConsentValue)
            {
                throw new System.InvalidOperationException(string.Join(", ", updatedConsents) + " " + newConsentValue);
            }
        }

        /// <summary>
        /// The queue is sent on one thread while the app adds requests on another one. A full queue is searched for old requests
        /// each time.
        /// </summary>
        [Test]
        public void FullQueue_CanChangeOnTwoThreads()
        {
            Store("{\"dort\":24,\"rqs\":3,\"ast\":false}");
            Countly cly = InitSDK(TestUtility.CreateBaseConfig());
            RequestRepository queue = cly.RequestHelper._requestRepo;
            int removed = 0;
            bool isDone = false;
            Task sender = Task.Factory.StartNew(() => {
                while (!System.Threading.Volatile.Read(ref isDone)) {
                    CountlyRequestModel first = queue.Snapshot().FirstOrDefault();
                    if (first != null && queue.RemoveFirst(first)) {
                        removed++;
                    }
                }
            }, TaskCreationOptions.LongRunning);

            for (int i = 0; i < 3000; i++) {
                cly.RequestHelper.AddRequestToQueue(Request(i, hoursAgo: 0));
            }
            System.Threading.Volatile.Write(ref isDone, true);
            sender.Wait();

            Assert.AreEqual(3000, removed + queue.Count + LogCode(cly, "w310"));
            Assert.AreEqual(queue.Count, cly.StorageHelper.RequestDao.LoadAll().Count);
        }

        /// <summary>
        /// Starts the SDK with a configuration without a valid server URL, so that no request leaves the queue.
        /// </summary>
        private static Countly InitSDK(CountlyConfiguration config)
        {
            Countly.Instance.Init(config);
            return Countly.Instance;
        }

        private static void Quit(Countly cly)
        {
            cly.SendMessage("OnApplicationQuit");
            Object.DestroyImmediate(cly);
        }

        private static void RestartSession(Countly cly)
        {
            _ = cly.Session.EndSessionAsync();
            _ = cly.Session.BeginSessionAsync();
        }

        private static string Answer(string settings)
        {
            return "{\"v\":2,\"t\":1742459739383,\"c\":" + settings + "}";
        }

        private static void Receive(Countly cly, string settings)
        {
            Assert.IsTrue(cly.BehaviorSettings.UseAnswer(Answer(settings)));
        }

        private static void Store(string settings)
        {
            PlayerPrefs.SetString(BehaviorSettingsCountlyService.StorageKey, Answer(settings));
        }

        private static string Stored()
        {
            return PlayerPrefs.GetString(BehaviorSettingsCountlyService.StorageKey, "");
        }

        /// <summary>
        /// The values of the configuration that a setting of the server can replace.
        /// </summary>
        private static object[] Values(CountlyConfiguration config)
        {
            return new object[] {
                config.GetMaxKeyLength(), config.GetMaxValueSize(), config.GetMaxSegmentationValues(), config.GetMaxBreadcrumbCount(),
                config.GetMaxStackTraceLinesPerThread(), config.GetMaxStackTraceLineLength(), config.GetEventQueueSizeToSend(), config.GetMaxRequestQueueSize(),
                config.GetRequestDropAgeHours(), config.GetUpdateSessionTimerDelay(), config.IsAutomaticCrashReportingEnabled(), config.IsAutomaticSessionTrackingDisabled, config.IsConsentRequired()
            };
        }

        private static CountlyRequestModel Request(int number, double hoursAgo)
        {
            long timestamp = System.DateTimeOffset.UtcNow.AddHours(-hoursAgo).ToUnixTimeMilliseconds();
            return new CountlyRequestModel(null, "app_key=a&n=" + number + "&timestamp=" + timestamp + "&hour=5");
        }

        private static NameValueCollection[] Queries(Countly cly)
        {
            return cly.RequestHelper._requestRepo.Models.Select(r => CountlyUtils.ParseQueryString(r.RequestData)).ToArray();
        }

        /// <summary>
        /// The kind of every queued request.
        /// </summary>
        private static string[] Requests(Countly cly)
        {
            string[] kinds = { "begin_session", "end_session", "session_duration", "events", "user_details", "crash", "consent", "city", "location" };
            return Queries(cly).Select(q => kinds.First(k => q[k] != null).Replace("_session", "").Replace("city", "location")).ToArray();
        }

        /// <summary>
        /// The keys of all recorded events, first of the queued requests, then of the event queue.
        /// </summary>
        private static string[] EventKeys(Countly cly)
        {
            return Queries(cly).Where(q => q["events"] != null).SelectMany(q => JArray.Parse(q["events"]).Select(e => (string)e["key"]))
                .Concat(cly.Events._eventRepo.Models.Select(e => e.Key)).ToArray();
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
            PlayerPrefs.DeleteAll();
        }
    }
}
