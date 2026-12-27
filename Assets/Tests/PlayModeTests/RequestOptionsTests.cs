using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using Plugins.CountlySDK;
using Plugins.CountlySDK.Helpers;
using Plugins.CountlySDK.Models;
using UnityEngine;
using UnityEngine.TestTools;

namespace Assets.Tests.PlayModeTests
{
    /// <summary>
    /// The HTTP headers of the app, the time limit of a request and compressed requests, against a local server.
    /// </summary>
    public class RequestOptionsTests
    {
        private const string Settings = "{\"v\":2,\"t\":1,\"c\":{},\"gzip\":true}";
        private readonly List<string> _log = new List<string>();
        private MockServer _server;

        private Countly InitSDK(Action<CountlyConfiguration> change)
        {
            CountlyConfiguration config = new CountlyConfiguration("options_app", _server.Url).SetDeviceId("options_device").DisableHealthCheck()
                .SetLogListener((message, level) => { lock (_log) { _log.Add(level + ": " + message); } });
            config.DisableAutomaticSessionTracking();
            change(config);
            Countly.Instance.Init(config);
            return Countly.Instance;
        }

        /// <summary>
        /// Queues a request with a text of the given length and sends the queue.
        /// </summary>
        private static void Send(string marker, int length = 1)
        {
            Countly.Instance.RequestHelper.AddToRequestQueue(new Dictionary<string, object> { { "marker", marker }, { "text", new string('a', length) } });
            _ = Countly.Instance.RequestHelper.ProcessQueue();
        }

        private static IEnumerator UntilSent()
        {
            yield return TestUtility.Until(() => Countly.Instance.RequestHelper._requestRepo.Count == 0, "an empty queue");
        }

        private NameValueCollection[] Requests(string marker)
        {
            return _server.Requests().Where(request => request["marker"] == marker).ToArray();
        }

        /// <summary>
        /// The headers of the configuration go with every request, queued or not. The app can change and add some later. Their values
        /// are not logged, as they can be secret.
        /// </summary>
        [UnityTest]
        public IEnumerator CustomHeaders_GoWithEveryRequest()
        {
            Dictionary<string, string> headers = new Dictionary<string, string> { { "X-Token", "secret-1" }, { "User-Agent", "Game/1.0" } };
            Countly cly = InitSDK(config => config.AddCustomNetworkRequestHeaders(headers).AddCustomNetworkRequestHeaders(null).AddCustomNetworkRequestHeaders(new Dictionary<string, string> { { "X-Region", "eu" } }));
            headers["X-Token"] = "changed after init";
            Send("first");
            yield return UntilSent();
            yield return cly.RemoteConfigs.Update().AsCoroutine();
            yield return TestUtility.Until(() => _server.Count >= 3, "the settings, the queue and the remote config");

            cly.AddCustomNetworkRequestHeaders(new Dictionary<string, string> { { "x-token", "secret-2" }, { "X-New", "new" } });
            cly.AddCustomNetworkRequestHeaders(null);
            Send("second");
            yield return UntilSent();
            yield return cly.RequestHelper.ProcessRequestCoroutine(cly.Utils.ServerInputUrl, "marker=webgl", null);

            foreach (NameValueCollection request in _server.Requests()) {
                bool isLater = request["marker"] == "second" || request["marker"] == "webgl";
                string sent = request[MockServer.HeadersKey].ToLowerInvariant();
                StringAssert.Contains("x-token: " + (isLater ? "secret-2" : "secret-1") + "\n", sent);
                StringAssert.Contains("x-region: eu\n", sent);
                StringAssert.Contains("user-agent: game/1.0", sent);
                Assert.AreEqual(isLater, sent.Contains("x-new: new\n"));
                StringAssert.StartsWith("application/x-www-form-urlencoded", request[MockServer.ContentTypeKey]);
            }
            AssertNoSecretIsLogged();
        }

