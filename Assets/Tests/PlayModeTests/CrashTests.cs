using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using Plugins.CountlySDK.Models;
using Plugins.CountlySDK.Enums;
using Plugins.CountlySDK.Services;
using Plugins.CountlySDK;
using UnityEngine.TestTools;
using System.Threading.Tasks;
using System.Collections.Specialized;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System;
using System.Collections;

namespace Assets.Tests.PlayModeTests
{
    public class CrashTests
    {
        // Verifies that the collected crash report matches the with the expected 
        private void AssertCrashRequest(NameValueCollection collection, string msg, string stackTrace, bool isNonFatal, IDictionary<string, object> segmentation)
        {
            JObject crashObj = JObject.Parse(collection["crash"]);

            Assert.AreEqual(msg, crashObj.GetValue("_name").ToString());
            Assert.AreEqual(isNonFatal, crashObj.GetValue("_nonfatal").ToObject<bool>());
            Assert.AreEqual(stackTrace, crashObj.GetValue("_error").ToString());

            JObject custom = crashObj["_custom"].ToObject<JObject>();

            if (segmentation != null) {
                Assert.AreEqual(segmentation.Count, custom.Count);

                foreach (KeyValuePair<string, object> entry in segmentation) {
                    string key = entry.Key;
                    object expectedValue = entry.Value;

                    // Check if key exists in custom
                    Assert.IsTrue(custom.ContainsKey(key), $"Key '{key}' not found in custom");

                    // Get actual value from custom
                    JToken actualValue = custom[key];

                    // Compare expected and actual values
                    if (expectedValue is Array || expectedValue is IList) {
                        // Convert expected value to JArray for comparison
                        JArray expectedArray = JArray.FromObject(expectedValue);
                        JArray actualArray = (JArray)actualValue;

                        for(int i = 0; i < actualArray.Count; i++)
                        {
                            Assert.AreEqual(expectedArray[i].ToString(), actualArray[i].ToString());
                        }
                    } else {
                        // Compare single values as strings
                        Assert.AreEqual(expectedValue.ToString(), actualValue.ToString(), $"Mismatch for key '{key}'");
                    }
                }
            }
        }

        // 'SendCrashReportAsync' method in CrashReportsCountlyService
        // Checks if crash service is working if no 'Crash' consent is given.
        // If consent is not given, no report should be sent.
        [UnityTest]
        public IEnumerator CrashConsent()
        {
            CountlyConfiguration configuration = TestUtility.CreateBaseConfigConsent(new Plugins.CountlySDK.Enums.Consents[] { });
            Countly.Instance.Init(configuration);

            Countly.Instance.CrashReports._requestCountlyHelper._requestRepo.Clear();
            Assert.IsNotNull(Countly.Instance.CrashReports);
            Assert.AreEqual(0, Countly.Instance.CrashReports._requestCountlyHelper._requestRepo.Count);

            Dictionary<string, object> seg = new Dictionary<string, object>
            {
                { "Time Spent", "1234455" },
                { "Retry Attempts", "10" }
            };

            yield return Countly.Instance.CrashReports.SendCrashReportAsync("message", "StackTrace", seg).AsCoroutine();
            Assert.AreEqual(0, Countly.Instance.CrashReports._requestCountlyHelper._requestRepo.Count);
        }

        // 'AddBreadcrumbs' method in the CrashReportsCountlyService
        // We provide a null value, for example a text the app could not find
        // It should be ignored, and the values before and after it should stay
        [Test]
        public void AddBreadcrumbs_NullIsIgnored()
        {
            Countly.Instance.Init(TestUtility.CreateBaseConfig());

            Countly.Instance.CrashReports.AddBreadcrumbs("before");
            Countly.Instance.CrashReports.AddBreadcrumbs(null);
            Countly.Instance.CrashReports.AddBreadcrumbs("after");

            Assert.AreEqual(new[] { "before", "after" }, Countly.Instance.CrashReports._crashBreadcrumbs);
        }

        // 'AddBreadcrumbs' method in the CrashReportsCountlyService 
        // We check the working of adding Breadcrumbs in Crash Reports.
        // Breadcrumbs should be added and stored.
        [Test]
        public void CrashBreadCrumbs()
        {
            Countly.Instance.Init(TestUtility.CreateBaseConfig());

            Assert.IsNotNull(Countly.Instance.CrashReports);
            Assert.AreEqual(0, Countly.Instance.CrashReports._crashBreadcrumbs.Count);

            Countly.Instance.CrashReports.AddBreadcrumbs("bread_crumbs");

            Assert.AreEqual(1, Countly.Instance.CrashReports._crashBreadcrumbs.Count);
            Assert.AreEqual("bread_crumbs", Countly.Instance.CrashReports._crashBreadcrumbs.Dequeue());
        }

