using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using Plugins.CountlySDK;
using Plugins.CountlySDK.Enums;
using Plugins.CountlySDK.Helpers;
using Plugins.CountlySDK.Models;
using UnityEngine;
using UnityEngine.TestTools;

namespace Assets.Tests.PlayModeTests
{
    /// <summary>
    /// Every request goes to the server as a form POST with its parameters in the body and none in the URL, whatever
    /// its size and whatever the configuration says.
    /// </summary>
    public class RequestMethodTests
    {
        private const string AppKey = "772c091355076ead703f987fee94490";
        private const string DeviceId = "request_method_device";
        private const string Salt = "request-method-salt";
        private MockServer _server;

        /// <summary>
        /// Initializes the SDK for the local server, without a session, so that it sends nothing by itself.
        /// </summary>
        private Countly InitSDK(bool forcedPost = false, string salt = null, Action<string, LogLevel> logListener = null, int timeLimit = 30)
        {
            CountlyConfiguration config = new CountlyConfiguration(AppKey, _server.Url)
                .SetDeviceId(DeviceId)
                .DisableHealthCheck()
                .DisableSDKBehaviorSettingsUpdates()
                .SetRequestTimeoutDuration(timeLimit);
            config.DisableAutomaticSessionTracking();
            if (forcedPost) {
                config.EnableForcedHttpPost();
            }
            if (salt != null) {
                config.SetParameterTamperingProtectionSalt(salt);
            }
            if (logListener != null) {
                config.SetLogListener(logListener);
            }

            Countly.Instance.Init(config);
            return Countly.Instance;
        }

        /// <summary>
        /// Queues a request with the given custom parameter and sends the queue.
        /// </summary>
        private IEnumerator QueueAndSend(Countly cly, string key, string value)
        {
            cly.RequestHelper.AddToRequestQueue(new Dictionary<string, object> { { key, value } });
            cly.AttemptToSendStoredRequests();
            yield return WaitFor(() => _server.Count >= 1, "request at the server");
        }

        /// <summary>
        /// Waits frame by frame until the condition holds, and fails the test after the timeout.
        /// </summary>
        private IEnumerator WaitFor(Func<bool> condition, string description, float timeoutSeconds = 30f)
        {
            float end = Time.realtimeSinceStartup + timeoutSeconds;
            while (!condition() && Time.realtimeSinceStartup < end) {
                yield return null;
            }
            Assert.IsTrue(condition(), "Timed out waiting for: " + description);
        }

