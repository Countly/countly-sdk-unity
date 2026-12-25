using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Plugins.CountlySDK.Enums;
using Plugins.CountlySDK.Helpers;
using Plugins.CountlySDK.Models;
using UnityEngine;

namespace Plugins.CountlySDK.Services
{
    public class CrashReportsCountlyService : AbstractBaseService
    {
        internal bool IsApplicationInBackground { get; set; }
        internal readonly Queue<string> _crashBreadcrumbs = new Queue<string>();
        internal readonly RequestCountlyHelper _requestCountlyHelper;

        /// <summary>
        /// How long an automatically caught exception is not reported again.
        /// </summary>
        internal TimeSpan RepeatInterval = TimeSpan.FromMinutes(1);
        private const int MaxRememberedCrashes = 1000;
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private readonly Dictionary<long, TimeSpan> _reportTimes = new Dictionary<long, TimeSpan>();
        private readonly GlobalCrashFilterCallback _crashFilter;
        private bool _isFilterRunning;

        /// <summary>
        /// How many times the user was merged into another one.
        /// </summary>
        private int _merges;

        internal CrashReportsCountlyService(CountlyConfiguration configuration, CountlyLogHelper logHelper, RequestCountlyHelper requestCountlyHelper, ConsentCountlyService consentService) : base(configuration, logHelper, consentService)
        {
            Log.Debug("[CrashReportsCountlyService] Initializing.");
            _requestCountlyHelper = requestCountlyHelper;
            _crashFilter = configuration.CrashFilter;
        }

        #region Helper Methods
        private string ManipulateStackTrace(string stackTrace)
        {
            string result = null;
            if (!string.IsNullOrEmpty(stackTrace)) {
                string[] lines = stackTrace.Split('\n');

                int limit = lines.Length;

                if (limit > _configuration.GetMaxStackTraceLinesPerThread()) {
                    limit = _configuration.GetMaxStackTraceLinesPerThread();
                }

                for (int i = 0; i < limit; ++i) {
                    string line = lines[i];

                    if (line.Length > _configuration.GetMaxStackTraceLineLength()) {
                        line = line.Substring(0, _configuration.GetMaxStackTraceLineLength());
                    }

                    if (i + 1 != limit) {
                        line += '\n';
                    }

                    result += line;
                }
            }

            return result;
        }
        #endregion

        /// <summary>
        /// Public method that sends crash details to the server. Set param "nonfatal" to true for Custom Logged errors
        /// </summary>
        /// <param name="message">a string that contain detailed description of the exception.</param>
        /// <param name="stackTrace">a string that describes the contents of the callstack.</param>
        /// <param name="type">the type of the log message</param>
        /// <param name="segments">custom key/values to be reported</param>
        /// <param name="nonfatal">Fof automatically captured errors, you should set to <code>false</code>, whereas on logged errors it should be <code>true</code></param>
        /// <returns></returns>
        [Obsolete("SendCrashReportAsync(string message, string stackTrace, LogType type, IDictionary<string, object> segments = null, bool nonfatal = true) is deprecated, this is going to be removed in the future.")]
        public async Task SendCrashReportAsync(string message, string stackTrace, LogType type,
        IDictionary<string, object> segments = null, bool nonfatal = true)
        {
            Log.Warning("[CrashReportsCountlyService] SendCrashReportAsync, this overload is deprecated, use 'SendCrashReportAsync(message, stackTrace, segments, nonfatal)' instead");
            Log.RecordLogCode("w120");
            Log.RecordUsage(HealthCheckCountlyService.AreaCrashes, "SendCrashReportAsync:d");
            RecordCrashOnMainThread(message, stackTrace, segments, nonfatal);
            await Task.CompletedTask;
        }

        /// <summary>
        /// Public method that sends crash details to the server. Set param "nonfatal" to true for Custom Logged errors
        /// </summary>
        /// <param name="message">a string that contain detailed description of the exception.</param>
        /// <param name="stackTrace">a string that describes the contents of the callstack.</param>
        /// <param name="segments">custom key/values to be reported</param>
        /// <param name="nonfatal">Fof automatically captured errors, you should set to <code>false</code>, whereas on logged errors it should be <code>true</code></param>
        /// <returns></returns>
        public async Task SendCrashReportAsync(string message, string stackTrace, IDictionary<string, object> segments = null, bool nonfatal = true)
        {
            Log.RecordUsage(HealthCheckCountlyService.AreaCrashes, "record");
            RecordCrashOnMainThread(message, stackTrace, segments, nonfatal);
            await Task.CompletedTask;
        }

