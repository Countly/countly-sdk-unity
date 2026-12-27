using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Plugins.CountlySDK.Models;
using Plugins.CountlySDK.Persistance.Repositories;
using UnityEngine;
using UnityEngine.Networking;

namespace Plugins.CountlySDK.Helpers
{
    public class RequestCountlyHelper
    {
        private bool _isQueueBeingProcess;

        /// <summary>Whether ProcessQueue was called while it was running, so that a request may wait which the running pass does not send.</summary>
        private bool _processAgain;
        private volatile bool _isSendingStopped;

        /// <summary>
        /// The headers of the app for every request. A change replaces the dictionary, as requests are sent on other threads.
        /// </summary>
        private volatile Dictionary<string, string> _customHeaders = new Dictionary<string, string>();
        internal readonly int _timeoutSeconds;
        internal readonly int _cooldownSeconds;

        /// <summary>
        /// The server that reads compressed requests, or null.
        /// </summary>
        private volatile string _compressionServer;
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private readonly object _sendLock = new object();

        /// <summary>
        /// Until when the queue waits after a slow answer.
        /// </summary>
        private TimeSpan _pausedUntil;

        /// <summary>
        /// Until when the queue waits after a failed request.
        /// </summary>
        private TimeSpan _coolsDownUntil;

        /// <summary>
        /// Goes up with every reason to try a failed request again before that.
        /// </summary>
        private int _reasonsToTryAgain;

        /// <summary>
        /// Whether the end of a pause is awaited. Used on the main thread only.
        /// </summary>
        private bool _isPauseAwaited;

        /// <summary>
        /// Goes up when the app goes to the background, where a request can stand still.
        /// </summary>
        private int _backgroundTimes;
        private volatile bool _isInBackground;
        private readonly CountlyLogHelper Log;
        private readonly CountlyUtils _countlyUtils;
        private readonly CountlyConfiguration _config;
        private readonly RequestBuilder _requestBuilder;
        internal readonly RequestRepository _requestRepo;
        private readonly RequestRepository _heldRequests;
        private readonly MonoBehaviour _monoBehaviour;
        private readonly CountlyMainThreadHandler _mainThread;
        private readonly int countlyRequestRemoveLimit = 100;

        /// <summary>
        /// The parameter that marks a queued request for the server's output endpoint. It is taken out before the request is sent.
        /// </summary>
        internal const string EndpointParam = "new_end_point";
        internal const string OutputEndpoint = "/o/sdk";
        private static readonly string OutputEndpointMark = $"&{EndpointParam}={Uri.EscapeDataString(OutputEndpoint)}";

        /// <summary>
        /// Raised when a request that merges two users was sent.
        /// </summary>
        internal event Action MergeRequestSent;

        /// <summary>
        /// Tells what waits for a merge request that it does not have to, as the app has removed that request from the queue.
        /// </summary>
        internal void ReleaseWaitingForMerge()
        {
            MergeRequestSent?.Invoke();
        }

        /// <summary>
        /// Whether the oldest request is from an earlier start and was not tried yet in this one. The app can have ended after the
        /// server got it and before the answer.
        /// </summary>
        private bool _isRepeatPossible;
        private Action _afterRepeat;

        /// <summary>
        /// Keeps an action until the oldest request of an earlier start was tried. The server refuses a request that it has already,
        /// but only as long as no other request to the same endpoint came after it.
        /// </summary>
        /// <param name="action">what has to wait. It can run on any thread</param>
        /// <returns>false when nothing has to wait, and the action is not kept</returns>
        internal bool RunAfterRepeat(Action action)
        {
            lock (_sendLock) {
                if (_isRepeatPossible) {
                    _afterRepeat += action;
                }
                return _isRepeatPossible;
            }
        }

        /// <summary>
        /// Runs what waited for the oldest request of an earlier start.
        /// </summary>
        private void RepeatIsOver()
        {
            Action waiting;
            lock (_sendLock) {
                _isRepeatPossible = false;
                waiting = _afterRepeat;
                _afterRepeat = null;
            }
            waiting?.Invoke();
        }

        /// <summary>
        /// Tells whether the user still has to decide about the consent. New requests are held in memory then, and not sent.
        /// </summary>
        internal Func<bool> IsUndecided { private get; set; } = () => false;

        /// <summary>
        /// The queue that new requests go to.
        /// </summary>
        private RequestRepository CurrentQueue => IsUndecided() ? _heldRequests : _requestRepo;

        internal RequestCountlyHelper(CountlyConfiguration config, CountlyLogHelper log, CountlyUtils countlyUtils, RequestBuilder requestBuilder, RequestRepository requestRepo, MonoBehaviour monoBehaviour)
        {
            Log = log;
            _config = config;
            _requestRepo = requestRepo;
            _isRepeatPossible = requestRepo?.Count > 0;
            _heldRequests = new RequestRepository(null, log);
            _countlyUtils = countlyUtils;
            _requestBuilder = requestBuilder;
            _monoBehaviour = monoBehaviour;
            _mainThread = CountlyMainThreadHandler.Instance;

            _timeoutSeconds = AtLeastOneSecond("request timeout", config.RequestTimeoutDuration, 30);
            _cooldownSeconds = AtLeastOneSecond("cooldown of a failed request", config.FailedRequestCooldown, 60);
            AddCustomHeaders(config.CustomNetworkRequestHeaders, "w121");
        }

