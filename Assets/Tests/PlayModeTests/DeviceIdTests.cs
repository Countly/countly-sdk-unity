using NUnit.Framework;
using UnityEngine;
using Plugins.CountlySDK.Models;
using Plugins.CountlySDK;
using UnityEngine.TestTools;
using System.Collections;
using System.Threading;
using System.Threading.Tasks;
using System.Collections.Specialized;
using Plugins.CountlySDK.Enums;
using Newtonsoft.Json.Linq;
using System.Linq;

namespace Assets.Tests.PlayModeTests
{
    public class DeviceIdTests
    {
        private readonly string _serverUrl = "https://xyz.com/";
        private readonly string _appKey = "772c091355076ead703f987fee94490";

        /// <summary>
        /// Assert an array of keys against the expected value in consnet reqeust json.
        /// </summary>
        /// <param name="expectedValue"> an expected values of consents</param>
        /// <param name="consents"> an array consents</param>
        private void AssertConsentKeys(JObject consentObj, string[] keys, bool expectedValue)
        {
            foreach (string key in keys) {
                Assert.AreEqual(expectedValue, consentObj.GetValue(key).ToObject<bool>());
            }
        }

        /// <summary>
        /// Assert session request.
        /// </summary>
        /// <param name="collection"> collection of params</param>
        /// <param name="sessionKey"> session predefined key </param>
        /// <param name="deviceId"> device id </param>
        private void AssertSessionRequest(NameValueCollection collection, string sessionKey, string deviceId, bool checkDuration = false)
        {
            Assert.AreEqual("1", collection.Get(sessionKey));
            Assert.AreEqual(deviceId, collection.Get("device_id"));
            if (checkDuration) {
                Assert.IsNotNull(collection["session_duration"]);
            }
        }

        private Countly ConfigureAndInitSDK(string deviceId = null, bool consentRequired = false, Consents[] consents = null, bool isAutomaticSessionTrackingDisabled = false)
        {
            CountlyConfiguration configuration = new CountlyConfiguration {
                AppKey = _appKey,
                ServerUrl = _serverUrl,
                RequiresConsent = consentRequired,
                DeviceId = deviceId,
                IsAutomaticSessionTrackingDisabled = isAutomaticSessionTrackingDisabled
            };

            configuration.GiveConsent(consents);

            Countly.Instance.Init(configuration);
            return Countly.Instance;
        }

        private void ValidateDeviceIDAndType(Countly instance, string deviceId, DeviceIdType type, bool compareDeviceId = true)
        {
            Assert.IsNotNull(instance.Device);
            Assert.AreEqual(type, instance.Device.DeviceIdType);

            if (compareDeviceId) {
                Assert.AreEqual(deviceId, instance.Device.DeviceId);
            } else {
                Assert.IsNotEmpty(instance.Device.DeviceId);
            }
        }

        /// <summary>
        /// It validates the working of methods 'ChangeDeviceIdWithMerge' and 'ChangeDeviceIdWithoutMerge' on giving same device id.
        /// </summary>
        [UnityTest]
        public IEnumerator TestSameDeviceIdLogic()
        {
            ConfigureAndInitSDK("device_id");

            Assert.IsNotNull(Countly.Instance.Device);
            Assert.AreEqual("device_id", Countly.Instance.Device.DeviceId);
            Assert.AreEqual(DeviceIdType.DeveloperProvided, Countly.Instance.Device.DeviceIdType);

            Countly.Instance.Device._requestCountlyHelper._requestRepo.Clear();
            yield return Countly.Instance.Device.ChangeDeviceIdWithMerge("device_id").AsCoroutine();
            Assert.AreEqual(0, Countly.Instance.Device._requestCountlyHelper._requestRepo.Count);
            Assert.AreEqual(DeviceIdType.DeveloperProvided, Countly.Instance.Device.DeviceIdType);

            yield return Countly.Instance.Device.ChangeDeviceIdWithoutMerge("device_id").AsCoroutine();
            Assert.AreEqual(0, Countly.Instance.Device._requestCountlyHelper._requestRepo.Count);
            Assert.AreEqual(DeviceIdType.DeveloperProvided, Countly.Instance.Device.DeviceIdType);

            Assert.AreEqual("device_id", Countly.Instance.Device.DeviceId);
        }