        /// <summary>
        /// The app can take a header back, for example the token of a user who leaves.
        /// </summary>
        [UnityTest]
        public IEnumerator CustomHeader_CanBeTakenBack()
        {
            Countly cly = InitSDK(config => config.AddCustomNetworkRequestHeaders(new Dictionary<string, string> { { "X-Token", "secret-1" }, { "X-Region", "eu" } }));
            cly.AddCustomNetworkRequestHeaders(new Dictionary<string, string> { { "x-token", null } });
            Assert.IsNull(cly.HealthCheck.Snapshot()["lc"]["w700"]);
            Send("marker");
            yield return UntilSent();
            string sent = Requests("marker").Single()[MockServer.HeadersKey].ToLowerInvariant();
            StringAssert.Contains("x-region: eu\n", sent);
            StringAssert.DoesNotContain("x-token", sent);
        }

        /// <summary>
        /// A header that cannot be sent, or that lets the server answer or read in another way, would let every request fail, so it
        /// is left out. The others are sent.
        /// </summary>
        [UnityTest]
        public IEnumerator InvalidHeaders_AreLeftOut()
        {
            Dictionary<string, string> headers = new Dictionary<string, string> { { "", "a" }, { "X-Null", null }, { "X-Empty", "" }, { "X-Lines", "a\r\nb: c" }, { "X Space", "secret-1" }, { "Content-Length", "5" }, { "Host", "secret-2" }, { "accept-encoding", "gzip" }, { "Content-Encoding", "gzip" }, { "X-Good", "good" } };
            Countly cly = InitSDK(config => config.AddCustomNetworkRequestHeaders(headers));
            Assert.AreEqual(9, (int)cly.HealthCheck.Snapshot()["lc"]["w121"]);
            cly.AddCustomNetworkRequestHeaders(headers);
            Assert.AreEqual(9, (int)cly.HealthCheck.Snapshot()["lc"]["w700"]);

            Send("marker");
            yield return UntilSent();
            StringAssert.Contains("X-Good: good\n", Requests("marker").Single()[MockServer.HeadersKey]);
            AssertNoSecretIsLogged();
        }

        private void AssertNoSecretIsLogged()
        {
            lock (_log) {
                Assert.IsFalse(_log.Any(message => message.Contains("secret-")));
            }
        }

        /// <summary>
        /// Unity refuses some headers. A request of a WebGL build goes out without them.
        /// </summary>
        [UnityTest]
        public IEnumerator WebGLRequest_LeavesOutTheHeadersOfUnity()
        {
            Countly cly = InitSDK(config => config.AddCustomNetworkRequestHeaders(new Dictionary<string, string> { { "X-Unity-Version", "1" }, { "X-Token", "secret" } }));
            CountlyResponse response = default(CountlyResponse);
            yield return cly.RequestHelper.ProcessRequestCoroutine(cly.Utils.ServerInputUrl, "marker=webgl", answer => response = answer);
            Assert.IsTrue(response.IsSuccess);
            StringAssert.Contains("x-token: secret", Requests("webgl").Single()[MockServer.HeadersKey].ToLowerInvariant());
        }

