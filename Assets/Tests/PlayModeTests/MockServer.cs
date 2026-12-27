using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using Plugins.CountlySDK;

namespace Assets.Tests.PlayModeTests
{
    /// <summary>
    /// Local HTTP server that answers like a Countly server and records the parameters of every request it gets, with
    /// its method, path, query, content type, body and "Expect" header under the "__" keys.
    /// "/i" accepts every request with a result, except one for a variant of an A/B test that it does not know; only "/o/sdk"
    /// answers a request for data.
    /// The connection stays open after every answer, also after an error. HttpListener closes it after some errors, 400 and 503
    /// for example, and IL2CPP on Apple systems can lose an answer that comes together with the end of the connection.
    /// </summary>
    internal sealed class MockServer : IDisposable
    {
        internal const string PathKey = "__path";
        internal const string MethodKey = "__method";
        internal const string QueryKey = "__query";
        internal const string ContentTypeKey = "__content_type";
        internal const string BodyKey = "__body";
        internal const string ExpectKey = "__expect";

        /// <summary>
        /// All headers of a request, one per line.
        /// </summary>
        internal const string HeadersKey = "__headers";

        /// <summary>
        /// Milliseconds that the server needs for each answer.
        /// </summary>
        internal volatile int Delay;

        /// <summary>
        /// Whether something in front of the server refuses compressed requests.
        /// </summary>
        internal volatile bool RefusesCompression;
        internal readonly string Url;
        internal volatile bool Down;

        /// <summary>
        /// The answers to the requests for data, by their "method". Without one, or with null, the server refuses the request.
        /// "{device_id}" stands for the device ID of the request.
        /// </summary>
        internal readonly ConcurrentDictionary<string, string> Answers = new ConcurrentDictionary<string, string>();

        /// <summary>
        /// The remote config of the app as a JSON object.
        /// </summary>
        internal string RemoteConfig { get { return Answers["rc"]; } set { Answers["rc"] = value; } }

        /// <summary>
        /// The SDK behavior settings of the app.
        /// </summary>
        internal string BehaviorSettings { get { return Answers["sc"]; } set { Answers["sc"] = value; } }

        /// <summary>
        /// URL of the server that every request is redirected to, and the status of the redirect. An empty URL gives a
        /// relative address, so the server redirects to itself. Null answers the requests here.
        /// </summary>
        internal volatile Tuple<string, int> Redirect;
        private readonly HttpListener _listener = new HttpListener();
        private readonly List<NameValueCollection> _requests = new List<NameValueCollection>();
        private readonly ManualResetEventSlim _gate = new ManualResetEventSlim(true);

        /// <summary>
        /// Starts listening on a free local port.
        /// </summary>
        internal MockServer()
        {
            TcpListener portFinder = new TcpListener(IPAddress.Loopback, 0);
            portFinder.Start();
            int port = ((IPEndPoint)portFinder.LocalEndpoint).Port;
            portFinder.Stop();

            Url = "http://127.0.0.1:" + port;
            _listener.Prefixes.Add(Url + "/");
            _listener.Start();
            new Thread(Serve) { IsBackground = true }.Start();
        }

        /// <summary>
        /// Number of received requests.
        /// </summary>
        internal int Count { get { lock (_requests) { return _requests.Count; } } }

        /// <summary>
        /// Returns the parameters of the request at the given index.
        /// </summary>
        internal NameValueCollection Request(int index)
        {
            lock (_requests) { return _requests[index]; }
        }

        /// <summary>
        /// Returns the parameters of all received requests.
        /// </summary>
        internal List<NameValueCollection> Requests()
        {
            lock (_requests) { return new List<NameValueCollection>(_requests); }
        }

        /// <summary>
        /// Keeps the next responses back until Release is called.
        /// </summary>
        internal void Hold()
        {
            _gate.Reset();
        }

        /// <summary>
        /// Sends the responses that were kept back.
        /// </summary>
        internal void Release()
        {
            _gate.Set();
        }

