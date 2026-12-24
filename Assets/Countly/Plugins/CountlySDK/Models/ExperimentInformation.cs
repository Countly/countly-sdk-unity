using System.Collections.Generic;

namespace Plugins.CountlySDK.Models
{
    /// <summary>
    /// An A/B test that runs on the server.
    /// </summary>
    public class ExperimentInformation
    {
        /// <summary>
        /// ID of the A/B test.
        /// </summary>
        public string ExperimentID { get; internal set; }

        /// <summary>
        /// Name of the A/B test.
        /// </summary>
        public string ExperimentName { get; internal set; }

        /// <summary>
        /// Description of the A/B test.
        /// </summary>
        public string ExperimentDescription { get; internal set; }

        /// <summary>
        /// Name of the variant the user has, or null when the user does not take part.
        /// </summary>
        public string CurrentVariant { get; internal set; }

        /// <summary>
        /// The variants by their names, each with the remote config values it sets.
        /// </summary>
        public Dictionary<string, Dictionary<string, object>> Variants { get; internal set; }
    }
}