        /// <summary>
        /// Records a crash the app reports. Unity gives the details of the device on the main thread only, so a call from another
        /// thread is recorded there in the next frame.
        /// </summary>
        private void RecordCrashOnMainThread(string message, string stackTrace, IDictionary<string, object> segments, bool nonfatal)
        {
            // The app can change its segmentation and the user before the next frame
            segments = segments == null ? null : new Dictionary<string, object>(segments);
            Func<Dictionary<string, object>> getBaseParams = RememberUser(Timeout.Infinite);
            CountlyMainThreadHandler.Instance.RunOnMainThread(() => RecordCrash(message, stackTrace, segments, nonfatal, getBaseParams));
        }

        /// <summary>
        /// Reports an exception that Unity logged, on any thread. The app keeps running after it, so the same exception can come
        /// on every frame: it is reported once per RepeatInterval.
        /// </summary>
        /// <param name="message">the exception message</param>
        /// <param name="stackTrace">the stack trace</param>
        internal void SendAutomaticCrashReport(string message, string stackTrace)
        {
            if (!_configuration.IsAutomaticCrashReportingEnabled()) {
                return;
            }

            long crash = ((long)(message ?? "").GetHashCode() << 32) | (uint)(stackTrace ?? "").GetHashCode();
            if (!RememberCrash(crash)) {
                return;
            }

            // The thread that logs can hold a lock of the app that the main thread needs next, so it must not wait for the SDK
            Func<Dictionary<string, object>> getBaseParams = RememberUser(0);
            CountlyMainThreadHandler.Instance.RunOnMainThread(() => {
                if (!RecordAutomaticCrash(message, stackTrace, getBaseParams)) {
                    lock (_reportTimes) {
                        _reportTimes.Remove(crash);
                    }
                }
            });
        }

        /// <summary>
        /// Records an exception that Unity logged. Meanwhile the health check counts no method usage and no log codes; the crash
        /// itself is counted as a stored number that the health check of the next start reports.
        /// </summary>
        /// <returns>whether the crash was reported or dropped by the filter</returns>
        private bool RecordAutomaticCrash(string message, string stackTrace, Func<Dictionary<string, object>> getBaseParams)
        {
            if (!_consentService.CheckConsentInternal(Consents.Crashes)) {
                return false;
            }

            HealthCheckCountlyService healthCheck = Log.HealthCheck;
            healthCheck?.StopRecordingForCrash();
            try {
                bool isRecorded = RecordCrash(message, stackTrace, null, true, getBaseParams);
                if (isRecorded) {
                    HealthCheckCountlyService.IncrementAutomaticCrashCount();
                }
                return isRecorded;
            } finally {
                healthCheck?.ResumeRecordingAfterCrash();
            }
        }

        /// <summary>
        /// Remembers when a crash was reported. An app can throw exceptions with a new message each time, so all are
        /// forgotten once there are MaxRememberedCrashes of them.
        /// </summary>
        /// <param name="crash">the hash of the message and the stack trace</param>
        /// <returns>false when the same crash was reported a short time ago</returns>
        private bool RememberCrash(long crash)
        {
            lock (_reportTimes) {
                if (_reportTimes.TryGetValue(crash, out TimeSpan reported) && _clock.Elapsed - reported < RepeatInterval) {
                    return false;
                }

                if (_reportTimes.Count >= MaxRememberedCrashes) {
                    _reportTimes.Clear();
                }
                _reportTimes[crash] = _clock.Elapsed;
                return true;
            }
        }

        /// <summary>
        /// Remembers the user and the app that a crash belongs to, as another thread can change them until its report is ready.
        /// </summary>
        /// <param name="timeout">how long to wait in milliseconds while another thread uses the SDK. After that, the crash belongs
        /// to the user at the time of the report</param>
        /// <returns>gives the base parameters for the report, or null for the present ones</returns>
        private Func<Dictionary<string, object>> RememberUser(int timeout)
        {
            if (!Monitor.TryEnter(LockObj, timeout)) {
                return () => null;
            }

            try {
                int merges = _merges;
                Dictionary<string, object> baseParams = Countly.Instance.Utils.GetBaseParams();
                // The server moves the data of a merged user, and would create that user again for a later report
                return () => merges == _merges ? baseParams : null;
            } finally {
                Monitor.Exit(LockObj);
            }
        }