        private int AtLeastOneSecond(string option, int seconds, int fallback)
        {
            if (seconds >= 1) {
                return seconds;
            }

            Log.Warning($"[RequestCountlyHelper] The {option} has to be at least 1 second, using [{fallback}] in place of [{seconds}]");
            Log.RecordLogCode("w121");
            return fallback;
        }

        /// <summary>
        /// Adds a Countly request to the queue, ensuring that the queue size does not exceed the maximum limit.
        /// If the queue size exceeds the limit, it removes the oldest requests to make space for the new one.
        /// </summary>
        /// <param name="request">The Countly request model to be added to the queue.</param>
        internal void AddRequestToQueue(CountlyRequestModel request)
        {
            Log.Verbose($"[RequestCountlyHelper] AddRequestToQueue, Request: [{request.ToString()}]");

            if (_config.EnableTestMode) {
                return;
            }

            RequestRepository queue = CurrentQueue;
            if (queue.Count >= _config.GetMaxRequestQueueSize() && _config.GetRequestDropAgeHours() > 0) {
                int tooOld = queue.RemoveWhere(IsTooOld);
                if (tooOld > 0) {
                    Log.Warning($"[RequestCountlyHelper] AddRequestToQueue, Request Queue is full. Dropped the requests that are older than [{_config.GetRequestDropAgeHours()}] hours: [{tooOld}]");
                    Log.RecordLogCode("w330", tooOld);
                }
            }

            if (queue.Count >= _config.GetMaxRequestQueueSize()) {
                // Calculate how many items need to be removed from the queue to accommodate the new request.
                int exceedAmount = queue.Count - _config.GetMaxRequestQueueSize();
                int removeAmount = Mathf.Min(exceedAmount, countlyRequestRemoveLimit) + 1;
                Log.Warning("[RequestCountlyHelper] AddRequestToQueue, Request Queue is full. Dropping the oldest request.");
                Log.RecordLogCode("w310", queue.RemoveOldest(removeAmount));
            }

            queue.Enqueue(request);
        }

        /// <summary>
        /// Moves the held requests behind the stored ones. When they do not fit together, the oldest requests go.
        /// </summary>
        internal void StoreHeldRequests()
        {
            int dropped = _requestRepo.TakeOver(_heldRequests, _config.GetMaxRequestQueueSize());
            if (dropped > 0) {
                Log.Warning($"[RequestCountlyHelper] StoreHeldRequests, Request Queue is full. Dropped the oldest requests: [{dropped}]");
                Log.RecordLogCode("w310", dropped);
            }
        }

        /// <summary>
        /// Deletes the held requests.
        /// </summary>
        internal void DropHeldRequests()
        {
            _heldRequests.Clear();
        }

        /// <summary>
        /// Sends no further request from the queue. What is in it stays there for the next start.
        /// </summary>
        internal void StopSending()
        {
            _isSendingStopped = true;
        }

        /// <summary>
        /// Whether the app closes or the SDK is gone. An answer that comes now must not change anything.
        /// </summary>
        internal bool IsSendingStopped => _isSendingStopped;

        /// <summary>
        ///  An internal method which iterates a queue of requests and sends them for processing.
        ///  If a request fails, processing stops, and only successful requests are removed from the queue.
        ///  A call that comes while the queue is being processed makes it run once more after the requests of the running pass.
        /// </summary>
        internal async Task ProcessQueue()
        {
            if (_isSendingStopped) {
                Log.Verbose("[RequestCountlyHelper] ProcessQueue, the app closes, the next start sends the queue.");
                return;
            }

            if (IsNetworkingOff) {
                Log.Verbose("[RequestCountlyHelper] ProcessQueue, the server's settings turn networking off, the queue waits.");
                return;
            }

            if (IsPaused) {
                Log.Verbose("[RequestCountlyHelper] ProcessQueue, the last request failed or took long, the queue waits.");
                return;
            }

            // The end of a pause calls this without the SDK lock
            lock (_sendLock) {
                if (_isQueueBeingProcess) {
                    _processAgain = true;
                    return;
                }
                _isQueueBeingProcess = true;
            }

            try {
                bool allSent;
                do {
                    _processAgain = false;
                    allSent = await SendQueuedRequests();
                } while (allSent && _processAgain && !_isSendingStopped);
            } finally {
                _isQueueBeingProcess = false;
            }

            Log.Verbose("[RequestCountlyHelper] ProcessQueue, _isQueueBeingProcess is false");
        }