        // 'SendCrashReportAsync' method in CrashReportsCountlyService.
        // Validate SDK limits on crash parameters
        // The provided values should be limited by the limits
        [UnityTest]
        public IEnumerator CrashLimits()
        {
            CountlyConfiguration configuration = TestUtility.CreateBaseConfig()
                .SetMaxValueSize(5)
                .SetMaxKeyLength(5)
                .SetMaxSegmentationValues(2)
                .SetMaxStackTraceLineLength(5)
                .SetMaxStackTraceLinesPerThread(2);

            Countly.Instance.Init(configuration);
            Assert.AreEqual(1, Countly.Instance.CrashReports._requestCountlyHelper._requestRepo.Count);
            Countly.Instance.CrashReports._requestCountlyHelper._requestRepo.Clear();

            Assert.IsNotNull(Countly.Instance.CrashReports);

            Dictionary<string, object> seg = new Dictionary<string, object>
            {
                { "Time", "1234455" },
                { "Retry Attempts", "10" },
                { "Temp", "100" }
            };

            yield return Countly.Instance.CrashReports.SendCrashReportAsync("message", "StackTrace_1\nStackTrace_2\nStackTrace_3", seg).AsCoroutine();

            // TODO: Instead use ValidateRQEQSize from TestUtility
            Assert.AreEqual(1, Countly.Instance.CrashReports._requestCountlyHelper._requestRepo.Count);

            // Dequeue the sent request and parse its data for further verification.
            CountlyRequestModel requestModel = Countly.Instance.CrashReports._requestCountlyHelper._requestRepo.Dequeue();
            NameValueCollection collection = CountlyUtils.ParseQueryString(requestModel.RequestData);

            Dictionary<string, object> segmentation = new Dictionary<string, object>
            {
                { "Time", "12344" },
                { "Retry", "10" },
            };

            AssertCrashRequest(collection, "messa", "Stack\nStack", true, segmentation);
        }

        // 'SendCrashReportAsync' deprecated method in CrashReportsCountlyService.
        // We verify if a CrashReport is sent with empty, null or whitespace messages
        // Deprecated function with LogType variable should still have the functionality and valid message should be sent. 
        [UnityTest]
        public IEnumerator SendCrashReportAsyncDeprecated()
        {
            Countly.Instance.Init(TestUtility.CreateBaseConfig());
            Countly.Instance.CrashReports._requestCountlyHelper._requestRepo.Clear();

            Assert.IsNotNull(Countly.Instance.CrashReports);
            Assert.AreEqual(0, Countly.Instance.CrashReports._requestCountlyHelper._requestRepo.Count);

            yield return Countly.Instance.CrashReports.SendCrashReportAsync(null, "stackTrace", LogType.Log, null).AsCoroutine();
            Assert.AreEqual(0, Countly.Instance.CrashReports._requestCountlyHelper._requestRepo.Count);

            yield return Countly.Instance.CrashReports.SendCrashReportAsync(" ", "stackTrace", LogType.Log, null).AsCoroutine();
            Assert.AreEqual(0, Countly.Instance.CrashReports._requestCountlyHelper._requestRepo.Count);

            yield return Countly.Instance.CrashReports.SendCrashReportAsync("", "stackTrace", LogType.Log, null).AsCoroutine();
            Assert.AreEqual(0, Countly.Instance.CrashReports._requestCountlyHelper._requestRepo.Count);

            Dictionary<string, object> seg = new Dictionary<string, object>{
                { "ExampleSegmentation", "Segment1"},
            };

            yield return Countly.Instance.CrashReports.SendCrashReportAsync("Crash message", "stackTrace", LogType.Log, seg).AsCoroutine();
            Assert.AreEqual(1, Countly.Instance.CrashReports._requestCountlyHelper._requestRepo.Count);

            CountlyRequestModel requestModel = Countly.Instance.CrashReports._requestCountlyHelper._requestRepo.Dequeue();
            NameValueCollection collection = CountlyUtils.ParseQueryString(requestModel.RequestData);
            AssertCrashRequest(collection, "Crash message", "stackTrace", true, seg);
        }

        // 'SendCrashReportAsync' method in CrashReportsCountlyService.
        // We verify if a CrashReport is sent with empty, null or whitespace messages
        // When provided a valid message, a crash report should be sent.
        [UnityTest]
        public IEnumerator SendCrashReportAsync()
        {
            Countly.Instance.Init(TestUtility.CreateBaseConfig());
            Countly.Instance.CrashReports._requestCountlyHelper._requestRepo.Clear();

            Assert.IsNotNull(Countly.Instance.CrashReports);
            Assert.AreEqual(0, Countly.Instance.CrashReports._requestCountlyHelper._requestRepo.Count);

            //crashes with bad params are not recorded
            yield return Countly.Instance.CrashReports.SendCrashReportAsync("", "StackTrace", null).AsCoroutine();
            Assert.AreEqual(0, Countly.Instance.CrashReports._requestCountlyHelper._requestRepo.Count);

            yield return Countly.Instance.CrashReports.SendCrashReportAsync(null, "StackTrace", null).AsCoroutine();
            Assert.AreEqual(0, Countly.Instance.CrashReports._requestCountlyHelper._requestRepo.Count);

            yield return Countly.Instance.CrashReports.SendCrashReportAsync(" ", "StackTrace", null).AsCoroutine();
            Assert.AreEqual(0, Countly.Instance.CrashReports._requestCountlyHelper._requestRepo.Count);


            Dictionary<string, object> seg = new Dictionary<string, object>{
                { "Time Spent", "1234455"},
                { "Retry Attempts", "10"}
            };

            // Send CrashReport with valid message and segmentation
            yield return Countly.Instance.CrashReports.SendCrashReportAsync("message", "StackTrace", seg).AsCoroutine();
            Assert.AreEqual(1, Countly.Instance.CrashReports._requestCountlyHelper._requestRepo.Count);

            CountlyRequestModel requestModel = Countly.Instance.CrashReports._requestCountlyHelper._requestRepo.Dequeue();
            NameValueCollection collection = CountlyUtils.ParseQueryString(requestModel.RequestData);
            AssertCrashRequest(collection, "message", "StackTrace", true, seg);
        }