        /// <summary>
        /// A redirect to another address of the same server keeps the headers. One to another server gets the data, but no headers, as
        /// they can have a token.
        /// </summary>
        [UnityTest]
        public IEnumerator Redirect_GivesTheHeadersToTheSameServerOnly()
        {
            StringBuilder received = new StringBuilder();
            // On Android, "localhost" has no IPv4 address
            IPAddress[] localhost = Dns.GetHostAddresses("localhost");
            TcpListener other = new TcpListener(localhost.FirstOrDefault(address => address.AddressFamily == AddressFamily.InterNetwork) ?? localhost[0], 0);
            other.Start();
            new Thread(() => {
                try {
                    using (TcpClient client = new TcpClient { Client = TestUtility.NextConnection(other) }) {
                        byte[] buffer = new byte[8192];
                        while (!received.ToString().Contains("marker=other")) {
                            received.Append(Encoding.ASCII.GetString(buffer, 0, client.GetStream().Read(buffer, 0, buffer.Length)));
                        }
                        byte[] answer = Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Length: 20\r\nConnection: close\r\n\r\n{\"result\":\"Success\"}");
                        client.GetStream().Write(answer, 0, answer.Length);
                        Thread.Sleep(200);
                    }
                } catch (Exception) {
                    // the test is over
                }
            }) { IsBackground = true }.Start();

            Countly cly = InitSDK(config => config.DisableSDKBehaviorSettingsUpdates().AddCustomNetworkRequestHeaders(new Dictionary<string, string> { { "X-Token", "secret" } }));
            using (MockServer moved = new MockServer()) {
                _server.Redirect = Tuple.Create(moved.Url, 308);
                Send("same");
                yield return UntilSent();
                StringAssert.Contains("X-Token: secret\n", moved.Request(0)[MockServer.HeadersKey]);
            }

            _server.Redirect = Tuple.Create("http://localhost:" + ((IPEndPoint)other.LocalEndpoint).Port, 308);
            Task<CountlyResponse> post = Task.Run(() => cly.RequestHelper.PostAsync(_server.Url + "/i?", "marker=other"));
            yield return post.AsCoroutine();
            other.Stop();
            Assert.IsTrue(post.Result.IsSuccess, post.Result.ErrorMessage);
            StringAssert.DoesNotContain("X-Token", received.ToString());
        }

        /// <summary>
        /// A request without an answer fails after the time limit, and is sent again later.
        /// </summary>
        [TestCase(false, ExpectedResult = null)]
        [TestCase(true, ExpectedResult = null)]
        [UnityTest]
        public IEnumerator RequestTimeout_EndsARequestWithoutAnAnswer(bool isWebGL)
        {
            Countly cly = InitSDK(config => config.DisableSDKBehaviorSettingsUpdates().SetRequestTimeoutDuration(1));
            _server.Hold();
            Stopwatch duration = Stopwatch.StartNew();
            CountlyResponse response = default(CountlyResponse);
            if (isWebGL) {
                yield return cly.RequestHelper.ProcessRequestCoroutine(cly.Utils.ServerInputUrl, "marker=late", answer => response = answer);
            } else {
                Task<CountlyResponse> post = Task.Run(() => cly.RequestHelper.PostAsync(cly.Utils.ServerInputUrl, "marker=late"));
                yield return post.AsCoroutine();
                response = post.Result;
            }
            Assert.That(duration.Elapsed.TotalSeconds, Is.InRange(0.8, 10));
            Assert.IsFalse(response.IsSuccess);
            Assert.AreEqual(0, response.StatusCode);
            Assert.IsNotEmpty(response.ErrorMessage);

            _server.Release();
            Send("next");
            yield return UntilSent();
        }

        /// <summary>
        /// The upload of a large request gets more time. A very long limit does not overflow.
        /// </summary>
        [TestCase(30, 0, 30)]
        [TestCase(30, 8191, 30)]
        [TestCase(30, 1024 * 1024, 158)]
        [TestCase(int.MaxValue, 100000, int.MaxValue / 1000)]
        public void RequestTimeout_IncludesTheUpload(int timeout, int length, int expected)
        {
            Assert.AreEqual(expected, RequestCountlyHelper.TimeoutWithUpload(timeout, new byte[length]));
        }

        /// <summary>
        /// The default is 30 seconds. A limit below one second is ignored with a warning.
        /// </summary>
        [TestCase(null, 30, 0)]
        [TestCase(1, 1, 0)]
        [TestCase(0, 30, 1)]
        [TestCase(-5, 30, 1)]
        public void RequestTimeout_HasADefault(int? timeout, int expected, int warnings)
        {
            Countly cly = InitSDK(config => {
                if (timeout != null) {
                    config.SetRequestTimeoutDuration(timeout.Value);
                }
            });
            Assert.AreEqual(expected, cly.RequestHelper._timeoutSeconds);
            Assert.AreEqual(warnings, (int?)cly.HealthCheck.Snapshot()["lc"]["w121"] ?? 0);
        }

