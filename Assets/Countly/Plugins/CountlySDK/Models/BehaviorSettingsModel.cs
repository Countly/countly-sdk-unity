using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Plugins.CountlySDK.Enums;

namespace Plugins.CountlySDK.Models
{
    /// <summary>
    /// The SDK behavior settings of one answer of the server. A setting is null when the answer does not have it, or has an
    /// invalid value for it. The configuration of the developer applies then.
    /// </summary>
    internal sealed class BehaviorSettingsModel
    {
        internal static readonly BehaviorSettingsModel Empty = new BehaviorSettingsModel(new JObject(), null);

        internal readonly bool? Tracking;
        internal bool? Networking { get; private set; }
        internal readonly bool? SessionTracking;
        internal readonly bool? AutomaticSessionTracking;
        internal readonly bool? ViewTracking;
        internal readonly bool? AutomaticViewTracking;
        internal readonly bool? CustomEventTracking;
        internal readonly bool? CrashTracking;
        internal readonly bool? AutomaticCrashReporting;
        internal readonly bool? LocationTracking;
        internal readonly bool? ConsentRequired;

        internal readonly int? RequestQueueSize;
        internal readonly int? EventQueueSize;
        internal readonly int? SessionUpdateInterval;
        internal readonly int? MaxKeyLength;
        internal readonly int? MaxValueSize;
        internal readonly int? MaxSegmentationValues;
        internal readonly int? MaxBreadcrumbCount;
        internal readonly int? MaxStackTraceLinesPerThread;
        internal readonly int? MaxStackTraceLineLength;

        /// <summary>
        /// Hours between two fetches of the settings.
        /// </summary>
        internal readonly int FetchInterval;

        /// <summary>
        /// Age in hours at which a request is dropped instead of sent, 0 to send every request, null when the settings do not have it.
        /// </summary>
        internal readonly int? RequestDropAge;

        /// <summary>
        /// Number of pending user property changes at which the SDK saves them.
        /// </summary>
        internal readonly int UserPropertyCacheLimit;

        /// <summary>
        /// Whether the request queue pauses after a slow answer of the server.
        /// </summary>
        internal readonly bool? BackoffMechanism;

        /// <summary>
        /// Seconds from which an answer is slow.
        /// </summary>
        internal readonly int BackoffAcceptedTimeout;

        /// <summary>
        /// The queue goes on without a pause while a larger part of it than this is full, from 0 to 1.
        /// </summary>
        internal readonly double BackoffQueueShare;

        /// <summary>
        /// The queue goes on without a pause after a request that is older than this, in hours.
        /// </summary>
        internal readonly int BackoffRequestAge;

        /// <summary>
        /// Length of the pause in seconds.
        /// </summary>
        internal readonly int BackoffDuration;

        private readonly NameFilter _events;
        private readonly NameFilter _userProperties;
        private readonly NameFilter _segmentation;
        private readonly Dictionary<string, NameFilter> _segmentationOfEvent;

        /// <summary>
        /// Reads the settings. An invalid value is ignored with a warning, and an unknown key without one, as a newer server
        /// can have more settings.
        /// </summary>
        /// <param name="settings">the "c" object of an answer</param>
        /// <param name="log">the SDK logger</param>
        internal BehaviorSettingsModel(JObject settings, CountlyLogHelper log)
        {
            Tracking = ReadSwitch(settings, "tracking", log);
            Networking = ReadSwitch(settings, "networking", log);
            SessionTracking = ReadSwitch(settings, "st", log);
            AutomaticSessionTracking = ReadSwitch(settings, "ast", log);
            ViewTracking = ReadSwitch(settings, "vt", log);
            AutomaticViewTracking = ReadSwitch(settings, "avt", log);
            CustomEventTracking = ReadSwitch(settings, "cet", log);
            CrashTracking = ReadSwitch(settings, "crt", log);
            AutomaticCrashReporting = ReadSwitch(settings, "acr", log);
            LocationTracking = ReadSwitch(settings, "lt", log);
            ConsentRequired = ReadSwitch(settings, "cr", log);

            RequestQueueSize = ReadNumber(settings, "rqs", 1, log);
            EventQueueSize = ReadNumber(settings, "eqs", 1, log);
            SessionUpdateInterval = ReadNumber(settings, "sui", 1, log);
            MaxKeyLength = ReadNumber(settings, "lkl", 1, log);
            MaxValueSize = ReadNumber(settings, "lvs", 1, log);
            MaxSegmentationValues = ReadNumber(settings, "lsv", 1, log);
            MaxBreadcrumbCount = ReadNumber(settings, "lbc", 1, log);
            MaxStackTraceLinesPerThread = ReadNumber(settings, "ltlpt", 1, log);
            MaxStackTraceLineLength = ReadNumber(settings, "ltl", 1, log);

            FetchInterval = ReadNumber(settings, "scui", 1, log) ?? 4;
            RequestDropAge = ReadNumber(settings, "dort", 0, log);
            UserPropertyCacheLimit = ReadNumber(settings, "upcl", 1, log) ?? 100;

            BackoffMechanism = ReadSwitch(settings, "bom", log);
            BackoffAcceptedTimeout = ReadNumber(settings, "bom_at", 1, log) ?? 10;
            BackoffQueueShare = ReadShare(settings, "bom_rqp", log) ?? 0.5;
            BackoffRequestAge = ReadNumber(settings, "bom_ra", 1, log) ?? 24;
            BackoffDuration = ReadNumber(settings, "bom_d", 1, log) ?? 60;

            _events = ReadFilter(settings, "eb", "ew", log);
            _userProperties = ReadFilter(settings, "upb", "upw", log);
            _segmentation = ReadFilter(settings, "sb", "sw", log);
            _segmentationOfEvent = ReadFilters(settings, "esb", false, log);
            if (_segmentationOfEvent.Count == 0) {
                _segmentationOfEvent = ReadFilters(settings, "esw", true, log);
            }
        }

