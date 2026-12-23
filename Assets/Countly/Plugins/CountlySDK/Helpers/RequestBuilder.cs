using System;
using System.Collections;
using System.Collections.Generic;
using System.Text;
using Plugins.CountlySDK;
using Plugins.CountlySDK.Models;
using UnityEngine;

internal class RequestBuilder
{
    // Uri.EscapeDataString throws for a text of 65520 characters or more
    private const int MaxEscapeLength = 30000;

    internal RequestBuilder()
    {
    }

    /// <summary>
    /// Builds request by adding Base params into supplied queryParams parameters.
    /// The data is appended in the URL.
    /// </summary>
    /// <param name="queryParams"></param>
    /// <returns></returns>
    internal CountlyRequestModel BuildRequest(IDictionary<string, object> baseParams, IDictionary<string, object> queryParams)
    {
        //Metrics added to each request
        IDictionary<string, object> requestData = baseParams;
        foreach (KeyValuePair<string, object> item in queryParams) {
            requestData.Add(item.Key, item.Value);
        }

        string data = BuildQueryString(requestData);
        CountlyRequestModel requestModel = new CountlyRequestModel(null, data);

        return requestModel;
    }

    /// <summary>
    /// Builds query string using supplied queryParams parameters.
    /// </summary>
    /// <param name="queryParams"></param>
    /// <returns></returns>
    internal string BuildQueryString(IDictionary<string, object> queryParams)
    {
        StringBuilder requestStringBuilder = new StringBuilder();

        //Query params supplied for creating request
        foreach (KeyValuePair<string, object> item in queryParams) {
            if (!string.IsNullOrEmpty(item.Key) && item.Value != null) {
                string key = Uri.EscapeDataString(item.Key);
                string value = Escape(Convert.ToString(item.Value));
                requestStringBuilder.AppendFormat(requestStringBuilder.Length == 0 ? "{0}={1}" : "&{0}={1}", key, value);
            }
        }

        return requestStringBuilder.ToString();
    }

    /// <summary>
    /// Escapes a text of any length. Half of a character that consists of two, for example of an emoji that was cut at a length
    /// limit, has no encoding and is replaced.
    /// </summary>
    /// <param name="text"></param>
    /// <returns></returns>
    private static string Escape(string text)
    {
        text = Encoding.UTF8.GetString(Encoding.UTF8.GetBytes(text));
        StringBuilder escaped = new StringBuilder(text.Length * 2);
        int start = 0;

        while (start < text.Length) {
            int length = Math.Min(MaxEscapeLength, text.Length - start);
            if (char.IsHighSurrogate(text[start + length - 1])) {
                length--;
            }

            escaped.Append(Uri.EscapeDataString(text.Substring(start, length)));
            start += length;
        }

        return escaped.ToString();
    }
}
