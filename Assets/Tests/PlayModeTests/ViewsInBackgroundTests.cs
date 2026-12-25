using System.Collections;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Linq;
using Newtonsoft.Json.Linq;
using Newtonsoft.Json;
using NUnit.Framework;
using Plugins.CountlySDK;
using Plugins.CountlySDK.Models;
using Plugins.CountlySDK.Services;
using UnityEngine;
using UnityEngine.TestTools;

namespace Assets.Tests.PlayModeTests
{
    /// <summary>
    /// What happens to the views while the app is in the background.
    /// </summary>
    public class ViewsInBackgroundTests
    {
        /// <summary>
        /// The time in the background does not count for a view. The view ends there, and starts again as a new visit with the
        /// segmentation it was started with. The ID the app got at the first start still stops it.
        /// </summary>
        [UnityTest]
        public IEnumerator RunningView_StopsAndStartsAgain()
        {
            Countly cly = InitSDK();
            string viewID = cly.Views.StartView("level", new Dictionary<string, object> { { "world", 3 } });
            cly.Views.AddSegmentationToViewWithID(viewID, new Dictionary<string, object> { { "score", 10 } });

            yield return new WaitForSecondsRealtime(1);
            Background(cly);
            yield return new WaitForSecondsRealtime(1.6f);
            Foreground(cly);
            cly.Views.StopViewWithID(viewID);

            Assert.AreEqual(new[] {
                "level idv1 starts world=3",
                "level idv1 ends after 1 s score=10",
                "level idv2 starts world=3",
                "level idv2 ends after 0 s score=10"
            }, ViewEvents(cly));
        }

        /// <summary>
        /// All running views start again. The auto-stopped one comes last, as any view that starts after it stops it.
        /// </summary>
        [Test]
        public void EveryRunningView_StartsAgain()
        {
            Countly cly = InitSDK();
            cly.Views.StartView("map");
            cly.Views.StopViewWithID(cly.Views.StartView("intro"));
            cly.Views.StartAutoStoppedView("level");
            TestUtility.ClearSDKQueues(cly);

            Background(cly);
            Foreground(cly);
            Assert.AreEqual(new[] { "map idv1 ends after 0 s", "level idv3 ends after 0 s", "map idv4 starts", "level idv5 starts" }, ViewEvents(cly));
            Assert.AreEqual(new[] { "idv3", "idv4" }, cly.Events._eventRepo.Models.Select(e => e.PreviousViewID).ToArray());

            TestUtility.ClearSDKQueues(cly);
            cly.Views.StartView("shop");
            Assert.AreEqual(new[] { "level idv5 ends after 0 s", "shop idv6 starts" }, ViewEvents(cly));
        }

        /// <summary>
        /// A view the app paused itself, for example on the pause menu, stays paused until the app resumes it.
        /// </summary>
        [Test]
        public void ViewTheAppPaused_StaysPaused()
        {
            Countly cly = InitSDK();
            string viewID = cly.Views.StartView("level");
            cly.Views.PauseViewWithID(viewID);
            TestUtility.ClearSDKQueues(cly);

            Background(cly);
            Foreground(cly);
            Assert.AreEqual(new string[0], ViewEvents(cly));

            cly.Views.ResumeViewWithID(viewID);
            cly.Views.StopViewWithID(viewID);
            Assert.AreEqual(new[] { "level idv1 ends after 0 s" }, ViewEvents(cly));
        }

        /// <summary>
        /// An app can stop or pause its view itself when it goes to the background, before or after the SDK does. The view ends
        /// once, and does not start again.
        /// </summary>
        [TestCase(false, false)]
        [TestCase(false, true)]
        [TestCase(true, false)]
        [TestCase(true, true)]
        public void ViewTheAppHandlesItself_EndsOnce(bool pause, bool afterTheSDK)
        {
            Countly cly = InitSDK();
            string viewID = cly.Views.StartView("level");
            TestUtility.ClearSDKQueues(cly);

            if (afterTheSDK) {
                Background(cly);
            }
            if (pause) {
                cly.Views.PauseViewWithID(viewID);
            } else {
                cly.Views.StopViewWithID(viewID);
            }
            if (!afterTheSDK) {
                Background(cly);
            }
            Foreground(cly);
            Assert.AreEqual(new[] { "level idv1 ends after 0 s" }, ViewEvents(cly));

            cly.Views.ResumeViewWithID(viewID);
            cly.Views.StopViewWithID(viewID);
            Assert.AreEqual(pause ? 2 : 1, ViewEvents(cly).Length);
        }

