using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using NUnit.Framework;
using Plugins.CountlySDK;
using Plugins.CountlySDK.Models;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;

/// <summary>
/// Tests the SDK that comes out of the download package, in a project with nothing else, through its public API.
/// </summary>
public class PackageTests
{
    private const string Folder = "Assets/Countly";

    /// <summary>
    /// The SDK starts from code and sends the session and an event.
    /// </summary>
    [UnityTest, Order(1)]
    public IEnumerator Init_SendsTheSessionAndAnEvent()
    {
        using (HttpListener server = new HttpListener()) {
            string url = "http://127.0.0.1:" + FreePort() + "/";
            string received = "";
            server.Prefixes.Add(url);
            server.Start();
            Answer(server, body => received += body + "\n");

            Countly.Instance.Init(new CountlyConfiguration("package_test", url).SetDeviceId("package_test").SetEventQueueSizeToSend(1));
            Assert.IsTrue(Countly.Instance.IsSDKInitialized);
            _ = Countly.Instance.Events.RecordEventAsync("package_event");

            float end = Time.realtimeSinceStartup + 30;
            while (Time.realtimeSinceStartup < end && !(received.Contains("begin_session=1") && received.Contains("package_event"))) {
                yield return null;
            }
            StringAssert.Contains("begin_session=1", received);
            StringAssert.Contains("package_event", received);
        }
    }

    /// <summary>
    /// No component of a prefab or an example scene lost its script. Unity finds a script by the ID in its .meta file, so
    /// a lost or changed .meta file shows up here.
    /// </summary>
    [UnityTest, Order(2)]
    public IEnumerator PrefabsAndScenes_HaveAllTheirScripts()
    {
        List<string> missing = new List<string>();
        string[] prefabs = Paths("t:Prefab");
        CollectionAssert.IsNotEmpty(prefabs);
        foreach (string path in prefabs) {
            missing.AddRange(MissingScripts(AssetDatabase.LoadAssetAtPath<GameObject>(path), path));
        }

        string[] scenes = Paths("t:Scene");
        CollectionAssert.IsNotEmpty(scenes);
        foreach (string path in scenes) {
            yield return EditorSceneManager.LoadSceneAsyncInPlayMode(path, new LoadSceneParameters(LoadSceneMode.Additive));
            foreach (GameObject root in SceneManager.GetSceneByPath(path).GetRootGameObjects()) {
                missing.AddRange(MissingScripts(root, path));
            }
        }
        CollectionAssert.IsEmpty(missing);
    }

    /// <summary>
    /// The paths of the assets of the package that match a search filter.
    /// </summary>
    private static string[] Paths(string filter)
    {
        return AssetDatabase.FindAssets(filter, new[] { Folder }).Select(AssetDatabase.GUIDToAssetPath).ToArray();
    }

    /// <summary>
    /// The objects under a root, active or not, that have a component without a script.
    /// </summary>
    private static IEnumerable<string> MissingScripts(GameObject root, string path)
    {
        return root.GetComponentsInChildren<Transform>(true)
            .Where(part => GameObjectUtility.GetMonoBehavioursWithMissingScriptCount(part.gameObject) > 0)
            .Select(part => path + ": " + part.name);
    }

    /// <summary>
    /// Accepts every request the way a Countly server does, until the listener closes.
    /// </summary>
    private static async void Answer(HttpListener server, Action<string> received)
    {
        try {
            while (true) {
                HttpListenerContext context = await server.GetContextAsync();
                using (StreamReader body = new StreamReader(context.Request.InputStream)) {
                    received(await body.ReadToEndAsync());
                }
                context.Response.Close(Encoding.UTF8.GetBytes("{\"result\":\"Success\"}"), false);
            }
        } catch (Exception ex) when (ex is HttpListenerException || ex is ObjectDisposedException) {
            // The test is over.
        }
    }

    /// <summary>
    /// A local port that no other program uses.
    /// </summary>
    private static int FreePort()
    {
        TcpListener finder = new TcpListener(IPAddress.Loopback, 0);
        finder.Start();
        int port = ((IPEndPoint)finder.LocalEndpoint).Port;
        finder.Stop();
        return port;
    }
}