        // 'AddBreadcrumbs' method in the CrashReportsCountlyService 
        // We add a long breadcrumb string, and method truncates long breadcrumbs to a maximum length of 256 characters
        // It should add Breadcrumbs to system and limit the maximum length
        [Test]
        public void CrashBreadCrumbsLength()
        {
            Countly.Instance.Init(TestUtility.CreateBaseConfig());

            Assert.IsNotNull(Countly.Instance.CrashReports);
            Assert.AreEqual(0, Countly.Instance.CrashReports._crashBreadcrumbs.Count);

            string breadCrumbs = "12345123451234512345123451234512345112345123451234512345123451234512345112345123451234512345123451234512345112345123451234512345123451234512345123451234512345123451234512345123451234512345123451234512345123451234512345123451234512345123451234512345123451234512345123451234512345123451234512345123451234512345123451234512345123451234512345123451234512345123451234512345123451234512345123451234512345123451234512345123451234512345123451234512345123451234512345123451234512345123451234512345123451234512345123451234512345123451234512345123451234512345123451234512345123451234512345123451234512345123451234512345123451234512345123451234512345123451234512345123451234512345123451234512345123451234512345123451234512345123451234512345123451234512345123451234512345123451234512345123451234512345123451234512345123451234512345123451234512345123451234512345123451234512345123451234512345123451234512345123451234512345123451234512345123451234512345123451234512345123451234512345123451234512345123451234512345123451234512345123451234512345123451234512345123451234512345123451234512345123451234512345123451234512345123451234512345123451234512345123451234512345";
            Countly.Instance.CrashReports.AddBreadcrumbs(breadCrumbs);

            Assert.AreEqual(1, Countly.Instance.CrashReports._crashBreadcrumbs.Count);
            string qBreadCrumbs = Countly.Instance.CrashReports._crashBreadcrumbs.Dequeue();
            Assert.AreEqual(256, qBreadCrumbs.Length);

            string validBreadcrumb = breadCrumbs.Length > 256 ? breadCrumbs.Substring(0, 256) : breadCrumbs;
            Assert.AreEqual(validBreadcrumb, qBreadCrumbs);
        }

        // 'AddBreadcrumbs' method in the CrashReportsCountlyService
        // It stores only the allowed number of breadcrumbs, dequeuing older ones when the limit is exceeded.
        // Older breadcrumbs should be dequeued, and the stored breadcrumb count remains within the limit.
        [Test]
        public void LimitOfAllowedBreadCrumbs()
        {
            CountlyConfiguration configuration = TestUtility.CreateBaseConfig();
            configuration.TotalBreadcrumbsAllowed = 5;
            Countly.Instance.Init(configuration);

            Assert.IsNotNull(Countly.Instance.CrashReports);
            Assert.AreEqual(0, Countly.Instance.CrashReports._crashBreadcrumbs.Count);

            Countly.Instance.CrashReports.AddBreadcrumbs("bread_crumbs_1");
            Countly.Instance.CrashReports.AddBreadcrumbs("bread_crumbs_2");
            Countly.Instance.CrashReports.AddBreadcrumbs("bread_crumbs_3");
            Assert.AreEqual(3, Countly.Instance.CrashReports._crashBreadcrumbs.Count);

            // Add more and recognize that they are already limited
            Countly.Instance.CrashReports.AddBreadcrumbs("bread_crumbs_4");
            Countly.Instance.CrashReports.AddBreadcrumbs("bread_crumbs_5");
            Countly.Instance.CrashReports.AddBreadcrumbs("bread_crumbs_6");
            Assert.AreEqual(5, Countly.Instance.CrashReports._crashBreadcrumbs.Count);

            // Add more breadcrumbs beyond the allowed limit.
            Countly.Instance.CrashReports.AddBreadcrumbs("bread_crumbs_7");
            Countly.Instance.CrashReports.AddBreadcrumbs("bread_crumbs_8");
            Countly.Instance.CrashReports.AddBreadcrumbs("bread_crumbs_9");
            Assert.AreEqual(5, Countly.Instance.CrashReports._crashBreadcrumbs.Count);

            // Verify that the oldest breadcrumbs have been dropped and only the latest ones remain
            Assert.AreEqual("bread_crumbs_5", Countly.Instance.CrashReports._crashBreadcrumbs.Dequeue());
            Assert.AreEqual("bread_crumbs_6", Countly.Instance.CrashReports._crashBreadcrumbs.Dequeue());
            Assert.AreEqual("bread_crumbs_7", Countly.Instance.CrashReports._crashBreadcrumbs.Dequeue());
            Assert.AreEqual("bread_crumbs_8", Countly.Instance.CrashReports._crashBreadcrumbs.Dequeue());
            Assert.AreEqual("bread_crumbs_9", Countly.Instance.CrashReports._crashBreadcrumbs.Dequeue());
        }