        /// <summary>
        /// Requests are compressed once the server says that it reads them. Only the way they are sent changes. A short one stays
        /// as it is.
        /// </summary>
        [UnityTest]
        public IEnumerator Compression_StartsWithTheAnswerOfTheServer()
        {
            Countly cly = InitSDK(config => config.EnableRequestCompression().SetParameterTamperingProtectionSalt("salt"));
            yield return TestUtility.Until(() => _server.Count == 1, "the request for the settings");
            Assert.AreEqual("1", _server.Request(0)["gzip"]);
            Send("before", 5000);
            yield return UntilSent();
            _server.BehaviorSettings = Settings;
            cly.BehaviorSettings.Fetch();
            yield return UntilCompressed();

            Send("long", 5000);
            Send("short");
            yield return cly.RequestHelper.ProcessRequestCoroutine(cly.Utils.ServerInputUrl, "marker=webgl&text=" + new string('a', 5000), null);
            yield return UntilSent();

            Assert.AreEqual("", Requests("before").Single()[MockServer.QueryKey]);
            Assert.AreEqual("", Requests("short").Single()[MockServer.QueryKey]);
            Assert.AreEqual("content_encoding=gzip", Requests("webgl").Single()[MockServer.QueryKey]);
            NameValueCollection request = Requests("long").Single();
            Assert.AreEqual("content_encoding=gzip", request[MockServer.QueryKey]);
            Assert.AreEqual("/i", request[MockServer.PathKey]);
            Assert.AreEqual("POST", request[MockServer.MethodKey]);
            StringAssert.StartsWith("application/x-www-form-urlencoded", request[MockServer.ContentTypeKey]);
            StringAssert.DoesNotContain("content-encoding", request[MockServer.HeadersKey].ToLowerInvariant());
            Assert.AreEqual(5000, request["text"].Length);
            string plain = request[MockServer.BodyKey];
            using (SHA256 sha = SHA256.Create()) {
                string checksum = string.Concat(sha.ComputeHash(Encoding.UTF8.GetBytes(plain.Substring(0, plain.IndexOf("&checksum256=", StringComparison.Ordinal)) + "salt")).Select(part => part.ToString("x2")));
                Assert.AreEqual(checksum, request["checksum256"]);
            }
        }

        /// <summary>
        /// Waits until the answer with the settings is in use, so that the next long request is compressed.
        /// </summary>
        private IEnumerator UntilCompressed()
        {
            int probe = 0;
            while (Requests("probe " + probe).All(request => request[MockServer.QueryKey] == "")) {
                Assert.Less(probe, 100, "no compressed request");
                Send("probe " + ++probe, 2000);
                yield return UntilSent();
            }
        }

        /// <summary>
        /// Nothing is compressed for a server that does not say that it reads it, and nothing is asked without the option.
        /// </summary>
        [TestCase(true, "{\"v\":2,\"t\":1,\"c\":{}}", ExpectedResult = null)]
        [TestCase(true, "{\"v\":2,\"t\":1,\"c\":{},\"gzip\":\"true\"}", ExpectedResult = null)]
        [TestCase(true, "{\"v\":2,\"t\":1,\"c\":{\"gzip\":true},\"gzip\":false}", ExpectedResult = null)]
        [TestCase(true, null, ExpectedResult = null)]
        [TestCase(false, Settings, ExpectedResult = null)]
        [UnityTest]
        public IEnumerator Compression_NeedsTheServerAndTheOption(bool isEnabled, string settings)
        {
            _server.BehaviorSettings = settings;
            Countly cly = InitSDK(config => {
                config.SetSDKBehaviorSettings(Settings);
                if (isEnabled) {
                    config.EnableRequestCompression();
                }
            });
            yield return TestUtility.Until(() => _server.Count == 1, "the request for the settings");
            Assert.AreEqual(isEnabled ? "1" : null, _server.Request(0)["gzip"]);
            yield return new WaitForSecondsRealtime(0.3f);
            Send("long", 5000);
            yield return UntilSent();
            Assert.AreEqual("", Requests("long").Single()[MockServer.QueryKey]);
            Assert.IsNotNull(cly.Configuration.BehaviorSettings);
        }

