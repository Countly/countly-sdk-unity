using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using Plugins.CountlySDK;
using Plugins.CountlySDK.Enums;
using Plugins.CountlySDK.Helpers;
using Plugins.CountlySDK.Models;
using Plugins.CountlySDK.Services;
using UnityEngine;
using UnityEngine.TestTools;

namespace Assets.Tests.PlayModeTests
{
    /// <summary>
    /// In each request scenario the SDK queues the requests api/requests/[scenario].json records, with the values that
    /// change from run to run masked. The scenarios make the calls the other Countly SDKs make in their own request
    /// tests. Queued requests go to /i, which is the path each record carries. A record that differs is also written
    /// under artifacts/request-records/, which the test results artifact of a CI run holds. A deliberate change: run these
    /// tests with the environment variable COUNTLY_UPDATE_REQUESTS=1, or take the files from that artifact, check the
    /// difference and add a line to CHANGELOG.md.
    /// </summary>
    public class RequestScenarioTests
    {
        private const string MASK = "<masked>";
        private const int MAX_INT = 2147483647;
        private static readonly string[] MaskedParams = { "timestamp", "hour", "dow", "tz", "sdk_version", "av", "rr", "checksum", "checksum256", "session_duration" };
        private static readonly string[] JsonParams = { "events", "metrics", "user_details", "crash", "consent", "hc" };
        private static readonly string[] MaskedEventFields = { "timestamp", "hour", "dow", "id", "pvid", "cvid", "peid" };
        private static readonly string[] MaskedCrashFields = { "_error", "_run", "_os", "_os_version", "_resolution", "_density", "_locale", "_device", "_device_type", "_manufacture", "_manufacturer", "_cpu", "_opengl", "_ram_current", "_ram_total", "_disk_current", "_disk_total", "_bat", "_orientation", "_root", "_online", "_muted", "_background" };
        // a view's "segment" is the platform the SDK runs on
        private static readonly string[] MaskedViewSegments = { "segment" };

        /// <summary>
        /// Starts and ends every scenario with an SDK that has no stored data.
        /// </summary>
        [SetUp]
        [TearDown]
        public void Cleanup()
        {
            TestUtility.TestCleanup();
        }

        /// <summary>
        /// A session with an event of every segmentation value type, the user details and a session update.
        /// </summary>
        [UnityTest]
        public IEnumerator Parity()
        {
            Countly.Instance.Init(Config());
            yield return Countly.Instance.Session.BeginSessionAsync().AsCoroutine();
            yield return Countly.Instance.Events.RecordEventAsync("purchase", ParitySegmentation(), 2, 9.99, 5).AsCoroutine();
            Countly.Instance.UserProfile.SetProperties(new Dictionary<string, object> {
                { "name", "John Doe" },
                { "username", "john_d" },
                { "email", "john@example.com" },
                { "organization", "Countly" },
                { "phone", "1234567890" },
                { "picture", "https://example.com/picture.jpg" },
                { "gender", "M" },
                { "byear", 1980 },
                { "tier", "gold" },
                { "age", 30 }
            });
            Countly.Instance.UserProfile.Save();
            // a session update reports elapsed seconds, so at least one has to pass for it to be sent
            yield return new WaitForSecondsRealtime(1.1f);
            yield return Countly.Instance.Session.ExtendSessionAsync().AsCoroutine();
            yield return Countly.Instance.Session.EndSessionAsync().AsCoroutine();
            AssertRequests("parity");
        }

        /// <summary>
        /// Two views in a session, the first with segmentation.
        /// </summary>
        [UnityTest]
        public IEnumerator Views()
        {
            Countly.Instance.Init(Config());
            yield return Countly.Instance.Session.BeginSessionAsync().AsCoroutine();
            Countly.Instance.Views.StartView("Home", new Dictionary<string, object> { { "source", "scenario" } });
            Countly.Instance.Views.StopViewWithName("Home");
            Countly.Instance.Views.StartView("Settings");
            yield return Countly.Instance.Session.EndSessionAsync().AsCoroutine();
            AssertRequests("views");
        }

        /// <summary>
        /// A handled exception with a breadcrumb and segmentation.
        /// </summary>
        [UnityTest]
        public IEnumerator Crash()
        {
            Countly.Instance.Init(Config());
            Countly.Instance.CrashReports.AddBreadcrumbs("breadcrumb one");
            yield return Countly.Instance.CrashReports.SendCrashReportAsync("parity crash", "parity crash\n  at the scenario", new Dictionary<string, object> { { "tier", "gold" } }, true).AsCoroutine();
            AssertRequests("crash");
        }