        // 'SendCrashReportAsync' method in CrashReportsCountlyService
        // We provide segmentation with crash and check every supported data type
        // string, bool, float, double, string, long and, their list and arrays are supported types
        // Supported data types should be recorded, unsupported types should be removed correctly
        [UnityTest]
        public IEnumerator SegmentationDataTypeValidation()
        {
            Countly.Instance.Init(TestUtility.CreateBaseConfig());
            Countly cly = Countly.Instance;

            Dictionary<string, object> seg = new Dictionary<string, object>
            {
                { "Time", 1234455 },
                { "Retry Attempts", 10 },
                { "Temp", 100.0f },
                { "IsSuccess", true },
                { "Message", "Test message" },
                { "Average", 75.5 },
                { "LargeNumber", 12345678901234L },
                { "IntArray", new int[] { 1, 2, 3 } },
                { "BoolArray", new bool[] { true, false, true } },
                { "FloatArray", new float[] { 1.1f, 2.2f, 3.3f } },
                { "DoubleArray", new double[] { 1.1, 2.2, 3.3 } },
                { "StringArray", new string[] { "a", "b", "c" } },
                { "LongArray", new long[] { 10000000000L, 20000000000L, 30000000000L } },
                { "IntList", new List<int> { 1, 2, 3 } },
                { "BoolList", new List<bool> { true, false, true } },
                { "FloatList", new List<float> { 1.1f, 2.2f, 3.3f } },
                { "DoubleList", new List<double> { 1.1, 2.2, 3.3 } },
                { "StringList", new List<string> { "a", "b", "c" } },
                { "LongList", new List<long> { 10000000000L, 20000000000L, 30000000000L } },
                { "MixedList", new List<object> { 1, "string", 2.3, true, new int[] { 1, 2, 3 }, new object(), Countly.Instance } }, // mixed list
                { "MixedArray", new object[] { 1, "string", 2.3, true, new int[] { 1, 2, 3 }, new object(), Countly.Instance } }, // mixed array
                { "Unsupported Object", new object() }, // invalid
                { "Unsupported Dictionary", new Dictionary<string, object>() } // invalid
            };

            Countly.Instance.CrashReports._requestCountlyHelper._requestRepo.Clear();
            Assert.IsNotNull(Countly.Instance.CrashReports);
            yield return Countly.Instance.CrashReports.SendCrashReportAsync("message", "StackTrace_1\nStackTrace_2\nStackTrace_3", seg).AsCoroutine();
            TestUtility.ValidateRQEQSize(cly, 1, 0);
            CountlyRequestModel requestModel = Countly.Instance.CrashReports._requestCountlyHelper._requestRepo.Dequeue();
            NameValueCollection collection = CountlyUtils.ParseQueryString(requestModel.RequestData);

            Dictionary<string, object> expectedSegm = new Dictionary<string, object>
            {
                { "Time", 1234455 },
                { "Retry Attempts", 10 },
                { "Temp", 100.0f },
                { "IsSuccess", true },
                { "Message", "Test message" },
                { "Average", 75.5 },
                { "LargeNumber", 12345678901234L },
                { "IntArray", new int[] { 1, 2, 3 } },
                { "BoolArray", new bool[] { true, false, true } },
                { "FloatArray", new float[] { 1.1f, 2.2f, 3.3f } },
                { "DoubleArray", new double[] { 1.1, 2.2, 3.3 } },
                { "StringArray", new string[] { "a", "b", "c" } },
                { "LongArray", new long[] { 10000000000L, 20000000000L, 30000000000L } },
                { "IntList", new List<int> { 1, 2, 3 } },
                { "BoolList", new List<bool> { true, false, true } },
                { "FloatList", new List<float> { 1.1f, 2.2f, 3.3f } },
                { "DoubleList", new List<double> { 1.1, 2.2, 3.3 } },
                { "StringList", new List<string> { "a", "b", "c" } },
                { "LongList", new List<long> { 10000000000L, 20000000000L, 30000000000L } }
            };

            AssertCrashRequest(collection, "message", "StackTrace_1\nStackTrace_2\nStackTrace_3", true, expectedSegm);
        }

        // Initializes the SDK without a session, so that only crash reports are in the request queue
        private Countly InitWithoutSession()
        {
            CountlyConfiguration configuration = TestUtility.CreateBaseConfig();
            configuration.DisableAutomaticSessionTracking();
            Countly.Instance.Init(configuration);
            return Countly.Instance;
        }

        // The names of the queued crash reports, oldest first
        private List<string> QueuedCrashes()
        {
            List<string> names = new List<string>();
            foreach (CountlyRequestModel request in Countly.Instance.RequestHelper._requestRepo.Models) {
                names.Add((string)JObject.Parse(CountlyUtils.ParseQueryString(request.RequestData)["crash"])["_name"]);
            }
            return names;
        }

        // Breadcrumbs of a crash report
        // We add breadcrumbs, report a crash, and do this again, for both kinds of reports
        // Each report should have the breadcrumbs since the report before it
        [Test]
        public void Breadcrumbs_GoWithOneCrashReport()
        {
            CrashReportsCountlyService crashes = InitWithoutSession().CrashReports;

            crashes.AddBreadcrumbs("shop opened");
            crashes.AddBreadcrumbs("item bought");
            _ = crashes.SendCrashReportAsync("Could not save the game", "SaveGame.Write ()");
            crashes.AddBreadcrumbs("level started");
            crashes.SendAutomaticCrashReport("NullReferenceException", "Enemy.Update ()");
            _ = crashes.SendCrashReportAsync("Download failed", "Downloader.Run ()");

            Assert.AreEqual(new[] { "shop opened\nitem bought", "level started", "" }, QueuedBreadcrumbs());
        }