        /// <summary>
        /// Queues a crash report, while crashes have consent and unless the filter of the app drops it. Call on the main thread.
        /// </summary>
        /// <returns>whether the crash was reported or dropped by the filter</returns>
        private bool RecordCrash(string message, string stackTrace, IDictionary<string, object> segments, bool nonfatal, Func<Dictionary<string, object>> getBaseParams)
        {
            CountlyExceptionDetailModel model;
            List<string> breadcrumbs;

            lock (LockObj) {
                Log.Info($"[CrashReportsCountlyService] SendCrashReportAsync, message: [{message}], stackTrace: [{stackTrace}]");

                if (IgnoreWhileTrackingIsOff("SendCrashReportAsync", Consents.Crashes) || !_consentService.CheckConsentInternal(Consents.Crashes)) {
                    return false;
                }

                if (_isFilterRunning) {
                    // It would call the filter again and again
                    Log.Warning("[CrashReportsCountlyService] SendCrashReportAsync, a crash inside the crash filter is not reported.");
                    return false;
                }

                if (string.IsNullOrEmpty(message) || string.IsNullOrWhiteSpace(message)) {
                    Log.Warning("[CrashReportsCountlyService] SendCrashReportAsync, The parameter 'message' can't be null or empty");
                    Log.RecordLogCode("w700", HealthCheckCountlyService.AreaCrashes);
                    return false;
                }

                IDictionary<string, object> segmentation = RemoveSegmentInvalidDataTypes(segments);
                segmentation = FixSegmentKeysAndValues(segmentation);

                // The server refuses a report without an error, for example of a build without stack traces
                string error = string.IsNullOrEmpty(stackTrace) ? message : stackTrace;
                model = ExceptionDetailModel(message, ManipulateStackTrace(error), nonfatal, segmentation);
                breadcrumbs = _crashBreadcrumbs.ToList();
                ClearBreadcrumbs();
            }

            JObject report = JObject.FromObject(model, JsonSerializer.Create(new JsonSerializerSettings { NullValueHandling = NullValueHandling.Ignore }));
            if (_crashFilter != null) {
                report = FilterCrash(model, string.IsNullOrEmpty(stackTrace) ? "" : model.Error, report, breadcrumbs);
            }

            lock (LockObj) {
                if (report != null && _consentService.CheckConsentInternal(Consents.Crashes)) {
                    _requestCountlyHelper.AddToRequestQueue(new Dictionary<string, object> { { "crash", report.ToString(Formatting.Indented) } }, baseParams: getBaseParams());
                    _ = _requestCountlyHelper.ProcessQueue();
                }
            }
            return true;
        }

        /// <summary>
        /// Lets the filter of the app change or drop a crash. Call it outside the SDK lock, as it runs code of the app.
        /// </summary>
        /// <param name="model">the crash</param>
        /// <param name="stackTrace">its stack trace, or an empty text when there is none</param>
        /// <param name="report">the crash as JSON</param>
        /// <param name="breadcrumbs">the breadcrumbs of the crash</param>
        /// <returns>the report as the filter wants it, or null when the crash is dropped</returns>
        private JObject FilterCrash(CountlyExceptionDetailModel model, string stackTrace, JObject report, List<string> breadcrumbs)
        {
            string[] fields = { "_name", "_error", "_nonfatal", "_logs", "_custom" };
            Dictionary<string, object> metrics = report.Properties().Where(property => !fields.Contains(property.Name)).ToDictionary(property => property.Name, property => ((JValue)property.Value).Value);
            CrashData crash = new CrashData(model.Name, stackTrace, model.Custom ?? new Dictionary<string, object>(), breadcrumbs, metrics, !model.Nonfatal);

            try {
                _isFilterRunning = true;
                if (_crashFilter(crash)) {
                    Log.Debug("[CrashReportsCountlyService] FilterCrash, the crash filter of the app drops the crash.");
                    return null;
                }
                return CreateReport(crash);
            } catch (Exception ex) {
                // The filter can be there to remove personal data, so nothing is sent without it
                Log.Error($"[CrashReportsCountlyService] FilterCrash, the crash filter of the app threw an exception, the crash is dropped: [{ex}]");
                return null;
            } finally {
                _isFilterRunning = false;
            }
        }

        /// <summary>
        /// Creates the report of a crash as the filter left it.
        /// </summary>
        private JObject CreateReport(CrashData crash)
        {
            int changedFields = crash.ChangedFields();
            Countly.Instance.Utils.RemoveUnsupportedDataTypes(crash.CrashMetrics, Log);
            IDictionary<string, object> segmentation = FixSegmentKeysAndValues(RemoveSegmentInvalidDataTypes(crash.CrashSegmentation));
            IEnumerable<string> logs = crash.Breadcrumbs.Where(breadcrumb => breadcrumb != null).Select(breadcrumb => TrimValue("breadcrumb", breadcrumb));

            JObject filtered = JObject.FromObject(crash.CrashMetrics);
            filtered["_name"] = crash.Description;
            filtered["_error"] = ManipulateStackTrace(string.IsNullOrEmpty(crash.StackTrace) ? crash.Description : crash.StackTrace);
            filtered["_nonfatal"] = !crash.Fatal;
            filtered["_logs"] = string.Join("\n", logs.Skip(Math.Max(0, logs.Count() - _configuration.GetMaxBreadcrumbCount())));
            filtered["_ob"] = changedFields;
            if (segmentation.Count > 0) {
                filtered["_custom"] = JObject.FromObject(segmentation);
            }
            return filtered;
        }