        /// <summary>
        /// Consent given for sessions and events, then taken back for events.
        /// </summary>
        [UnityTest]
        public IEnumerator Consent()
        {
            Countly.Instance.Init(Config().SetRequiresConsent(true));
            Countly.Instance.Consents.GiveConsent(new[] { Consents.Sessions, Consents.Events });
            yield return Countly.Instance.Session.BeginSessionAsync().AsCoroutine();
            yield return Countly.Instance.Events.RecordEventAsync("consented").AsCoroutine();
            Countly.Instance.Events.AddEventsToRequestQueue();
            Countly.Instance.Consents.RemoveConsent(new[] { Consents.Events });
            yield return Countly.Instance.Events.RecordEventAsync("not_consented").AsCoroutine();
            yield return Countly.Instance.Session.EndSessionAsync().AsCoroutine();
            AssertRequests("consent");
        }

        /// <summary>
        /// A device ID change with merge, then one without.
        /// </summary>
        [UnityTest]
        public IEnumerator DeviceId()
        {
            Countly.Instance.Init(Config());
            yield return Countly.Instance.Session.BeginSessionAsync().AsCoroutine();
            yield return Countly.Instance.Device.ChangeDeviceIdWithMerge("parity-device-002").AsCoroutine();
            yield return Countly.Instance.Events.RecordEventAsync("after_merge").AsCoroutine();
            Countly.Instance.Events.AddEventsToRequestQueue();
            yield return Countly.Instance.Device.ChangeDeviceIdWithoutMerge("parity-device-003").AsCoroutine();
            yield return Countly.Instance.Events.RecordEventAsync("after_new_id").AsCoroutine();
            yield return Countly.Instance.Session.EndSessionAsync().AsCoroutine();
            AssertRequests("device-id");
        }

        /// <summary>
        /// A device ID change without merge while a view and a timed event run and a user property is not saved yet.
        /// </summary>
        [UnityTest]
        public IEnumerator UserChange()
        {
            Countly.Instance.Init(Config());
            yield return Countly.Instance.Session.BeginSessionAsync().AsCoroutine();
            Countly.Instance.Views.StartView("Home");
            Countly.Instance.Events.StartEvent("timed");
            Countly.Instance.Events.AddEventsToRequestQueue();
            Countly.Instance.CrashReports.AddBreadcrumbs("step of the old user");
            Countly.Instance.UserProfile.SetProperty("color", "red");
            yield return Countly.Instance.Device.ChangeDeviceIdWithoutMerge("parity-device-002").AsCoroutine();
            Countly.Instance.Events.EndEvent("timed");
            yield return Countly.Instance.Events.RecordEventAsync("of_new_user").AsCoroutine();
            Countly.Instance.UserProfile.SetProperty("size", 1);
            Countly.Instance.UserProfile.Save();
            yield return Countly.Instance.CrashReports.SendCrashReportAsync("of the new user", "of the new user\n  at the scenario", null, true).AsCoroutine();
            yield return Countly.Instance.Session.EndSessionAsync().AsCoroutine();
            AssertRequests("user-change");
        }

        /// <summary>
        /// Several changes of each user property before a save, values that cannot be sent, a save without changes, and
        /// different changes of one property.
        /// </summary>
        [Test]
        public void UserProperties()
        {
            Countly.Instance.Init(Config());
            IUserProfileModule user = Countly.Instance.UserProfile;
            user.SetProperty("plan", "free");
            user.SetProperty("plan", "pro");
            user.Increment("visits");
            user.IncrementBy("visits", 2);
            user.Multiply("factor", 2);
            user.Multiply("factor", 3);
            user.SaveMax("highest", 5);
            user.SaveMax("highest", 9);
            user.SaveMax("highest", 7);
            user.SaveMin("lowest", 5);
            user.SaveMin("lowest", 2);
            user.SaveMin("lowest", 3);
            user.SetOnce("first", "a");
            user.SetOnce("first", "b");
            user.Push("colors", "red");
            user.Push("colors", "blue");
            user.PushUnique("tags", "new");
            user.PushUnique("tags", "paid");
            user.Pull("sizes", "small");
            user.Pull("sizes", "large");
            user.SetProperty("city", "");
            user.SetProperty("nothing", null);
            user.SetProperty("broken", double.NaN);
            user.Save();
            user.Save();
            user.SetProperty("score", 1);
            user.Increment("score");
            user.SetProperty("score", 5);
            user.Save();
            AssertRequests("user-properties");
        }

