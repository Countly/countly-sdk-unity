using System.Collections;
using System.Collections.Specialized;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using Plugins.CountlySDK;
using Plugins.CountlySDK.Helpers;
using Plugins.CountlySDK.Models;
using UnityEngine;
using UnityEngine.TestTools;

namespace Assets.Tests.PlayModeTests
{
    /// <summary>
    /// "RemoteConfigs.Update" and "RemoteConfigs.Configs" against a local server that answers like a Countly server.
    /// </summary>
    public class RemoteConfigTests
    {
        private const string AppKey = "772c091355076ead703f987fee94490";
        private const string DeviceId = "remote_config_device";
        private MockServer _server;

        /// <summary>
        /// Initializes the SDK for the local server, without a session, so that it sends nothing by itself.
        /// </summary>
        private Countly InitSDK(bool consentRequired = false, bool post = false)
        {
            CountlyConfiguration config = new CountlyConfiguration(AppKey, _server.Url)
                .SetDeviceId(DeviceId)
                .DisableHealthCheck()
                .DisableSDKBehaviorSettingsUpdates()
                .SetRequiresConsent(consentRequired);
            config.DisableAutomaticSessionTracking();
            if (post) {
                config.EnableForcedHttpPost();
            }

            Countly.Instance.Init(config);
            return Countly.Instance;
        }

        /// <summary>
        /// Without stored values there is no config. An update asks "/o/sdk" for the values of this app and device, and
        /// the game reads them with their types.
        /// </summary>
        [UnityTest]
        public IEnumerator Update_ReturnsTheValuesOfTheServer()
        {
            yield return UpdateAndCheckValues(post: false);
        }

        /// <summary>
        /// With forced HTTP POST, the same request goes as a POST and gets the same answer.
        /// </summary>
        [UnityTest]
        public IEnumerator Update_WithForcedPost_ReturnsTheValuesOfTheServer()
        {
            yield return UpdateAndCheckValues(post: true);
        }

        /// <summary>
        /// Sets values of every type on the server, updates, and checks the request and the values the game gets.
        /// </summary>
        private IEnumerator UpdateAndCheckValues(bool post)
        {
            _server.RemoteConfig = "{\"level_speed\":5,\"welcome\":\"Hello\",\"ads\":false,\"shop\":{\"price\":1.5}}";
            Countly cly = InitSDK(post: post);
            Assert.IsNull(cly.RemoteConfigs.Configs);

            Task<CountlyResponse> update = cly.RemoteConfigs.Update();
            yield return update.AsCoroutine();

            Assert.IsTrue(update.Result.IsSuccess);
            Assert.AreEqual(4, cly.RemoteConfigs.Configs.Count);
            Assert.AreEqual(5, cly.RemoteConfigs.Configs["level_speed"]);
            Assert.AreEqual("Hello", cly.RemoteConfigs.Configs["welcome"]);
            Assert.AreEqual(false, cly.RemoteConfigs.Configs["ads"]);
            Assert.AreEqual(1.5, (double)((JObject)cly.RemoteConfigs.Configs["shop"])["price"]);

            NameValueCollection request = _server.Requests().Single();
            Assert.AreEqual(post ? "POST" : "GET", request[MockServer.MethodKey]);
            Assert.AreEqual("/o/sdk", request[MockServer.PathKey]);
            Assert.AreEqual("fetch_remote_config", request["method"]);
            Assert.AreEqual(AppKey, request["app_key"]);
            Assert.AreEqual(DeviceId, request["device_id"]);
            Assert.AreEqual(Application.version, (string)JObject.Parse(request["metrics"])["_app_version"]);
        }

        /// <summary>
        /// The values are there at the next start, before any request and without a connection.
        /// </summary>
        [UnityTest]
        public IEnumerator Update_KeepsTheValuesForTheNextStart()
        {
            _server.RemoteConfig = "{\"level_speed\":5}";
            yield return InitSDK().RemoteConfigs.Update().AsCoroutine();

            Countly.Instance.CloseDBConnection();
            Object.DestroyImmediate(Countly.Instance);
            _server.Down = true;

            Assert.AreEqual(5, InitSDK().RemoteConfigs.Configs["level_speed"]);
        }