        /// <summary>
        /// Sends the requests that are in the queue at the time of the call, the oldest first, and removes each one the server accepted.
        /// </summary>
        /// <returns>false when the queue has to wait, after a request that failed or a slow answer</returns>
        private async Task<bool> SendQueuedRequests()
        {
            CountlyRequestModel[] requests = _requestRepo.Snapshot();
            Log.Verbose($"[RequestCountlyHelper] SendQueuedRequests, request count: [{requests.Length}]");

            foreach (CountlyRequestModel reqModel in requests) {
                // The queue can be flushed or filtered while a request is on its way
                if (_isSendingStopped || IsNetworkingOff || !_requestRepo.IsFirst(reqModel)) {
                    break;
                }

                if (IsTooOld(reqModel)) {
                    Log.Warning($"[RequestCountlyHelper] SendQueuedRequests, dropping a request that is older than [{_config.GetRequestDropAgeHours()}] hours.");
                    Log.RecordLogCode("w330");
                    _requestRepo.RemoveFirst(reqModel);
                    continue;
                }

                int reasonsToTryAgain = Volatile.Read(ref _reasonsToTryAgain);
                CountlyResponse response = await SendQueuedRequest(reqModel);
                RepeatIsOver();

                if (!response.IsSuccess) {
                    Log.Verbose($"[RequestCountlyHelper] SendQueuedRequests, Request failed. Response: [{response.ToString()}]");
                    if (response.StatusCode > 0) {
                        Log.HealthCheck?.LogFailedNetworkRequest(response.StatusCode, response.Data);
                    }
                    if (CoolDown(reasonsToTryAgain)) {
                        return false;
                    }
                    _processAgain = true;
                    return true;
                }

                if (!_isSendingStopped && _requestRepo.RemoveFirst(reqModel) && IsMergeRequest(reqModel)) {
                    MergeRequestSent?.Invoke();
                }

                if (PauseAfterSlowAnswer(reqModel, response.Duration)) {
                    return false;
                }
            }

            if (_requestRepo.Count == 0) {
                RepeatIsOver();
            }
            return true;
        }

        /// <summary>
        /// Sends a request of the queue to its endpoint.
        /// </summary>
        /// <returns>the answer, successful only when the server confirmed the request</returns>
        private async Task<CountlyResponse> SendQueuedRequest(CountlyRequestModel request)
        {
            // "rr", the number of requests behind this one, is not stored, because it changes with every try
            string data = $"{request.RequestData}&rr={_requestRepo.Count - 1}";
            if (!data.Contains(OutputEndpointMark)) {
                return await ProcessRequest(data);
            }

            CountlyResponse response = await FetchAsync(data.Replace(OutputEndpointMark, ""));
            response.IsSuccess = response.IsSuccess && HasResult(response.Data);
            return response;
        }

        /// <summary>
        /// Whether the server's settings let the SDK send nothing but the request for these settings.
        /// </summary>
        internal bool IsNetworkingOff => _config.BehaviorSettings.Networking == false;

        /// <summary>
        /// Whether a request that merges two users waits in the queue.
        /// </summary>
        internal bool HasMergeRequest()
        {
            return _requestRepo.Snapshot().Any(IsMergeRequest);
        }

        private static bool IsMergeRequest(CountlyRequestModel request)
        {
            return (request.RequestData ?? "").Contains("&old_device_id=");
        }

        /// <summary>
        /// Whether a request is older than the server's settings or the configuration allow. A request without a timestamp never is.
        /// </summary>
        private bool IsTooOld(CountlyRequestModel request)
        {
            int maxHours = _config.GetRequestDropAgeHours();
            return maxHours > 0 && IsOlderThan(request, maxHours);
        }

        private static bool IsOlderThan(CountlyRequestModel request, int hours)
        {
            const string timestampParam = "&timestamp=";
            string data = request.RequestData ?? "";
            int start = data.IndexOf(timestampParam, StringComparison.Ordinal);
            if (start < 0) {
                return false;
            }

            start += timestampParam.Length;
            int end = data.IndexOf('&', start);
            string timestamp = end < 0 ? data.Substring(start) : data.Substring(start, end - start);
            return long.TryParse(timestamp, NumberStyles.None, CultureInfo.InvariantCulture, out long recorded)
                && DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - recorded > hours * 3600000L;
        }

        /// <summary>
        /// Removes the queued requests that have no device ID. The server refuses such a request every time, so it would
        /// keep all later ones from being sent. Versions up to 24.8.2 queued them after a device ID change to an empty value.
        /// </summary>
        /// <returns>number of removed requests</returns>
        internal int RemoveRequestsWithoutDeviceId()
        {
            const string deviceIdParam = "device_id=";
            return _requestRepo.RemoveWhere(request => !(request.RequestData ?? "").Split('&')
                .Any(param => param.StartsWith(deviceIdParam, StringComparison.Ordinal) && param.Length > deviceIdParam.Length));
        }

        /// <summary>
        /// Replaces the app key of every queued or held request with the current app key.
        /// </summary>
        internal void ReplaceAllAppKeysInQueue()
        {
            string appKeyParam = "app_key=" + Uri.EscapeDataString(_countlyUtils.AppKey);

            foreach (RequestRepository queue in new[] { _requestRepo, _heldRequests }) {
                foreach (CountlyRequestModel request in queue.Snapshot()) {
                    request.RequestData = string.Join("&", request.RequestData.Split('&')
                        .Select(param => param.StartsWith("app_key=") ? appKeyParam : param));
                    queue.Update(request);
                }
            }
        }

        /// <summary>
        /// Removes the queued and held requests whose app key is not the current app key.
        /// </summary>
        /// <returns>number of removed requests</returns>
        internal int RemoveDifferentAppKeysFromQueue()
        {
            string appKeyParam = "app_key=" + Uri.EscapeDataString(_countlyUtils.AppKey);
            Func<CountlyRequestModel, bool> isOfOtherApp = request => !request.RequestData.Split('&').Contains(appKeyParam);
            return _requestRepo.RemoveWhere(isOfOtherApp) + _heldRequests.RemoveWhere(isOfOtherApp);
        }