        // Breadcrumbs of a crash that is not reported
        // The same exception comes again within a minute, so it is not reported a second time
        // Its breadcrumbs should stay for the next report
        [Test]
        public void Breadcrumbs_StayWhenACrashIsNotReported()
        {
            CrashReportsCountlyService crashes = InitWithoutSession().CrashReports;

            crashes.SendAutomaticCrashReport("NullReferenceException", "Enemy.Update ()");
            crashes.AddBreadcrumbs("level started");
            crashes.SendAutomaticCrashReport("NullReferenceException", "Enemy.Update ()");
            _ = crashes.SendCrashReportAsync("Download failed", "Downloader.Run ()");

            Assert.AreEqual(new[] { "", "level started" }, QueuedBreadcrumbs());
        }

        // Breadcrumbs when the consent for crashes is removed
        // They were collected with the consent, so they should be gone, also when it is given again
        [Test]
        public void Breadcrumbs_AreRemovedWithTheConsent()
        {
            CountlyConfiguration configuration = TestUtility.CreateBaseConfigConsent(new[] { Consents.Crashes, Consents.Events });
            configuration.DisableAutomaticSessionTracking();
            Countly.Instance.Init(configuration);
            Countly.Instance.CrashReports.AddBreadcrumbs("shop opened");

            Countly.Instance.Consents.RemoveConsent(new[] { Consents.Events });
            Assert.AreEqual(1, Countly.Instance.CrashReports._crashBreadcrumbs.Count);
            Countly.Instance.Consents.RemoveConsent(new[] { Consents.Crashes });
            Assert.AreEqual(0, Countly.Instance.CrashReports._crashBreadcrumbs.Count);
        }

        // The breadcrumbs of every queued crash report
        private string[] QueuedBreadcrumbs()
        {
            return Countly.Instance.RequestHelper._requestRepo.Models
                .Select(r => (string)JObject.Parse(CountlyUtils.ParseQueryString(r.RequestData)["crash"])["_logs"]).ToArray();
        }

        // 'SendAutomaticCrashReport' method in CrashReportsCountlyService
        // The same exception, with the same message and stack trace, is caught many times in a row
        // It should be reported once, and any other exception at once
        [Test]
        public void AutomaticCrash_SameExceptionIsReportedOnce()
        {
            CrashReportsCountlyService crashes = InitWithoutSession().CrashReports;

            for (int i = 0; i < 100; i++) {
                crashes.SendAutomaticCrashReport("NullReferenceException", "Enemy.Update ()");
                crashes.SendAutomaticCrashReport("NullReferenceException", "Player.Update ()");
                crashes.SendAutomaticCrashReport("ArgumentException", "Enemy.Update ()");
                crashes.SendAutomaticCrashReport("ArgumentException", null);
            }

            Assert.AreEqual(new List<string> { "NullReferenceException", "NullReferenceException", "ArgumentException", "ArgumentException" }, QueuedCrashes());
        }

        // 'SendAutomaticCrashReport' method in CrashReportsCountlyService
        // The same exception comes back after the interval of repeated reports has passed
        // It should be reported again, so that the server sees that it still happens
        [UnityTest]
        public IEnumerator AutomaticCrash_SameExceptionIsReportedAgainAfterTheInterval()
        {
            CrashReportsCountlyService crashes = InitWithoutSession().CrashReports;
            Assert.AreEqual(TimeSpan.FromMinutes(1), crashes.RepeatInterval);
            crashes.RepeatInterval = TimeSpan.FromSeconds(0.5);

            crashes.SendAutomaticCrashReport("NullReferenceException", "Enemy.Update ()");
            crashes.SendAutomaticCrashReport("NullReferenceException", "Enemy.Update ()");
            Assert.AreEqual(1, QueuedCrashes().Count);

            yield return new WaitForSecondsRealtime(0.6f);
            crashes.SendAutomaticCrashReport("NullReferenceException", "Enemy.Update ()");
            crashes.SendAutomaticCrashReport("NullReferenceException", "Enemy.Update ()");
            Assert.AreEqual(2, QueuedCrashes().Count);
        }

        // 'SendAutomaticCrashReport' method in CrashReportsCountlyService
        // An exception happens before the consent for crashes is given, and again right after it
        // The first one is not reported, so it should not hold back the second one
        [Test]
        public void AutomaticCrash_UnreportedExceptionDoesNotHoldBackTheNext()
        {
            CountlyConfiguration configuration = TestUtility.CreateNoConsentConfig();
            configuration.DisableAutomaticSessionTracking();
            Countly.Instance.Init(configuration);
            Countly.Instance.CrashReports.SendAutomaticCrashReport("NullReferenceException", "Enemy.Update ()");

            Countly.Instance.Consents.GiveConsent(new[] { Plugins.CountlySDK.Enums.Consents.Crashes });
            Countly.Instance.RequestHelper._requestRepo.Clear();
            Countly.Instance.CrashReports.SendAutomaticCrashReport("NullReferenceException", "Enemy.Update ()");

            Assert.AreEqual(new List<string> { "NullReferenceException" }, QueuedCrashes());
        }

