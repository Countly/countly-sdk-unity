using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Plugins.CountlySDK.Enums;
using Plugins.CountlySDK.Models;

namespace Plugins.CountlySDK.Services
{
    public abstract class AbstractBaseService
    {
        internal object LockObj { get; set; }
        internal List<AbstractBaseService> Listeners { get; set; }
        protected CountlyLogHelper Log { get; private set; }
        protected readonly CountlyConfiguration _configuration;
        protected readonly ConsentCountlyService _consentService;

        protected AbstractBaseService(CountlyConfiguration configuration, CountlyLogHelper logHelper, ConsentCountlyService consentService)
        {
            Log = logHelper;
            _configuration = configuration;
            _consentService = consentService;
        }

        /// <summary>
        /// Ignores a call that would record something while the SDK behavior settings turn tracking off. A call with consent is
        /// logged, and counted for the health check.
        /// </summary>
        /// <param name="call">name of the call, for the log</param>
        /// <param name="consent">the consent that the call needs</param>
        /// <returns>whether the call has to be ignored</returns>
        internal bool IgnoreWhileTrackingIsOff(string call, Consents consent)
        {
            if (_configuration.BehaviorSettings.Tracking != false) {
                return false;
            }

            if (_consentService.IsConsentGiven(consent)) {
                Log.Warning($"[{GetType().Name}] {call}, the server's settings turn tracking off, ignoring the call.");
                Log.RecordLogCode("w505");
            }
            return true;
        }

        protected IDictionary<string, object> RemoveSegmentInvalidDataTypes(IDictionary<string, object> segments, ICollection<string> reservedKeys = null)
        {
            if (segments == null || segments.Count == 0) {
                return segments;
            }

            // Work on a copy so the caller-supplied dictionary is never mutated in place.
            segments = new Dictionary<string, object>(segments);

            string moduleName = GetType().Name;
            int i = 0;
            List<string> toRemove = new List<string>();
            foreach (KeyValuePair<string, object> item in segments) {
                // Reserved (SDK-injected) keys do not count toward the cap and are never dropped by it.
                if ((reservedKeys == null || !reservedKeys.Contains(item.Key)) && ++i > _configuration.GetMaxSegmentationValues()) {
                    toRemove.Add(item.Key);
                    continue;
                }

                Type type = item.Value?.GetType();
                bool isValidDataType = item.Value != null
                    && (type == typeof(int)
                    || type == typeof(bool)
                    || type == typeof(float)
                    || type == typeof(double)
                    || type == typeof(string)
                    || type == typeof(long)
                    || (type.IsArray && IsValidElementType(type.GetElementType()))
                    || (IsListType(type) && IsValidElementType(type.GetGenericArguments()[0])));

                if (!isValidDataType) {
                    toRemove.Add(item.Key);
                    Log.Warning($"[{moduleName}][RemoveSegmentInvalidDataTypes]: In provided segmentation, value: [{item.Value}], for key: [{item.Key}], is not an allowed data type. Will be removed.");
                }
            }

            foreach (string k in toRemove) {
                segments.Remove(k);
            }

            return segments;
        }

        private bool IsValidElementType(Type type)
        {
            return type == typeof(int)
                || type == typeof(bool)
                || type == typeof(float)
                || type == typeof(double)
                || type == typeof(string)
                || type == typeof(long);
        }

        private bool IsValidDataType(object value)
        {
            if (value == null) {
                return false;
            }

            Type type = value.GetType();

            return type == typeof(int)
                || type == typeof(bool)
                || type == typeof(float)
                || type == typeof(double)
                || type == typeof(string)
                || type == typeof(long)
                || (type.IsArray && IsValidElementType(type.GetElementType()))
                || (IsListType(type) && IsValidElementType(type.GetGenericArguments()[0]));
        }

        private bool IsListType(Type type)
        {
            return type.IsGenericType && type.GetGenericTypeDefinition() == typeof(List<>);
        }

        protected string TrimKey(string k)
        {
            if (k.Length > _configuration.GetMaxKeyLength()) {
                Log.Warning($"[{GetType().Name}][TrimKey]: Max allowed key length is {_configuration.GetMaxKeyLength()}. Key: [{k}] will be truncated.");
                k = k.Substring(0, _configuration.GetMaxKeyLength());
            }

            return k;
        }

        protected string[] TrimValues(string[] values)
        {
            for (int i = 0; i < values.Length; ++i) {
                if (values[i].Length > _configuration.GetMaxValueSize()) {
                    Log.Warning($"[{GetType().Name}][TrimValues]: Max allowed value length is {_configuration.GetMaxValueSize()}. Value: [{values[i]}] will be truncated.");
                    values[i] = values[i].Substring(0, _configuration.GetMaxValueSize());
                }
            }

            return values;
        }

        protected string TrimValue(string fieldName, string v)
        {
            if (v != null && v.Length > _configuration.GetMaxValueSize()) {
                Log.Warning($"[{GetType().Name}][TrimValue]: Max allowed length for [{fieldName}] is {_configuration.GetMaxValueSize()}. Value: [{v}] will be truncated.");
                v = v.Substring(0, _configuration.GetMaxValueSize());
            }

            return v;
        }

        /// <summary>
        /// Cuts the picture URL of the user to its length limit, which is another one than that of the other values.
        /// </summary>
        /// <param name="url">URL of the picture, or null</param>
        /// <returns>the URL that fits the limit</returns>
        internal string TrimPictureUrl(string url)
        {
            if (url != null && url.Length > _configuration.MaxValueSizePicture) {
                Log.Warning($"[{GetType().Name}][TrimPictureUrl]: Max allowed length of the picture URL is {_configuration.MaxValueSizePicture}. It will be truncated.");
                url = url.Substring(0, _configuration.MaxValueSizePicture);
            }

            return url;
        }

