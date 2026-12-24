using System.Collections;
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using Plugins.CountlySDK;
using Plugins.CountlySDK.Models;
using UnityEngine;
using UnityEngine.TestTools;

/// <summary>
/// Uses the last release of the SDK while no server can be reached, so that everything stays on the device. UpdateTests
/// then finds it there. Both use only what the public API of both versions has.
/// </summary>
public class LastReleaseTests
{
    /// <summary>
    /// Records a session, events, a user property and a crash, and notes the device ID that the SDK made up.
    /// </summary>
    [UnityTest]
    public IEnumerator Offline_RecordsEverything()
    {
        Countly.Instance.Init(new CountlyConfiguration("update_test", "http://127.0.0.1:1/"));
        Assert.IsTrue(Countly.Instance.IsSDKInitialized);
        RecordEvent(1);
        RecordEvent(2);
        Countly.Instance.UserProfile.SetProperty("level", 7);
        Countly.Instance.UserProfile.Save();
        _ = Countly.Instance.CrashReports.SendCrashReportAsync("crash of the last release", "stack trace");
        RecordEvent(3);
        yield return new WaitForSecondsRealtime(3);

        File.WriteAllText(Path.Combine(Application.persistentDataPath, "device_id.txt"), Countly.Instance.Device.DeviceId);
        PlayerPrefs.Save();
    }

    private static void RecordEvent(int number)
    {
        _ = Countly.Instance.Events.RecordEventAsync("event" + number, new Dictionary<string, object> { { "number", number } });
    }
}