        /// <summary>
        /// It validates the functionality of method 'ChangeDeviceIdWithoutMerge'.
        /// </summary>
        [UnityTest]
        public IEnumerator TestDeviceServiceMethod_ChangeDeviceIdWithoutMerge()
        {
            ConfigureAndInitSDK();
            Assert.IsNotNull(Countly.Instance.Consents);
            Assert.AreEqual(DeviceIdType.SDKGenerated, Countly.Instance.Device.DeviceIdType);

            string oldDeviceId = Countly.Instance.Device.DeviceId;
            Countly.Instance.CrashReports._requestCountlyHelper._requestRepo.Clear();
            yield return Countly.Instance.Device.ChangeDeviceIdWithoutMerge("new_device_id").AsCoroutine();
            //RQ will have begin session and end session requests
            Assert.AreEqual(2, Countly.Instance.Device._requestCountlyHelper._requestRepo.Count);
            Assert.AreEqual(DeviceIdType.DeveloperProvided, Countly.Instance.Device.DeviceIdType);

            CountlyRequestModel requestModel = Countly.Instance.Device._requestCountlyHelper._requestRepo.Dequeue();
            NameValueCollection collection = CountlyUtils.ParseQueryString(requestModel.RequestData);

            Assert.AreEqual("1", collection.Get("t"));
            AssertSessionRequest(collection, "end_session", oldDeviceId, true);

            requestModel = Countly.Instance.Device._requestCountlyHelper._requestRepo.Dequeue();
            collection = CountlyUtils.ParseQueryString(requestModel.RequestData);

            Assert.AreEqual("0", collection.Get("t"));
            AssertSessionRequest(collection, "begin_session", "new_device_id");
        }

        /// <summary>
        /// It validates the consent removal after changing the device id without merging.
        /// </summary>
        [UnityTest]
        public IEnumerator TestConsentRemoval_ChangeDeviceIdWithoutMerge()
        {
            ConfigureAndInitSDK(consentRequired: true, consents: new[] { Consents.Crashes, Consents.Events, Consents.Clicks, Consents.StarRating, Consents.Views, Consents.Users, Consents.Sessions, Consents.Push, Consents.RemoteConfig, Consents.Location, Consents.Feedback });
            Assert.IsNotNull(Countly.Instance.Consents);
            Assert.AreEqual(DeviceIdType.SDKGenerated, Countly.Instance.Device.DeviceIdType);

            Countly.Instance.CrashReports._requestCountlyHelper._requestRepo.Clear();
            string oldDeviceId = Countly.Instance.Device.DeviceId;
            yield return Countly.Instance.Device.ChangeDeviceIdWithoutMerge("new_device_id_1").AsCoroutine();
            //RQ will have end session request
            Assert.AreEqual(1, Countly.Instance.Device._requestCountlyHelper._requestRepo.Count);
            Assert.AreEqual(DeviceIdType.DeveloperProvided, Countly.Instance.Device.DeviceIdType);

            CountlyRequestModel requestModel = Countly.Instance.Device._requestCountlyHelper._requestRepo.Dequeue();
            NameValueCollection collection = CountlyUtils.ParseQueryString(requestModel.RequestData);

            Assert.AreEqual("1", collection.Get("t"));
            AssertSessionRequest(collection, "end_session", oldDeviceId, true);

            Assert.IsTrue(Countly.Instance.Consents.RequiresConsent);

            Consents[] consents = System.Enum.GetValues(typeof(Consents)).Cast<Consents>().ToArray();
            foreach (Consents consent in consents) {
                Assert.IsFalse(Countly.Instance.Consents.CheckConsentInternal(consent));
            }
        }

