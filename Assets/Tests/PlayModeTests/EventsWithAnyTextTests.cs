using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using Plugins.CountlySDK;
using Plugins.CountlySDK.Models;

namespace Assets.Tests.PlayModeTests
{
    /// <summary>
    /// Events are sent whatever their texts and their number. An event that cannot be sent would hold back all later ones.
    /// </summary>
    public class EventsWithAnyTextTests
    {
        /// <summary>
        /// A text of 256 characters, the limit for a value, and half of an emoji at its end. The SDK cuts longer texts there.
        /// </summary>
        private readonly string _cutText = new string('x', 255) + "\uD83D\uDE00 and more";

        /// <summary>
        /// Many events with many details make a long request.
        /// </summary>
        [Test]
        public void ManyEventsWithManyDetails_AreSent()
        {
            Countly cly = InitSDK();

            for (int i = 0; i < 100; i++) {
                _ = cly.Events.RecordEventAsync("step_" + i, Enumerable.Range(0, 20).ToDictionary(k => "parameter_" + k, k => (object)("value " + k + " of step " + i)));
            }
            _ = cly.Events.RecordEventAsync("later");
            cly.Events.AddEventsToRequestQueue();

            JArray[] requests = EventRequests(cly);
            Assert.AreEqual(new[] { 100, 1 }, requests.Select(r => r.Count).ToArray());
            Assert.AreEqual(20, ((JObject)requests[0][99]["segmentation"]).Count);
            Assert.AreEqual("value 19 of step 99", (string)requests[0][99]["segmentation"]["parameter_19"]);
            Assert.AreEqual(0, cly.Events._eventRepo.Count);
        }

        /// <summary>
        /// The cut at a length limit can leave half of an emoji. The text is sent with a replacement for that half, and the data
        /// after it is sent as well.
        /// </summary>
        [TestCase("segmentation")]
        [TestCase("user property")]
        [TestCase("breadcrumb")]
        public void TextCutInsideAnEmoji_IsSent(string use)
        {
            Countly cly = InitSDK();

            if (use == "segmentation") {
                _ = cly.Events.RecordEventAsync("chat", new Dictionary<string, object> { { "text", _cutText } });
            } else if (use == "user property") {
                cly.UserProfile.SetProperty("status", _cutText);
            } else {
                cly.CrashReports.AddBreadcrumbs(_cutText);
                _ = cly.CrashReports.SendCrashReportAsync("load failed", "at Load ()");
            }
            _ = cly.Events.RecordEventAsync("later");
            cly.Events.AddEventsToRequestQueue();

            string sent = string.Join(" ", cly.RequestHelper._requestRepo.Models.Select(r => Uri.UnescapeDataString(r.RequestData)));
            StringAssert.Contains(new string('x', 255) + "\uFFFD", sent);
            StringAssert.Contains("\"later\"", sent);
            Assert.AreEqual(0, cly.Events._eventRepo.Count);
        }

        /// <summary>
        /// A text that looks like a date is sent as the app gave it, also after a restart. It could get another time zone otherwise.
        /// </summary>
        [TestCase("2026-12-27T10:00:00+02:00")]
        [TestCase("2026-12-27T10:00:00.120Z")]
        [TestCase("2026-12-27T10:00:00")]
        public void TextThatLooksLikeADate_StaysAsItIs(string text)
        {
            Countly cly = InitSDK();
            cly.UserProfile.SetProperty("joined", text);
            cly.UserProfile.SetProperties(new Dictionary<string, object> { { "name", text } });
            _ = cly.Events.RecordEventAsync("visit", new Dictionary<string, object> { { "at", text } });
            cly = RestartSDK();
            cly.UserProfile.Push("visits", text);
            cly.UserProfile.Save();
            cly.Events.AddEventsToRequestQueue();

            string sent = string.Join(" ", cly.RequestHelper._requestRepo.Models.Select(r => Regex.Replace(Uri.UnescapeDataString(r.RequestData), "\\s", "")));
            StringAssert.Contains("\"at\":\"" + text + "\"", sent);
            StringAssert.Contains("\"visits\":{\"$push\":[\"" + text + "\"]}", sent);
            StringAssert.Contains("\"joined\":\"" + text + "\"", sent);
            StringAssert.Contains("\"name\":\"" + text + "\"", sent);
        }

