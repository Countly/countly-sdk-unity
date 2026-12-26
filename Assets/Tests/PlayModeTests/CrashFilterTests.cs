using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using Plugins.CountlySDK;
using Plugins.CountlySDK.Enums;
using Plugins.CountlySDK.Models;
using Plugins.CountlySDK.Services;
using UnityEngine;
using UnityEngine.TestTools;

namespace Assets.Tests.PlayModeTests
{
    /// <summary>
    /// The filter of the app that sees every crash before its report is sent.
    /// </summary>
    public class CrashFilterTests
    {
        private static readonly string[] StackTrace = { "at Shop.Buy (Player player)", "at Shop.Update ()" };

        private static Countly InitSDK(GlobalCrashFilterCallback filter, Action<CountlyConfiguration> change = null)
        {
            CountlyConfiguration config = TestUtility.CreateBaseConfig().SetGlobalCrashFilterCallback(filter);
            config.DisableAutomaticSessionTracking();
            change?.Invoke(config);
            Countly.Instance.Init(config);
            Countly.Instance.RequestHelper._requestRepo.Clear();
            return Countly.Instance;
        }

        /// <summary>
        /// Lets the app report a crash with a breadcrumb and segmentation.
        /// </summary>
        private static void Crash(Countly cly, string message = "Shop is closed")
        {
            cly.CrashReports.AddBreadcrumbs("opened the shop");
            _ = cly.CrashReports.SendCrashReportAsync(message, string.Join("\n", StackTrace), new Dictionary<string, object> { { "item", "sword" }, { "coins", 5 } });
        }

        private static JObject[] Reports()
        {
            return Countly.Instance.RequestHelper._requestRepo.Models.Select(request => CountlyUtils.ParseQueryString(request.RequestData)["crash"])
                .Where(crash => crash != null).Select(JObject.Parse).ToArray();
        }

        /// <summary>
        /// The filter gets all data of the crash. One that changes nothing leaves the report as it is, and the server learns that
        /// there was no change.
        /// </summary>
        [Test]
        public void Filter_GetsTheDataOfTheCrash()
        {
            CrashData seen = null;
            Crash(InitSDK(null));
            JObject withoutFilter = Reports().Single();
            TestUtility.TestCleanup();

            Crash(InitSDK(crash => {
                seen = crash;
                return false;
            }));
            Assert.AreEqual("Shop is closed", seen.Description);
            Assert.AreEqual(string.Join("\n", StackTrace), seen.StackTrace);
            Assert.AreEqual("opened the shop", seen.Breadcrumbs.Single());
            Assert.AreEqual("sword", seen.CrashSegmentation["item"]);
            Assert.AreEqual(Application.version, seen.CrashMetrics["_app_version"]);
            Assert.IsEmpty(seen.CrashMetrics.Keys.Intersect(new[] { "_name", "_error", "_logs", "_custom", "_nonfatal" }));
            Assert.IsFalse(seen.Fatal);

            JObject report = Reports().Single();
            Assert.AreEqual(0, (int)report["_ob"]);
            Assert.IsNull(withoutFilter["_ob"]);
            foreach (string key in new[] { "_ob", "_run" }) {
                report.Remove(key);
                withoutFilter.Remove(key);
            }
            Assert.IsTrue(JToken.DeepEquals(withoutFilter, report), report.ToString());
        }

