using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using Plugins.CountlySDK;
using Plugins.CountlySDK.Models;
using UnityEngine;
using UnityEngine.TestTools;

/// <summary>
/// Starts the new version of the SDK with the data that LastReleaseTests left on the device, now with a server.
/// </summary>
public class UpdateTests
{
    /// <summary>
    /// The user keeps the device ID, and everything the last release recorded arrives once and in order, before the new
    /// session.
    /// </summary>
    [UnityTest]
    public IEnumerator DataOfTheLastRelease_ArrivesOnce()
    {
        string deviceId = File.ReadAllText(Path.Combine(Application.persistentDataPath, "device_id.txt"));
        using (TestServer server = new TestServer()) {
            Countly.Instance.Init(new CountlyConfiguration("update_test", server.Url).SetEventQueueSizeToSend(1));
            Assert.AreEqual(deviceId, Countly.Instance.Device.DeviceId);
            _ = Countly.Instance.Events.RecordEventAsync("event4", new Dictionary<string, object> { { "number", 4 } });

            float end = Time.realtimeSinceStartup + 30;
            while (Time.realtimeSinceStartup < end && !server.Values("events").Any(events => events.Contains("event4"))) {
                yield return null;
            }
            CollectionAssert.AreEqual(new[] { "event1 1", "event2 2", "event3 3", "event4 4" }, EventsWithTheirNumber(server.Values("events")));
            Assert.AreEqual(2, server.Values("begin_session").Count, "a session of each version");
            StringAssert.Contains("\"level\":7", server.Values("user_details").Single());
            StringAssert.Contains("crash of the last release", server.Values("crash").Single());
            CollectionAssert.AreEqual(new[] { deviceId }, server.Values("device_id").Distinct());
        }
    }

    /// <summary>
    /// The names of the events in the requests, each with the number in its segmentation. A version can write the JSON
    /// with or without spaces.
    /// </summary>
    private static IEnumerable<string> EventsWithTheirNumber(IEnumerable<string> requests)
    {
        return Regex.Matches(string.Concat(requests), "\"key\":\\s*\"(event\\d)\".*?\"number\":\\s*(\\d)", RegexOptions.Singleline).Cast<Match>()
            .Select(match => match.Groups[1].Value + " " + match.Groups[2].Value);
    }
}