        /// <summary>
        /// Earlier versions kept all events of a player after such a text. They are sent after the update, in their order and in
        /// requests of a normal size.
        /// </summary>
        [Test]
        public void EventsThatWereHeldBack_AreSentAfterTheUpdate()
        {
            Countly cly = InitSDK(threshold: 1000);
            for (int i = 0; i < 250; i++) {
                _ = cly.Events.RecordEventAsync("step_" + i, new Dictionary<string, object> { { "text", i == 0 ? _cutText : "text" } });
            }
            cly = RestartSDK();
            Assert.AreEqual(250, cly.Events._eventRepo.Count);
            for (int i = 250; i < 253; i++) {
                _ = cly.Events.RecordEventAsync("step_" + i);
            }
            cly.Events.AddEventsToRequestQueue();

            JArray[] requests = EventRequests(cly);
            Assert.AreEqual(new[] { 100, 100, 53 }, requests.Select(r => r.Count).ToArray());
            Assert.AreEqual(Enumerable.Range(0, 253).Select(i => "step_" + i).ToArray(), requests.SelectMany(r => r).Select(e => (string)e["key"]).ToArray());
            Assert.AreEqual(0, cly.StorageHelper.EventDao.LoadAll().Count);
        }

        /// <summary>
        /// Many thousand events can wait. Each new event moves a part of them, so that the app does not stand still. Before the
        /// device ID changes, all of them are moved, because they belong to the old one.
        /// </summary>
        [Test]
        public void ManyHeldBackEvents_AreMovedInSteps()
        {
            Countly cly = InitSDK();
            for (int i = 0; i < 1200; i++) {
                cly.Events._eventRepo.Enqueue(new CountlyEventModel("step_" + i));
            }
            cly = RestartSDK();
            string oldDeviceID = cly.Device.DeviceId;
            _ = cly.Events.RecordEventAsync("step_1200");
            Assert.AreEqual(1, EventRequests(cly).Length);
            _ = cly.Events.RecordEventAsync("step_1201");
            Assert.AreEqual(2, EventRequests(cly).Length);
            Assert.AreEqual(1002, cly.StorageHelper.EventDao.LoadAll().Count);

            _ = cly.Device.ChangeDeviceIdWithoutMerge("next user");

            Assert.AreEqual(Enumerable.Range(0, 1202).Select(i => "step_" + i).ToArray(), EventRequests(cly).SelectMany(r => r).Select(e => (string)e["key"]).ToArray());
            Assert.AreEqual(13, cly.RequestHelper._requestRepo.Models.Count(r => CountlyUtils.ParseQueryString(r.RequestData)["device_id"] == oldDeviceID));
        }

        /// <summary>
        /// An error while events are packed into a request does not end the sending of events.
        /// </summary>
        [Test]
        public void ErrorWhilePacking_DoesNotBlockTheNextEvents()
        {
            Countly cly = InitSDK();
            cly.Events._eventRepo.Models.Enqueue(new CountlyEventModel("broken", new Dictionary<string, object> { { "value", new Broken() } }));
            Assert.Catch(() => cly.Events.AddEventsToRequestQueue());
            cly.Events._eventRepo.Models.Clear();

            _ = cly.Events.RecordEventAsync("later");
            cly.Events.AddEventsToRequestQueue();

            Assert.AreEqual("later", (string)EventRequests(cly).Single()[0]["key"]);
        }

        private class Broken { public int Value { get { throw new InvalidOperationException(); } } }

        private Countly InitSDK(int threshold = 100)
        {
            CountlyConfiguration config = TestUtility.CreateBaseConfig().SetEventQueueSizeToSend(threshold);
            config.DisableAutomaticSessionTracking();
            Countly.Instance.Init(config);
            return Countly.Instance;
        }

        /// <summary>
        /// Closes the SDK and starts it again with the data it stored.
        /// </summary>
        private Countly RestartSDK()
        {
            Countly.Instance.Session.StopSessionTimer();
            Countly.Instance.CloseDBConnection();
            UnityEngine.Object.DestroyImmediate(Countly.Instance);
            return InitSDK();
        }

        /// <summary>
        /// The events of every queued request.
        /// </summary>
        private JArray[] EventRequests(Countly cly)
        {
            return cly.RequestHelper._requestRepo.Models.Select(r => CountlyUtils.ParseQueryString(r.RequestData)["events"]).Where(e => e != null).Select(JArray.Parse).ToArray();
        }

        [SetUp]
        [TearDown]
        public void End()
        {
            TestUtility.TestCleanup();
        }
    }
}