        /// <summary>
        /// The view that was current before is current again, whatever was started and stopped before it. Events link to it.
        /// </summary>
        [Test]
        public void CurrentView_StaysTheSame()
        {
            Countly cly = InitSDK();
            string menu = cly.Views.StartView("menu");
            cly.Views.StartView("hud");
            cly.Views.StopViewWithID(menu);
            cly.Views.StartView("level");
            Background(cly);
            TestUtility.ClearSDKQueues(cly);

            Foreground(cly);

            Assert.AreEqual(new[] { "hud idv4 starts", "level idv5 starts" }, ViewEvents(cly));
        }

        /// <summary>
        /// A view that started again has a new ID in its events. The SDK finds the view by this one as well.
        /// </summary>
        [Test]
        public void NewIDOfAView_Works()
        {
            Countly cly = InitSDK();
            cly.Views.StartView("level");
            Background(cly);
            Foreground(cly);
            TestUtility.ClearSDKQueues(cly);

            string current = ((ViewCountlyService)cly.Views).GetCurrentViewId();
            cly.Views.AddSegmentationToViewWithID(current, new Dictionary<string, object> { { "score", 10 } });
            cly.Views.PauseViewWithID(current);
            cly.Views.ResumeViewWithID(current);
            cly.Views.StopViewWithID(current);

            Assert.AreEqual("idv2", current);
            Assert.AreEqual(new[] { "level idv2 ends after 0 s score=10", "level idv2 ends after 0 s score=10" }, ViewEvents(cly));
        }

        /// <summary>
        /// An app can stop its view with a segmentation after the SDK already ended the view in the background. The segmentation
        /// is sent all the same.
        /// </summary>
        [Test]
        public void SegmentationOfALateStop_IsSent()
        {
            Countly cly = InitSDK();
            string viewID = cly.Views.StartView("level");
            TestUtility.ClearSDKQueues(cly);

            Background(cly);
            cly.Views.StopViewWithID(viewID, new Dictionary<string, object> { { "score", 120 } });
            Foreground(cly);

            Assert.AreEqual(new[] { "level idv1 ends after 0 s", "level idv1 ends after 0 s score=120" }, ViewEvents(cly));
        }

        /// <summary>
        /// An app can open its pause menu when it goes to the background. The user sees it after coming back, so the view starts
        /// then, in the new session, and the time before does not count.
        /// </summary>
        [Test]
        public void ViewStartedInTheBackground_StartsWhenTheAppComesBack()
        {
            Countly cly = InitSDK(automaticSessions: true);

            Background(cly);
            string viewID = cly.Views.StartView("pause_menu", new Dictionary<string, object> { { "world", 3 } });
            Assert.AreEqual(new string[0], ViewEvents(cly));

            Foreground(cly);
            cly.Views.StopViewWithID(viewID);
            Assert.AreEqual(new[] { "pause_menu idv2 starts first world=3", "pause_menu idv2 ends after 0 s" }, ViewEvents(cly));
        }

        /// <summary>
        /// A view that was started in the background can be stopped, paused and resumed there too. It has no events until the user
        /// sees it.
        /// </summary>
        [Test]
        public void ViewStartedInTheBackground_CanStopPauseAndResumeThere()
        {
            Countly cly = InitSDK();

            Background(cly);
            cly.Views.StopViewWithID(cly.Views.StartView("stopped"), new Dictionary<string, object> { { "score", 1 } });
            string paused = cly.Views.StartView("paused");
            cly.Views.PauseViewWithID(paused);
            string pausedAndStopped = cly.Views.StartView("paused and stopped");
            cly.Views.PauseViewWithID(pausedAndStopped);
            string resumed = cly.Views.StartView("resumed");
            cly.Views.PauseViewWithID(resumed);
            cly.Views.ResumeViewWithID(resumed);
            Assert.AreEqual(new string[0], ViewEvents(cly));

            Foreground(cly);
            cly.Views.StopViewWithID(pausedAndStopped);
            cly.Views.ResumeViewWithID(paused);
            Assert.AreEqual(new[] { "resumed idv5 starts", "paused idv6 starts" }, ViewEvents(cly));
        }

        /// <summary>
        /// An app that starts its views itself when it comes back can turn the restart off. Its views still end in the background.
        /// </summary>
        [Test]
        public void DisabledRestart_LeavesTheViewsStopped()
        {
            Countly cly = Countly.Instance;
            cly.Init(Config(false).DisableViewRestartForManualRecording());
            string viewID = cly.Views.StartView("level");
            TestUtility.ClearSDKQueues(cly);

            Background(cly);
            Foreground(cly);
            cly.Views.StopViewWithID(viewID);

            Assert.AreEqual(new[] { "level idv1 ends after 0 s" }, ViewEvents(cly));
        }