        /// <summary>
        /// Every field can be changed, by a new value or in place, and the server learns which ones were.
        /// </summary>
        [TestCase("description", 64, "_name", "\"closed\"")]
        [TestCase("stack trace", 16, "_error", "\"at Shop\"")]
        [TestCase("segmentation", 8, "_custom", "{\"item\":\"shield\"}")]
        [TestCase("segmentation in place", 8, "_custom", "{\"item\":\"sword\",\"coins\":5,\"level\":7}")]
        [TestCase("no segmentation", 8, "_custom", null)]
        [TestCase("breadcrumbs", 4, "_logs", "\"first\\nsecond\"")]
        [TestCase("breadcrumbs in place", 4, "_logs", "\"opened the shop\\nsecond\"")]
        [TestCase("metrics", 2, "_device", "\"hidden\"")]
        [TestCase("removed metric", 2, "_device", null)]
        [TestCase("fatal", 1, "_nonfatal", "false")]
        [TestCase("same content", 0, "_custom", "{\"coins\":5,\"item\":\"sword\"}")]
        [TestCase("null", 0, "_name", "\"Shop is closed\"")]
        [TestCase("fatal, segmentation and stack trace", 25, "_nonfatal", "false")]
        public void Filter_ChangesTheReport(string change, int changedFields, string key, string value)
        {
            Crash(InitSDK(crash => {
                ChangeCrash(crash, change);
                return false;
            }));
            JObject report = Reports().Single();
            Assert.AreEqual(changedFields, (int)report["_ob"]);
            Assert.AreEqual(value, report[key]?.ToString(Formatting.None));
        }

        private static void ChangeCrash(CrashData crash, string change)
        {
            switch (change) {
                case "description":
                    crash.Description = "closed";
                    break;
                case "stack trace":
                    crash.StackTrace = "at Shop";
                    break;
                case "segmentation":
                    crash.CrashSegmentation = new Dictionary<string, object> { { "item", "shield" } };
                    break;
                case "segmentation in place":
                    crash.CrashSegmentation["level"] = 7;
                    break;
                case "no segmentation":
                    crash.CrashSegmentation.Clear();
                    break;
                case "breadcrumbs":
                    crash.Breadcrumbs = new List<string> { "first", null, "second" };
                    break;
                case "breadcrumbs in place":
                    crash.Breadcrumbs.Add("second");
                    break;
                case "metrics":
                    crash.CrashMetrics["_device"] = "hidden";
                    break;
                case "removed metric":
                    crash.CrashMetrics.Remove("_device");
                    break;
                case "fatal":
                    crash.Fatal = true;
                    break;
                case "same content":
                    crash.CrashSegmentation = new Dictionary<string, object> { { "coins", 5 }, { "item", "sword" } };
                    crash.Breadcrumbs = new List<string>(crash.Breadcrumbs);
                    crash.CrashMetrics = new Dictionary<string, object>(crash.CrashMetrics);
                    break;
                case "null":
                    crash.Description = null;
                    crash.StackTrace = null;
                    crash.CrashSegmentation = null;
                    crash.Breadcrumbs = null;
                    crash.CrashMetrics = null;
                    break;
                default:
                    ChangeCrash(crash, "fatal");
                    ChangeCrash(crash, "segmentation");
                    ChangeCrash(crash, "stack trace");
                    break;
            }
        }

        /// <summary>
        /// The limits of the SDK apply before the filter and after it. They do not count as a change.
        /// </summary>
        [Test]
        public void Limits_ApplyBeforeAndAfterTheFilter()
        {
            string seen = null;
            Crash(InitSDK(crash => {
                seen = $"{crash.StackTrace} {crash.CrashSegmentation.Count} {crash.CrashSegmentation["item"]} {crash.Breadcrumbs.Single()}";
                crash.StackTrace = "123456789\nabc\ndef";
                crash.CrashSegmentation = new Dictionary<string, object> { { "a long key", "a long value" }, { "vector", new Vector3() }, { "third", 3 } };
                crash.Breadcrumbs = new List<string> { "first", "second", "third" };
                crash.CrashMetrics["vector"] = new Vector3();
                return false;
            }, config => config.SetMaxStackTraceLinesPerThread(2).SetMaxStackTraceLineLength(4).SetMaxSegmentationValues(2).SetMaxKeyLength(6).SetMaxValueSize(4).SetMaxBreadcrumbCount(2)));

            Assert.AreEqual("at S\nat S 2 swor open", seen);
            JObject report = Reports().Single();
            Assert.AreEqual("1234\nabc", (string)report["_error"]);
            Assert.AreEqual("{\"a long\":\"a lo\"}", report["_custom"].ToString(Formatting.None));
            Assert.AreEqual("seco\nthir", (string)report["_logs"]);
            Assert.IsNull(report["vector"]);
            Assert.AreEqual(2 + 4 + 8 + 16, (int)report["_ob"]);
        }