        /// <summary>
        /// Two sessions, the first with one view and the second with two.
        /// </summary>
        [UnityTest]
        public IEnumerator SecondSession()
        {
            Countly.Instance.Init(Config());
            yield return Countly.Instance.Session.BeginSessionAsync().AsCoroutine();
            Countly.Instance.Views.StartView("First");
            yield return Countly.Instance.Session.EndSessionAsync().AsCoroutine();
            yield return Countly.Instance.Session.BeginSessionAsync().AsCoroutine();
            Countly.Instance.Views.StartView("Second");
            Countly.Instance.Views.StartView("Third");
            yield return Countly.Instance.Session.EndSessionAsync().AsCoroutine();
            AssertRequests("second-session");
        }

        /// <summary>
        /// Two handled exceptions, each after a breadcrumb of its own, and only the first with segmentation.
        /// </summary>
        [UnityTest]
        public IEnumerator TwoCrashes()
        {
            Countly.Instance.Init(Config());
            Countly.Instance.CrashReports.AddBreadcrumbs("step one");
            yield return Countly.Instance.CrashReports.SendCrashReportAsync("first crash", "first crash\n  at the scenario", new Dictionary<string, object> { { "tier", "gold" } }, true).AsCoroutine();
            Countly.Instance.CrashReports.AddBreadcrumbs("step two");
            yield return Countly.Instance.CrashReports.SendCrashReportAsync("second crash", "second crash\n  at the scenario", null, true).AsCoroutine();
            AssertRequests("two-crashes");
        }

        /// <summary>
        /// Calls before the consent, and a view, a timed event, a user property and a breadcrumb that are open when it is
        /// removed.
        /// </summary>
        [UnityTest]
        public IEnumerator ConsentRemoved()
        {
            Consents[] features = { Consents.Users, Consents.Events, Consents.Views, Consents.Crashes };
            Countly.Instance.Init(Config().SetRequiresConsent(true));
            Countly.Instance.CrashReports.AddBreadcrumbs("before the consent");
            Countly.Instance.UserProfile.SetProperty("early", 1);
            Countly.Instance.Views.StartView("Early");
            Countly.Instance.Events.StartEvent("early");
            Countly.Instance.Events.AddEventsToRequestQueue();
            Countly.Instance.Consents.GiveConsent(new[] { Consents.Sessions });
            Countly.Instance.Consents.GiveConsent(features);
            Countly.Instance.Events.EndEvent("early");
            yield return Countly.Instance.Session.BeginSessionAsync().AsCoroutine();
            Countly.Instance.Views.StartView("Home");
            Countly.Instance.Events.StartEvent("timed");
            Countly.Instance.CrashReports.AddBreadcrumbs("with the consent");
            Countly.Instance.Events.AddEventsToRequestQueue();
            Countly.Instance.UserProfile.SetProperty("late", 1);
            Countly.Instance.Consents.RemoveConsent(new[] { Consents.Users });
            Countly.Instance.Consents.RemoveConsent(features);
            Countly.Instance.Views.StartView("After");
            Countly.Instance.Events.EndEvent("timed");
            Countly.Instance.UserProfile.Save();
            Countly.Instance.Events.AddEventsToRequestQueue();
            Countly.Instance.Consents.GiveConsent(features);
            yield return Countly.Instance.Events.RecordEventAsync("after_all").AsCoroutine();
            Countly.Instance.Events.EndEvent("timed");
            Countly.Instance.UserProfile.Save();
            yield return Countly.Instance.CrashReports.SendCrashReportAsync("after all", "after all\n  at the scenario", null, true).AsCoroutine();
            Countly.Instance.Consents.RemoveConsent(new[] { Consents.Sessions });
            Countly.Instance.Consents.GiveConsent(new[] { Consents.Sessions });
            yield return Countly.Instance.Session.BeginSessionAsync().AsCoroutine();
            yield return Countly.Instance.Session.EndSessionAsync().AsCoroutine();
            AssertRequests("consent-removed");
        }