        /// <summary>
        /// Records each request and answers it, or answers with 502 when the server was down as the request arrived.
        /// </summary>
        private void Serve()
        {
            while (_listener.IsListening) {
                HttpListenerContext context;
                try {
                    context = _listener.GetContext();
                } catch (Exception) {
                    return;
                }

                string query = context.Request.Url.Query.TrimStart('?');
                string requestBody = "";
                if (context.Request.HasEntityBody) {
                    bool isCompressed = query == "content_encoding=gzip";
                    using (StreamReader reader = new StreamReader(isCompressed ? new GZipStream(context.Request.InputStream, CompressionMode.Decompress) : context.Request.InputStream)) {
                        requestBody = reader.ReadToEnd();
                    }
                }
                NameValueCollection parameters = CountlyUtils.ParseQueryString(requestBody.Length > 0 ? requestBody : query);
                parameters.Add(PathKey, context.Request.Url.AbsolutePath);
                parameters.Add(MethodKey, context.Request.HttpMethod);
                parameters.Add(QueryKey, query);
                parameters.Add(ContentTypeKey, context.Request.ContentType ?? "");
                parameters.Add(BodyKey, requestBody);
                parameters.Add(ExpectKey, context.Request.Headers["Expect"] ?? "");
                parameters.Add(HeadersKey, string.Concat(Array.ConvertAll(context.Request.Headers.AllKeys, name => name + ": " + context.Request.Headers[name] + "\n")));
                bool down = Down || (RefusesCompression && query.Length > 0);
                lock (_requests) {
                    _requests.Add(parameters);
                }

                Thread.Sleep(Delay);
                _gate.Wait(TimeSpan.FromSeconds(30));
                try {
                    int status = GetAnswer(parameters, out string answer);
                    Tuple<string, int> redirect = Redirect;
                    if (redirect != null) {
                        status = redirect.Item2;
                        context.Response.RedirectLocation = redirect.Item1 + parameters[PathKey];
                    }
                    byte[] body = Encoding.UTF8.GetBytes(answer);
                    context.Response.StatusCode = down ? 502 : status;
                    context.Response.ContentType = "application/json";
                    context.Response.ContentLength64 = body.Length;
                    context.Response.OutputStream.Write(body, 0, body.Length);
                    context.Response.Close();
                } catch (Exception) {
                    // the client went away
                }
            }
        }

        /// <summary>
        /// Answers a request like a Countly server.
        /// </summary>
        /// <returns>the status of the answer</returns>
        private int GetAnswer(NameValueCollection request, out string answer)
        {
            string method = request["method"] ?? "";
            Answers.TryGetValue(method, out answer);
            answer = answer?.Replace("{device_id}", request["device_id"]);

            if (request[PathKey] != "/o/sdk") {
                int status = method == "ab_enroll_variant" && answer == null ? 404 : 200;
                answer = answer ?? (status == 200 ? "{\"result\":\"Success\"}" : "{\"result\":\"No experiments found\"}");
                return status;
            }

            if (method == "ab" && request["keys"] != null) {
                answer = answer ?? "{\"result\":\"Successfully enrolled in ab tests\"}";
            }
            if (method == "rc" && answer != null && (request["keys"] ?? request["omit_keys"]) != null) {
                JObject values = JObject.Parse(answer);
                string[] keys = JArray.Parse(request["keys"] ?? request["omit_keys"]).Select(key => (string)key).ToArray();
                values.Properties().Where(value => keys.Contains(value.Name) == (request["keys"] == null)).ToList().ForEach(value => value.Remove());
                answer = values.ToString();
            }
            if (answer == null) {
                answer = "{\"result\":\"Error while fetching remote config data.\"}";
                return 404;
            }
            return 200;
        }

        /// <summary>
        /// Lets kept back responses go, and stops the server ten seconds later. HttpListener throws on a thread of its own
        /// when it closes while a request arrives, and the SDK can still be sending its last one.
        /// </summary>
        public void Dispose()
        {
            _gate.Set();
            Task.Delay(TimeSpan.FromSeconds(10)).ContinueWith(_ => _listener.Close());
        }
    }
}
