using System;
using System.Collections.Generic;
using System.Globalization;
using Newtonsoft.Json;

namespace Plugins.CountlySDK.Models
{
    internal class TimeMetricModel
    {
        [JsonProperty("timestamp")]
        public long Timestamp { get; set; }
        [JsonProperty("hour")]
        public int Hour { get; set; }
        [JsonProperty("dow")]
        public int DayOfWeek { get; set; }
        [JsonProperty("tz")]
        public string Timezone { get; set; }

        // A clock that goes back by more than this was set back, by less it was only corrected
        private const long ClockSetBackMs = 1000;
        private static readonly object _timestampLock = new object();
        private static long _lastClockMs;
        private static long _lastTimestamp;

        static TimeMetricModel() { }
        private TimeMetricModel() { }

        internal static Dictionary<string, object> GetTimeMetricModel()
        {
            TimeMetricModel model = TimeMetricModel.GetTimeZoneInfoForRequest();
            return new Dictionary<string, object>
            {
                {"timestamp", model.Timestamp },
                {"hour", model.Hour },
                {"dow", model.DayOfWeek },
                {"tz", model.Timezone },
            };
        }

        /// <summary>
        /// Gives every request and event its own millisecond, in the order of the calls. Many calls in one millisecond run ahead
        /// of the clock, until it passes them.
        /// </summary>
        /// <param name="clockMs">time of the device clock as a Unix timestamp in milliseconds</param>
        internal static long GetUniqueMilliSecTimeStamp(long clockMs)
        {
            lock (_timestampLock) {
                bool clockWasSetBack = _lastClockMs - clockMs > ClockSetBackMs;
                _lastTimestamp = clockWasSetBack ? clockMs : Math.Max(clockMs, _lastTimestamp + 1);
                _lastClockMs = clockMs;
                return _lastTimestamp;
            }
        }

        internal static TimeMetricModel GetTimeZoneInfoForRequest()
        {
            DateTime currentDateTime = DateTime.Now;
            TimeMetricModel model =
                new TimeMetricModel {
                    Hour = currentDateTime.TimeOfDay.Hours,
                    DayOfWeek = (int)currentDateTime.DayOfWeek,
                    Timezone = TimeZone.CurrentTimeZone.GetUtcOffset(currentDateTime).TotalMinutes.ToString(CultureInfo.InvariantCulture)
                };

            model.Timestamp = GetUniqueMilliSecTimeStamp(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
            return model;
        }
    }
}