        /// <summary>
        /// Removes the breadcrumbs, so that the next crash report starts with an empty trail.
        /// </summary>
        private void ClearBreadcrumbs()
        {
            lock (LockObj) {
                _crashBreadcrumbs.Clear();
            }
        }

        /// <summary>
        /// Adds string value to a list which is later sent over as logs whenever a cash is reported by system.
        /// </summary>
        /// <param name="value">a bread crumb for the crash report</param>
        public void AddBreadcrumbs(string value)
        {
            Log.Info($"[CrashReportsCountlyService] AddBreadcrumbs, value: [{value}]");
            Log.RecordUsage(HealthCheckCountlyService.AreaCrashes, "log");

            if (IgnoreWhileTrackingIsOff("AddBreadcrumbs", Consents.Crashes) || !_consentService.CheckConsentInternal(Consents.Crashes)) {
                return;
            }

            if (_configuration.EnableTestMode) {
                return;
            }

            if (value == null) {
                Log.Warning("[CrashReportsCountlyService] AddBreadcrumbs, Provided value is null. Will be ignored.");
                return;
            }

            string validBreadcrumb = value.Length > _configuration.GetMaxValueSize() ? value.Substring(0, _configuration.GetMaxValueSize()) : value;

            lock (LockObj) {
                while (_crashBreadcrumbs.Count >= _configuration.GetMaxBreadcrumbCount()) {
                    _crashBreadcrumbs.Dequeue();
                }

                _crashBreadcrumbs.Enqueue(validBreadcrumb);
            }
        }

        /// <summary>
        /// Create an CountlyExceptionDetailModel object from parameters.
        /// </summary>
        /// <param name="message">a string that contain detailed description of the exception.</param>
        /// <param name="stackTrace">a string that describes the contents of the callstack.</param>
        /// <param name="nonfatal">for automatically captured errors, you should set to <code>false</code>, whereas on logged errors it should be <code>true</code></param>
        /// <param name="segments">custom key/values to be reported</param>
        /// <returns>CountlyExceptionDetailModel</returns>
        internal CountlyExceptionDetailModel ExceptionDetailModel(string message, string stackTrace, bool nonfatal, IDictionary<string, object> segments)
        {
            return new CountlyExceptionDetailModel {
                OS = _configuration.metricHelper.OS,
                OSVersion = SystemInfo.operatingSystem,
                Device = _configuration.metricHelper.Device,
                Resolution = Screen.currentResolution.ToString(),
                AppVersion = Application.version,
                Cpu = SystemInfo.processorType,
                Opengl = SystemInfo.graphicsDeviceVersion,
                RamTotal = SystemInfo.systemMemorySize.ToString(),
                Battery = BatteryPercentage(SystemInfo.batteryLevel),
                Orientation = Screen.orientation.ToString(),
                Online = (Application.internetReachability > 0).ToString(),

                Name = message,
                Error = stackTrace,
                Nonfatal = nonfatal,
                RamCurrent = null,
                DiskCurrent = null,
                DiskTotal = null,
                Muted = null,
                Background = IsApplicationInBackground.ToString(),
                Root = null,
                Logs = string.Join("\n", _crashBreadcrumbs),
                Custom = segments as Dictionary<string, object>,
                Run = Time.realtimeSinceStartup.ToString(),
#if UNITY_IOS
                Manufacture = UnityEngine.iOS.Device.generation.ToString()
#endif
#if UNITY_ANDROID
                Manufacture = SystemInfo.deviceModel
#endif
            };
        }

        /// <summary>
        /// The battery level as the server expects it.
        /// </summary>
        /// <param name="level">level of Unity, from 0 to 1, or -1 when it is not known</param>
        /// <returns>percentage from 0 to 100, or null when it is not known</returns>
        internal static string BatteryPercentage(float level)
        {
            return level < 0 ? null : Math.Round(level * 100).ToString(CultureInfo.InvariantCulture);
        }

        #region override Methods
        internal override void DeviceIdChanged(string deviceId, bool merged)
        {
            if (merged) {
                _merges++;
            }
        }

        internal override void ConsentChanged(List<Consents> updatedConsents, bool newConsentValue, ConsentChangedAction action)
        {
            if (updatedConsents.Contains(Consents.Crashes) && !newConsentValue) {
                ClearBreadcrumbs();
            }
        }
        #endregion
    }
}
