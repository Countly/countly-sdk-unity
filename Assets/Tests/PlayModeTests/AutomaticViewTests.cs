using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using Plugins.CountlySDK;
using Plugins.CountlySDK.Enums;
using Plugins.CountlySDK.Models;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;

namespace Assets.Tests.PlayModeTests
{
    /// <summary>
    /// Automatic view tracking: every scene is a view while it is the active one.
    /// </summary>
    public class AutomaticViewTests
    {
        private Scene _firstScene;

        private static Countly InitSDK(Action<CountlyConfiguration> change = null)
        {
            CountlyConfiguration config = TestUtility.CreateBaseConfig().EnableAutomaticViewTracking().SetEventQueueSizeToSend(1000);
            change?.Invoke(config);
            Countly.Instance.Init(config);
            return Countly.Instance;
        }

        /// <summary>
        /// Makes a scene the active one, and creates it before that when it does not exist.
        /// </summary>
        private static void Show(string sceneName)
        {
            Scene scene = SceneManager.GetSceneByName(sceneName);
            SceneManager.SetActiveScene(scene.IsValid() ? scene : SceneManager.CreateScene(sceneName));
        }

        /// <summary>
        /// The views that were recorded so far: the start and the end of each, with the device ID when it is not the first one.
        /// </summary>
        private static string Views()
        {
            IEnumerable<KeyValuePair<string, JObject>> sent = Countly.Instance.RequestHelper._requestRepo.Models.Select(request => CountlyUtils.ParseQueryString(request.RequestData))
                .Where(request => request["events"] != null).SelectMany(request => JArray.Parse(request["events"]).Select(e => new KeyValuePair<string, JObject>(request["device_id"], (JObject)e)));
            IEnumerable<KeyValuePair<string, JObject>> waiting = Countly.Instance.Events._eventRepo.Models.Select(e => new KeyValuePair<string, JObject>(Countly.Instance.Device.DeviceId, JObject.FromObject(e)));
            return string.Join(", ", sent.Concat(waiting).Where(e => (string)e.Value["key"] == CountlyEventModel.ViewEvent)
                .Select(e => (e.Value["segmentation"]["visit"] == null ? "end " : e.Value["segmentation"]["start"] == null ? "start " : "first ") + e.Value["segmentation"]["name"] + (e.Key == "test_user" ? "" : " of " + e.Key)));
        }

        private static string Codes()
        {
            JObject report = Countly.Instance.HealthCheck.Snapshot();
            return report["fu"]["views"]?.ToString(Formatting.None) + report["lc"].ToString(Formatting.None);
        }

        /// <summary>
        /// The scene that is shown at init and every later one is a view, with the segmentation of all views. The first one is
        /// the first of the session.
        /// </summary>
        [Test]
        public void EveryScene_IsAView()
        {
            Show("Menu");
            Countly cly = InitSDK();
            cly.Views.SetGlobalViewSegmentation(new Dictionary<string, object> { { "world", 7 } });
            Show("Level");
            Show("Menu");

            Assert.AreEqual("first Menu, end Menu, start Level, end Level, start Menu", Views());
            Assert.AreEqual(7, cly.Events._eventRepo.Models.Last().Segmentation["world"]);
            Assert.AreEqual("{\"start:a\":3}{}", Codes());
        }

        /// <summary>
        /// A level that is loaded again is a new visit.
        /// </summary>
        [UnityTest]
        public IEnumerator SceneThatIsLoadedAgain_IsAnotherView()
        {
            InitSDK(config => config.SetAutomaticViewTrackingExclusions(new[] { _firstScene.name }));
            Show("Level");
            Scene level = SceneManager.GetActiveScene();
            SceneManager.SetActiveScene(_firstScene);
            yield return SceneManager.UnloadSceneAsync(level);
            Show("Level");
            Assert.AreEqual("first Level, end Level, start Level", Views());
        }

        /// <summary>
        /// By default the scenes are not recorded, and the app controls the views.
        /// </summary>
        [Test]
        public void WithoutTheOption_OnlyTheAppStartsViews()
        {
            Countly.Instance.Init(TestUtility.CreateBaseConfig().SetAutomaticViewTrackingExclusions(null));
            Show("Level");
            Countly.Instance.Views.StartView("shop");
            Show("Menu");
            Assert.AreEqual("first shop", Views());
        }

        /// <summary>
        /// An excluded scene starts no view and ends none. The view before it goes on, also when its scene comes back.
        /// </summary>
        [Test]
        public void ExcludedScene_LetsTheViewGoOn()
        {
            Show("Loading");
            string[] excluded = { "Loading" };
            InitSDK(config => config.SetAutomaticViewTrackingExclusions(excluded));
            excluded[0] = "Level";
            Assert.AreEqual("", Views());

            Show("Level");
            Show("Loading");
            Show("Level");
            Show("Loading");
            Show("Menu");
            Assert.AreEqual("first Level, end Level, start Menu", Views());
        }