        /// <summary>
        /// Sends a request to the server's input endpoint.
        /// </summary>
        private Task<CountlyResponse> ProcessRequest(string data)
        {
            Log.Verbose($"[RequestCountlyHelper] ProcessRequest, request: [{data}]");
            return SendAsync(_countlyUtils.ServerInputUrl, data);
        }

        /// <summary>
        /// Asks the server's output endpoint for data right away, outside the request queue, and returns the answer. It
        /// is not stored and not retried.
        /// </summary>
        /// <param name="data">the url encoded request data, with the base request parameters</param>
        /// <returns>the answer, successful when it is a 2xx with a JSON object or array</returns>
        internal Task<CountlyResponse> FetchAsync(string data)
        {
            return SendAsync(_countlyUtils.ServerOutputUrl, data);
        }

        /// <summary>
        /// Sends the request as a form POST, with its data in the body.
        /// </summary>
        private Task<CountlyResponse> SendAsync(string uri, string data)
        {
#if UNITY_WEBGL
            // WebGL has no HttpWebRequest, so the request goes through UnityWebRequest
            Log.Debug($"[RequestCountlyHelper] SendAsync, Calling StartProcessRequestRoutine for WebGL");
            return StartProcessRequestRoutine(uri, data);
#else
            return Task.Run(() => PostAsync(uri, data));
#endif
        }

        /// <summary>
        /// Replaces the network for immediate requests: given the request data, it returns the answer. Null sends
        /// them to the server. Set by the tests only.
        /// </summary>
        internal static Func<string, Task<CountlyResponse>> ImmediateRequestSender;

        private const int MaxRedirects = 5;

        /// <summary>
        /// Sends a request right away, outside the request queue, with the base request parameters, and returns the
        /// answer. It is not stored and not retried.
        /// </summary>
        /// <param name="queryParams">the parameters of the request</param>
        internal Task<CountlyResponse> SendImmediateRequestAsync(Dictionary<string, object> queryParams)
        {
            CountlyRequestModel requestModel = _requestBuilder.BuildRequest(_countlyUtils.GetBaseParams(), queryParams);
            Func<string, Task<CountlyResponse>> sender = ImmediateRequestSender;
            if (sender != null) {
                return sender(requestModel.RequestData);
            }
            return ProcessRequest(requestModel.RequestData);
        }

        /// <summary>
        /// An internal function to add a request to request queue. While the server's settings turn tracking off, a new request
        /// is ignored.
        /// </summary>
        /// <param name="queryParams">the parameters of the request</param>
        /// <param name="isRecordedBefore">true when the data was recorded while tracking was on, so that it is still sent</param>
        /// <param name="baseParams">the base parameters of the time the data is from, or null for the present ones</param>
        internal void AddToRequestQueue(Dictionary<string, object> queryParams, bool isRecordedBefore = false, Dictionary<string, object> baseParams = null)
        {
            if (_config.BehaviorSettings.Tracking == false && !isRecordedBefore) {
                Log.Debug("[RequestCountlyHelper] AddToRequestQueue, the server's settings turn tracking off, ignoring the request.");
                return;
            }

            CountlyRequestModel requestModel = _requestBuilder.BuildRequest(baseParams ?? _countlyUtils.GetBaseParams(), queryParams);
            AddRequestToQueue(requestModel);
        }

        private string AddChecksum(string query)
        {
            if (!string.IsNullOrEmpty(_config.GetParameterTamperingProtectionSalt())) {
                // Create a SHA256
                using (SHA256 sha256Hash = SHA256.Create()) {
                    byte[] bytes = sha256Hash.ComputeHash(Encoding.UTF8.GetBytes(query + _config.GetParameterTamperingProtectionSalt()));
                    string hex = _countlyUtils.GetStringFromBytes(bytes);
                    query += "&checksum256=" + hex;
                    Log.Debug($"[RequestCountlyHelper] AddChecksum, Checksum added query: [{query}]");
                }
            }
            return query;
        }

