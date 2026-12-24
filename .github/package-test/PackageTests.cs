using System.Collections;
using System.Collections.Generic;
using System.Linq;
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
        using (TestServer server = new TestServer()) {
            Countly.Instance.Init(new CountlyConfiguration("package_test", server.Url).SetDeviceId("package_test").SetEventQueueSizeToSend(1));
            Assert.IsTrue(Countly.Instance.IsSDKInitialized);
            _ = Countly.Instance.Events.RecordEventAsync("package_event");

            float end = Time.realtimeSinceStartup + 30;
            while (Time.realtimeSinceStartup < end && !server.Values("events").Any(events => events.Contains("package_event"))) {
                yield return null;
            }
            Assert.AreEqual(1, server.Values("begin_session").Count);
            Assert.AreEqual(1, server.Values("events").Count(events => events.Contains("package_event")));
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
}
