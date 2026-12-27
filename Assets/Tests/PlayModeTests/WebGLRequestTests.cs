using System.Collections;
using System.Collections.Specialized;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using NUnit.Framework;
using Plugins.CountlySDK;
using Plugins.CountlySDK.Helpers;
using Plugins.CountlySDK.Models;
using UnityEngine.TestTools;

namespace Assets.Tests.PlayModeTests
{
    /// <summary>
    /// The request path WebGL builds use: every request goes as a POST through UnityWebRequest. It is called directly
    /// here, as the editor and the other players send through HttpWebRequest instead.
    /// </summary>
    public class WebGLRequestTests
    {
        private const string AppKey = "772c091355076ead703f987fee94490";
        private const string DeviceId = "webgl_test_device";
        private const string Salt = "webgl-test-salt";
        private MockServer _server;

        /// <summary>
        /// A request is a form POST with its parameters and checksum in the body and none in the URL, the same request
        /// the other platforms send, so the checksum covers what the server reads.
        /// </summary>
        [UnityTest]
        public IEnumerator Request_SendsTheParametersAndChecksumInTheBodyOnly()
        {
            CountlyConfiguration config = new CountlyConfiguration(AppKey, _server.Url)
                .SetDeviceId(DeviceId)
                .DisableHealthCheck()
                .SetParameterTamperingProtectionSalt(Salt);
            config.DisableAutomaticSessionTracking();
            Countly.Instance.Init(config);
            string data = "app_key=" + AppKey + "&device_id=" + DeviceId + "&marker=webgl_probe&events=%5B%5D";

            bool answered = false;
            CountlyResponse response = default(CountlyResponse);
            yield return Countly.Instance.RequestHelper.ProcessRequestCoroutine(_server.Url + "/i?", data, (r) => {
                response = r;
                answered = true;
            });

            NameValueCollection request = _server.Requests().Single(r => r["marker"] == "webgl_probe");
            Assert.AreEqual("POST", request[MockServer.MethodKey]);
            Assert.AreEqual("/i", request[MockServer.PathKey]);
            Assert.AreEqual("", request[MockServer.QueryKey], "no parameter travels in the URL");
            StringAssert.StartsWith("application/x-www-form-urlencoded", request[MockServer.ContentTypeKey]);
            Assert.AreEqual(data + "&checksum256=" + Sha256Hex(data + Salt), request[MockServer.BodyKey]);
            Assert.IsTrue(answered);
            Assert.IsTrue(response.IsSuccess);
        }

        /// <summary>
        /// Without a salt, the body is the request data as it is.
        /// </summary>
        [UnityTest]
        public IEnumerator Request_WithoutSalt_SendsTheParametersInTheBody()
        {
            CountlyConfiguration config = new CountlyConfiguration(AppKey, _server.Url)
                .SetDeviceId(DeviceId)
                .DisableHealthCheck();
            config.DisableAutomaticSessionTracking();
            Countly.Instance.Init(config);
            string data = "app_key=" + AppKey + "&device_id=" + DeviceId + "&marker=webgl_plain";

            yield return Countly.Instance.RequestHelper.ProcessRequestCoroutine(_server.Url + "/i?", data, null);

            NameValueCollection request = _server.Requests().Single(r => r["marker"] == "webgl_plain");
            Assert.AreEqual("", request[MockServer.QueryKey], "no parameter travels in the URL");
            Assert.AreEqual(data, request[MockServer.BodyKey]);
        }

        /// <summary>
        /// The SHA-256 of the text as lowercase hex, as the SDK writes the checksum.
        /// </summary>
        private static string Sha256Hex(string text)
        {
            using (SHA256 sha256 = SHA256.Create()) {
                return string.Concat(sha256.ComputeHash(Encoding.UTF8.GetBytes(text)).Select(b => b.ToString("x2")));
            }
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