        /// <summary>
        /// Reads an answer of the server: a JSON object with a numeric "v", a numeric "t" and an object "c".
        /// </summary>
        /// <param name="answer">the answer as text</param>
        /// <returns>the answer with these three keys only, or null when it is not valid</returns>
        internal static JObject ParseAnswer(string answer)
        {
            JObject json;
            try {
                // Without this, a name in a filter that looks like a date would be changed
                using (JsonTextReader reader = new JsonTextReader(new StringReader(answer ?? "")) { DateParseHandling = DateParseHandling.None }) {
                    json = JObject.Load(reader);
                }
            } catch (JsonException) {
                return null;
            }

            if (!IsNumber(json["v"]) || !IsNumber(json["t"]) || !(json["c"] is JObject)) {
                return null;
            }

            return new JObject { ["v"] = json["v"], ["t"] = json["t"], ["c"] = json["c"] };
        }

        /// <summary>
        /// Returns a copy of these settings with another value for networking.
        /// </summary>
        internal BehaviorSettingsModel WithNetworking(bool? networking)
        {
            BehaviorSettingsModel copy = (BehaviorSettingsModel)MemberwiseClone();
            copy.Networking = networking;
            return copy;
        }

        /// <summary>
        /// Whether the settings let a feature work. While tracking is off, no feature records anything. The push token and the
        /// location stay known to the SDK then, but it sends no request with them.
        /// </summary>
        /// <param name="feature">the feature, by the consent it needs</param>
        internal bool Allows(Consents feature)
        {
            switch (feature) {
                case Consents.Push:
                case Consents.RemoteConfig:
                    return true;
                case Consents.Location:
                    return LocationTracking != false;
                case Consents.Sessions:
                    return Tracking != false && SessionTracking != false;
                case Consents.Views:
                    return Tracking != false && ViewTracking != false;
                case Consents.Events:
                    return Tracking != false && CustomEventTracking != false;
                case Consents.Crashes:
                    return Tracking != false && CrashTracking != false;
                default:
                    return Tracking != false;
            }
        }

        /// <summary>
        /// Whether the filters let an event through. The events of the SDK itself always pass.
        /// </summary>
        /// <param name="key">the event key as the app gives it</param>
        internal bool AllowsEvent(string key)
        {
            return _events == null || CountlyEventModel.IsInternalEvent(key) || _events.Allows(key);
        }

        /// <summary>
        /// Whether the filters let a custom user property through.
        /// </summary>
        /// <param name="key">the name of the property as the app gives it</param>
        internal bool AllowsUserProperty(string key)
        {
            return _userProperties == null || _userProperties.Allows(key);
        }

        /// <summary>
        /// Returns the custom user properties that the filters let through.
        /// </summary>
        internal IDictionary<string, object> FilterUserProperties(IDictionary<string, object> properties)
        {
            return Filter(properties, _userProperties);
        }

        /// <summary>
        /// Returns the segmentation of an event that the filters let through. The events of the SDK itself keep all of it.
        /// </summary>
        /// <param name="key">the event key as the app gives it</param>
        /// <param name="segmentation">the segmentation, which is not changed</param>
        internal IDictionary<string, object> FilterSegmentation(string key, IDictionary<string, object> segmentation)
        {
            if (CountlyEventModel.IsInternalEvent(key)) {
                return segmentation;
            }

            _segmentationOfEvent.TryGetValue(key, out NameFilter filterOfEvent);
            return Filter(Filter(segmentation, _segmentation), filterOfEvent);
        }