        /// <summary>
        /// While the scenes are tracked, the app cannot start, stop, pause or resume a view. The calls are counted for the health
        /// check. It can still add segmentation to the view of the scene.
        /// </summary>
        [Test]
        public void CallsOfTheApp_AreIgnored()
        {
            Show("Level");
            Countly cly = InitSDK();
            string viewID = ((IViewIDProvider)cly.Views).GetCurrentViewId();
            Assert.IsNull(cly.Views.StartView("shop"));
            Assert.IsNull(cly.Views.StartView("shop", null));
            Assert.IsNull(cly.Views.StartAutoStoppedView("shop"));
            cly.Views.PauseViewWithID(viewID);
            cly.Views.ResumeViewWithID(viewID);
            cly.Views.StopViewWithID(viewID);
            cly.Views.StopViewWithID(viewID, null);
            cly.Views.StopViewWithName("Level");
            cly.Views.StopViewWithName("Level", null);
            cly.Views.StopAllViews(null);
#pragma warning disable CS0618
            _ = cly.Views.RecordOpenViewAsync("shop");
            _ = cly.Views.RecordCloseViewAsync("Level");
#pragma warning restore CS0618
            Assert.AreEqual("first Level", Views());
            JObject codes = (JObject)cly.HealthCheck.Snapshot()["lc"];
            Assert.AreEqual(12, (int)codes["w740"]);

            cly.Views.AddSegmentationToViewWithName("Level", new Dictionary<string, object> { { "stars", 3 } });
            Show("Menu");
            Assert.AreEqual(3, cly.Events._eventRepo.Models.Single(e => e.Segmentation.ContainsKey("stars")).Segmentation["stars"]);
        }

        /// <summary>
        /// The time in the background does not count. The view of the scene comes back with the app, also when the app starts its
        /// own views itself then. A scene that was changed in the meantime is recorded once the app is back.
        /// </summary>
        [TestCase(false)]
        [TestCase(true)]
        public void Background_StopsTheView(bool isRestartDisabled)
        {
            Show("Level");
            Countly cly = InitSDK(config => {
                config.DisableAutomaticSessionTracking();
                if (isRestartDisabled) {
                    config.DisableViewRestartForManualRecording();
                }
            });
            cly.SendMessage("OnApplicationPause", true);
            cly.SendMessage("OnApplicationPause", false);
            Assert.AreEqual("start Level, end Level, start Level", Views().Replace("first", "start"));

            cly.SendMessage("OnApplicationPause", true);
            Show("Menu");
            Assert.AreEqual("start Level, end Level, start Level, end Level", Views().Replace("first", "start"));
            cly.SendMessage("OnApplicationPause", false);
            Assert.AreEqual("start Level, end Level, start Level, end Level, start Menu", Views().Replace("first", "start"));
        }

        /// <summary>
        /// The view follows the consent, also when that comes from another thread. Another consent does not start it again.
        /// </summary>
        [UnityTest]
        public IEnumerator Consent_StartsAndEndsTheView()
        {
            Show("Level");
            Countly cly = InitSDK(config => config.SetRequiresConsent(true));
            Show("Menu");
            Assert.AreEqual("", Views());

            yield return Task.Factory.StartNew(() => cly.Consents.GiveConsent(new[] { Consents.Views, Consents.Sessions }), TaskCreationOptions.LongRunning).AsCoroutine();
            yield return TestUtility.Until(() => Views() == "first Menu", "the view of the scene");
            cly.Consents.GiveConsent(new[] { Consents.Events });
            cly.Consents.RemoveConsent(new[] { Consents.Views });
            Show("Level");
            cly.Consents.GiveConsent(new[] { Consents.Views });
            Assert.AreEqual("first Menu, end Menu, start Level", Views());

            // The scene changes before the consent from the other thread has reached the main thread
            cly.Consents.RemoveConsent(new[] { Consents.Views });
            Task.Factory.StartNew(() => cly.Consents.GiveConsent(new[] { Consents.Views }), TaskCreationOptions.LongRunning).Wait();
            Show("Menu");
            yield return null;
            yield return null;
            Assert.AreEqual("first Menu, end Menu, start Level, end Level, start Menu", Views());
        }