        protected IDictionary<string, object> FixSegmentKeysAndValues(IDictionary<string, object> segments)
        {
            return FixSegmentKeysAndValues(segments, null, false);
        }

        /// <summary>
        /// Cuts the keys and the texts of a segmentation to their length limits.
        /// </summary>
        /// <param name="segments">the segmentation, which is not changed</param>
        /// <param name="reservedKeys">keys of the SDK itself, which are not cut, as the server needs them</param>
        /// <param name="keepsReservedValues">true when the SDK gives the values of these keys too, so that they are not cut either</param>
        internal IDictionary<string, object> FixSegmentKeysAndValues(IDictionary<string, object> segments, ICollection<string> reservedKeys, bool keepsReservedValues)
        {
            if (segments == null || segments.Count == 0) {
                return segments;
            }

            IDictionary<string, object> segmentation = new Dictionary<string, object>();
            foreach (KeyValuePair<string, object> item in segments) {
                string k = item.Key;
                object v = item.Value;

                if (k == null || k.Length == 0) {
                    Log.Warning($"[{GetType().Name}][FixSegmentKeysAndValues]: Provided key is {(k == null ? "null" : "empty")}, will be skipped.");
                    continue;
                }
                if (v == null) {
                    Log.Warning($"[{GetType().Name}][FixSegmentKeysAndValues]: Provided value for '[{k}]' is null, will be skipped.");
                    continue;
                }
                if (!IsFinite(v)) {
                    Log.Warning($"[{GetType().Name}][FixSegmentKeysAndValues]: Provided value for '[{k}]' is or has NaN or infinity, will be skipped.");
                    continue;
                }

                bool isReserved = reservedKeys != null && reservedKeys.Contains(k);
                if (!isReserved) {
                    k = TrimKey(k);
                }

                if (v.GetType() == typeof(string) && !(isReserved && keepsReservedValues)) {
                    v = TrimValue(k, (string)v);
                }

                if (segmentation.ContainsKey(k)) {
                    Log.Warning($"[{GetType().Name}][FixSegmentKeysAndValues]: More than one key is [{k}] after the cut to the key length limit, the last value stays.");
                }

                segmentation[k] = v;
            }

            return segmentation;
        }

        /// <summary>
        /// Tells whether the server can read the numbers of a value: JSON has no NaN and no infinity.
        /// </summary>
        /// <param name="value">the value, also an array or a list</param>
        /// <returns>false when it is or has a number that is not finite</returns>
        protected static bool IsFinite(object value)
        {
            switch (value) {
                case double number:
                    return !double.IsNaN(number) && !double.IsInfinity(number);
                case float number:
                    return !float.IsNaN(number) && !float.IsInfinity(number);
                case IEnumerable<double> numbers:
                    return numbers.All(number => IsFinite(number));
                case IEnumerable<float> numbers:
                    return numbers.All(number => IsFinite(number));
                default:
                    return true;
            }
        }

        protected void LogSegmentation(Dictionary<string, object> data, string prefix)
        {
            if (data != null && data.Count > 0) {
                StringBuilder validEntries = new StringBuilder();
                StringBuilder invalidEntries = new StringBuilder();

                foreach (var kvp in data) {
                    string valueType = kvp.Value?.GetType().ToString() ?? "null";
                    string valueStr = kvp.Value?.ToString() ?? "null";

                    if (IsValidDataType(kvp.Value)) {
                        if (kvp.Value is Array array) {
                            valueStr = "{" + string.Join(", ", array.Cast<object>()) + "}";
                        } else if (IsListType(kvp.Value.GetType())) {
                            var list = kvp.Value as System.Collections.IEnumerable;
                            valueStr = "{" + string.Join(", ", list.Cast<object>()) + "}";
                        }

                        validEntries.AppendLine($"Key: {kvp.Key}, Value: {valueStr}, Type: {valueType}");
                    } else {
                        invalidEntries.AppendLine($"Key: {kvp.Key}, Value: {valueStr}, Type: {valueType}");
                    }
                }

                if (validEntries.Length > 0) {
                    Log.Info($"{prefix} Valid Entries:\n{validEntries}");
                }

                if (invalidEntries.Length > 0) {
                    Log.Warning($"{prefix} Invalid Entries (skipped):\n{invalidEntries}");
                }
            } else {
                Log.Info($"{prefix} No values provided");
            }
        }

        internal virtual void OnInitializationCompleted() { }

        /// <summary>
        /// Called before a device ID change without merge, while requests still belong to the leaving user.
        /// </summary>
        internal virtual void DeviceIdWillChange() { }
        internal virtual void DeviceIdChanged(string deviceId, bool merged) { }

        /// <summary>
        /// Called before consents change, while the old values still apply.
        /// </summary>
        internal virtual void ConsentWillChange(List<Consents> updatedConsents, bool newConsentValue) { }
        internal virtual void ConsentChanged(List<Consents> updatedConsents, bool newConsentValue, ConsentChangedAction action) { }

        /// <summary>
        /// Called when what was recorded before the user decided about the consent is deleted, and when a user refuses or leaves.
        /// The feature drops what it still holds of the user. Used with the temporary consent mode only.
        /// </summary>
        internal virtual void ForgetUser() { }
    }

    internal enum ConsentChangedAction
    {
        Initialization,
        ConsentUpdated,
        DeviceIDChangedNotMerged,
    }
}