        /// <summary>
        /// It validates functionality of method 'ChangeDeviceIdWithMerge'.
        /// </summary>
        [UnityTest]
        public IEnumerator TestConset_ChangeDeviceIdWithMerge()
        {
            ConfigureAndInitSDK();

            Assert.IsNotNull(Countly.Instance.Consents);
            Assert.AreEqual(DeviceIdType.SDKGenerated, Countly.Instance.Device.DeviceIdType);

            string oldDeviceId = Countly.Instance.Device.DeviceId;
            Countly.Instance.CrashReports._requestCountlyHelper._requestRepo.Clear();
            yield return Countly.Instance.Device.ChangeDeviceIdWithMerge("new_device_id").AsCoroutine();
            //RQ will have begin session and end session requests
            Assert.AreEqual(1, Countly.Instance.Device._requestCountlyHelper._requestRepo.Count);
            Assert.AreEqual(DeviceIdType.DeveloperProvided, Countly.Instance.Device.DeviceIdType);

            CountlyRequestModel requestModel = Countly.Instance.Device._requestCountlyHelper._requestRepo.Dequeue();
            NameValueCollection collection = CountlyUtils.ParseQueryString(requestModel.RequestData);

            Assert.AreEqual("0", collection.Get("t"));
            Assert.AreEqual(oldDeviceId, collection.Get("old_device_id"));
            Assert.AreEqual("new_device_id", collection.Get("device_id"));
            Assert.AreEqual("new_device_id", Countly.Instance.Device.DeviceId);
        }

        /// <summary>
        /// It validates the functionality of method 'ChangeDeviceIdWithoutMerge' when automatic session tracking is enabled.
        /// </summary>
        [UnityTest]
        public IEnumerator TestMethod_ChangeDeviceIdWithoutMerge_WhenAutomaticSessionTrackingEnabled()
        {
            ConfigureAndInitSDK(consentRequired: true, consents: new[] { Consents.Crashes, Consents.Events, Consents.Clicks, Consents.StarRating, Consents.Views, Consents.Users, Consents.Sessions, Consents.Push, Consents.RemoteConfig, Consents.Location, Consents.Feedback });
            Assert.IsNotNull(Countly.Instance.Consents);
            Assert.AreEqual(DeviceIdType.SDKGenerated, Countly.Instance.Device.DeviceIdType);

            string oldDeviceId = Countly.Instance.Device.DeviceId;
            Countly.Instance.CrashReports._requestCountlyHelper._requestRepo.Clear();
            yield return Countly.Instance.Device.ChangeDeviceIdWithoutMerge("new_device_id").AsCoroutine();
            //RQ will have end session request
            Assert.AreEqual(1, Countly.Instance.Device._requestCountlyHelper._requestRepo.Count);
            Assert.AreEqual(DeviceIdType.DeveloperProvided, Countly.Instance.Device.DeviceIdType);

            CountlyRequestModel requestModel = Countly.Instance.Device._requestCountlyHelper._requestRepo.Dequeue();
            NameValueCollection collection = CountlyUtils.ParseQueryString(requestModel.RequestData);

            Assert.AreEqual("1", collection.Get("t"));
            Assert.AreEqual(oldDeviceId, collection.Get("device_id"));
            AssertSessionRequest(collection, "end_session", oldDeviceId, true);

            Countly.Instance.Consents.GiveConsentAll();

            //RQ will have consent request and begin session request
            Assert.AreEqual(2, Countly.Instance.Device._requestCountlyHelper._requestRepo.Count);

            requestModel = Countly.Instance.Device._requestCountlyHelper._requestRepo.Dequeue();
            collection = CountlyUtils.ParseQueryString(requestModel.RequestData);

            JObject consentObj = JObject.Parse(collection.Get("consent"));
            AssertConsentKeys(consentObj, new[] { "push", "users", "views", "clicks", "events", "crashes", "sessions", "location", "feedback", "star-rating", "remote-config" }, true);

            requestModel = Countly.Instance.Device._requestCountlyHelper._requestRepo.Dequeue();
            collection = CountlyUtils.ParseQueryString(requestModel.RequestData);

            AssertSessionRequest(collection, "begin_session", "new_device_id");

            Assert.AreEqual("1", collection.Get("begin_session"));
            Assert.AreEqual("0", collection.Get("t"));
        }

