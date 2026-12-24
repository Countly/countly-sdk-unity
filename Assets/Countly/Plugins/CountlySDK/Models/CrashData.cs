using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Plugins.CountlySDK.Models
{
    /// <summary>
    /// Looks at a crash before its report is sent, and can change it.
    /// </summary>
    /// <param name="crash">the data of the crash, which can be changed in place</param>
    /// <returns>true to drop the crash, false to send its report</returns>
    public delegate bool GlobalCrashFilterCallback(CrashData crash);

    /// <summary>
    /// The data of a crash report. A crash filter can change it. A property that is set to null keeps its value.
    /// </summary>
    public class CrashData
    {
        private string _description;
        private string _stackTrace;
        private Dictionary<string, object> _crashSegmentation;
        private List<string> _breadcrumbs;
        private Dictionary<string, object> _crashMetrics;
        private readonly string[] _originalFields;

        internal CrashData(string description, string stackTrace, Dictionary<string, object> crashSegmentation, List<string> breadcrumbs, Dictionary<string, object> crashMetrics, bool fatal)
        {
            _description = description;
            _stackTrace = stackTrace;
            _crashSegmentation = crashSegmentation;
            _breadcrumbs = breadcrumbs;
            _crashMetrics = crashMetrics;
            Fatal = fatal;
            _originalFields = Fields();
        }

        /// <summary>
        /// The title of the crash, usually the message of the exception.
        /// </summary>
        public string Description { get { return _description; } set { _description = value ?? _description; } }

        /// <summary>
        /// The stack trace, with a line break between two lines. Empty when there is none: the report has the description in its
        /// place then.
        /// </summary>
        public string StackTrace { get { return _stackTrace; } set { _stackTrace = value ?? _stackTrace; } }

        /// <summary>
        /// The segmentation that the app gave with the crash.
        /// </summary>
        public Dictionary<string, object> CrashSegmentation { get { return _crashSegmentation; } set { _crashSegmentation = value ?? _crashSegmentation; } }

        /// <summary>
        /// The breadcrumbs, the oldest first.
        /// </summary>
        public List<string> Breadcrumbs { get { return _breadcrumbs; } set { _breadcrumbs = value ?? _breadcrumbs; } }

        /// <summary>
        /// The details of the device and the app, by the names that the server uses, for example "_os_version".
        /// </summary>
        public Dictionary<string, object> CrashMetrics { get { return _crashMetrics; } set { _crashMetrics = value ?? _crashMetrics; } }

        /// <summary>
        /// Whether the crash ended the app. An exception that Unity caught is not fatal, as the app goes on after it.
        /// </summary>
        public bool Fatal { get; set; }

        /// <summary>
        /// Tells which fields are not as they were at first, with one bit for each field. The server knows the order.
        /// </summary>
        internal int ChangedFields()
        {
            string[] fields = Fields();
            return Enumerable.Range(0, fields.Length).Where(field => fields[field] != _originalFields[field]).Sum(field => 1 << field);
        }

        /// <summary>
        /// The content of the fields in the order of their bits. The sixth one is the type of the exception, which Unity does not tell.
        /// </summary>
        private string[] Fields()
        {
            return new[] { Describe(Fatal), Describe(_crashMetrics), Describe(_breadcrumbs), Describe(_crashSegmentation), _stackTrace, null, _description };
        }

        /// <summary>
        /// The content of a value as text. The order of the entries in a dictionary does not matter.
        /// </summary>
        private static string Describe(object value)
        {
            if (value is Dictionary<string, object> entries) {
                return "{" + string.Join("|", entries.OrderBy(entry => entry.Key, StringComparer.Ordinal).Select(entry => entry.Key + "=" + Describe(entry.Value))) + "}";
            }
            if (value is IEnumerable values && !(value is string)) {
                return "[" + string.Join("|", values.Cast<object>().Select(Describe)) + "]";
            }
            return value == null ? "null" : value.GetType().Name + ":" + Convert.ToString(value, CultureInfo.InvariantCulture);
        }
    }
}