        /// <summary>
        /// Sends the data to the Countly server as a form POST, also to the address the server redirects to. A failed
        /// request gives a response that is not successful, and never an exception.
        /// </summary>
        /// <param name="uri">the URL to send to</param>
        /// <param name="data">the url encoded request data, without the checksum</param>
        /// <returns>the answer</returns>
        internal async Task<CountlyResponse> PostAsync(string uri, string data)
        {
            CountlyResponse countlyResponse = new CountlyResponse();
            byte[] compressed = null;
            Stopwatch duration = Stopwatch.StartNew();
            bool isInBackground = _isInBackground;
            int backgroundTimes = Volatile.Read(ref _backgroundTimes);

            try {
                byte[] dataBytes = Encoding.ASCII.GetBytes(AddChecksum(data));
                compressed = Compress(uri, dataBytes);
                Uri address = new Uri(compressed == null ? uri : uri + CompressionMark);
                HttpWebResponse response = await SendFormAsync(address, compressed ?? dataBytes, _customHeaders, _timeoutSeconds);
                int redirects = 0;
                while (redirects < MaxRedirects && TryGetRedirect(response.ResponseUri, (int)response.StatusCode, response.Headers["Location"], out Uri target)) {
                    redirects++;
                    Log.Debug($"[RequestCountlyHelper] PostAsync, The server redirects to: [{target}]");
                    response.Dispose();
                    if (compressed != null) {
                        target = new UriBuilder(target) { Query = CompressionMark }.Uri;
                    }
                    // The headers can have a token, which is for no other server
                    Dictionary<string, string> headers = target.Host == address.Host ? _customHeaders : new Dictionary<string, string>();
                    response = await SendFormAsync(target, compressed ?? dataBytes, headers, _timeoutSeconds);
                }

                using (response) {
                    // everything the headers say is kept first, because the connection can break off within the body
                    countlyResponse.StatusCode = (int)response.StatusCode;
                    if (countlyResponse.StatusCode < 200 || countlyResponse.StatusCode >= 300) {
                        countlyResponse.ErrorMessage = $"The remote server returned an error: ({countlyResponse.StatusCode}) {response.StatusDescription}.";
                    }
                    if (countlyResponse.StatusCode >= 300 && countlyResponse.StatusCode < 400) {
                        string reason = redirects == MaxRedirects
                            ? $"after [{MaxRedirects}] redirects that were followed, so the request is given up. Check whether your server redirects in a circle."
                            : "which is not followed. Set the final server URL if your server has moved.";
                        Log.Warning($"[RequestCountlyHelper] PostAsync, The server redirects to: [{response.Headers["Location"]}] with the status: [{countlyResponse.StatusCode}], {reason}");
                    }

                    using (StreamReader reader = new StreamReader(response.GetResponseStream())) {
                        countlyResponse.Data = await reader.ReadToEndAsync();
                    }
                    countlyResponse.Duration = !isInBackground && backgroundTimes == Volatile.Read(ref _backgroundTimes) ? duration.Elapsed : (TimeSpan?)null;
                    SetSuccess(uri, ref countlyResponse);
                }
            } catch (Exception ex) {
                // a connection that is closed early gives an IOException or an ObjectDisposedException
                countlyResponse.ErrorMessage = countlyResponse.ErrorMessage ?? ex.Message;
            }

            if (compressed != null) {
                StopCompressionIfRefused(countlyResponse);
            }

            Log.Verbose($"[RequestCountlyHelper] PostAsync, Request URL: [{uri}], Body: [{data}], Response: [{countlyResponse.ToString()}]");
            return countlyResponse;
        }

        /// <summary>
        /// Sends one form POST and returns its answer, also when that is an error or a redirect. A redirect is not
        /// followed here, because the automatic one sends a GET without the data.
        /// </summary>
        /// <param name="uri">the URL to send to</param>
        /// <param name="body">the form data</param>
        /// <param name="headers">the headers of the app</param>
        /// <param name="timeoutSeconds">how long to wait for the server</param>
        /// <returns>the answer</returns>
        private static async Task<HttpWebResponse> SendFormAsync(Uri uri, byte[] body, Dictionary<string, string> headers, int timeoutSeconds)
        {
            HttpWebRequest request = (HttpWebRequest)WebRequest.Create(uri);
            request.ContentLength = body.Length;
            request.ContentType = "application/x-www-form-urlencoded";
            request.Method = "POST";
            request.AllowAutoRedirect = false;
            request.Timeout = TimeoutWithUpload(timeoutSeconds, body) * 1000;
            request.ReadWriteTimeout = request.Timeout;
            foreach (KeyValuePair<string, string> header in headers) {
                if (IsUserAgent(header.Key)) {
                    request.UserAgent = header.Value;
                } else {
                    request.Headers[header.Key] = header.Value;
                }
            }
            // some proxies refuse the "Expect: 100-continue" header that a POST gets by default
            request.ServicePoint.Expect100Continue = false;

            try {
                using (Stream requestBody = await StartAsync(request)) {
                    await requestBody.WriteAsync(body, 0, body.Length);
                }
                return (HttpWebResponse)await request.GetResponseAsync();
            } catch (WebException ex) when (ex.Response is HttpWebResponse) {
                return (HttpWebResponse)ex.Response;
            }
        }

        /// <summary>
        /// Lets one request start at a time.
        /// </summary>
        private static readonly SemaphoreSlim StartingRequest = new SemaphoreSlim(1, 1);

        /// <summary>
        /// Starts a request. .NET holds a thread of its pool at this moment, until another one is free. When several requests do
        /// this at once, they can hold all threads for seconds, also the ones that the tasks of the app need.
        /// </summary>
        /// <param name="request">the request, with its headers</param>
        /// <returns>the stream for the body, when the server is connected</returns>
        private static async Task<Stream> StartAsync(HttpWebRequest request)
        {
            Task<Stream> start;
            await StartingRequest.WaitAsync();
            try {
                // This returns before the server is connected, so a slow server holds up no other request
                start = request.GetRequestStreamAsync();
            } finally {
                StartingRequest.Release();
            }
            return await start;
        }

        #region Headers and Timeout
        /// <summary>
        /// The SDK does not read a compressed answer, and says itself when a request is compressed.
        /// </summary>
        private static readonly string[] EncodingHeaders = { "Accept-Encoding", "Content-Encoding" };