        /// <summary>
        /// It validates the functionality of method 'ChangeDeviceIdWithoutMerge' when automatic session tracking is disabled.
        /// </summary>
        [UnityTest]
        public IEnumerator TestMethod_ChangeDeviceIdWithoutMerge_WhenAutomaticSessionTrackingIsDisabled()
        {
            ConfigureAndInitSDK(consentRequired: true, consents: new[] { Consents.Crashes, Consents.Events, Consents.Clicks, Consents.StarRating, Consents.Views, Consents.Users, Consents.Sessions, Consents.Push, Consents.RemoteConfig, Consents.Location, Consents.Feedback }, isAutomaticSessionTrackingDisabled: true);

            Assert.IsNotNull(Countly.Instance.Consents);
            Assert.AreEqual(DeviceIdType.SDKGenerated, Countly.Instance.Device.DeviceIdType);

            Countly.Instance.CrashReports._requestCountlyHelper._requestRepo.Clear();
            yield return Countly.Instance.Device.ChangeDeviceIdWithoutMerge("new_device_id").AsCoroutine();
            //Since automatic session tracking is disabled, RQ will be empty
            Assert.AreEqual(0, Countly.Instance.Device._requestCountlyHelper._requestRepo.Count);
            Assert.AreEqual(DeviceIdType.DeveloperProvided, Countly.Instance.Device.DeviceIdType);

            Countly.Instance.Consents.GiveConsentAll();

            //RQ will have only consent request
            Assert.AreEqual(1, Countly.Instance.Device._requestCountlyHelper._requestRepo.Count);
            CountlyRequestModel requestModel = Countly.Instance.Device._requestCountlyHelper._requestRepo.Dequeue();
            NameValueCollection collection = CountlyUtils.ParseQueryString(requestModel.RequestData);

            JObject consentObj = JObject.Parse(collection.Get("consent"));
            AssertConsentKeys(consentObj, new string[] { "push", "users", "views", "clicks", "events", "crashes", "sessions", "location", "feedback", "star-rating", "remote-config" }, true);

            Assert.IsTrue(Countly.Instance.Configuration.IsAutomaticSessionTrackingDisabled);
        }

        /**
         * +--------------------------------------------------+------------------------------------+----------------------+
         * | SDK state at the end of the previous app session | Provided configuration during init | Action taken by SDK  |
         * +--------------------------------------------------+------------------------------------+----------------------+
         * |           Custom      |   SDK used a             |              Custom                |    Flag   |   flag   |
         * |         device ID     |   generated              |            device ID               |    not    |          |
         * |         was set       |       ID                 |             provided               |    set    |   set    |
         * +--------------------------------------------------+------------------------------------+----------------------+
         * |                     First init                   |                   -                |    1      |    -     |
         * +--------------------------------------------------+------------------------------------+----------------------+
         * |                     First init                   |                   x                |    2      |    -     |
         * +--------------------------------------------------+------------------------------------+----------------------+
         * |            x          |             -            |                   -                |    3      |    -     |
         * +--------------------------------------------------+------------------------------------+----------------------+
         * |            x          |             -            |                   x                |    4      |    -     |
         * +--------------------------------------------------+------------------------------------+----------------------+
         * |            -          |             x            |                   -                |    5      |    -     |
         * +--------------------------------------------------+------------------------------------+----------------------+
         * |            -          |             x            |                   x                |    6      |    -     |
         * +--------------------------------------------------+------------------------------------+----------------------+
         */

        /// <summary>
        /// Scenario 1: First time init the SDK without custom device ID and init the SDK second time with custom device ID.
        /// SDK Action: During second init, SDK will not override the device ID generated during first init. 
        /// </summary>
        [Test]
        public void TestDeviceIdGeneratedBySDK()
        {
            ConfigureAndInitSDK();
            ValidateDeviceIDAndType(Countly.Instance, null, DeviceIdType.SDKGenerated, false);
        }

