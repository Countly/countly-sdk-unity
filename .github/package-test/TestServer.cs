using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;
using UnityEngine;

/// <summary>
/// A local server that accepts every request the way a Countly server does, and keeps the parameters of each one.
/// </summary>
internal sealed class TestServer : IDisposable
{
    internal readonly string Url;
    internal readonly List<Dictionary<string, string>> Requests = new List<Dictionary<string, string>>();
    private readonly HttpListener _listener = new HttpListener();
    private bool _stopped;

    /// <summary>
    /// Starts on a local port that no other program uses.
    /// </summary>
    internal TestServer()
    {
        TcpListener finder = new TcpListener(IPAddress.Loopback, 0);
        finder.Start();
        Url = "http://127.0.0.1:" + ((IPEndPoint)finder.LocalEndpoint).Port + "/";
        finder.Stop();
        _listener.Prefixes.Add(Url);
        _listener.Start();
        _ = Answer();
    }

    /// <summary>
    /// The values of a parameter in all requests that have it, in the order the requests came.
    /// </summary>
    internal List<string> Values(string parameter)
    {
        return Requests.Where(request => request.ContainsKey(parameter)).Select(request => request[parameter]).ToList();
    }

    /// <summary>
    /// Stops the server.
    /// </summary>
    public void Dispose()
    {
        _stopped = true;
        _listener.Close();
    }

    /// <summary>
    /// Answers on the main thread, one request after the other, until the server stops.
    /// </summary>
    private async Task Answer()
    {
        try {
            while (true) {
                HttpListenerContext context = await _listener.GetContextAsync();
                using (StreamReader body = new StreamReader(context.Request.InputStream)) {
                    Dictionary<string, string> parameters = new Dictionary<string, string>();
                    foreach (string[] field in (await body.ReadToEndAsync()).Split('&').Select(field => field.Split('='))) {
                        parameters[field[0]] = Uri.UnescapeDataString(field.Last());
                    }
                    Requests.Add(parameters);
                }
                context.Response.Close(Encoding.UTF8.GetBytes("{\"result\":\"Success\"}"), false);
            }
        } catch (Exception ex) {
            // Stopping the server ends the wait for the next request with an exception too.
            if (!_stopped) {
                Debug.LogException(ex);
            }
        }
    }
}