        // 'SendCrashReportAsync' method in CrashReportsCountlyService
        // The app reports the same handled exception several times
        // Every report should be sent, as the app decides about them
        [UnityTest]
        public IEnumerator ManualCrash_SameExceptionIsReportedEveryTime()
        {
            CrashReportsCountlyService crashes = InitWithoutSession().CrashReports;

            for (int i = 0; i < 3; i++) {
                yield return crashes.SendCrashReportAsync("NullReferenceException", "Enemy.Update ()").AsCoroutine();
            }

            Assert.AreEqual(3, QueuedCrashes().Count);
        }

        // Throws the same exception on every frame, like a game object with a missing reference
        private class ThrowsOnEveryFrame : MonoBehaviour
        {
            internal int Thrown { get; private set; }

            private void Update()
            {
                Thrown++;
                throw new InvalidOperationException("thrown on every frame");
            }
        }

        // Automatic crash reporting, from the exception to the request queue
        // A game object throws the same exception on every frame while another request waits to be sent
        // There should be one crash report, and the waiting request should still be there
        [UnityTest]
        public IEnumerator AutomaticCrash_ExceptionOnEveryFrameIsReportedOnce()
        {
            InitWithoutSession();
            LogAssert.ignoreFailingMessages = true;
            ThrowsOnEveryFrame enemy = new GameObject("enemy").AddComponent<ThrowsOnEveryFrame>();

            for (int frame = 0; frame < 30; frame++) {
                yield return null;
            }
            int thrown = enemy.Thrown;
            UnityEngine.Object.DestroyImmediate(enemy.gameObject);
            LogAssert.ignoreFailingMessages = false;

            Assert.Greater(thrown, 10);
            Assert.AreEqual(1, QueuedCrashes().Count);
            StringAssert.Contains("thrown on every frame", QueuedCrashes()[0]);
        }

        // Automatic crash reporting on other threads
        // A thread of the app throws exceptions that Unity logs, for example while it downloads something
        // Each one should be reported once, although Unity gives the details of the device on the main thread only
        [UnityTest]
        public IEnumerator AutomaticCrash_OnAnotherThreadIsReported()
        {
            InitWithoutSession();
            yield return OnAnotherThread(() => {
                for (int i = 0; i < 100; i++) {
                    Debug.LogException(new InvalidOperationException("download failed"));
                }
                Debug.LogException(new InvalidOperationException("file is damaged"));
            });

            Assert.AreEqual(2, QueuedCrashes().Count);
            StringAssert.Contains("download failed", QueuedCrashes()[0]);
            StringAssert.Contains("file is damaged", QueuedCrashes()[1]);
            // These are the first requests of the run, and Unity tells the version of the app on the main thread only
            foreach (CountlyRequestModel request in Countly.Instance.RequestHelper._requestRepo.Models) {
                Assert.AreEqual(Application.version, CountlyUtils.ParseQueryString(request.RequestData)["av"]);
            }
        }

        // Automatic crash reporting without the focus and in the background
        // A desktop game goes on while another window has the focus, and the threads of an app go on for a while in the background
        // An exception should be reported there too
        [UnityTest]
        public IEnumerator AutomaticCrash_IsReportedWithoutTheFocus()
        {
            Countly cly = InitWithoutSession();
            cly.SendMessage("OnApplicationFocus", false);
            yield return OnAnotherThread(() => Debug.LogException(new InvalidOperationException("no focus")));
            cly.SendMessage("OnApplicationPause", true);
            // A phone runs no frame in the background, so the report is made when the app is back
            LogAssert.ignoreFailingMessages = true;
            Assert.IsTrue(Task.Factory.StartNew(() => {
                Debug.LogException(new InvalidOperationException("in the background"));
                _ = cly.CrashReports.SendCrashReportAsync("reported by the app", "stack trace");
            }, TaskCreationOptions.LongRunning).Wait(5000));
            cly.SendMessage("OnApplicationPause", false);
            cly.SendMessage("OnApplicationFocus", true);
            yield return OnAnotherThread(() => Debug.LogException(new InvalidOperationException("back again")));

            JObject[] reports = Countly.Instance.RequestHelper._requestRepo.Models.Select(r => JObject.Parse(CountlyUtils.ParseQueryString(r.RequestData)["crash"])).ToArray();
            Assert.AreEqual(4, reports.Length);
            // The server reads only these two words
            Assert.AreEqual(new[] { "false", "true", "true", "false" }, reports.Select(r => r["_background"].ToString(Formatting.None)).ToArray());
        }

        // Automatic crash reporting and a change of the user
        // A thread throws an exception, and changes the user before the next frame
        // The report should belong to the user of the exception, and have only the breadcrumbs from before it
        [UnityTest]
        public IEnumerator AutomaticCrash_OnAnotherThreadStaysWithItsUser()
        {
            Countly cly = InitWithoutSession();
            cly.CrashReports.AddBreadcrumbs("login");
            yield return OnAnotherThread(() => {
                Debug.LogException(new InvalidOperationException("login failed"));
                _ = cly.Device.ChangeDeviceIdWithoutMerge("guest");
                cly.CrashReports.AddBreadcrumbs("a guest came");
            });

            NameValueCollection report = cly.RequestHelper._requestRepo.Models.Select(r => CountlyUtils.ParseQueryString(r.RequestData)).Single(r => r["crash"] != null);
            Assert.AreEqual("test_user", report["device_id"]);
            Assert.AreEqual("login", (string)JObject.Parse(report["crash"])["_logs"]);
            CollectionAssert.AreEqual(new[] { "a guest came" }, cly.CrashReports._crashBreadcrumbs);
        }

