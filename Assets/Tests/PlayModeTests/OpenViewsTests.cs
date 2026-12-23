using System.Collections.Generic;
using System.Collections.Specialized;
using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using Plugins.CountlySDK;
using Plugins.CountlySDK.Enums;
using Plugins.CountlySDK.Models;

namespace Assets.Tests.PlayModeTests
{
    /// <summary>
    /// What happens to the open views when another user takes over, and when the views consent is removed.
    /// </summary>
    public class OpenViewsTests
    {
        /// <summary>
        /// The open views belong to the user who leaves. They end before the session does, and the next user starts without them.
        /// </summary>
        [TestCase(false)]
        [TestCase(true)]
        public void ChangeWithoutMerge_EndsTheViewsOfTheLeavingUser(bool requiresConsent)
        {
            Countly cly = InitSDK(requiresConsent);
            string viewID = cly.Views.StartView("map");
            cly.Views.StartAutoStoppedView("level");

            _ = cly.Device.ChangeDeviceIdWithoutMerge("bob");
            cly.Consents.GiveConsent(new[] { Consents.Views });
            cly.Views.StopViewWithID(viewID);
            cly.Views.StopViewWithName("level");
            cly.Events.AddEventsToRequestQueue();

            Assert.AreEqual(new[] { "begin", "map starts, level starts, map ends, level ends", "end" }, Requests(cly, "alice"));
            Assert.AreEqual(requiresConsent ? new string[0] : new[] { "begin" }, Requests(cly, "bob"));
        }

        /// <summary>
        /// The next user has views of their own, and the first one is the first of the new session.
        /// </summary>
        [Test]
        public void ChangeWithoutMerge_LetsTheNextUserStartViews()
        {
            Countly cly = InitSDK();
            cly.Views.StartView("map");

            _ = cly.Device.ChangeDeviceIdWithoutMerge("bob");
            string viewID = cly.Views.StartView("map");
            cly.Views.StopViewWithID(viewID);

            Assert.AreEqual(new[] { "map starts", "map ends" }, QueuedEvents(cly));
            Assert.IsTrue(cly.Events._eventRepo.Models.First().Segmentation.ContainsKey("start"));
        }

        /// <summary>
        /// With merge the user stays the same, so an open view continues.
        /// </summary>
        [Test]
        public void ChangeWithMerge_KeepsTheViewsOpen()
        {
            Countly cly = InitSDK();
            string viewID = cly.Views.StartView("map");

            _ = cly.Device.ChangeDeviceIdWithMerge("bob");
            Assert.AreEqual(new[] { "map starts" }, QueuedEvents(cly));

            cly.Views.StopViewWithID(viewID);
            Assert.AreEqual(new[] { "map starts", "map ends" }, QueuedEvents(cly));
        }

        /// <summary>
        /// The time until the consent is removed was recorded with it, so the views end with that time. The time after it is not
        /// recorded, also when the consent comes back while the app still shows the view.
        /// </summary>
        [TestCase("RemoveConsent")]
        [TestCase("RemoveAllConsent")]
        [TestCase("RemoveConsentOfGroup")]
        public void RemovedConsent_EndsTheViews(string call)
        {
            Countly cly = InitSDK(true, automaticSessions: false);
            string viewID = cly.Views.StartView("map");
            cly.Views.StartAutoStoppedView("level");

            if (call == "RemoveConsent") {
                cly.Consents.RemoveConsent(new[] { Consents.Views });
            } else if (call == "RemoveAllConsent") {
                cly.Consents.RemoveAllConsent();
            } else {
                cly.Consents.RemoveConsentOfGroup(new[] { "screens" });
            }
            string[] expected = { "map starts", "level starts", "map ends", "level ends" };
            Assert.AreEqual(expected, QueuedEvents(cly));

            cly.Consents.GiveConsent(new[] { Consents.Views });
            cly.Views.StopViewWithID(viewID);
            cly.Views.StopViewWithName("level");
            Assert.AreEqual(expected, QueuedEvents(cly));
        }

        /// <summary>
        /// A user enters an e-mail address and then takes the consent back. The address was not saved yet, so it is dropped. The
        /// end of the open view does not take it along, and it does not come back with the consent.
        /// </summary>
        [Test]
        public void RemovedConsent_DropsTheProfileThatIsNotSaved()
        {
            Countly cly = InitSDK(true);
            cly.Views.StartView("map");
            cly.UserProfile.SetProperty("email", "alice@example.com");

            cly.Consents.RemoveAllConsent();
            cly.Consents.GiveConsentAll();
            _ = cly.Events.RecordEventAsync("after");
            cly.UserProfile.Save();

            Assert.AreEqual(0, cly.RequestHelper._requestRepo.Models.Count(r => r.RequestData.Contains("user_details")));
        }

        /// <summary>
        /// Another consent that is removed, or a consent that is given, does not touch the views.
        /// </summary>
        [Test]
        public void OtherConsentChanges_KeepTheViewsOpen()
        {
            Countly cly = InitSDK(true);
            cly.Views.StartView("map");

            cly.Consents.RemoveConsent(new[] { Consents.Events, Consents.Crashes });
            cly.Consents.GiveConsentAll();

            Assert.AreEqual(new[] { "map starts" }, QueuedEvents(cly));
        }

        /// <summary>
        /// Initializes the SDK for the user "alice". When consent is required, she gave it for everything these tests need.
        /// </summary>
        private Countly InitSDK(bool requiresConsent = false, bool automaticSessions = true)
        {
            CountlyConfiguration config = TestUtility.CreateBaseConfig().SetDeviceId("alice").SetRequiresConsent(requiresConsent);
            if (!automaticSessions) {
                config.DisableAutomaticSessionTracking();
            }
            config.CreateConsentGroup("screens", new[] { Consents.Views, Consents.Clicks });
            config.GiveConsent(new[] { Consents.Sessions, Consents.Views, Consents.Events, Consents.Crashes, Consents.Users });
            Countly.Instance.Init(config);
            return Countly.Instance;
        }

        /// <summary>
        /// The view events that wait in the event queue.
        /// </summary>
        private string[] QueuedEvents(Countly cly)
        {
            return cly.Events._eventRepo.Models.Select(e => Text(JObject.FromObject(e))).ToArray();
        }

        /// <summary>
        /// The session and event requests of a user, the event requests with the views they start and end.
        /// </summary>
        private string[] Requests(Countly cly, string deviceID)
        {
            return cly.RequestHelper._requestRepo.Models.Select(r => CountlyUtils.ParseQueryString(r.RequestData))
                .Where(q => q["device_id"] == deviceID && (q["begin_session"] ?? q["end_session"] ?? q["events"]) != null)
                .Select(q => q["begin_session"] != null ? "begin" : q["end_session"] != null ? "end" : string.Join(", ", JArray.Parse(q["events"]).Select(Text))).ToArray();
        }

        private string Text(JToken viewEvent)
        {
            return viewEvent["segmentation"]["name"] + (viewEvent["segmentation"]["visit"] != null ? " starts" : " ends");
        }

        [SetUp]
        [TearDown]
        public void End()
        {
            TestUtility.TestCleanup();
        }
    }
}