        /// <summary>
        /// Events with special characters, with more or longer data than the limits allow, and with values that cannot be sent.
        /// </summary>
        [UnityTest]
        public IEnumerator Limits()
        {
            Countly.Instance.Init(Config().SetMaxKeyLength(10).SetMaxValueSize(20).SetMaxSegmentationValues(5));
            EventCountlyService events = Countly.Instance.Events;
            yield return events.RecordEventAsync("special", new Dictionary<string, object> { { "quotes", "a'\"b\\c" }, { "signs", "a&b=c+d%20e" }, { "lines", "a\nb" }, { "time", "2026-01-02T03:04Z" }, { "emoji", "\U0001F600" } }).AsCoroutine();
            yield return events.RecordEventAsync("a_long_key_of_an_event", new Dictionary<string, object> { { "a_long_name_of_a_value", "a text of 20 letters and more" } }).AsCoroutine();
            yield return events.RecordEventAsync("many", new Dictionary<string, object> { { "s1", 1 }, { "s2", 2 }, { "s3", 3 }, { "s4", 4 }, { "s5", 5 }, { "s6", 6 }, { "s7", 7 } }).AsCoroutine();
            yield return events.RecordEventAsync("partly", new Dictionary<string, object> { { "good", "yes" }, { "nothing", null }, { "broken", double.NaN } }).AsCoroutine();
            yield return events.RecordEventAsync("negative", null, -2, -1.5, -3).AsCoroutine();
            yield return events.RecordEventAsync("zero", null, 0).AsCoroutine();
            yield return events.RecordEventAsync("").AsCoroutine();
            AssertRequests("limits");
        }

        /// <summary>
        /// The init config every scenario starts from: the parity app key and device ID, a server that cannot be reached so
        /// that every request stays queued, and manual sessions.
        /// </summary>
        /// <returns>the config</returns>
        private static CountlyConfiguration Config()
        {
            CountlyConfiguration config = new CountlyConfiguration("parity-app-key", "https://parity.example")
                .SetDeviceId("parity-device-001")
                .DisableHealthCheck();
            config.DisableAutomaticSessionTracking();
            return config;
        }

        /// <summary>
        /// The event segmentation of the parity scenario, with one value of every type.
        /// </summary>
        /// <returns>the segmentation</returns>
        private static Dictionary<string, object> ParitySegmentation()
        {
            return new Dictionary<string, object> {
                { "nar", "uto" },
                { "sasuke", MAX_INT },
                { "sakura", false },
                { "itachi", double.MaxValue },
                { "kakaski", double.Epsilon },
                { "hashirama", -MAX_INT },
                { "tobi", new Dictionary<string, object> { { "obito", "uchiha" }, { "zetsu", "white" } } },
                { "stringList", new List<string> { "value1", "value2", "value3" } },
                { "intList", new List<int> { 1, 2, 3 } },
                { "doubleList", new List<double> { 1.1, 2.2, 3.3 } },
                { "boolList", new List<bool> { true, false, true } },
                { "mixedList", new List<object> { "value1", 2, 3.3, true } },
                { "mapList", new List<Dictionary<string, object>> {
                    new Dictionary<string, object> { { "key1", "value1" }, { "key2", 2 } },
                    new Dictionary<string, object> { { "key1", "value2" }, { "key2", 3 } },
                    new Dictionary<string, object> { { "key1", "value3" }, { "key2", 4 } }
                } }
            };
        }

        /// <summary>
        /// Moves the recorded events into the request queue and compares the queue with the record of the scenario, or
        /// writes the record when COUNTLY_UPDATE_REQUESTS is set.
        /// </summary>
        /// <param name="name">scenario name, the record file name without .json</param>
        private static void AssertRequests(string name)
        {
            Countly.Instance.Events.AddEventsToRequestQueue();
            // The records come from the editor. A built app has the SDK name of its own platform, and a crash report of a phone
            // also has the manufacturer.
            string current = Report(Countly.Instance.RequestHelper._requestRepo.Models.ToArray()).Replace(Constants.SdkName, "csharp-unity-editor");
            current = Regex.Replace(current, "\n *\"_manufacture\": \"<masked>\",", "");
            string projectRoot = ProjectRoot();
            string file = Path.Combine(projectRoot, "api", "requests", name + ".json");
            if (Environment.GetEnvironmentVariable("COUNTLY_UPDATE_REQUESTS") != null) {
                Directory.CreateDirectory(Path.GetDirectoryName(file));
                File.WriteAllText(file, current, new UTF8Encoding(false));
                return;
            }
            // An app on a phone cannot read the project, so the test app for it contains the records
            TextAsset copy = Resources.Load<TextAsset>("requests/" + name);
            string record = File.Exists(file) ? File.ReadAllText(file) : copy != null ? copy.text : null;
            string committed = record?.Replace("\r\n", "\n") ?? "(no api/requests/" + name + ".json)\n";
            if (committed != current && copy == null) {
                string kept = Path.Combine(projectRoot, "artifacts", "request-records", "api", "requests");
                Directory.CreateDirectory(kept);
                File.WriteAllText(Path.Combine(kept, name + ".json"), current, new UTF8Encoding(false));
            }
            Assert.AreEqual(committed, current, "the requests of the " + name + " scenario differ from api/requests/" + name + ".json. If that is deliberate, take the file from the test results artifact or run these tests with COUNTLY_UPDATE_REQUESTS=1, check the difference and add a line to CHANGELOG.md.");
        }