        // 'SendCrashReportAsync' method in CrashReportsCountlyService
        // We report an error without a message, which is ignored
        // The breadcrumbs should stay for the next report
        [Test]
        public void SendCrashReport_WithoutAMessageKeepsTheBreadcrumbs()
        {
            Countly cly = InitWithoutSession();
            cly.CrashReports.AddBreadcrumbs("shop");
            _ = cly.CrashReports.SendCrashReportAsync(" ", "stack trace");

            Assert.AreEqual(0, cly.RequestHelper._requestRepo.Count);
            CollectionAssert.AreEqual(new[] { "shop" }, cly.CrashReports._crashBreadcrumbs);
        }

        // Automatic crash reporting while the SDK is busy
        // A thread of the app can hold a lock that the main thread needs next, so a log message must not wait for the SDK
        // The exception should be reported once the main thread is free, for the user at the time of the exception
        [UnityTest]
        public IEnumerator AutomaticCrash_OnAnotherThreadDoesNotWaitForTheSDK()
        {
            Countly cly = InitWithoutSession();
            LogAssert.ignoreFailingMessages = true;
            bool hasLogged;
            lock (cly.CrashReports.LockObj) {
                hasLogged = Task.Factory.StartNew(() => Debug.LogException(new InvalidOperationException("log is full")), TaskCreationOptions.LongRunning).Wait(5000);
            }
            _ = cly.Device.ChangeDeviceIdWithoutMerge("guest");
            yield return null;
            yield return null;
            LogAssert.ignoreFailingMessages = false;

            Assert.IsTrue(hasLogged);
            NameValueCollection report = cly.RequestHelper._requestRepo.Models.Select(r => CountlyUtils.ParseQueryString(r.RequestData)).Single(r => r["crash"] != null);
            Assert.AreEqual("test_user", report["device_id"]);
        }

        // Crash reports of other threads and the consent
        // A thread reports an error or logs an exception, and the user gives the consent before the next frame
        // Only what comes after the consent should be reported
        [TestCase(true, ExpectedResult = null)]
        [TestCase(false, ExpectedResult = null)]
        [UnityTest]
        public IEnumerator Crash_OnAnotherThreadBeforeTheConsentIsNotReported(bool isAutomatic)
        {
            CountlyConfiguration config = TestUtility.CreateNoConsentConfig();
            config.DisableAutomaticSessionTracking();
            Countly cly = Countly.Instance;
            cly.Init(config);
            Action<string> crash = message => {
                if (isAutomatic) {
                    Debug.LogException(new InvalidOperationException(message));
                } else {
                    _ = cly.CrashReports.SendCrashReportAsync(message, "stack trace");
                }
            };

            yield return OnAnotherThread(() => {
                crash("without the consent");
                cly.Consents.GiveConsent(new[] { Consents.Crashes });
            });
            yield return OnAnotherThread(() => crash("with the consent"));

            string report = cly.RequestHelper._requestRepo.Models.Select(r => CountlyUtils.ParseQueryString(r.RequestData)["crash"]).Single(json => json != null);
            StringAssert.Contains("with the consent", report);
        }


        // Runs an action on a thread of its own, and waits until the main thread handled what it logged
        private static IEnumerator OnAnotherThread(Action action)
        {
            LogAssert.ignoreFailingMessages = true;
            yield return Task.Factory.StartNew(action, TaskCreationOptions.LongRunning).AsCoroutine();
            yield return null;
            yield return null;
            LogAssert.ignoreFailingMessages = false;
        }

        // 'SendCrashReportAsync' method in CrashReportsCountlyService
        // We turn the automatic crash reports off and report an error and an uncaught exception
        // Only the report the app makes itself should be recorded
        [Test]
        public void ManualCrash_IsReportedWhileAutomaticReportsAreOff()
        {
            CountlyConfiguration configuration = TestUtility.CreateBaseConfig().DisableAutomaticCrashReporting();
            configuration.DisableAutomaticSessionTracking();
            Countly.Instance.Init(configuration);

            Countly.Instance.CrashReports.SendAutomaticCrashReport("NullReferenceException", "Enemy.Update ()");
            _ = Countly.Instance.CrashReports.SendCrashReportAsync("Could not save the game", "SaveGame.Write ()");

            Assert.AreEqual(new List<string> { "Could not save the game" }, QueuedCrashes());
        }

        // 'SendCrashReportAsync' method in CrashReportsCountlyService
        // We report an error from a background thread, for example of a download
        // A report has details of the device that Unity gives on the main thread only, so it should be made there
        [UnityTest]
        public IEnumerator ManualCrash_FromABackgroundThread()
        {
            CrashReportsCountlyService crashes = InitWithoutSession().CrashReports;

            Task report = Task.Factory.StartNew(() => crashes.SendCrashReportAsync("Download failed", "Downloader.Run ()").Wait(), TaskCreationOptions.LongRunning);
            DateTime timeout = DateTime.UtcNow.AddSeconds(20);
            while (!(report.IsCompleted && QueuedCrashes().Count > 0) && DateTime.UtcNow < timeout) {
                yield return null;
            }

            Assert.IsNull(report.Exception);
            Assert.AreEqual(new List<string> { "Download failed" }, QueuedCrashes());
        }

