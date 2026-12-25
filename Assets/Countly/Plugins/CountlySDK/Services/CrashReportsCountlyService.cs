using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json;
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

        internal CrashReportsCountlyService(CountlyConfiguration configuration, CountlyLogHelper logHelper, RequestCountlyHelper requestCountlyHelper, ConsentCountlyService consentService) : base(configuration, logHelper, consentService)
        {
            Log.Debug("[CrashReportsCountlyService] Initializing.");
            _requestCountlyHelper = requestCountlyHelper;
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
            if (_consentService.IsTempConsentMode && !_consentService.HasConsent(Consents.Crashes)) {
                // The user can give the consent before the next frame, but this crash belongs to the time without it
                return;
            }

            int visit = _consentService.Visit;
            // The app can change its segmentation before the next frame
            segments = segments == null ? null : new Dictionary<string, object>(segments);
            CountlyMainThreadHandler.Instance.RunOnMainThread(() => RecordCrash(message, stackTrace, segments, nonfatal, visit));
        }

        /// <summary>
        /// Reports an exception Unity caught. The app keeps running after it, so the same exception can come on every
        /// frame: it is reported once per RepeatInterval. While it is reported, the health check counts no method usage
        /// and no log codes; the crash itself is counted as a stored number that the health check of the next start
        /// reports, unless the user has not decided about the consent yet.
        /// </summary>
        /// <param name="message">the exception message</param>
        /// <param name="stackTrace">the stack trace</param>
        internal void SendAutomaticCrashReport(string message, string stackTrace)
        {
            int visit = _consentService.Visit;
            bool isCounted = !_consentService.IsUndecided;
            if (!_configuration.IsAutomaticCrashReportingEnabled() || !_consentService.CheckConsentInternal(Consents.Crashes)) {
                return;
            }

            if (visit != _visitOfReports) {
                // The reports of the visit before were deleted
                _reportTimes.Clear();
                _visitOfReports = visit;
            }

            long crash = ((long)(message ?? "").GetHashCode() << 32) | (uint)(stackTrace ?? "").GetHashCode();
            if (_reportTimes.TryGetValue(crash, out TimeSpan reported) && _clock.Elapsed - reported < RepeatInterval) {
                return;
            }

            HealthCheckCountlyService healthCheck = Log.HealthCheck;
            healthCheck?.StopRecordingForCrash();
            try {
                if (RecordCrash(message, stackTrace, null, true, visit)) {
                    RememberCrash(crash);
                    if (isCounted) {
                        HealthCheckCountlyService.IncrementAutomaticCrashCount();
                    }
                }
            } finally {
                healthCheck?.ResumeRecordingAfterCrash();
            }
        }

        /// <summary>
        /// Remembers when a crash was reported. An app can throw exceptions with a new message each time, so all are
        /// forgotten once there are MaxRememberedCrashes of them.
        /// </summary>
        /// <param name="crash">the hash of the message and the stack trace</param>
        private void RememberCrash(long crash)
        {
            if (_reportTimes.Count >= MaxRememberedCrashes) {
                _reportTimes.Clear();
            }
            _reportTimes[crash] = _clock.Elapsed;
        }

        /// <summary>
        /// Queues a crash report, while crashes have consent.
        /// </summary>
        /// <param name="visit">the visit in which the crash happened. When its data was deleted since then, the crash is too</param>
        /// <returns>whether the report was queued</returns>
        private bool RecordCrash(string message, string stackTrace, IDictionary<string, object> segments, bool nonfatal, int visit)
        {
            lock (LockObj) {
                Log.Info($"[CrashReportsCountlyService] SendCrashReportAsync, message: [{message}], stackTrace: [{stackTrace}]");

                if (visit != _consentService.Visit) {
                    Log.Debug("[CrashReportsCountlyService] SendCrashReportAsync, the user has refused the consent or left since the crash, ignoring it.");
                    return false;
                }

                if (IgnoreWhileTrackingIsOff("SendCrashReportAsync", Consents.Crashes) || !_consentService.CheckConsentInternal(Consents.Crashes)) {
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
                CountlyExceptionDetailModel model = ExceptionDetailModel(message, ManipulateStackTrace(error), nonfatal, segmentation);
                _ = SendCrashReportInternal(model);
                return true;
            }
        }

        internal async Task SendCrashReportInternal(CountlyExceptionDetailModel model)
        {
            Log.Debug($"[CrashReportsCountlyService] SendCrashReportInternal, model: [{model}]");

            Dictionary<string, object> requestParams = new Dictionary<string, object>
            {
                {
                    "crash", JsonConvert.SerializeObject(model, Formatting.Indented,
                    new JsonSerializerSettings { NullValueHandling = NullValueHandling.Ignore })
                }
            };

            _requestCountlyHelper.AddToRequestQueue(requestParams);
            ClearBreadcrumbs();
            await _requestCountlyHelper.ProcessQueue();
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

            lock (LockObj) {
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
