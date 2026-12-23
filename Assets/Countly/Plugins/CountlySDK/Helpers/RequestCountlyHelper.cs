using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Text;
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
        private volatile bool _isSendingStopped;
        private readonly CountlyLogHelper Log;
        private readonly CountlyUtils _countlyUtils;
        private readonly CountlyConfiguration _config;
        private readonly RequestBuilder _requestBuilder;
        internal readonly RequestRepository _requestRepo;
        private readonly MonoBehaviour _monoBehaviour;
        private readonly int countlyRequestRemoveLimit = 100;

        /// <summary>
        /// Called when a request that merges two users was sent.
        /// </summary>
        internal Action MergeRequestSent;

        internal RequestCountlyHelper(CountlyConfiguration config, CountlyLogHelper log, CountlyUtils countlyUtils, RequestBuilder requestBuilder, RequestRepository requestRepo, MonoBehaviour monoBehaviour)
        {
            Log = log;
            _config = config;
            _requestRepo = requestRepo;
            _countlyUtils = countlyUtils;
            _requestBuilder = requestBuilder;
            _monoBehaviour = monoBehaviour;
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

            if (_requestRepo.Count >= _config.GetMaxRequestQueueSize() && _config.BehaviorSettings.RequestDropAge > 0) {
                int tooOld = _requestRepo.RemoveWhere(IsTooOld);
                if (tooOld > 0) {
                    Log.Warning($"[RequestCountlyHelper] AddRequestToQueue, Request Queue is full. Dropped the requests that are older than the server's settings allow: [{tooOld}]");
                    Log.RecordLogCode("w330", tooOld);
                }
            }

            if (_requestRepo.Count >= _config.GetMaxRequestQueueSize()) {
                // Calculate how many items need to be removed from the queue to accommodate the new request.
                int exceedAmount = _requestRepo.Count - _config.GetMaxRequestQueueSize();
                int removeAmount = Mathf.Min(exceedAmount, countlyRequestRemoveLimit) + 1;
                Log.Warning("[RequestCountlyHelper] AddRequestToQueue, Request Queue is full. Dropping the oldest request.");
                Log.RecordLogCode("w310", removeAmount);

                // Remove the calculated amount of oldest requests from the queue.
                while (removeAmount > 0) {
                    _requestRepo.Dequeue();
                    removeAmount--;
                }
            }

            _requestRepo.Enqueue(request);
        }

        /// <summary>
        /// Sends no further request from the queue. What is in it stays there for the next start.
        /// </summary>
        internal void StopSending()
        {
            _isSendingStopped = true;
        }

        /// <summary>
        ///  An internal method which iterates a queue of requests and sends them for processing.
        ///  If a request fails, processing stops, and only successful requests are removed from the queue.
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

            if (_isQueueBeingProcess) {
                Log.Verbose("[RequestCountlyHelper] ProcessQueue, queue is being processed.");
                return;
            }

            _isQueueBeingProcess = true;
            CountlyRequestModel[] requests = null;

            try {
                requests = _requestRepo.Models.ToArray();
                Log.Verbose($"[RequestCountlyHelper] ProcessQueue, request count: [{requests.Length}]");
            } catch (Exception ex) {
                Log.Warning($"[RequestCountlyHelper] ProcessQueue, exception occurred while converting Models to array. Exception: {ex}");
                _isQueueBeingProcess = false;
                return;
            }

            // make sure that flag is corrected and exit
            if (requests.Length == 0) {
                Log.Verbose("[RequestCountlyHelper] ProcessQueue, Request Queue is empty. Returning.");
                _isQueueBeingProcess = false;
                return;
            }

            try {
                foreach (CountlyRequestModel reqModel in requests) {
                    // The queue can be flushed or filtered while a request is on its way
                    if (_isSendingStopped || IsNetworkingOff || !IsFirstInQueue(reqModel)) {
                        break;
                    }

                    if (IsTooOld(reqModel)) {
                        Log.Warning("[RequestCountlyHelper] ProcessQueue, dropping a request that is older than the server's settings allow.");
                        Log.RecordLogCode("w330");
                        _requestRepo.Dequeue();
                        continue;
                    }

                    // Add the remaining request count in RequestData
                    reqModel.RequestData += "&rr=" + (requests.Length - 1);

                    CountlyResponse response = await ProcessRequest(reqModel);

                    if (!response.IsSuccess) {
                        Log.Verbose($"[RequestCountlyHelper] ProcessQueue, Request failed. Response: [{response.ToString()}]");
                        if (response.StatusCode > 0) {
                            Log.HealthCheck?.LogFailedNetworkRequest(response.StatusCode, response.Data);
                        }
                        break;
                    }

                    if (!_isSendingStopped && IsFirstInQueue(reqModel)) {
                        _requestRepo.Dequeue();
                        if (IsMergeRequest(reqModel)) {
                            MergeRequestSent?.Invoke();
                        }
                    }
                }
            } finally {
                _isQueueBeingProcess = false;
            }

            Log.Verbose("[RequestCountlyHelper] ProcessQueue, _isQueueBeingProcess is false");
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
            return _requestRepo.Models.ToArray().Any(IsMergeRequest);
        }

        private static bool IsMergeRequest(CountlyRequestModel request)
        {
            return (request.RequestData ?? "").Contains("&old_device_id=");
        }

        /// <summary>
        /// Whether a request is older than the server's settings allow. A request without a timestamp never is.
        /// </summary>
        private bool IsTooOld(CountlyRequestModel request)
        {
            int maxHours = _config.BehaviorSettings.RequestDropAge;
            if (maxHours == 0) {
                return false;
            }

            const string timestampParam = "timestamp=";
            string timestamp = (request.RequestData ?? "").Split('&').FirstOrDefault(param => param.StartsWith(timestampParam, StringComparison.Ordinal));
            return timestamp != null
                && long.TryParse(timestamp.Substring(timestampParam.Length), NumberStyles.None, CultureInfo.InvariantCulture, out long recorded)
                && DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - recorded > maxHours * 3600000L;
        }

        /// <summary>
        /// Checks whether the request is still the first one in the queue.
        /// </summary>
        private bool IsFirstInQueue(CountlyRequestModel request)
        {
            return _requestRepo.Count > 0 && ReferenceEquals(_requestRepo.Models.Peek(), request);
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
        /// Replaces the app key of every queued request with the current app key.
        /// </summary>
        internal void ReplaceAllAppKeysInQueue()
        {
            string appKeyParam = "app_key=" + Uri.EscapeDataString(_countlyUtils.AppKey);

            foreach (CountlyRequestModel request in _requestRepo.Models.ToArray()) {
                // "rr" is added in memory on every send attempt and is not part of the stored request
                request.RequestData = string.Join("&", request.RequestData.Split('&')
                    .Where(param => !param.StartsWith("rr="))
                    .Select(param => param.StartsWith("app_key=") ? appKeyParam : param));
                _requestRepo.Update(request);
            }
        }

        /// <summary>
        /// Removes the queued requests whose app key is not the current app key.
        /// </summary>
        /// <returns>number of removed requests</returns>
        internal int RemoveDifferentAppKeysFromQueue()
        {
            string appKeyParam = "app_key=" + Uri.EscapeDataString(_countlyUtils.AppKey);
            return _requestRepo.RemoveWhere(request => !request.RequestData.Split('&').Contains(appKeyParam));
        }

        /// <summary>
        /// Sends a request to the server's input endpoint.
        /// </summary>
        private Task<CountlyResponse> ProcessRequest(CountlyRequestModel model)
        {
            Log.Verbose($"[RequestCountlyHelper] ProcessRequest, request: [{model}]");
            return SendAsync(_countlyUtils.ServerInputUrl, model.RequestData);
        }

        /// <summary>
        /// Asks the server's output endpoint for data right away, outside the request queue, and returns the answer. It
        /// is not stored and not retried.
        /// </summary>
        /// <param name="data">the url encoded request data, with the base request parameters</param>
        /// <returns>the answer, successful when it is a 2xx with a JSON object</returns>
        internal Task<CountlyResponse> FetchAsync(string data)
        {
            return SendAsync(_countlyUtils.ServerOutputUrl, data);
        }

        /// <summary>
        /// Decides whether to use a POST or GET method based on configuration and request size, and then send the request accordingly.
        /// </summary>
        private async Task<CountlyResponse> SendAsync(string uri, string data)
        {
            bool shouldPost = _config.IsForcedHttpPostEnabled() || data.Length > 2000;

#if UNITY_WEBGL
            // There is not HTTP GET for WebGL. We always do a HTTP POST
            Log.Debug($"[RequestCountlyHelper] SendAsync, Calling StartProcessRequestRoutine for WebGL");
            return await StartProcessRequestRoutine(uri, data);
#else
            if (shouldPost) {
                Log.Debug($"[RequestCountlyHelper] SendAsync, Using HTTP POST");
                return await Task.Run(() => PostAsync(uri, data));
            }
            Log.Debug($"[RequestCountlyHelper] SendAsync, Using HTTP GET");
            return await Task.Run(() => GetAsync(uri, data));
#endif
        }

        /// <summary>
        /// Replaces the network for immediate requests: given the request data, it returns the answer. Null sends
        /// them to the server. Set by the tests only.
        /// </summary>
        internal static Func<string, Task<CountlyResponse>> ImmediateRequestSender;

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
            return ProcessRequest(requestModel);
        }

        /// <summary>
        /// An internal function to add a request to request queue. While the server's settings turn tracking off, a new request
        /// is ignored.
        /// </summary>
        /// <param name="queryParams">the parameters of the request</param>
        /// <param name="isRecordedBefore">true when the data was recorded while tracking was on, so that it is still sent</param>
        internal void AddToRequestQueue(Dictionary<string, object> queryParams, bool isRecordedBefore = false)
        {
            if (_config.BehaviorSettings.Tracking == false && !isRecordedBefore) {
                Log.Warning("[RequestCountlyHelper] AddToRequestQueue, the server's settings turn tracking off, ignoring the request.");
                Log.RecordLogCode("w505");
                return;
            }

            CountlyRequestModel requestModel = _requestBuilder.BuildRequest(_countlyUtils.GetBaseParams(), queryParams);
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
        /// Makes an Asynchronous GET request to the Countly server.
        /// </summary>
        /// <param name="uri"></param>
        /// <param name="data"></param>
        /// <returns></returns>
        internal async Task<CountlyResponse> GetAsync(string uri, string data)
        {
            Log.Verbose($"[RequestCountlyHelper] GetAsync, calling with request: [{uri}], params: [{data}]");

            CountlyResponse countlyResponse = new CountlyResponse();
            string query = AddChecksum(data);
            string url = uri + query;

            try {
                HttpWebRequest request = (HttpWebRequest)WebRequest.Create(url);
                using (HttpWebResponse response = (HttpWebResponse)await request.GetResponseAsync()) {
                    int code = (int)response.StatusCode;
                    using (Stream stream = response.GetResponseStream())
                    using (StreamReader reader = new StreamReader(stream)) {
                        string res = await reader.ReadToEndAsync();

                        countlyResponse.Data = res;
                        countlyResponse.StatusCode = code;
                        countlyResponse.IsSuccess = IsSuccess(uri, countlyResponse);
                    }
                }
            } catch (WebException ex) {
                countlyResponse.ErrorMessage = ex.Message;
                if (ex.Response != null) {
                    HttpWebResponse response = (HttpWebResponse)ex.Response;
                    int code = (int)response.StatusCode;
                    using (Stream stream = ex.Response.GetResponseStream())
                    using (StreamReader reader = new StreamReader(stream)) {
                        string res = await reader.ReadToEndAsync();
                        countlyResponse.StatusCode = code;
                        countlyResponse.Data = res;
                        countlyResponse.IsSuccess = IsSuccess(uri, countlyResponse);
                    }
                }
            }

            Log.Verbose($"[RequestCountlyHelper] GetAsync, Request URL: [{url}], Params: [{query}], Response: [{countlyResponse.ToString()}]");
            return countlyResponse;
        }

        /// <summary>
        /// Makes an Asynchronous POST request to the Countly server.
        /// </summary>
        /// <param name="uri"></param>
        /// <param name="data"></param>
        /// <returns></returns>
        internal async Task<CountlyResponse> PostAsync(string uri, string data)
        {
            CountlyResponse countlyResponse = new CountlyResponse();

            try {
                string query = AddChecksum(data);
                byte[] dataBytes = Encoding.ASCII.GetBytes(query);

                HttpWebRequest request = (HttpWebRequest)WebRequest.Create(uri);
                request.ContentLength = dataBytes.Length;
                request.ContentType = "application/x-www-form-urlencoded";
                request.Method = "POST";

                using (Stream requestBody = request.GetRequestStream()) {
                    await requestBody.WriteAsync(dataBytes, 0, dataBytes.Length);
                }

                using (HttpWebResponse response = (HttpWebResponse)await request.GetResponseAsync()) {
                    int code = (int)response.StatusCode;
                    using (Stream stream = response.GetResponseStream())
                    using (StreamReader reader = new StreamReader(stream)) {
                        string res = await reader.ReadToEndAsync();

                        countlyResponse.Data = res;
                        countlyResponse.StatusCode = code;
                        countlyResponse.IsSuccess = IsSuccess(uri, countlyResponse);
                    }
                }
            } catch (WebException ex) {
                countlyResponse.ErrorMessage = ex.Message;
                if (ex.Response != null) {
                    HttpWebResponse response = (HttpWebResponse)ex.Response;
                    int code = (int)response.StatusCode;
                    using (Stream stream = ex.Response.GetResponseStream())
                    using (StreamReader reader = new StreamReader(stream)) {
                        string res = await reader.ReadToEndAsync();
                        countlyResponse.StatusCode = code;
                        countlyResponse.Data = res;
                        countlyResponse.IsSuccess = IsSuccess(uri, countlyResponse);
                    }
                }
            }

            Log.Verbose($"[RequestCountlyHelper] PostAsync, Request URL: [{uri}], Body: [{data}], Response: [{countlyResponse.ToString()}]");
            return countlyResponse;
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

            using (UnityWebRequest webRequest = UnityWebRequest.Put(uri, body)) {
                webRequest.method = UnityWebRequest.kHttpVerbPOST;
                webRequest.SetRequestHeader("Content-Type", "application/x-www-form-urlencoded");
                yield return webRequest.SendWebRequest();
                int code = (int)webRequest.responseCode;

                countlyResponse.Data = webRequest.downloadHandler.text;
                countlyResponse.ErrorMessage = webRequest.error;
                countlyResponse.StatusCode = code;
                countlyResponse.IsSuccess = IsSuccess(uri, countlyResponse);
                Log.Debug($"[RequestCountlyHelper] ProcessRequestCoroutine, Request URL: [{uri}], Body: [{body}], Response: [{countlyResponse}]");
            }
            Log.Debug($"[RequestCountlyHelper] ProcessRequestCoroutine, Process completed invoking callback.");
            callback?.Invoke(countlyResponse);
        }

        /// <summary>
        /// Determines if a CountlyResponse indicates a successful request based on the HTTP status code and the JSON response data.
        /// The input endpoint confirms a request with a "result" key, while the answer of the output endpoint is the data itself.
        /// </summary>
        /// <param name="uri">The endpoint that answered.</param>
        /// <param name="countlyResponse">The CountlyResponse object to evaluate.</param>
        /// <returns>True if the status code is between 200 and 299 and the response data is a JSON object, from the input endpoint one with a "result" key; otherwise, false.</returns>
        private bool IsSuccess(string uri, CountlyResponse countlyResponse)
        {
            if (countlyResponse.StatusCode >= 200 && countlyResponse.StatusCode < 300) {
                try {
                    JObject json = JObject.Parse(countlyResponse.Data);

                    if (uri == _countlyUtils.ServerOutputUrl || json.ContainsKey("result")) {
                        return true;
                    }
                } catch (JsonException ex) {
                    Log.Debug($"[RequestCountlyHelper] IsSuccess, Returned request is not a JSON object. Exception: [{ex}]");
                    return false;
                }
            } else {
                Log.Debug($"[RequestCountlyHelper] IsSuccess, Status Code: [{countlyResponse.StatusCode}] is not in between 200-299. Returning false.");
            }
            return false;
        }
    }
}