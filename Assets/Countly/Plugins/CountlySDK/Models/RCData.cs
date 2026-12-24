using Newtonsoft.Json.Linq;

namespace Plugins.CountlySDK.Models
{
    /// <summary>
    /// A remote config value.
    /// </summary>
    public class RCData
    {
        private readonly object _value;

        /// <summary>
        /// The value: a string, long, double or bool, or a copy as JObject or JArray for a value with parts. Null when there is no
        /// value for the key.
        /// </summary>
        public object Value { get { return _value is JToken parts ? parts.DeepClone() : _value; } }

        /// <summary>
        /// False when the value can belong to an earlier user. This happens only with "EnableRemoteConfigValueCaching", between a
        /// change of the device ID and the next download.
        /// </summary>
        public bool IsCurrentUsersData { get; }

        internal RCData(object value, bool isCurrentUsersData)
        {
            _value = value is JValue json ? json.Value : value;
            IsCurrentUsersData = isCurrentUsersData;
        }
    }
}