        /// <summary>
        /// Asserts that the request is a form POST to the path, with nothing in the URL and the base parameters in the body.
        /// </summary>
        private void AssertFormPost(NameValueCollection request, string path)
        {
            Assert.AreEqual("POST", request[MockServer.MethodKey]);
            Assert.AreEqual(path, request[MockServer.PathKey]);
            Assert.AreEqual("", request[MockServer.QueryKey], "no parameter travels in the URL");
            StringAssert.StartsWith("application/x-www-form-urlencoded", request[MockServer.ContentTypeKey]);
            Assert.AreEqual("", request[MockServer.ExpectKey], "some proxies refuse this header");
            Assert.AreEqual(AppKey, request["app_key"]);
            Assert.AreEqual(DeviceId, request["device_id"]);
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

        /// <summary>
        /// A short queued request, which used to go as a GET, is a POST with an empty query, and leaves the queue.
        /// </summary>
        [UnityTest]
        public IEnumerator QueuedRequest_IsPostWithEmptyQuery()
        {
            Countly cly = InitSDK();

            yield return QueueAndSend(cly, "marker", "short");
            yield return WaitFor(() => cly.RequestHelper._requestRepo.Count == 0, "queue empty");

            NameValueCollection request = _server.Requests().Single();
            AssertFormPost(request, "/i");
            Assert.AreEqual("short", request["marker"]);
            Assert.AreEqual("0", request["rr"]);
        }

        /// <summary>
        /// "EnableForcedHttpPost" has no effect any more: the request is the same POST.
        /// </summary>
        [UnityTest]
        public IEnumerator QueuedRequest_WithForcedPost_IsTheSamePost()
        {
            Countly cly = InitSDK(forcedPost: true);

            yield return QueueAndSend(cly, "marker", "forced");

            NameValueCollection request = _server.Requests().Single();
            AssertFormPost(request, "/i");
            Assert.AreEqual("forced", request["marker"]);
        }

        /// <summary>
        /// A request over 2000 characters is a POST, as before, with its whole value in the body.
        /// </summary>
        [UnityTest]
        public IEnumerator QueuedRequest_Long_IsPost()
        {
            Countly cly = InitSDK();
            string longValue = new string('a', 3000);

            yield return QueueAndSend(cly, "marker", longValue);

            NameValueCollection request = _server.Requests().Single();
            AssertFormPost(request, "/i");
            Assert.AreEqual(longValue, request["marker"]);
        }

        /// <summary>
        /// With a salt, the checksum is in the body and covers the body before it, and the URL stays empty.
        /// </summary>
        [UnityTest]
        public IEnumerator QueuedRequest_WithSalt_HasTheChecksumInTheBody()
        {
            Countly cly = InitSDK(salt: Salt);

            yield return QueueAndSend(cly, "marker", "salted");

            NameValueCollection request = _server.Requests().Single();
            AssertFormPost(request, "/i");
            string body = request[MockServer.BodyKey];
            int checksumAt = body.LastIndexOf("&checksum256=", StringComparison.Ordinal);
            Assert.Greater(checksumAt, 0);
            Assert.AreEqual(Sha256Hex(body.Substring(0, checksumAt) + Salt), request["checksum256"]);
        }

        /// <summary>
        /// When the server answers with an error, the request stays queued and is sent again as the same POST.
        /// </summary>
        [UnityTest]
        public IEnumerator QueuedRequest_ServerError_StaysAndIsSentAgainAsPost()
        {
            Countly cly = InitSDK();
            _server.Down = true;

            cly.RequestHelper.AddToRequestQueue(new Dictionary<string, object> { { "marker", "retried" } });
            Task failed = cly.RequestHelper.ProcessQueue();
            yield return failed.AsCoroutine();
            Assert.AreEqual(1, _server.Count);
            Assert.AreEqual(1, cly.RequestHelper._requestRepo.Count);

            _server.Down = false;
            yield return WaitFor(() => {
                cly.AttemptToSendStoredRequests();
                return cly.RequestHelper._requestRepo.Count == 0;
            }, "queue empty");

            List<NameValueCollection> requests = _server.Requests();
            Assert.AreEqual(2, requests.Count);
            foreach (NameValueCollection request in requests) {
                AssertFormPost(request, "/i");
                Assert.AreEqual("retried", request["marker"]);
                Assert.AreEqual("0", request["rr"]);
            }
        }

        /// <summary>
        /// Each request carries the number of requests that wait behind it, which goes down while the queue is sent.
        /// </summary>
        [UnityTest]
        public IEnumerator QueuedRequests_CarryTheNumberOfRequestsBehindThem()
        {
            Countly cly = InitSDK();
            foreach (string marker in new[] { "first", "second", "third" }) {
                cly.RequestHelper.AddToRequestQueue(new Dictionary<string, object> { { "marker", marker } });
            }

            Task send = cly.RequestHelper.ProcessQueue();
            yield return send.AsCoroutine();

            Assert.AreEqual(new[] { "first 2", "second 1", "third 0" }, _server.Requests().Select(request => request["marker"] + " " + request["rr"]).ToArray());
        }

        /// <summary>
        /// A request sent right away, outside the queue, is a POST to "/i" with an empty query.
        /// </summary>
        [UnityTest]
        public IEnumerator ImmediateRequest_IsPostWithEmptyQuery()
        {
            Countly cly = InitSDK();

            Task<CountlyResponse> send = cly.RequestHelper.SendImmediateRequestAsync(new Dictionary<string, object> { { "marker", "immediate" } });
            yield return send.AsCoroutine();

            Assert.IsTrue(send.Result.IsSuccess);
            NameValueCollection request = _server.Requests().Single();
            AssertFormPost(request, "/i");
            Assert.AreEqual("immediate", request["marker"]);
        }

        /// <summary>
        /// A peer that closes the connection without an answer is a failed request and no exception, which would end the
        /// session handling. The exception depends on the moment of the close, so it is tried many times. IL2CPP on Apple systems
        /// can miss the close, and the request ends with its time limit then.
        /// </summary>
        [UnityTest]
        public IEnumerator Request_ConnectionClosedEarly_FailsWithoutAnException()
        {
            Countly cly = InitSDK(timeLimit: 5);
            TcpListener peer = new TcpListener(IPAddress.Loopback, 0);
            peer.Start();
            new Thread(() => {
                try {
                    while (true) {
                        TestUtility.NextConnection(peer).Close();
                    }
                } catch (Exception) {
                    // the test is over
                }
            }) { IsBackground = true }.Start();

            string url = "http://127.0.0.1:" + ((IPEndPoint)peer.LocalEndpoint).Port + "/i";
            try {
                for (int i = 0; i < 50; i++) {
                    Task<CountlyResponse> send = Task.Run(() => cly.RequestHelper.PostAsync(url, "app_key=a&device_id=b"));
                    yield return WaitFor(() => send.IsCompleted, "end of the request");
                    Assert.IsNull(send.Exception);
                    Assert.IsFalse(send.Result.IsSuccess);
                    Assert.IsNotEmpty(send.Result.ErrorMessage);
                }
            } finally {
                peer.Stop();
            }
        }

        /// <summary>
        /// Starts a server that reads one form POST per connection, answers it with the given text and resets the
        /// connection.
        /// </summary>
        /// <param name="lastField">the last field of the POST, with its value</param>
        /// <param name="answer">the whole HTTP answer, or a part of it</param>
        /// <returns>the server, which the caller stops</returns>
        private static TcpListener StartPeer(string lastField, string answer)
        {
            TcpListener peer = new TcpListener(IPAddress.Loopback, 0);
            peer.Start();
            new Thread(() => {
                try {
                    while (true) {
                        Socket client = TestUtility.NextConnection(peer);
                        byte[] buffer = new byte[4096];
                        StringBuilder request = new StringBuilder();
                        int count = 1;
                        while (count > 0 && !request.ToString().EndsWith(lastField, StringComparison.Ordinal)) {
                            count = client.Receive(buffer);
                            request.Append(Encoding.ASCII.GetString(buffer, 0, count));
                        }
                        client.Send(Encoding.ASCII.GetBytes(answer));
                        // the client reads what was sent before the reset arrives
                        Thread.Sleep(200);
                        client.LingerState = new LingerOption(true, 0);
                        client.Close();
                    }
                } catch (Exception) {
                    // the test is over
                }
            }) { IsBackground = true }.Start();
            return peer;
        }

        /// <summary>
        /// A 200 that is not an answer of a Countly server, for example of the login page of a network, is a failed request
        /// with an error message.
        /// </summary>
        [UnityTest]
        public IEnumerator Request_AnsweredByAnotherServer_HasAnErrorMessage()
        {
            Countly cly = InitSDK();
            TcpListener peer = StartPeer("device_id=b", "HTTP/1.1 200 OK\r\nContent-Type: text/html\r\nContent-Length: 13\r\n\r\n<html></html>");
            try {
                string url = "http://127.0.0.1:" + ((IPEndPoint)peer.LocalEndpoint).Port + "/i";
                Task<CountlyResponse> send = Task.Run(() => cly.RequestHelper.PostAsync(url, "app_key=a&device_id=b"));
                yield return WaitFor(() => send.IsCompleted, "end of the request");

                Assert.IsFalse(send.Result.IsSuccess);
                Assert.AreEqual(200, send.Result.StatusCode);
                Assert.AreEqual("<html></html>", send.Result.Data);
                StringAssert.Contains("(200)", send.Result.ErrorMessage);
            } finally {
                peer.Stop();
            }
        }

        /// <summary>
        /// When the connection breaks off within the body of a redirect that is not followed, the status and the warning
        /// about the redirect are still there.
        /// </summary>
        [UnityTest]
        public IEnumerator Request_AnswerBreaksOff_KeepsTheStatusAndTheWarning()
        {
            List<string> warnings = new List<string>();
            Countly cly = InitSDK(logListener: (message, level) => {
                if (level == LogLevel.Warning) {
                    lock (warnings) {
                        warnings.Add(message);
                    }
                }
            });
            TcpListener peer = StartPeer("device_id=b", "HTTP/1.1 302 Found\r\nLocation: http://login.example/\r\nContent-Length: 1000\r\n\r\n<html>");
            try {
                string url = "http://127.0.0.1:" + ((IPEndPoint)peer.LocalEndpoint).Port + "/i";
                Task<CountlyResponse> send = Task.Run(() => cly.RequestHelper.PostAsync(url, "app_key=a&device_id=b"));
                yield return WaitFor(() => send.IsCompleted, "end of the request");

                Assert.IsFalse(send.Result.IsSuccess);
                Assert.AreEqual(302, send.Result.StatusCode);
                StringAssert.Contains("(302)", send.Result.ErrorMessage);
                lock (warnings) {
                    Assert.AreEqual(1, warnings.Count(message => message.Contains("[http://login.example/] with the status: [302]")));
                }
            } finally {
                peer.Stop();
            }
        }

        /// <summary>
        /// A redirect, for example from "http" to "https", is followed with the same POST.
        /// </summary>
        [UnityTest]
        public IEnumerator QueuedRequest_Redirected_IsTheSamePostAtTheNewAddress()
        {
            Countly cly = InitSDK();
            int[] statuses = { 301, 302, 307, 308 };
            using (MockServer target = new MockServer()) {
                foreach (int status in statuses) {
                    _server.Redirect = Tuple.Create(target.Url, status);
                    cly.RequestHelper.AddToRequestQueue(new Dictionary<string, object> { { "marker", "redirected" + status } });
                    yield return WaitFor(() => {
                        cly.AttemptToSendStoredRequests();
                        return cly.RequestHelper._requestRepo.Count == 0;
                    }, "queue empty after " + status);
                }

                List<NameValueCollection> requests = target.Requests();
                Assert.AreEqual(statuses.Select(status => "redirected" + status).ToArray(), requests.Select(request => request["marker"]).ToArray());
                foreach (NameValueCollection request in requests) {
                    AssertFormPost(request, "/i");
                }
            }
        }

        /// <summary>
        /// A redirect to another page, for example to the login page of a network, and one that asks for a GET send
        /// nothing there. The request stays in the queue, and a warning names the target.
        /// </summary>
        [UnityTest]
        public IEnumerator QueuedRequest_RedirectNotFollowed_StaysInTheQueueWithAWarning()
        {
            List<string> warnings = new List<string>();
            Countly cly = InitSDK(logListener: (message, level) => {
                if (level == LogLevel.Warning) {
                    lock (warnings) {
                        warnings.Add(message);
                    }
                }
            });
            cly.RequestHelper.AddToRequestQueue(new Dictionary<string, object> { { "marker", "kept" } });

            using (MockServer target = new MockServer()) {
                foreach (KeyValuePair<string, int> redirect in new Dictionary<string, int> { { target.Url + "/login?from=", 302 }, { target.Url, 303 } }) {
                    _server.Redirect = Tuple.Create(redirect.Key, redirect.Value);
                    string expected = $"[{redirect.Key}/i] with the status: [{redirect.Value}]";
                    yield return WaitFor(() => {
                        cly.AttemptToSendStoredRequests();
                        lock (warnings) {
                            return warnings.Any(message => message.Contains(expected));
                        }
                    }, "warning about " + expected);
                }

                Assert.AreEqual(0, target.Count);
                Assert.AreEqual(1, cly.RequestHelper._requestRepo.Count);
            }
        }

        /// <summary>
        /// A server that always redirects to itself gets the request a limited number of times, and the request fails with a
        /// warning about the circle.
        /// </summary>
        [UnityTest]
        public IEnumerator Request_RedirectedWithoutEnd_Fails()
        {
            List<string> warnings = new List<string>();
            Countly cly = InitSDK(logListener: (message, level) => {
                if (level == LogLevel.Warning) {
                    lock (warnings) {
                        warnings.Add(message);
                    }
                }
            });
            _server.Redirect = Tuple.Create("", 301);

            Task<CountlyResponse> send = cly.RequestHelper.SendImmediateRequestAsync(new Dictionary<string, object> { { "marker", "circle" } });
            yield return send.AsCoroutine();

            Assert.IsFalse(send.Result.IsSuccess);
            Assert.AreEqual(301, send.Result.StatusCode);
            Assert.AreEqual(6, _server.Count);
            AssertFormPost(_server.Request(5), "/i");
            lock (warnings) {
                Assert.AreEqual(1, warnings.Count(message => message.Contains("redirects in a circle")));
                Assert.IsFalse(warnings.Any(message => message.Contains("is not followed")));
            }
        }

        /// <summary>
        /// Only the redirects of a POST to the same endpoint are followed, never from HTTPS to HTTP or to something else
        /// than a web address.
        /// </summary>
        [TestCase("http://a.example/i", 301, "https://a.example/i", "https://a.example/i")]
        [TestCase("https://a.example/i", 308, "https://www.a.example/i", "https://www.a.example/i")]
        [TestCase("https://a.example/i", 302, "/countly/i", "https://a.example/countly/i")]
        [TestCase("http://a.example/countly/i?", 302, "https://b.example/i/", "https://b.example/i/")]
        [TestCase("http://a.example/o/sdk?", 307, "http://b.example/o/sdk", "http://b.example/o/sdk")]
        [TestCase("http://a.example/i?", 302, "http://login.example/login?from=http://a.example/i", null)]
        [TestCase("http://a.example/i?", 307, "https://login.example", null)]
        [TestCase("https://a.example/o/sdk?", 301, "https://a.example/i", null)]
        [TestCase("https://a.example/i", 301, "http://a.example/i", null)]
        [TestCase("https://a.example/i", 303, "https://b.example/i", null)]
        [TestCase("https://a.example/i", 200, "https://b.example/i", null)]
        [TestCase("https://a.example/i", 301, "ftp://a.example/i", null)]
        [TestCase("https://a.example/i", 301, null, null)]
        public void TryGetRedirect_FollowsOnlyTheSameEndpoint(string uri, int status, string location, string expected)
        {
            bool followed = RequestCountlyHelper.TryGetRedirect(new Uri(uri), status, location, out Uri target);

            Assert.AreEqual(expected != null, followed);
            if (followed) {
                Assert.AreEqual(expected, target.AbsoluteUri);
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