        /// <summary>
        /// Scenario 2: First time init the SDK with custom device ID and init the SDK second time without device ID.
        /// SDK Action: During second init, SDK will not override the custom device ID provided in first init. 
        /// </summary>
        [Test]
        public void TestDeviceIdGivenInConfig()
        {
            ConfigureAndInitSDK("device_id");
            ValidateDeviceIDAndType(Countly.Instance, "device_id", DeviceIdType.DeveloperProvided);
        }

        /// <summary>
        /// Scenario 3: First time init the SDK with custom device ID and init the SDK second time without device ID.
        /// SDK Action: During second init, SDK will not override the custom device ID provided in first init. 
        /// </summary>
        [Test]
        public void CustomDeviceIDWasSet_CustomDeviceIDNotProvided()
        {
            ConfigureAndInitSDK("device_id");
            ValidateDeviceIDAndType(Countly.Instance, "device_id", DeviceIdType.DeveloperProvided);

            // Destroy instance before init SDK again.
            CloseDBConnectionAndDestroyInstance();

            ConfigureAndInitSDK();
            ValidateDeviceIDAndType(Countly.Instance, "device_id", DeviceIdType.DeveloperProvided);
        }

        /// <summary>
        /// Scenario 4: First time init the SDK with custom device ID and init the SDK second time with a new custom device ID.
        /// SDK Action: During second init, SDK will not override the custom device ID provided in first init. 
        /// </summary>
        [Test]
        public void CustomDeviceIDWasSet_CustomDeviceIDProvided()
        {
            ConfigureAndInitSDK("device_id");
            ValidateDeviceIDAndType(Countly.Instance, "device_id", DeviceIdType.DeveloperProvided);

            // Destroy instance before init SDK again.
            CloseDBConnectionAndDestroyInstance();

            ConfigureAndInitSDK("device_id_new");
            ValidateDeviceIDAndType(Countly.Instance, "device_id", DeviceIdType.DeveloperProvided);
        }

        /// <summary>
        /// Scenario 5: First time init the SDK without custom device ID and init the SDK second time without custom device ID.
        /// SDK Action: During second init, SDK will not override the device ID generated during first init.
        /// </summary>
        [Test]
        public void GeneratedDeviceID_CustomDeviceIDNotProvided()
        {
            ConfigureAndInitSDK();
            ValidateDeviceIDAndType(Countly.Instance, null, DeviceIdType.SDKGenerated, false);

            string deviceID = Countly.Instance.Device.DeviceId;

            // Destroy instance before init SDK again.
            CloseDBConnectionAndDestroyInstance();

            ConfigureAndInitSDK();
            ValidateDeviceIDAndType(Countly.Instance, deviceID, DeviceIdType.SDKGenerated);
        }

        /// <summary>
        /// Scenario 6: First time init the SDK without custom device ID and init the SDK second time with a custom device ID.
        /// SDK Action: During second init, SDK will not override the device ID generated during first init.
        /// </summary>
        [Test]
        public void GeneratedDeviceID_CustomDeviceIDProvided()
        {
            ConfigureAndInitSDK();
            ValidateDeviceIDAndType(Countly.Instance, null, DeviceIdType.SDKGenerated, false);

            string deviceID = Countly.Instance.Device.DeviceId;

            // Destroy instance before init SDK again.
            CloseDBConnectionAndDestroyInstance();

            ConfigureAndInitSDK("device_id_new");
            ValidateDeviceIDAndType(Countly.Instance, deviceID, DeviceIdType.SDKGenerated);
        }