        /// <summary>
        /// The folder of the project, which has the records. It is above the data folder: right above it in the editor,
        /// and further up for a test app in a build folder of the project.
        /// </summary>
        private static string ProjectRoot()
        {
            string parent = Path.GetDirectoryName(Application.dataPath);
            for (string folder = parent; folder != null; folder = Path.GetDirectoryName(folder)) {
                if (Directory.Exists(Path.Combine(folder, "api", "requests"))) {
                    return folder;
                }
            }
            return parent;
        }

        /// <summary>
        /// The record of the queued requests: each with its path and its parameters, the values that change from run to run
        /// masked, the JSON parameters parsed and the keys of every object sorted.
        /// </summary>
        /// <param name="requests">the request queue, oldest first</param>
        /// <returns>file content</returns>
        private static string Report(CountlyRequestModel[] requests)
        {
            JArray report = new JArray();
            foreach (CountlyRequestModel request in requests) {
                NameValueCollection sent = CountlyUtils.ParseQueryString(request.RequestData);
                JObject parameters = new JObject();
                foreach (string name in sent.AllKeys.Where(key => key != null).OrderBy(key => key, StringComparer.Ordinal)) {
                    string value = sent[name];
                    if (MaskedParams.Contains(name)) {
                        parameters[name] = MASK;
                    } else if (JsonParams.Contains(name) && !string.IsNullOrEmpty(value)) {
                        parameters[name] = MaskedJson(name, JToken.Parse(value));
                    } else {
                        parameters[name] = value;
                    }
                }
                report.Add(new JObject { ["path"] = "/i", ["params"] = parameters });
            }
            return report.ToString(Formatting.Indented).Replace("\r\n", "\n") + "\n";
        }

        /// <summary>
        /// The value of a JSON parameter with the values that change from run to run masked and the keys of every object
        /// sorted.
        /// </summary>
        /// <param name="name">parameter name</param>
        /// <param name="value">parsed parameter value</param>
        /// <returns>the masked value</returns>
        private static JToken MaskedJson(string name, JToken value)
        {
            if ((name == "metrics" || name == "hc") && value is JObject fields) {
                return Masked(fields, fields.Properties().Select(property => property.Name).ToArray());
            }
            if (name == "events" && value is JArray events) {
                return new JArray(events.Select(MaskedEvent));
            }
            if (name == "crash" && value is JObject crash) {
                // a machine without a battery sends no level
                crash["_bat"] = crash["_bat"] ?? "";
                return Masked(crash, MaskedCrashFields);
            }
            return Sorted(value);
        }

        /// <summary>
        /// An event with the values that change from run to run masked, for a view also in its segmentation.
        /// </summary>
        /// <param name="value">the event</param>
        /// <returns>the masked event</returns>
        private static JToken MaskedEvent(JToken value)
        {
            if (!(value is JObject sentEvent)) {
                return Sorted(value);
            }
            if ((string)sentEvent["key"] != "[CLY]_view") {
                return Masked(sentEvent, MaskedEventFields);
            }
            JObject view = Masked(sentEvent, MaskedEventFields.Concat(new[] { "dur" }).ToArray());
            if (view["segmentation"] is JObject segmentation) {
                view["segmentation"] = Masked(segmentation, MaskedViewSegments);
            }
            return view;
        }

        /// <summary>
        /// A copy of an object with the values of the given keys masked and the keys of every object sorted.
        /// </summary>
        /// <param name="value">object</param>
        /// <param name="keys">keys to mask</param>
        /// <returns>the masked copy</returns>
        private static JObject Masked(JObject value, string[] keys)
        {
            JObject copy = new JObject();
            foreach (JProperty property in value.Properties().OrderBy(property => property.Name, StringComparer.Ordinal)) {
                copy[property.Name] = keys.Contains(property.Name) ? new JValue(MASK) : Sorted(property.Value);
            }
            return copy;
        }

        /// <summary>
        /// A copy of a JSON value with the keys of every object sorted.
        /// </summary>
        /// <param name="value">JSON value</param>
        /// <returns>the sorted copy</returns>
        private static JToken Sorted(JToken value)
        {
            if (value is JObject obj) {
                return Masked(obj, new string[0]);
            }
            if (value is JArray array) {
                return new JArray(array.Select(Sorted));
            }
            return value.DeepClone();
        }
    }
}
