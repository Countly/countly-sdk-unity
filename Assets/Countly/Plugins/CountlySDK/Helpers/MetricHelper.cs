using System.Collections.Generic;
using Newtonsoft.Json;
using UnityEngine;

namespace Plugins.CountlySDK.Helpers
{
    public class MetricHelper
    {
        /// <summary>
        /// The languages Unity reports and their codes, which the server compares with the languages of a translation. They
        /// are listed by name, as newer Unity versions know more languages, and have two names for Hungarian.
        /// </summary>
        private static readonly Dictionary<string, string> LanguageCodes = new Dictionary<string, string>
        {
            { "Afrikaans", "af" }, { "Arabic", "ar" }, { "Basque", "eu" }, { "Belarusian", "be" }, { "Bulgarian", "bg" },
            { "Catalan", "ca" }, { "Chinese", "zh_Hans" }, { "ChineseSimplified", "zh_Hans" }, { "ChineseTraditional", "zh_Hant" },
            { "Czech", "cs" }, { "Danish", "da" }, { "Dutch", "nl" }, { "English", "en" }, { "Estonian", "et" },
            { "Faroese", "fo" }, { "Finnish", "fi" }, { "French", "fr" }, { "German", "de" }, { "Greek", "el" },
            { "Hebrew", "he" }, { "Hindi", "hi" }, { "Hugarian", "hu" }, { "Hungarian", "hu" }, { "Icelandic", "is" },
            { "Indonesian", "id" }, { "Italian", "it" }, { "Japanese", "ja" }, { "Korean", "ko" }, { "Latvian", "lv" },
            { "Lithuanian", "lt" }, { "Norwegian", "nb" }, { "Polish", "pl" }, { "Portuguese", "pt" }, { "Romanian", "ro" },
            { "Russian", "ru" }, { "SerboCroatian", "sh" }, { "Slovak", "sk" }, { "Slovenian", "sl" }, { "Spanish", "es" },
            { "Swedish", "sv" }, { "Thai", "th" }, { "Turkish", "tr" }, { "Ukrainian", "uk" }, { "Vietnamese", "vi" }
        };

        internal Dictionary<string, string> overridenMetrics;
        readonly string unityPlatform;

        public MetricHelper() : this(null)
        {

        }

        public MetricHelper(Dictionary<string, string> overridenMetrics)
        {
            string platform = Application.platform.ToString().ToLower();
            unityPlatform = (Application.platform == RuntimePlatform.IPhonePlayer) ? "iOS" : platform;

            this.overridenMetrics = overridenMetrics;
        }

        public string OS
        {
            get {
                if (overridenMetrics != null && overridenMetrics.ContainsKey("_os")) {
                    return overridenMetrics["_os"];
                }
                return unityPlatform;
            }
        }

        public string OSVersion
        {
            get {
                if (overridenMetrics != null && overridenMetrics.ContainsKey("_os_version")) {
                    return overridenMetrics["_os_version"];
                }
                return SystemInfo.operatingSystem;
            }
        }

        public string Device
        {
            get {
                if (overridenMetrics != null && overridenMetrics.ContainsKey("_device")) {
                    return overridenMetrics["_device"];
                }
                return SystemInfo.deviceModel;
            }
        }

        public string Resolution
        {
            get {
                if (overridenMetrics != null && overridenMetrics.ContainsKey("_resolution")) {
                    return overridenMetrics["_resolution"];
                }
                return Screen.currentResolution.ToString();
            }
        }

        public string AppVersion
        {
            get {
                if (overridenMetrics != null && overridenMetrics.ContainsKey("_app_version")) {
                    return overridenMetrics["_app_version"];
                }
                return Application.version;
            }
        }

        public string Density
        {
            get {
                if (overridenMetrics != null && overridenMetrics.ContainsKey("_density")) {
                    return overridenMetrics["_density"];
                }
                return Screen.dpi.ToString();
            }
        }

        public string Locale
        {
            get {
                if (overridenMetrics != null && overridenMetrics.ContainsKey("_locale")) {
                    return overridenMetrics["_locale"];
                }
                return LanguageCode(Application.systemLanguage);
            }
        }

        /// <summary>
        /// The code of a language Unity reports, for example "de" for German.
        /// </summary>
        /// <param name="language">language of the device</param>
        /// <returns>the code, or the name Unity has for it when there is no code, such as "Unknown"</returns>
        internal static string LanguageCode(SystemLanguage language)
        {
            return LanguageCodes.TryGetValue(language.ToString(), out string code) ? code : language.ToString();
        }

        public string UnityVersion
        {
            get {
                if (overridenMetrics != null && overridenMetrics.ContainsKey("_unity_version")) {
                    return overridenMetrics["_unity_version"];
                }
                return Application.unityVersion.ToString();
            }
        }

        /// <summary>
        /// Generates a JSON representation of device and application metrics, combining default and overridden metrics.
        /// </summary>
        public string buildMetricJSON()
        {
            return BuildMetricJSON(new Dictionary<string, string>());
        }

        /// <summary>
        /// Generates the JSON of the metrics for one request.
        /// </summary>
        /// <param name="requestMetrics">the values that win over the default and the overridden metrics</param>
        /// <returns>the JSON of all metrics</returns>
        internal string BuildMetricJSON(Dictionary<string, string> requestMetrics)
        {
            Dictionary<string, string> metrics = new Dictionary<string, string>
            {
                { "_os", OS },
                { "_os_version", OSVersion},
                { "_device", Device},
                { "_resolution", Resolution},
                { "_app_version", AppVersion},
                { "_density", Density},
                { "_locale", Locale},
                { "_unity_version", UnityVersion}
            };

            if (overridenMetrics != null) {
                foreach (KeyValuePair<string, string> kvp in overridenMetrics) {
                    if (!metrics.ContainsKey(kvp.Key)) {
                        metrics[kvp.Key] = kvp.Value;
                    }
                }
            }

            foreach (KeyValuePair<string, string> metric in requestMetrics) {
                metrics[metric.Key] = metric.Value;
            }

            return JsonConvert.SerializeObject(metrics, Formatting.Indented,
                new JsonSerializerSettings { NullValueHandling = NullValueHandling.Ignore });
        }
    }
}

