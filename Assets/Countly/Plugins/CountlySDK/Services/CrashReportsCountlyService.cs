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
        private int _visitOfReports;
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
        /// <summary>
        /// Cuts a line of a stack trace, or the message of a crash, to the length limit of a line.
        /// </summary>
        private string TrimLine(string line)
        {
            int limit = _configuration.GetMaxStackTraceLineLength();
            return line.Length > limit ? line.Substring(0, limit) : line;
        }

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
                    string line = TrimLine(lines[i]);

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
            int visit = _consentService.Visit;
            if (!_consentService.HasConsent(Consents.Crashes)) {
                Log.Debug("[CrashReportsCountlyService] RecordCrashOnMainThread, consent is not given, ignoring the request.");
                return;
            }

            CrashMoment moment = RememberMoment(message, visit);
            // The app can change it before the next frame
            segments = segments == null ? null : new Dictionary<string, object>(segments);
            CountlyMainThreadHandler.Instance.RunOnMainThread(() => RecordCrash(message, stackTrace, segments, nonfatal, moment));
        }

        /// <summary>
        /// Reports an exception that Unity logged, on any thread. The app keeps running after it, so the same exception can come
        /// on every frame: it is reported once per RepeatInterval.
        /// </summary>
        /// <param name="message">the exception message</param>
        /// <param name="stackTrace">the stack trace</param>
        internal void SendAutomaticCrashReport(string message, string stackTrace)
        {
            int visit = _consentService.Visit;
            bool isCounted = !_consentService.IsUndecided;
            if (!_configuration.IsAutomaticCrashReportingEnabled() || !_consentService.HasConsent(Consents.Crashes)) {
                return;
            }

            long crash = ((long)(message ?? "").GetHashCode() << 32) | (uint)(stackTrace ?? "").GetHashCode();
            if (!RememberCrash(crash, visit)) {
                return;
            }

            CrashMoment moment = RememberMoment(message, visit);
            CountlyMainThreadHandler.Instance.RunOnMainThread(() => {
                if (!RecordAutomaticCrash(message, stackTrace, moment, isCounted)) {
                    lock (_reportTimes) {
                        _reportTimes.Remove(crash);
                    }
                }
            });
        }

        /// <summary>
        /// Records an exception that Unity logged. Meanwhile the health check counts no method usage and no log codes; the crash
        /// itself is counted as a stored number that the health check of the next start reports, unless the user had not decided
        /// about the consent yet.
        /// </summary>
        /// <returns>whether the crash was reported or dropped by the filter</returns>
        private bool RecordAutomaticCrash(string message, string stackTrace, CrashMoment moment, bool isCounted)
        {
            if (!_consentService.CheckConsentInternal(Consents.Crashes)) {
                return false;
            }

            HealthCheckCountlyService healthCheck = Log.HealthCheck;
            healthCheck?.StopRecordingForCrash();
            try {
                bool isRecorded = RecordCrash(message, stackTrace, null, true, moment);
                if (isRecorded && isCounted) {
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
        /// <param name="visit">the visit in which the crash happened</param>
        /// <returns>false when the same crash was reported a short time ago</returns>
        private bool RememberCrash(long crash, int visit)
        {
            lock (_reportTimes) {
                if (visit != _visitOfReports) {
                    // The reports of the visit before were deleted
                    _reportTimes.Clear();
                    _visitOfReports = visit;
                }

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
        /// What a crash report has to know of the moment of the crash, as it is made on the main thread later.
        /// </summary>
        private sealed class CrashMoment
        {
            internal List<string> Breadcrumbs = new List<string>();
            internal Dictionary<string, object> BaseParams;
            internal bool IsInBackground;

            /// <summary>
            /// The visit in which the crash happened. When its data was deleted since then, the crash is too.
            /// </summary>
            internal int Visit;

            /// <summary>
            /// How many times the user had been merged into another one.
            /// </summary>
            internal int Merges;
        }

        /// <summary>
        /// Remembers the breadcrumbs, the user and the app of a crash. The thread of the crash can hold a lock of the app that the
        /// main thread needs next, so it does not wait for the SDK lock.
        /// </summary>
        /// <param name="message">the message of the crash. Without one the crash is ignored, and the breadcrumbs stay</param>
        /// <param name="visit">the visit in which the crash happened</param>
        private CrashMoment RememberMoment(string message, int visit)
        {
            CrashMoment moment = new CrashMoment { IsInBackground = IsApplicationInBackground, Visit = visit };
            if (!string.IsNullOrWhiteSpace(message)) {
                lock (_crashBreadcrumbs) {
                    moment.Breadcrumbs = _crashBreadcrumbs.ToList();
                    ClearBreadcrumbs();
                }
            }

            // A merge changes the user first and this number afterwards
            moment.Merges = Volatile.Read(ref _merges);
            moment.BaseParams = Countly.Instance.Utils.GetBaseParams();
            return moment;
        }

        /// <summary>
        /// Queues a crash report, while crashes have consent and unless the filter of the app drops it. Call on the main thread.
        /// </summary>
        /// <returns>whether the crash was reported or dropped by the filter</returns>
        private bool RecordCrash(string message, string stackTrace, IDictionary<string, object> segments, bool nonfatal, CrashMoment moment)
        {
            CountlyExceptionDetailModel model;

            lock (LockObj) {
                Log.Info($"[CrashReportsCountlyService] SendCrashReportAsync, message: [{message}], stackTrace: [{stackTrace}]");

                if (moment.Visit != _consentService.Visit) {
                    Log.Debug("[CrashReportsCountlyService] SendCrashReportAsync, the user has refused the consent or left since the crash, ignoring it.");
                    return false;
                }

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
                model = ExceptionDetailModel(TrimLine(message), ManipulateStackTrace(error), nonfatal, segmentation);
                model.Background = moment.IsInBackground;
                model.Logs = string.Join("\n", moment.Breadcrumbs);
            }

            JObject report = JObject.FromObject(model, JsonSerializer.Create(new JsonSerializerSettings { NullValueHandling = NullValueHandling.Ignore }));
            if (_crashFilter != null) {
                report = FilterCrash(model, string.IsNullOrEmpty(stackTrace) ? "" : model.Error, report, moment.Breadcrumbs);
            }

            lock (LockObj) {
                if (report != null && moment.Visit == _consentService.Visit && _consentService.CheckConsentInternal(Consents.Crashes)) {
                    // The server moves the data of a merged user, and would create that user again for a later report
                    Dictionary<string, object> baseParams = moment.Merges == _merges ? moment.BaseParams : null;
                    _requestCountlyHelper.AddToRequestQueue(new Dictionary<string, object> { { "crash", report.ToString(Formatting.Indented) } }, baseParams: baseParams);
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
            filtered["_name"] = TrimLine(crash.Description);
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
            lock (_crashBreadcrumbs) {
                _crashBreadcrumbs.Clear();
            }
        }

        /// <summary>
        /// Adds string value to a list which is later sent over as logs whenever a cash is reported by system.
        /// </summary>
        /// <param name="value">a bread crumb for the crash report</param>
        public void AddBreadcrumbs(string value)
        {
            int visit = _consentService.Visit;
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

            lock (_crashBreadcrumbs) {
                if (visit != _consentService.Visit) {
                    return;
                }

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
                Online = Application.internetReachability > 0,

                Name = message,
                Error = stackTrace,
                Nonfatal = nonfatal,
                RamCurrent = null,
                DiskCurrent = null,
                DiskTotal = null,
                Muted = null,
                Root = null,
                Custom = segments as Dictionary<string, object>,
                Run = Time.realtimeSinceStartup.ToString(CultureInfo.InvariantCulture),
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
                Interlocked.Increment(ref _merges);
            } else {
                ClearBreadcrumbs();
            }
        }

        internal override void ConsentChanged(List<Consents> updatedConsents, bool newConsentValue, ConsentChangedAction action)
        {
            if (updatedConsents.Contains(Consents.Crashes) && !newConsentValue) {
                ClearBreadcrumbs();
            }
        }

        internal override void ForgetUser()
        {
            ClearBreadcrumbs();
        }
        #endregion
    }
}