        /// <summary>
        /// Adds headers to every request from now on. A header with the name of an earlier one replaces it, and removes it when its
        /// value is null. A header that cannot be sent is left out with a warning, as it would let every request fail. The values
        /// can be secret, so they are not logged.
        /// </summary>
        /// <param name="headers">the headers by their names</param>
        /// <param name="logCode">code of the health check for a header that is left out</param>
        internal void AddCustomHeaders(Dictionary<string, string> headers, string logCode)
        {
            Dictionary<string, string> all = new Dictionary<string, string>(_customHeaders, StringComparer.OrdinalIgnoreCase);
            foreach (KeyValuePair<string, string> header in headers) {
                if (IsValidHeader(header.Key, header.Value)) {
                    all[header.Key] = header.Value;
                } else if (header.Value != null || !all.Remove(header.Key)) {
                    Log.Warning($"[RequestCountlyHelper] AddCustomHeaders, the header is not valid, or the SDK sets it itself, ignoring it: [{header.Key}]");
                    Log.RecordLogCode(logCode);
                }
            }
            _customHeaders = all;
        }

        /// <summary>
        /// Gives the headers of the app to a UnityWebRequest, which throws for some headers that it sets itself.
        /// </summary>
        private void SetCustomHeaders(UnityWebRequest webRequest)
        {
            foreach (KeyValuePair<string, string> header in _customHeaders) {
                try {
                    webRequest.SetRequestHeader(header.Key, header.Value);
                } catch (Exception ex) when (ex is ArgumentException || ex is InvalidOperationException) {
                    Log.Debug($"[RequestCountlyHelper] SetCustomHeaders, Unity does not send the header: [{header.Key}], [{ex.Message}]");
                }
            }
        }

        private static bool IsValidHeader(string name, string value)
        {
            if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(value)) {
                return false;
            }

            try {
                new WebHeaderCollection().Add(name, value);
                return IsUserAgent(name) || !(WebHeaderCollection.IsRestricted(name) || EncodingHeaders.Contains(name, StringComparer.OrdinalIgnoreCase));
            } catch (ArgumentException) {
                return false;
            }
        }