        // 'SetId' method in DeviceIdCountlyService
        // We provide empty, null, whitespace and valid ids to SetId method over DeveloperProvided id
        // Id should only change in case of a valid id
        [TestCase(DeviceIdType.DeveloperProvided, "", DeviceIdType.DeveloperProvided, false, false)]
        [TestCase(DeviceIdType.DeveloperProvided, null, DeviceIdType.DeveloperProvided, false, false)]
        [TestCase(DeviceIdType.DeveloperProvided, " ", DeviceIdType.DeveloperProvided, false, false)]
        [TestCase(DeviceIdType.DeveloperProvided, "new_user", DeviceIdType.DeveloperProvided, true, false)]
        [TestCase(DeviceIdType.SDKGenerated, "", DeviceIdType.SDKGenerated, false, false)]
        [TestCase(DeviceIdType.SDKGenerated, null, DeviceIdType.SDKGenerated, false, false)]
        [TestCase(DeviceIdType.SDKGenerated, " ", DeviceIdType.SDKGenerated, false, false)]
        [TestCase(DeviceIdType.SDKGenerated, "new_user", DeviceIdType.DeveloperProvided, true, true)]
        public void SetId(DeviceIdType startingType, string id, DeviceIdType expectedIdType, bool isExpectingChange, bool isExpectingMerge)
        {
            CountlyConfiguration config = new CountlyConfiguration(_appKey, _serverUrl);
            if (startingType == DeviceIdType.DeveloperProvided) {
                config = TestUtility.CreateBaseConfig();
            }
            Countly.Instance.Init(config);
            string deviceID = Countly.Instance.Device.DeviceId; // either becomes "test_user" or a id generated by sdk
            ValidateDeviceIDAndType(Countly.Instance, deviceID, startingType, true);
            Countly.Instance.Device.SetId(id);
            if (isExpectingChange) {
                deviceID = id;
            }
            ValidateDeviceIDAndType(Countly.Instance, deviceID, expectedIdType, true);
            CountlyRequestModel[] requests = Countly.Instance.Device._requestCountlyHelper._requestRepo.Models.ToArray();
            Assert.AreEqual(isExpectingMerge, ValidateMergeOccured(requests));
        }

        // 'SetId' method in DeviceIdCountlyService
        // We provide the same device id that SDK generated 
        // Id should remain same and type shouldn't change
        [TestCase(DeviceIdType.SDKGenerated, false)]
        [TestCase(DeviceIdType.DeveloperProvided, false)]
        public void SetId_SameId(DeviceIdType startType, bool isExpectingMerge)
        {
            CountlyConfiguration config = new CountlyConfiguration(_appKey, _serverUrl);
            if (startType == DeviceIdType.DeveloperProvided) {
                config = TestUtility.CreateBaseConfig();
            }
            Countly.Instance.Init(config);
            DeviceIdType currentType = startType;
            string deviceId = Countly.Instance.Device.DeviceId;
            ValidateDeviceIDAndType(Countly.Instance, deviceId, currentType, true);
            Countly.Instance.Device.SetId(deviceId);
            ValidateDeviceIDAndType(Countly.Instance, deviceId, currentType, true);
            CountlyRequestModel[] requests = Countly.Instance.Device._requestCountlyHelper._requestRepo.Models.ToArray();
            Assert.AreEqual(isExpectingMerge, ValidateMergeOccured(requests));
        }

        // 'SetId' method in DeviceIdCountlyService
        // We call SetId method twice over the SDK generated id
        // Id should change correctly both times and type should change into DeveloperProvided
        [Test]
        public void SetId_DoubleCall()
        {
            Countly.Instance.Init(new CountlyConfiguration(_appKey, _serverUrl));
            string deviceId = Countly.Instance.Device.DeviceId;
            DeviceIdType currentType = DeviceIdType.SDKGenerated;
            ValidateDeviceIDAndType(Countly.Instance, deviceId, currentType, true);

            string newId1 = "newId1";
            string newId2 = "newId2";

            Countly.Instance.Device.SetId(newId1);
            currentType = DeviceIdType.DeveloperProvided;
            ValidateDeviceIDAndType(Countly.Instance, newId1, currentType, true);
            Countly.Instance.Device.SetId(newId2);
            ValidateDeviceIDAndType(Countly.Instance, newId2, currentType, true);

            CountlyRequestModel[] requests = Countly.Instance.Device._requestCountlyHelper._requestRepo.Models.ToArray();
            Assert.AreEqual(true, ValidateMergeOccured(requests));
        }