        // 'SendCrashReportAsync' method in CrashReportsCountlyService
        // We report an error from a background thread, and use its segmentation for something else before the next frame
        // The report should have the segmentation of the call
        [UnityTest]
        public IEnumerator ManualCrash_FromABackgroundThreadKeepsItsSegmentation()
        {
            CrashReportsCountlyService crashes = InitWithoutSession().CrashReports;
            Dictionary<string, object> segmentation = new Dictionary<string, object> { { "file", "a.png" } };

            Task.Factory.StartNew(() => { _ = crashes.SendCrashReportAsync("Download failed", "Downloader.Run ()", segmentation); }, TaskCreationOptions.LongRunning).Wait();
            segmentation["file"] = "b.png";
            yield return null;
            yield return null;

            JObject report = JObject.Parse(CountlyUtils.ParseQueryString(Countly.Instance.RequestHelper._requestRepo.Models.Single().RequestData)["crash"]);
            Assert.AreEqual("a.png", (string)report["_custom"]["file"]);
        }

        // The length of the message of a crash report
        // We report an error with a very long message, or the crash filter of the app sets such a message
        // The message should have the same limit as a line of the stack trace, as it would make a very long request otherwise
        [TestCase(0, false, 200)]
        [TestCase(0, true, 200)]
        [TestCase(50, false, 50)]
        public void CrashMessage_HasALimit(int limit, bool isSetByTheFilter, int expected)
        {
            string message = "Cannot read the level: " + new string('x', 5000);
            CountlyConfiguration config = TestUtility.CreateBaseConfig();
            if (limit > 0) {
                config.SetMaxStackTraceLineLength(limit);
            }
            if (isSetByTheFilter) {
                config.SetGlobalCrashFilterCallback(crash => {
                    crash.Description = message;
                    return false;
                });
            }
            Countly.Instance.Init(config);
            _ = Countly.Instance.CrashReports.SendCrashReportAsync(isSetByTheFilter ? "short" : message, "at Level.Load ()");

            NameValueCollection request = CountlyUtils.ParseQueryString(Countly.Instance.RequestHelper._requestRepo.Models.Last().RequestData);
            Assert.AreEqual(message.Substring(0, expected), (string)JObject.Parse(request["crash"])["_name"]);
        }

        // The error of a crash report
        // We report an error and an uncaught exception that have no stack trace
        // The server refuses a report without an error, so the message should be the error
        [TestCase(null)]
        [TestCase("")]
        public void CrashWithoutStackTrace_HasTheMessageAsError(string stackTrace)
        {
            CrashReportsCountlyService crashes = InitWithoutSession().CrashReports;

            _ = crashes.SendCrashReportAsync("Could not save the game", stackTrace);
            crashes.SendAutomaticCrashReport("NullReferenceException", stackTrace);

            JObject[] reports = Countly.Instance.RequestHelper._requestRepo.Models.Select(r => JObject.Parse(CountlyUtils.ParseQueryString(r.RequestData)["crash"])).ToArray();
            Assert.AreEqual(new[] { "Could not save the game", "NullReferenceException" }, reports.Select(r => (string)r["_error"]).ToArray());
            Assert.AreEqual(new[] { "Could not save the game", "NullReferenceException" }, reports.Select(r => (string)r["_name"]).ToArray());
        }

        // The device details of a crash report
        // The device should be its model, like in the metrics of a session, and not the name the user gave to it
        // The battery level should be a percentage, and left out when Unity does not know it
        [Test]
        public void CrashReport_DeviceDetails()
        {
            Countly cly = Countly.Instance;
            CountlyConfiguration configuration = TestUtility.CreateBaseConfig();
            configuration.DisableAutomaticSessionTracking();
            configuration.SetMetricOverride(new Dictionary<string, string> { { "_device", "Calculator" } });
            cly.Init(configuration);

            JObject report = JObject.Parse(JsonConvert.SerializeObject(cly.CrashReports.ExceptionDetailModel("message", "stack trace", true, null),
                new JsonSerializerSettings { NullValueHandling = NullValueHandling.Ignore }));

            Assert.AreEqual("Calculator", (string)report["_device"]);
            Assert.AreEqual(Application.internetReachability > 0 ? "true" : "false", report["_online"].ToString(Formatting.None));
            Assert.AreEqual(CrashReportsCountlyService.BatteryPercentage(SystemInfo.batteryLevel), (string)report["_bat"]);
            Assert.AreEqual("85", CrashReportsCountlyService.BatteryPercentage(0.85f));
            Assert.AreEqual("0", CrashReportsCountlyService.BatteryPercentage(0));
            Assert.AreEqual("100", CrashReportsCountlyService.BatteryPercentage(1));
            Assert.IsNull(CrashReportsCountlyService.BatteryPercentage(-1));
        }

        [SetUp]
        [TearDown]
        public void End()
        {
            LogAssert.ignoreFailingMessages = false;
            TestUtility.TestCleanup();
        }
    }
}
