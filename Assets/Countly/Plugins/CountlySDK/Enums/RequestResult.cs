namespace Plugins.CountlySDK.Enums
{
    /// <summary>
    /// How a request ended whose answer the app waits for.
    /// </summary>
    public enum RequestResult
    {
        /// <summary>The server answered as expected.</summary>
        Success,

        /// <summary>The server could not be reached.</summary>
        NetworkIssue,

        /// <summary>Everything else, for example when the server refused the request, or when the SDK could not send it.</summary>
        Error
    }
}