        // 'ChangeDeviceIdWithMerge' and 'ChangeDeviceIdWithoutMerge' methods in DeviceIdCountlyService
        // We provide null, empty and whitespace ids, over a developer provided and an sdk generated id
        // Nothing should change: not the id, its type, the consent or a timed event, and no request should be queued
        [TestCase(null, "device_id")]
        [TestCase("", "device_id")]
        [TestCase(" ", "device_id")]
        [TestCase("", null)]
        public void ChangeDeviceId_EmptyIdIsIgnored(string emptyId, string currentId)
        {
            Countly cly = ConfigureAndInitSDK(currentId, true, new Consents[] { Consents.Events });
            string deviceId = cly.Device.DeviceId;
            DeviceIdType type = cly.Device.DeviceIdType;
            cly.Events.StartEvent("timed_event");
            cly.RequestHelper._requestRepo.Clear();

            _ = cly.Device.ChangeDeviceIdWithMerge(emptyId);
            _ = cly.Device.ChangeDeviceIdWithoutMerge(emptyId);

            ValidateDeviceIDAndType(cly, deviceId, type);
            Assert.AreEqual(deviceId, PlayerPrefs.GetString("DeviceID"));
            Assert.IsTrue(cly.Consents.CheckConsent(Consents.Events));
            Assert.IsTrue(cly.Events._timedEvents.ContainsKey("timed_event"));
            Assert.AreEqual(0, cly.RequestHelper._requestRepo.Count);
        }

        // Device id changes from a background thread, for example in the callback of a login
        // The new id should be in use at once, so that what the thread records next belongs to the new user
        // Unity stores values and reads device metrics on the main thread only, so the id is stored and the session begins there
        [UnityTest]
        public IEnumerator ChangeDeviceId_FromABackgroundThread()
        {
            Countly cly = ConfigureAndInitSDK();
            string generatedId = cly.Device.DeviceId;
            cly.RequestHelper._requestRepo.Clear();

            Task login = Task.Factory.StartNew(() => {
                cly.Device.ChangeDeviceIdWithMerge("first_user").Wait();
                cly.Device.SetId("second_user");
                cly.UserProfile.SetProperty("name", "Second");
                cly.UserProfile.Save();
            }, TaskCreationOptions.LongRunning);
            System.DateTime timeout = System.DateTime.UtcNow.AddSeconds(20);
            while (!(login.IsCompleted && cly.RequestHelper._requestRepo.Count >= 4) && System.DateTime.UtcNow < timeout) {
                yield return null;
            }

            Assert.IsNull(login.Exception);
            ValidateDeviceIDAndType(cly, "second_user", DeviceIdType.DeveloperProvided);
            Assert.AreEqual("second_user", PlayerPrefs.GetString("DeviceID"));
            NameValueCollection[] requests = cly.RequestHelper._requestRepo.Models.Select(r => CountlyUtils.ParseQueryString(r.RequestData)).ToArray();
            Assert.AreEqual(new[] { "first_user", "first_user", "second_user", "second_user" }, requests.Select(r => r["device_id"]).ToArray());
            Assert.AreEqual(generatedId, requests[0]["old_device_id"]);
            Assert.AreEqual("1", requests[1]["end_session"]);
            // The session of the new user begins on the main thread, before or after the thread saves the name
            Assert.AreEqual(1, requests.Count(r => r["user_details"] == "{\"name\":\"Second\"}"));
            Assert.AreEqual(1, requests.Count(r => r["begin_session"] == "1"));
        }