        private static bool IsUserAgent(string name)
        {
            return string.Equals(name, "User-Agent", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// The time limit of a request in seconds. It includes the upload, so a large request gets a second more for every 8 KB:
        /// on a slow network it would fail each time otherwise.
        /// </summary>
        internal static int TimeoutWithUpload(int timeoutSeconds, byte[] body)
        {
            // .NET takes the limit in milliseconds as an int
            return (int)Math.Min(timeoutSeconds + body.Length / 8192L, int.MaxValue / 1000);
        }
        #endregion

        #region Request Compression
        private const string CompressionMark = "content_encoding=gzip";
        private const int MinCompressedLength = 1024;
        private const int MaxCompressedLength = 1024 * 1024;

        /// <summary>
        /// Sets which server gets compressed requests from now on.
        /// </summary>
        /// <param name="serverUrl">the server that said that it reads them, or null for none</param>
        internal void UseCompressionFor(string serverUrl)
        {
            _compressionServer = _config.IsRequestCompressionEnabled ? serverUrl : null;
        }

        /// <summary>
        /// Compresses a request for a server that reads this. A short request fits into one packet anyway, and the server refuses a
        /// long one.
        /// </summary>
        /// <param name="uri">the URL to send to</param>
        /// <param name="body">the form data with the checksum</param>
        /// <returns>the compressed data, or null when the request is sent as it is</returns>
        private byte[] Compress(string uri, byte[] body)
        {
            string server = _compressionServer;
            if (server == null || (uri != server + "/i?" && uri != server + "/o/sdk?") || body.Length < MinCompressedLength || body.Length > MaxCompressedLength) {
                return null;
            }

            try {
                using (MemoryStream compressed = new MemoryStream()) {
                    using (GZipStream gzip = new GZipStream(compressed, CompressionMode.Compress, true)) {
                        gzip.Write(body, 0, body.Length);
                    }
                    return compressed.Length < body.Length ? compressed.ToArray() : null;
                }
            } catch (Exception ex) {
                Log.Debug($"[RequestCountlyHelper] Compress, the request is sent uncompressed: [{ex.Message}]");
                return null;
            }
        }

        /// <summary>
        /// Stops the compression when the server, or something in front of it, answered a compressed request but did not accept it.
        /// The next answer with the SDK behavior settings can start it again.
        /// </summary>
        private void StopCompressionIfRefused(CountlyResponse response)
        {
            if (!response.IsSuccess && response.StatusCode > 0) {
                Log.Debug("[RequestCountlyHelper] StopCompressionIfRefused, a compressed request was refused, the next ones are sent uncompressed.");
                _compressionServer = null;
            }
        }
        #endregion

        #region Pauses
        private bool IsPaused
        {
            get {
                lock (_sendLock) {
                    return _clock.Elapsed < _pausedUntil || _clock.Elapsed < _coolsDownUntil;
                }
            }
        }

        /// <summary>
        /// The app went to the background or came back. A request that is on its way in the background can fail or get its answer
        /// late because of that. An app in the background may not come back, so a failed request can be tried again there.
        /// </summary>
        internal void BackgroundChanged(bool isInBackground)
        {
            _isInBackground = isInBackground;
            if (isInBackground) {
                Interlocked.Increment(ref _backgroundTimes);
            }
            EndCooldown();
        }

        /// <summary>
        /// Lets the queue wait after a failed request, as the next try would most likely fail too.
        /// </summary>
        /// <param name="reasonsToTryAgain">the number of reasons to try again when the request started. With a new one since then,
        /// the queue does not wait</param>
        /// <returns>whether the queue waits now</returns>
        private bool CoolDown(int reasonsToTryAgain)
        {
            lock (_sendLock) {
                if (reasonsToTryAgain != _reasonsToTryAgain) {
                    return false;
                }
                _coolsDownUntil = _clock.Elapsed + TimeSpan.FromSeconds(_cooldownSeconds);
            }
            SendAfterPause();
            return true;
        }

        /// <summary>
        /// Lets the queue try a failed request again before its time is over, also one that is on its way now and fails later.
        /// </summary>
        internal void EndCooldown()
        {
            lock (_sendLock) {
                _reasonsToTryAgain++;
                _coolsDownUntil = TimeSpan.Zero;
            }
        }

        /// <summary>
        /// Lets the queue wait when the server took long for an answer, so that it can recover. With a full queue or an old request
        /// the SDK has to catch up, and goes on.
        /// </summary>
        /// <param name="request">the request that the server accepted</param>
        /// <param name="duration">how long that took, or null when it is not known</param>
        /// <returns>whether the queue waits now</returns>
        private bool PauseAfterSlowAnswer(CountlyRequestModel request, TimeSpan? duration)
        {
            BehaviorSettingsModel settings = _config.BehaviorSettings;
            bool isEnabled = settings.BackoffMechanism ?? !_config.IsBackoffMechanismDisabled;
            if (!isEnabled || duration == null) {
                return false;
            }

            if (duration.Value.TotalSeconds < settings.BackoffAcceptedTimeout) {
                Log.HealthCheck?.LogConsecutiveBackoffRequest();
                return false;
            }

            if (_requestRepo.Count > _config.GetMaxRequestQueueSize() * settings.BackoffQueueShare || IsOlderThan(request, settings.BackoffRequestAge)) {
                return false;
            }

            Log.Warning($"[RequestCountlyHelper] PauseAfterSlowAnswer, the server answered after [{duration}], the queue waits for [{settings.BackoffDuration}] seconds.");
            Log.HealthCheck?.LogBackoffRequest();
            lock (_sendLock) {
                _pausedUntil = _clock.Elapsed + TimeSpan.FromSeconds(settings.BackoffDuration);
            }
            SendAfterPause();
            return true;
        }

        /// <summary>
        /// Lets the queue go on by itself at the end of the pause.
        /// </summary>
        private void SendAfterPause()
        {
            _mainThread.RunOnMainThread(() => {
                if (_monoBehaviour != null && !_isPauseAwaited) {
                    _isPauseAwaited = true;
                    _monoBehaviour.StartCoroutine(AwaitPause());
                }
            });
        }

        private IEnumerator AwaitPause()
        {
            while (IsPaused) {
                yield return null;
            }
            _isPauseAwaited = false;
            _ = ProcessQueue();
        }
        #endregion

        /// <summary>
        /// Reads where an answer redirects a POST to. Only a redirect to the same endpoint is one to follow, and none
        /// from HTTPS to HTTP, because it would send the data unencrypted.
        /// </summary>
        /// <param name="uri">the URL that answered</param>
        /// <param name="statusCode">status code of the answer</param>
        /// <param name="location">the "Location" header of the answer, or null</param>
        /// <param name="target">the URL to repeat the request at</param>
        /// <returns>true when the request has to be repeated at the target</returns>
        internal static bool TryGetRedirect(Uri uri, int statusCode, string location, out Uri target)
        {
            target = null;
            bool isRedirect = statusCode == 301 || statusCode == 302 || statusCode == 307 || statusCode == 308;
            return isRedirect && Uri.TryCreate(uri, location, out target)
                && (target.Scheme == Uri.UriSchemeHttps || (target.Scheme == Uri.UriSchemeHttp && uri.Scheme == Uri.UriSchemeHttp))
                // a network's login page can answer in place of an "http" server. It usually has a path of its own, so it
                // gets no data
                && GetEndpoint(target) == GetEndpoint(uri);
        }

        /// <summary>
        /// Returns the last part of the URL's path, which names the endpoint, for example "i" or "sdk".
        /// </summary>
        private static string GetEndpoint(Uri uri)
        {
            return uri.Segments[uri.Segments.Length - 1].Trim('/');
        }

        /// <summary>
        /// Asynchronously initiates a request routine: starts a coroutine that sends the data, with its checksum, in the body of a POST to the URL.
        /// </summary>
        /// <param name="uri"></param>
        /// <param name="data"></param>
        /// <returns></returns>
        private Task<CountlyResponse> StartProcessRequestRoutine(string uri, string data)
        {
            Log.Debug($"[RequestCountlyHelper] StartProcessRequestRoutine, Start");
            TaskCompletionSource<CountlyResponse> tcs = new TaskCompletionSource<CountlyResponse>();

            try {
                // 'IsObjectMonoBehaviour can only be called from the main thread'
                // That's why we have to move it to main thread.
                CountlyMainThreadHandler.Instance.RunOnMainThread(() => {
                    try {
                        _monoBehaviour.StartCoroutine(ProcessRequestCoroutine(uri, data, (response) => {
                            tcs.SetResult(response);
                        }));
                    } catch (Exception ex) {
                        Log.Error($"[RequestCountlyHelper] StartProcessRequestRoutine, Exception occurred while starting coroutine. Exception: [{ex}]");
                        tcs.SetException(ex);
                    }
                });
            } catch (Exception ex) {
                Log.Error($"[RequestCountlyHelper] StartProcessRequestRoutine, Exception occurred while queueing to main thread. Exception: [{ex}]");
                tcs.SetException(ex);
            }

            return tcs.Task;
        }

        /// <summary>
        /// Sends a request with a UnityWebRequest, as a form POST with the data and its checksum in the body, the way
        /// PostAsync sends it, and invokes the callback with the CountlyResponse.
        /// </summary>
        /// <param name="uri">the URL to send to, with no parameters of its own</param>
        /// <param name="data">the url encoded request data, without the checksum</param>
        /// <param name="callback">called with the answer, or null</param>
        /// <returns>the coroutine that sends the request</returns>
        internal IEnumerator ProcessRequestCoroutine(string uri, string data, Action<CountlyResponse> callback)
        {
            Log.Debug($"[RequestCountlyHelper] ProcessRequestCoroutine, Start");
            CountlyResponse countlyResponse = new CountlyResponse();

            string body = AddChecksum(data);
            byte[] plain = Encoding.ASCII.GetBytes(body);
            byte[] compressed = Compress(uri, plain);

            using (UnityWebRequest webRequest = UnityWebRequest.Put(compressed == null ? uri : uri + CompressionMark, compressed ?? plain)) {
                webRequest.method = UnityWebRequest.kHttpVerbPOST;
                webRequest.timeout = TimeoutWithUpload(_timeoutSeconds, compressed ?? plain);
                webRequest.SetRequestHeader("Content-Type", "application/x-www-form-urlencoded");
                SetCustomHeaders(webRequest);

                UnityWebRequestAsyncOperation sending = webRequest.SendWebRequest();
                TimeSpan duration = TimeSpan.Zero;
                TimeSpan lastFrame = _clock.Elapsed;
                while (!sending.isDone) {
                    yield return null;
                    TimeSpan frame = _clock.Elapsed - lastFrame;
                    lastFrame += frame;
                    // A long frame, for example in a hidden browser tab, tells nothing about the server
                    if (frame.TotalSeconds < 1) {
                        duration += frame;
                    }
                }
                countlyResponse.Duration = duration;
                int code = (int)webRequest.responseCode;

                countlyResponse.Data = webRequest.downloadHandler.text;
                countlyResponse.ErrorMessage = webRequest.error;
                countlyResponse.StatusCode = code;
                SetSuccess(uri, ref countlyResponse);
                if (compressed != null) {
                    StopCompressionIfRefused(countlyResponse);
                }
                Log.Debug($"[RequestCountlyHelper] ProcessRequestCoroutine, Request URL: [{uri}], Body: [{body}], Response: [{countlyResponse}]");
            }
            Log.Debug($"[RequestCountlyHelper] ProcessRequestCoroutine, Process completed invoking callback.");
            callback?.Invoke(countlyResponse);
        }

        /// <summary>
        /// Sets whether the server accepted the request. When it did not and there is no error message yet, the new one
        /// says that the answer is not one of a Countly server.
        /// </summary>
        /// <param name="uri">the endpoint that answered</param>
        /// <param name="countlyResponse">the answer with its status and data, changed in place</param>
        private void SetSuccess(string uri, ref CountlyResponse countlyResponse)
        {
            countlyResponse.IsSuccess = IsSuccess(uri, countlyResponse);
            if (!countlyResponse.IsSuccess && string.IsNullOrEmpty(countlyResponse.ErrorMessage)) {
                countlyResponse.ErrorMessage = $"The answer with the status ({countlyResponse.StatusCode}) is not one of a Countly server.";
            }
        }

        /// <summary>
        /// Determines if a CountlyResponse indicates a successful request based on the HTTP status code and the JSON response data.
        /// The input endpoint confirms a request with a "result" key, while the answer of the output endpoint is the data itself.
        /// </summary>
        /// <param name="uri">The endpoint that answered.</param>
        /// <param name="countlyResponse">The CountlyResponse object to evaluate.</param>
        /// <returns>True if the status code is between 200 and 299 and the response data is, from the input endpoint, a JSON object with a "result" key, or from the output endpoint a JSON object or array; otherwise, false.</returns>
        private bool IsSuccess(string uri, CountlyResponse countlyResponse)
        {
            if (countlyResponse.StatusCode >= 200 && countlyResponse.StatusCode < 300) {
                try {
                    // The server URL can change while the request is on its way
                    bool isFetch = uri.EndsWith(OutputEndpoint + "?", StringComparison.Ordinal);
                    return isFetch ? JToken.Parse(countlyResponse.Data) is JContainer : HasResult(countlyResponse.Data);
                } catch (JsonException ex) {
                    Log.Debug($"[RequestCountlyHelper] IsSuccess, Returned request is not JSON. Exception: [{ex}]");
                    return false;
                }
            } else {
                Log.Debug($"[RequestCountlyHelper] IsSuccess, Status Code: [{countlyResponse.StatusCode}] is not in between 200-299. Returning false.");
            }
            return false;
        }

        /// <summary>
        /// Whether an answer is a JSON object with a "result", with which the server confirms a request.
        /// </summary>
        private static bool HasResult(string answer)
        {
            return JToken.Parse(answer) is JObject json && json.ContainsKey("result");
        }
    }
}