        /// <summary>
        /// A crash that the filter drops leaves nothing: no report, and no breadcrumbs for the next one. The same automatic crash on
        /// the next frame does not reach the filter again.
        /// </summary>
        [Test]
        public void DroppedCrash_LeavesNothing()
        {
            int calls = 0;
            Countly cly = InitSDK(crash => {
                calls++;
                return crash.Description.Contains("closed");
            });
            Crash(cly);
            cly.CrashReports.SendAutomaticCrashReport("closed for today", "at Shop");
            cly.CrashReports.SendAutomaticCrashReport("closed for today", "at Shop");
            Assert.IsEmpty(Reports());
            Assert.IsEmpty(cly.CrashReports._crashBreadcrumbs);
            Assert.AreEqual(2, calls);

            cly.CrashReports.SendAutomaticCrashReport("other", "at Shop");
            Assert.AreEqual("other", (string)Reports().Single()["_name"]);
            Assert.AreEqual("", (string)Reports().Single()["_logs"]);
        }

        /// <summary>
        /// Nothing is sent when the filter fails, or when it leaves something that cannot be read, as it can be there to remove
        /// personal data. The app goes on.
        /// </summary>
        [TestCase(false)]
        [TestCase(true)]
        public void FilterThatThrows_DropsTheCrash(bool isThrownLater)
        {
            Countly cly = InitSDK(crash => {
                // This query fails only when the SDK reads it
                crash.CrashSegmentation["value"] = new[] { "" }.Select(text => text.Substring(1));
                if (!isThrownLater) {
                    throw new InvalidOperationException("thrown on purpose");
                }
                return false;
            });
            cly.CrashReports.SendAutomaticCrashReport("Shop is closed", "at Shop");
            Assert.IsEmpty(Reports());
        }

        /// <summary>
        /// A crash that happens inside the filter does not call it again and is neither reported nor counted. The next one is.
        /// </summary>
        [Test]
        public void CrashInsideTheFilter_IsNotReported()
        {
            int calls = 0;
            Countly cly = null;
            cly = InitSDK(crash => {
                calls++;
                if (calls < 100) {
                    cly.CrashReports.SendAutomaticCrashReport("inside " + calls, "at Filter");
                    Crash(cly, "inside too");
                }
                return false;
            });
            Crash(cly);
            Assert.AreEqual(1, calls);
            Crash(cly, "next");
            CollectionAssert.AreEqual(new[] { "Shop is closed", "next" }, Reports().Select(report => (string)report["_name"]));
            Assert.AreEqual(0, PlayerPrefs.GetInt(HealthCheckCountlyService.AutomaticCrashesStorageKey, 0));

            calls = 100;
            cly.CrashReports.SendAutomaticCrashReport("counted", "at Shop");
            Assert.AreEqual(1, PlayerPrefs.GetInt(HealthCheckCountlyService.AutomaticCrashesStorageKey, 0));
        }

        /// <summary>
        /// The filter runs on the main thread, while the SDK holds no lock: another thread can use the SDK. What that adds belongs to
        /// the next crash.
        /// </summary>
        [UnityTest]
        public IEnumerator Filter_RunsOutsideTheLockOfTheSDK()
        {
            bool isMainThread = false;
            bool isFree = false;
            Countly cly = null;
            cly = InitSDK(crash => {
                isMainThread = CountlyMainThreadHandler.Instance.IsMainThread();
                isFree = Task.Factory.StartNew(() => cly.CrashReports.AddBreadcrumbs("later"), TaskCreationOptions.LongRunning).Wait(5000);
                return false;
            });
            yield return Task.Factory.StartNew(() => Crash(cly), TaskCreationOptions.LongRunning).AsCoroutine();
            yield return TestUtility.Until(() => Reports().Length == 1, "the report");
            Assert.IsTrue(isMainThread);
            Assert.IsTrue(isFree);
            Assert.AreEqual("opened the shop", (string)Reports()[0]["_logs"]);
            CollectionAssert.AreEqual(new[] { "later" }, cly.CrashReports._crashBreadcrumbs);
        }