        private static IDictionary<string, object> Filter(IDictionary<string, object> values, NameFilter names)
        {
            return values == null || names == null ? values : values.Where(value => names.Allows(value.Key)).ToDictionary(value => value.Key, value => value.Value);
        }

        private static bool IsNumber(JToken value)
        {
            return value != null && (value.Type == JTokenType.Integer || value.Type == JTokenType.Float);
        }

        private static bool? ReadSwitch(JObject settings, string key, CountlyLogHelper log)
        {
            JToken value = settings[key];
            if (value != null && value.Type == JTokenType.Boolean) {
                return (bool)value;
            }

            WarnIfPresent(key, value, log);
            return null;
        }

        private static int? ReadNumber(JObject settings, string key, int min, CountlyLogHelper log)
        {
            JToken value = settings[key];
            if (value is JValue json && json.Value is long number && number >= min) {
                return (int)Math.Min(number, int.MaxValue);
            }

            WarnIfPresent(key, value, log);
            return null;
        }

        /// <summary>
        /// Reads a number above 0 and up to 1.
        /// </summary>
        private static double? ReadShare(JObject settings, string key, CountlyLogHelper log)
        {
            JToken value = settings[key];
            if (IsNumber(value) && (double)value > 0 && (double)value <= 1) {
                return (double)value;
            }

            WarnIfPresent(key, value, log);
            return null;
        }

        private static HashSet<string> ReadNames(JObject settings, string key, CountlyLogHelper log)
        {
            JToken value = settings[key];
            if (value is JArray names) {
                return new HashSet<string>(names.Where(name => name.Type == JTokenType.String).SelectMany(name => Spellings((string)name)));
            }

            WarnIfPresent(key, value, log);
            return new HashSet<string>();
        }

        /// <summary>
        /// The name as the server sent it, and as the app writes it. A server before 27.0.1 sends characters such as "&amp;" and
        /// "'" as HTML entities.
        /// </summary>
        private static IEnumerable<string> Spellings(string name)
        {
            return new[] { name, WebUtility.HtmlDecode(name) }.Distinct();
        }

        /// <summary>
        /// Reads a filter. An empty list counts as missing, and the blacklist applies when both lists have names.
        /// </summary>
        /// <returns>the filter, or null when everything passes</returns>
        private static NameFilter ReadFilter(JObject settings, string blacklistKey, string whitelistKey, CountlyLogHelper log)
        {
            HashSet<string> blacklist = ReadNames(settings, blacklistKey, log);
            HashSet<string> whitelist = ReadNames(settings, whitelistKey, log);
            if (blacklist.Count > 0) {
                return new NameFilter(blacklist, false);
            }

            return whitelist.Count > 0 ? new NameFilter(whitelist, true) : null;
        }

        /// <summary>
        /// Reads the filters of single events: an object with an event key for each list of names.
        /// </summary>
        private static Dictionary<string, NameFilter> ReadFilters(JObject settings, string key, bool isWhitelist, CountlyLogHelper log)
        {
            Dictionary<string, NameFilter> filters = new Dictionary<string, NameFilter>();
            JToken value = settings[key];
            if (!(value is JObject events)) {
                WarnIfPresent(key, value, log);
                return filters;
            }

            foreach (JProperty rule in events.Properties()) {
                HashSet<string> names = ReadNames(events, rule.Name, log);
                foreach (string name in names.Count > 0 ? Spellings(rule.Name) : new string[0]) {
                    filters[name] = new NameFilter(names, isWhitelist);
                }
            }

            return filters;
        }

        private static void WarnIfPresent(string key, JToken value, CountlyLogHelper log)
        {
            if (value != null) {
                log?.Warning($"[BehaviorSettingsModel] WarnIfPresent, the setting [{key}] has an invalid value and is ignored: [{value.ToString(Formatting.None)}]");
                log?.RecordLogCode("w121");
            }
        }

        /// <summary>
        /// A blacklist or a whitelist of names, which match only exactly.
        /// </summary>
        private sealed class NameFilter
        {
            private readonly HashSet<string> _names;
            private readonly bool _isWhitelist;

            internal NameFilter(HashSet<string> names, bool isWhitelist)
            {
                _names = names;
                _isWhitelist = isWhitelist;
            }

            internal bool Allows(string name)
            {
                return _names.Contains(name) == _isWhitelist;
            }
        }
    }
}