        // Device id changes on a background thread, and again on the main thread before the next frame
        // The id that is in use should be the stored one, because the next start uses the stored one
        [UnityTest]
        public IEnumerator ChangeDeviceId_TwiceInOneFrameStoresTheLastOne()
        {
            Countly cly = ConfigureAndInitSDK("alice");

            Task.Factory.StartNew(() => { _ = cly.Device.ChangeDeviceIdWithoutMerge("bob"); }, TaskCreationOptions.LongRunning).Wait();
            _ = cly.Device.ChangeDeviceIdWithoutMerge("carol");
            yield return null;
            yield return null;

            Assert.AreEqual("carol", cly.Device.DeviceId);
            Assert.AreEqual("carol", PlayerPrefs.GetString("DeviceID"));
        }

        // Device id changes on a background thread that goes on using the sdk, while the main thread begins the new session
        // The session should begin under the lock of the sdk, because two threads that add a request at once damage the queue
        [Test]
        public void ChangeDeviceId_FromABackgroundThreadBeginsTheSessionUnderTheLock()
        {
            Countly cly = Countly.Instance;
            cly.Init(TestUtility.CreateBaseConfig().SetDeviceId("alice").DisableAutoSendUserPropertiesOnSessions());
            cly.RequestHelper._requestRepo.Clear();
            ManualResetEventSlim changed = new ManualResetEventSlim();

            Task<int> thread = Task.Factory.StartNew(() => {
                lock (cly.Device.LockObj) {
                    _ = cly.Device.ChangeDeviceIdWithoutMerge("bob");
                    changed.Set();
                    SpinWait.SpinUntil(() => cly.RequestHelper._requestRepo.Count > 1, 1000);
                    return cly.RequestHelper._requestRepo.Count;
                }
            }, TaskCreationOptions.LongRunning);
            changed.Wait();
            CountlyMainThreadHandler.Instance.SendMessage("Update");

            Assert.AreEqual(1, thread.Result);
            Assert.AreEqual(2, cly.RequestHelper._requestRepo.Count);
        }

        // Request queue at init
        // Earlier versions queued requests without a device id, which the server refuses, so no later request was sent
        // They should be removed at the next init, from memory and from the database, and all others should stay in order
        [Test]
        public void StoredRequestsWithoutDeviceId_AreRemovedAtInit()
        {
            Countly cly = ConfigureAndInitSDK("device_id", isAutomaticSessionTrackingDisabled: true);
            foreach (string stored in new[] {
                "app_key=a&device_id=first&t=0&events=%5B%5D",
                "app_key=a&device_id=&t=0&begin_session=1",
                "app_key=a&t=0&old_device_id=first",
                "app_key=a&device_id=&t=0&old_device_id=first",
                "device_id=second&app_key=a&t=0",
                "app_key=a&t=0&device_id=" }) {
                cly.RequestHelper.AddRequestToQueue(new CountlyRequestModel(null, stored));
            }

            CloseDBConnectionAndDestroyInstance();
            cly = ConfigureAndInitSDK(isAutomaticSessionTrackingDisabled: true);

            string[] expected = { "app_key=a&device_id=first&t=0&events=%5B%5D", "device_id=second&app_key=a&t=0" };
            Assert.AreEqual(expected, cly.RequestHelper._requestRepo.Models.Select(r => r.RequestData.Split(new[] { "&rr=" }, System.StringSplitOptions.None)[0]).ToArray());
            Assert.AreEqual(2, cly.StorageHelper.RequestDao.LoadAll().Count);
        }

        private bool ValidateMergeOccured(CountlyRequestModel[] requestModels)
        {
            foreach (CountlyRequestModel item in requestModels) {
                if (item.RequestData.Contains("old_device_id")) {
                    return true;
                }
            }
            return false;
        }

        private void CloseDBConnectionAndDestroyInstance(bool clearStorage = false)
        {
            if (clearStorage) {
                PlayerPrefs.DeleteAll();
            }

            Countly.Instance.CloseDBConnection();
            Object.DestroyImmediate(Countly.Instance);
        }

        [SetUp]
        [TearDown]
        public void End()
        {
            TestUtility.TestCleanup();
        }
    }
}