        /// <summary>
        /// An app can use its segmentation for something else after the start. A view that starts again has the values of the start.
        /// </summary>
        [Test]
        public void StartSegmentation_IsKeptAsItWas()
        {
            Countly cly = InitSDK();
            Dictionary<string, object> segmentation = new Dictionary<string, object> { { "world", 3 } };
            cly.Views.StartView("level", segmentation);
            segmentation["world"] = 4;
            TestUtility.ClearSDKQueues(cly);

            Background(cly);
            Foreground(cly);

            Assert.AreEqual("level idv2 starts world=3", ViewEvents(cly)[1]);
        }

        /// <summary>
        /// The session ends in the background too. A view ends in its session, and is the first view of the next one.
        /// </summary>
        [Test]
        public void ViewThatStartsAgain_IsTheFirstOfItsSession()
        {
            Countly cly = InitSDK(automaticSessions: true);
            cly.Views.StartView("map");
            cly.Views.StartView("level");

            Background(cly);
            Foreground(cly);

            Assert.AreEqual(new[] { "map idv3 starts first", "level idv4 starts" }, ViewEvents(cly).Skip(4).ToArray());
            string[] requests = cly.RequestHelper._requestRepo.Models.Select(r => {
                NameValueCollection query = CountlyUtils.ParseQueryString(r.RequestData);
                return query["begin_session"] != null ? "begin" : query["end_session"] != null ? "end" : JArray.Parse(query["events"]).Count + " events";
            }).ToArray();
            Assert.AreEqual(new[] { "begin", "4 events", "end", "begin" }, requests);
        }

        /// <summary>
        /// A desktop app closes without going to the background. Its running view ends in the last session.
        /// </summary>
        [Test]
        public void ApplicationQuit_EndsTheView()
        {
            Countly cly = InitSDK(automaticSessions: true);
            cly.Views.StartView("level");

            cly.SendMessage("OnApplicationQuit");
            string[] requests = cly.RequestHelper._requestRepo.Models.Select(r => r.RequestData).ToArray();
            UnityEngine.Object.DestroyImmediate(cly);
            InitSDK();

            Assert.AreEqual(3, requests.Length);
            JArray events = JArray.Parse(CountlyUtils.ParseQueryString(requests[1])["events"]);
            Assert.AreEqual(2, events.Count);
            Assert.AreEqual("idv1", (string)events[1]["id"]);
            Assert.IsNotNull(events[1]["dur"]);
            StringAssert.Contains("end_session=1", requests[2]);
        }

        /// <summary>
        /// Initializes the SDK with view IDs that count from "idv1".
        /// </summary>
        private Countly InitSDK(bool automaticSessions = false)
        {
            CountlyConfiguration config = Config(automaticSessions);
            Countly.Instance.Init(config);
            return Countly.Instance;
        }

        private CountlyConfiguration Config(bool automaticSessions)
        {
            CountlyConfiguration config = TestUtility.CreateBaseConfig();
            if (!automaticSessions) {
                config.DisableAutomaticSessionTracking();
            }
            config.SafeViewIDGenerator = new CustomIdProvider();
            return config;
        }

        private void Background(Countly cly) { cly.SendMessage("OnApplicationPause", true); }
        private void Foreground(Countly cly) { cly.SendMessage("OnApplicationPause", false); }

        /// <summary>
        /// The recorded view events as text: name, ID, start or end, and the segmentation of the app.
        /// </summary>
        private string[] ViewEvents(Countly cly)
        {
            IEnumerable<CountlyEventModel> queued = cly.RequestHelper._requestRepo.Models.Select(request => CountlyUtils.ParseQueryString(request.RequestData)["events"])
                .Where(events => events != null).SelectMany(JsonConvert.DeserializeObject<CountlyEventModel[]>);
            return queued.Concat(cly.Events._eventRepo.Models).Select(e => {
                bool starts = e.Segmentation.ContainsKey("visit");
                string text = $"{e.Segmentation["name"]} {e.EventID} " + (starts ? "starts" : $"ends after {e.Duration} s");
                if (e.Segmentation.ContainsKey("start")) {
                    text += " first";
                }
                return e.Segmentation.Where(s => !new[] { "name", "visit", "start", "segment" }.Contains(s.Key)).Aggregate(text, (t, s) => $"{t} {s.Key}={s.Value}");
            }).ToArray();
        }

        [SetUp]
        [TearDown]
        public void End()
        {
            TestUtility.TestCleanup();
        }
    }
}