        /// <summary>
        /// After a change of the user without merge, the scene is a new view of the next user, once the consent allows it. After a
        /// change with merge, the view goes on.
        /// </summary>
        [TestCase(false, "first Level, end Level of merged, first Level of next")]
        [TestCase(true, "first Level, end Level of merged")]
        public void ChangedUser_GetsTheViewOfTheScene(bool isConsentRequired, string views)
        {
            Show("Level");
            Countly cly = InitSDK(config => config.SetRequiresConsent(isConsentRequired).GiveConsent(new[] { Consents.Views, Consents.Sessions }));
            cly.Events.AddEventsToRequestQueue(all: true);
            _ = cly.Device.ChangeDeviceIdWithMerge("merged");
            _ = cly.Device.ChangeDeviceIdWithoutMerge("next");
            Assert.AreEqual(views, Views());

            if (isConsentRequired) {
                cly.Consents.GiveConsent(new[] { Consents.Views, Consents.Sessions });
                Assert.AreEqual(views + ", first Level of next", Views());
            }
        }

        /// <summary>
        /// The view ends for the old app and starts for the new one.
        /// </summary>
        [Test]
        public void ChangedAppKey_StartsTheViewAgain()
        {
            Show("Level");
            Countly cly = InitSDK();
            cly.ChangeAppKey("another_app");
            cly.Events.AddEventsToRequestQueue(all: true);
            Assert.AreEqual("first Level, end Level, first Level", Views());
            string[] keys = cly.RequestHelper._requestRepo.Models.Select(request => CountlyUtils.ParseQueryString(request.RequestData)).Where(request => request["events"] != null).Select(request => request["app_key"]).ToArray();
            Assert.AreEqual("another_app", keys.Last());
            Assert.AreEqual(1, keys.Count(key => key == "another_app"));
            Assert.AreEqual("{\"start:a\":2}{}", Codes());
        }

        /// <summary>
        /// The server can turn the tracking of the scenes on and off, and all views. The views of the other way end.
        /// </summary>
        [Test]
        public void ServerSettings_TurnTheTrackingOnAndOff()
        {
            Show("Level");
            Countly.Instance.Init(TestUtility.CreateBaseConfig());
            Countly cly = Countly.Instance;
            cly.Views.StartView("shop");

            Receive("{\"avt\":true}");
            Assert.AreEqual("first shop, end shop, start Level", Views());
            Receive("{\"avt\":true,\"vt\":false}");
            Show("Menu");
            Receive("{\"avt\":true}");
            Assert.AreEqual("first shop, end shop, start Level, end Level, start Menu", Views());
            Receive("{\"tracking\":false,\"avt\":true}");
            Show("Level");
            Show("Menu");
            Assert.IsNull(cly.HealthCheck.Snapshot()["lc"]["w505"]);
            Receive("{\"avt\":true}");
            Receive("{\"tracking\":false}");
            Receive("{\"avt\":true}");
            Receive("{\"avt\":false}");
            Show("Level");
            cly.Views.StartView("shop");
            Assert.AreEqual("first shop, end shop, start Level, end Level, start Menu, end Menu, first Menu, end Menu, first Menu, end Menu, start shop", Views());
        }

        /// <summary>
        /// The setting of the server takes precedence over the configuration from the start.
        /// </summary>
        [Test]
        public void StoredServerSetting_AppliesAtInit()
        {
            Show("Level");
            InitSDK(config => config.SetSDKBehaviorSettings("{\"v\":2,\"t\":1,\"c\":{\"avt\":false}}"));
            Countly.Instance.Views.StartView("shop");
            Assert.AreEqual("first shop", Views());
        }

        /// <summary>
        /// An SDK that is gone does not record the scenes any more, and a new one records them once.
        /// </summary>
        [Test]
        public void DestroyedSDK_RecordsNoScenes()
        {
            // The last request of a closed SDK can still log something meanwhile, on another thread
            ConcurrentQueue<string> messages = new ConcurrentQueue<string>();
            for (int start = 0; start < 3; start++) {
                InitSDK(config => config.SetLogListener((message, level) => messages.Enqueue($"{level} {message}")));
                TestUtility.TestCleanup();
            }
            int earlier = messages.Count;
            Show("Menu");
            Assert.IsEmpty(messages.Skip(earlier).Where(message => message.Contains("[ViewCountlyService]")));

            InitSDK();
            Show("Level");
            Assert.AreEqual("first Menu, end Menu, start Level", Views());
        }

        private static void Receive(string settings)
        {
            Assert.IsTrue(Countly.Instance.BehaviorSettings.UseAnswer("{\"v\":2,\"t\":1,\"c\":" + settings + "}"));
        }

        [SetUp]
        public void Begin()
        {
            _firstScene = SceneManager.GetActiveScene();
            TestUtility.TestCleanup();
        }

        [TearDown]
        public void End()
        {
            TestUtility.TestCleanup();
            SceneManager.SetActiveScene(_firstScene);
        }
    }
}