        /// <summary>
        /// The server ignores a report without an error, so an empty stack trace is replaced by the description.
        /// </summary>
        [Test]
        public void EmptyStackTrace_IsReplaced()
        {
            Crash(InitSDK(crash => {
                crash.StackTrace = "";
                return false;
            }));
            Assert.AreEqual("Shop is closed", (string)Reports().Single()["_error"]);
            Assert.AreEqual(16, (int)Reports().Single()["_ob"]);
        }

        /// <summary>
        /// A crash without a stack trace has its description in place of it, as the server needs one. A filter that cleans the
        /// description cleans both.
        /// </summary>
        [TestCase("")]
        [TestCase(null)]
        public void CrashWithoutStackTrace_IsCleanedByTheFilter(string stackTrace)
        {
            string seen = null;
            Countly cly = InitSDK(crash => {
                seen = crash.StackTrace;
                crash.Description = crash.Description.Replace("Anna", "[user]");
                return false;
            });
            cly.CrashReports.SendAutomaticCrashReport("No save game of Anna", stackTrace);

            Assert.AreEqual("", seen);
            JObject report = Reports().Single();
            Assert.AreEqual("No save game of [user]", (string)report["_name"]);
            Assert.AreEqual("No save game of [user]", (string)report["_error"]);
            Assert.AreEqual(64, (int)report["_ob"]);
        }

        /// <summary>
        /// Another thread can change the user or the app while a crash report is made. The crash stays with the user it happened to,
        /// and goes with that user when the change is a merge.
        /// </summary>
        [TestCase("user", "crash of test_user", ExpectedResult = null)]
        [TestCase("merge", "crash of next", ExpectedResult = null)]
        [TestCase("app", "crash of test_user", ExpectedResult = null)]
        [UnityTest]
        public IEnumerator Crash_StaysWithItsUser(string change, string expected)
        {
            Countly cly = null;
            string appKey = null;
            Action changeUser = () => {
                if (change == "user") {
                    _ = cly.Device.ChangeDeviceIdWithoutMerge("next");
                } else if (change == "merge") {
                    _ = cly.Device.ChangeDeviceIdWithMerge("next");
                } else {
                    cly.ChangeAppKey("another_app");
                }
            };
            Func<string> crashes = () => string.Join(", ", cly.RequestHelper._requestRepo.Models.Select(request => CountlyUtils.ParseQueryString(request.RequestData))
                .Where(request => request["crash"] != null && request["app_key"] == appKey).Select(request => "crash of " + request["device_id"]));

            cly = InitSDK(crash => {
                Task.Factory.StartNew(changeUser, TaskCreationOptions.LongRunning).Wait(5000);
                return false;
            });
            appKey = cly.Utils.AppKey;
            Crash(cly);
            Assert.AreEqual(expected, crashes());
            TestUtility.TestCleanup();

            cly = InitSDK(null);
            yield return Task.Factory.StartNew(() => {
                Crash(cly);
                changeUser();
            }, TaskCreationOptions.LongRunning).AsCoroutine();
            yield return null;
            yield return null;
            Assert.AreEqual(expected, crashes());
        }

        /// <summary>
        /// Without the consent there is no crash to filter. A consent that is removed while the filter runs keeps the report.
        /// </summary>
        [Test]
        public void Filter_FollowsTheConsent()
        {
            int calls = 0;
            Countly cly = null;
            cly = InitSDK(crash => {
                calls++;
                cly.Consents.RemoveConsent(new[] { Consents.Crashes });
                return false;
            }, config => config.SetRequiresConsent(true));
            Crash(cly);
            Assert.AreEqual(0, calls);

            cly.Consents.GiveConsent(new[] { Consents.Crashes });
            Crash(cly);
            Assert.AreEqual(1, calls);
            Assert.IsEmpty(Reports());
        }

        [SetUp]
        [TearDown]
        public void Cleanup()
        {
            TestUtility.TestCleanup();
        }
    }
}