        /// <summary>
        /// The size limits, on the byte.
        /// </summary>
        [TestCase(1023, false, ExpectedResult = null)]
        [TestCase(1024, true, ExpectedResult = null)]
        [TestCase(1024 * 1024, true, ExpectedResult = null)]
        [TestCase(1024 * 1024 + 1, false, ExpectedResult = null)]
        [UnityTest]
        public IEnumerator Compression_HasLimits(int length, bool isCompressed)
        {
            Countly cly = InitSDK(config => config.EnableRequestCompression().DisableSDKBehaviorSettingsUpdates());
            cly.RequestHelper.UseCompressionFor(_server.Url);
            Task<CountlyResponse> post = Task.Run(() => cly.RequestHelper.PostAsync(_server.Url + "/i?", "a=" + new string('b', length - 2)));
            yield return post.AsCoroutine();
            Assert.IsTrue(post.Result.IsSuccess);
            Assert.AreEqual(isCompressed ? "content_encoding=gzip" : "", _server.Request(0)[MockServer.QueryKey]);
            Assert.AreEqual(length, _server.Request(0)[MockServer.BodyKey].Length);
        }

        /// <summary>
        /// A refused compressed request stays in the queue and goes out uncompressed. The next answer with the settings starts the
        /// compression again. A request without an answer does not stop it.
        /// </summary>
        [UnityTest]
        public IEnumerator Compression_StopsWhenItIsRefused()
        {
            Countly cly = InitSDK(config => config.EnableRequestCompression().DisableSDKBehaviorSettingsUpdates().SetRequestTimeoutDuration(1));
            cly.RequestHelper.UseCompressionFor(_server.Url);
            _server.Hold();
            Task<CountlyResponse> late = Task.Run(() => cly.RequestHelper.PostAsync(_server.Url + "/i?", "marker=late&text=" + new string('a', 2000)));
            yield return late.AsCoroutine();
            Assert.IsFalse(late.Result.IsSuccess);
            _server.Release();

            _server.RefusesCompression = true;
            Send("refused", 2000);
            yield return TestUtility.Until(() => Requests("refused").Length == 1, "the refused request");
            yield return new WaitForSecondsRealtime(0.3f);
            Assert.AreEqual(1, cly.RequestHelper._requestRepo.Count);
            cly.AttemptToSendStoredRequests();
            yield return UntilSent();
            Assert.AreEqual(new[] { "content_encoding=gzip", "" }, Requests("refused").Select(request => request[MockServer.QueryKey]).ToArray());

            _server.RefusesCompression = false;
            cly.RequestHelper.UseCompressionFor(_server.Url);
            Send("again", 2000);
            yield return UntilSent();
            Assert.AreEqual("content_encoding=gzip", Requests("again").Single()[MockServer.QueryKey]);
        }

        /// <summary>
        /// Another server has not said yet that it reads compressed requests. One that redirects still gets the mark.
        /// </summary>
        [UnityTest]
        public IEnumerator Compression_IsForOneServer()
        {
            Countly cly = InitSDK(config => config.EnableRequestCompression().DisableSDKBehaviorSettingsUpdates());
            cly.RequestHelper.UseCompressionFor(_server.Url);
            using (MockServer other = new MockServer()) {
                _server.Redirect = Tuple.Create(other.Url, 307);
                Send("redirected", 2000);
                yield return UntilSent();
                Assert.AreEqual("content_encoding=gzip", other.Request(0)[MockServer.QueryKey]);
                Assert.AreEqual("redirected", other.Request(0)["marker"]);

                cly.ChangeServerUrl(other.Url);
                Send("other", 2000);
                yield return UntilSent();
                Assert.AreEqual("", other.Request(1)[MockServer.QueryKey]);
            }
        }

        [SetUp]
        public void Begin()
        {
            TestUtility.TestCleanup();
            _log.Clear();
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