        /// <summary>
        /// An update replaces every earlier value, also when the server has no value for this user any more.
        /// </summary>
        [UnityTest]
        public IEnumerator Update_ReplacesTheEarlierValues()
        {
            _server.RemoteConfig = "{\"level_speed\":5,\"welcome\":\"Hello\"}";
            Countly cly = InitSDK();
            yield return cly.RemoteConfigs.Update().AsCoroutine();

            _server.RemoteConfig = "{\"level_speed\":7}";
            yield return cly.RemoteConfigs.Update().AsCoroutine();
            Assert.AreEqual(7, cly.RemoteConfigs.Configs.Single().Value);

            _server.RemoteConfig = "{}";
            Task<CountlyResponse> update = cly.RemoteConfigs.Update();
            yield return update.AsCoroutine();
            Assert.IsTrue(update.Result.IsSuccess);
            Assert.IsEmpty(cly.RemoteConfigs.Configs);
        }

        /// <summary>
        /// A refused request, a server that is down and an answer that is not a JSON object leave the values as they are.
        /// </summary>
        [UnityTest]
        public IEnumerator Update_FailedRequestKeepsTheValues()
        {
            _server.RemoteConfig = "{\"level_speed\":5}";
            Countly cly = InitSDK();
            yield return cly.RemoteConfigs.Update().AsCoroutine();

            foreach (string answer in new[] { null, "<html>Sign in to the network</html>", "[]" }) {
                _server.RemoteConfig = answer;
                Task<CountlyResponse> update = cly.RemoteConfigs.Update();
                yield return update.AsCoroutine();
                Assert.IsFalse(update.Result.IsSuccess, "answer: " + answer);
                Assert.AreEqual(5, cly.RemoteConfigs.Configs.Single().Value);
            }

            _server.RemoteConfig = "{\"level_speed\":7}";
            _server.Down = true;
            Task<CountlyResponse> refused = cly.RemoteConfigs.Update();
            yield return refused.AsCoroutine();
            Assert.IsFalse(refused.Result.IsSuccess);
            Assert.AreEqual(5, cly.RemoteConfigs.Configs.Single().Value);
        }

        /// <summary>
        /// Without the remote config consent, nothing is asked from the server.
        /// </summary>
        [UnityTest]
        public IEnumerator Update_WithoutConsent_SendsNothing()
        {
            _server.RemoteConfig = "{\"level_speed\":5}";
            Countly cly = InitSDK(consentRequired: true);

            Task<CountlyResponse> update = cly.RemoteConfigs.Update();
            yield return update.AsCoroutine();

            Assert.IsFalse(update.Result.IsSuccess);
            Assert.IsNull(cly.RemoteConfigs.Configs);
            Assert.IsFalse(_server.Requests().Any(request => request["method"] != null));
        }

        /// <summary>
        /// The request path of WebGL builds, which send through UnityWebRequest, accepts the same answer.
        /// </summary>
        [UnityTest]
        public IEnumerator WebGLRequest_AcceptsTheValuesOfTheServer()
        {
            _server.RemoteConfig = "{\"level_speed\":5}";
            Countly cly = InitSDK();
            CountlyResponse response = default(CountlyResponse);

            yield return cly.RequestHelper.ProcessRequestCoroutine(cly.Utils.ServerOutputUrl,
                "app_key=" + AppKey + "&device_id=" + DeviceId + "&method=fetch_remote_config", answer => response = answer);

            Assert.IsTrue(response.IsSuccess);
            Assert.AreEqual("{\"level_speed\":5}", response.Data);
        }

        [SetUp]
        public void Begin()
        {
            TestUtility.TestCleanup();
            _server = new MockServer();
        }

        [TearDown]
        public void End()
        {
            TestUtility.TestCleanup();
            _server.Dispose();
        }
    }
}
