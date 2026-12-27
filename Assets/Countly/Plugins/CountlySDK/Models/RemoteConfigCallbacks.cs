using System.Collections.Generic;
using Plugins.CountlySDK.Enums;

namespace Plugins.CountlySDK.Models
{
    /// <summary>
    /// Gets the result of a remote config download, on the main thread.
    /// </summary>
    /// <param name="requestResult">how the download ended</param>
    /// <param name="error">why it failed, or null</param>
    /// <param name="fullValueUpdate">true when the download was for all values, false when it was for some of them</param>
    /// <param name="downloadedValues">the values of this download by their keys, empty when it failed</param>
    public delegate void RCDownloadCallback(RequestResult requestResult, string error, bool fullValueUpdate, Dictionary<string, RCData> downloadedValues);

    /// <summary>
    /// Gets the result of a request for testing A/B tests, on the main thread.
    /// </summary>
    /// <param name="requestResult">how the request ended</param>
    /// <param name="error">why it failed, or null</param>
    public delegate void RCVariantCallback(RequestResult requestResult, string error);
}
