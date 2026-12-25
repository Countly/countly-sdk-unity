using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using Plugins.CountlySDK;
using Plugins.CountlySDK.Enums;
using Plugins.CountlySDK.Models;
using UnityEngine;
using UnityEngine.TestTools;

namespace Assets.Tests.PlayModeTests
{
    /// <summary>
    /// Taking part in A/B tests and leaving them, and the calls for testing A/B tests, against a local server that answers like a
    /// Countly server.
    /// </summary>
    public class ABTestingTests
    {
        private const string Variants = "{\"color\":[{\"name\":\"Control\",\"value\":\"red\"},{\"name\":\"Variant A\",\"value\":\"blue\"},{\"value\":\"no name\"}],\"speed\":[],\"other\":5}";
        private const string Experiments = "[{\"id\":\"e1\",\"name\":\"Colors\",\"description\":\"Which color\",\"currentVariant\":\"Control\",\"variants\":{\"Control\":{\"color\":\"red\",\"size\":5},\"Variant A\":{\"color\":\"blue\"}}},"
            + "{\"id\":\"e2\",\"name\":\"Speed\",\"description\":\"\",\"currentVariant\":null,\"variants\":{}},{\"name\":\"no id\"}]";
        private readonly List<string> _results = new List<string>();
        private MockServer _server;

        /// <summary>
        /// Initializes the SDK for the local server, without a session, so that it sends nothing by itself.
        /// </summary>
        private Countly InitSDK(Action<CountlyConfiguration> change = null)
        {
            CountlyConfiguration config = new CountlyConfiguration("ab_app", _server.Url)
                .SetDeviceId("ab_device")
                .DisableHealthCheck()
                .DisableSDKBehaviorSettingsUpdates();
            config.DisableAutomaticSessionTracking();
            change?.Invoke(config);

            Countly.Instance.Init(config);
            return Countly.Instance;
        }

        private void Note(RequestResult result, string error)
        {
            Assert.IsTrue(CountlyMainThreadHandler.Instance.IsMainThread());
            _results.Add(error == null ? result.ToString() : result + ": " + error);
        }

        private IEnumerator UntilResults(int count)
        {
            yield return TestUtility.Until(() => _results.Count >= count, count + " results");
            Assert.AreEqual(count, _results.Count);
        }

        private static List<NameValueCollection> Queued()
        {
            return Countly.Instance.RequestHelper._requestRepo.Models.Select(request => CountlyUtils.ParseQueryString(request.RequestData)).ToList();
        }

        private static IEnumerator UntilSent()
        {
            Countly.Instance.AttemptToSendStoredRequests();
            yield return TestUtility.Until(() => Countly.Instance.RequestHelper._requestRepo.Count == 0, "an empty queue");
        }

        /// <summary>
        /// The requests of a user who takes part and leaves wait in the queue while the server cannot be reached. They arrive in the
        /// order of the calls, each at the endpoint that knows it, and without the mark for the endpoint.
        /// </summary>
        [UnityTest]
        public IEnumerator EnrollAndExit_GoThroughTheQueue()
        {
            _server.Down = true;
            Countly cly = InitSDK(config => config.SetParameterTamperingProtectionSalt("salt"));
            cly.RemoteConfigs.EnrollIntoABTestsForKeys(new[] { "color", null, "speed & size", "" });
            cly.RemoteConfigs.ExitABTestsForKeys(new[] { "color", "" });
            cly.RemoteConfigs.ExitABTestsForKeys(null);
            cly.RemoteConfigs.ExitABTestsForKeys(new string[0]);
            yield return cly.Events.RecordEventAsync("event").AsCoroutine();
            Assert.AreEqual(4, cly.RequestHelper._requestRepo.Count);
            yield return TestUtility.Until(() => _server.Count > 0, "the first try");
            yield return new WaitForSecondsRealtime(0.3f);

            int tries = _server.Count;
            _server.Down = false;
            yield return UntilSent();

            List<NameValueCollection> sent = _server.Requests().Skip(tries).ToList();
            CollectionAssert.AreEqual(new[] { "/o/sdk ab", "/i ab_opt_out", "/i ab_opt_out", "/i ab_opt_out", "/i " }, sent.Select(request => request[MockServer.PathKey] + " " + request["method"]));
            CollectionAssert.AreEqual(new[] { "[\"color\",\"speed & size\"]", "[\"color\"]", null, null, null }, sent.Select(request => request["keys"]));
            CollectionAssert.AreEqual(new[] { "4", "3", "2", "1", "0" }, sent.Select(request => request["rr"]));
            Assert.IsTrue(sent.All(request => !request[MockServer.BodyKey].Contains("new_end_point")));
            Assert.IsTrue(sent.All(request => request["device_id"] == "ab_device" && request["app_key"] == "ab_app"));

            string body = sent[0][MockServer.BodyKey];
            int checksum = body.IndexOf("&checksum256=", StringComparison.Ordinal);
            using (SHA256 sha = SHA256.Create()) {
                string expected = string.Concat(sha.ComputeHash(Encoding.UTF8.GetBytes(body.Substring(0, checksum) + "salt")).Select(part => part.ToString("x2")));
                Assert.AreEqual(expected, sent[0]["checksum256"]);
            }
        }

        /// <summary>
        /// An answer without a confirmation, for example of a network's login page, leaves the request in the queue.
        /// </summary>
        [UnityTest]
        public IEnumerator Enroll_NeedsAConfirmation()
        {
            _server.Answers["ab"] = "{\"login\":\"needed\"}";
            Countly cly = InitSDK();
            cly.RemoteConfigs.EnrollIntoABTestsForKeys(new[] { "color" });
            yield return TestUtility.Until(() => _server.Count == 1, "the request");
            yield return new WaitForSecondsRealtime(0.3f);
            Assert.AreEqual(1, cly.RequestHelper._requestRepo.Count);

            _server.Answers["ab"] = null;
            yield return UntilSent();
        }

        /// <summary>
        /// No request without a valid key, as the server refuses it, or takes the user out of all A/B tests. None either without the
        /// consent, while the server turns tracking off, and before init.
        /// </summary>
        [Test]
        public void EnrollAndExit_AreIgnored()
        {
            Countly.Instance.RemoteConfigs.EnrollIntoABTestsForKeys(new[] { "color" });
            Countly.Instance.RemoteConfigs.ExitABTestsForKeys(null);

            Countly cly = InitSDK(config => config.SetRequiresConsent(true).GiveConsent(new[] { Consents.RemoteConfig }));
            TestUtility.ClearSDKQueues(cly);
            foreach (string[] keys in new[] { null, new string[0], new[] { null, "" } }) {
                cly.RemoteConfigs.EnrollIntoABTestsForKeys(keys);
            }
            cly.RemoteConfigs.ExitABTestsForKeys(new[] { null, "" });
            Assert.AreEqual(4, (int)cly.HealthCheck.Snapshot()["lc"]["w700"]);

            cly.Configuration.BehaviorSettings = new BehaviorSettingsModel(JObject.Parse("{\"tracking\":false}"), null);
            cly.RemoteConfigs.EnrollIntoABTestsForKeys(new[] { "color" });
            cly.RemoteConfigs.ExitABTestsForKeys(null);
            cly.Configuration.BehaviorSettings = BehaviorSettingsModel.Empty;
            Assert.IsEmpty(Queued());
            Assert.AreEqual(2, (int?)cly.HealthCheck.Snapshot()["lc"]["w505"] ?? 0);

            cly.Consents.RemoveConsent(new[] { Consents.RemoteConfig });
            TestUtility.ClearSDKQueues(cly);
            cly.RemoteConfigs.EnrollIntoABTestsForKeys(new[] { "color" });
            cly.RemoteConfigs.ExitABTestsForKeys(null);
            Assert.IsEmpty(Queued());
        }

        /// <summary>
        /// The user takes part once the app reads a value, and only for a key that has one.
        /// </summary>
        [UnityTest]
        public IEnumerator GetValueAndEnroll_EnrollsForAKeyWithAValue()
        {
            Countly cly = InitSDK();
            _server.RemoteConfig = "{\"color\":\"red\",\"speed\":5,\"nothing\":null}";
            Assert.IsEmpty(cly.RemoteConfigs.GetAllValuesAndEnroll());
            Assert.IsNull(cly.RemoteConfigs.GetValueAndEnroll("color").Value);
            yield return cly.RemoteConfigs.Update().AsCoroutine();
            Assert.AreEqual(1, _server.Count);

            Assert.AreEqual("red", cly.RemoteConfigs.GetValueAndEnroll("color").Value);
            Assert.IsNull(cly.RemoteConfigs.GetValueAndEnroll("nothing").Value);
            Assert.IsNull(cly.RemoteConfigs.GetValueAndEnroll("unknown").Value);
            Assert.IsNull(cly.RemoteConfigs.GetValueAndEnroll(null).Value);
            Assert.AreEqual(3, cly.RemoteConfigs.GetAllValuesAndEnroll().Count);
            yield return UntilSent();

            CollectionAssert.AreEqual(new[] { "[\"color\"]", "[\"color\",\"speed\",\"nothing\"]" }, _server.Requests().Where(request => request["method"] == "ab").Select(request => request["keys"]));
        }

        /// <summary>
        /// The variants of the A/B tests by their keys. A new download replaces them, and a failed one does not.
        /// </summary>
        [UnityTest]
        public IEnumerator TestingDownloadVariantInformation_KeepsTheVariants()
        {
            Countly cly = InitSDK();
            Assert.IsEmpty(cly.RemoteConfigs.TestingGetAllVariants());
            Assert.IsNull(cly.RemoteConfigs.TestingGetVariantsForKey("color"));

            _server.Answers["ab_fetch_variants"] = Variants;
            cly.RemoteConfigs.TestingDownloadVariantInformation(Note);
            Assert.IsEmpty(_results);
            yield return UntilResults(1);
            Assert.AreEqual("Success", _results[0]);
            CollectionAssert.AreEquivalent(new[] { "color", "speed" }, cly.RemoteConfigs.TestingGetAllVariants().Keys);
            CollectionAssert.AreEqual(new[] { "Control", "Variant A" }, cly.RemoteConfigs.TestingGetVariantsForKey("color"));
            Assert.IsEmpty(cly.RemoteConfigs.TestingGetVariantsForKey("speed"));
            Assert.IsNull(cly.RemoteConfigs.TestingGetVariantsForKey("other"));
            Assert.IsNull(cly.RemoteConfigs.TestingGetVariantsForKey(null));
            NameValueCollection request = _server.Requests().Single();
            Assert.AreEqual("/o/sdk", request[MockServer.PathKey]);
            Assert.AreEqual("ab_device", request["device_id"]);

            _server.Answers["ab_fetch_variants"] = "[]";
            cly.RemoteConfigs.TestingDownloadVariantInformation(Note);
            yield return UntilResults(2);
            StringAssert.StartsWith("Error: ", _results[1]);
            _server.Answers["ab_fetch_variants"] = null;
            cly.RemoteConfigs.TestingDownloadVariantInformation(Note);
            yield return UntilResults(3);
            StringAssert.Contains("(400)", _results[2]);
            Assert.AreEqual(2, cly.RemoteConfigs.TestingGetAllVariants().Count);

            _server.Answers["ab_fetch_variants"] = "{}";
            cly.RemoteConfigs.TestingDownloadVariantInformation(null);
            yield return TestUtility.Until(() => cly.RemoteConfigs.TestingGetAllVariants().Count == 0, "no variants");
        }

        /// <summary>
        /// The information about the A/B tests by their IDs. A new download replaces it, and a failed one does not.
        /// </summary>
        [UnityTest]
        public IEnumerator TestingDownloadExperimentInformation_KeepsTheInformation()
        {
            Countly cly = InitSDK();
            Assert.IsEmpty(cly.RemoteConfigs.TestingGetAllExperimentInfo());

            _server.Answers["ab_fetch_experiments"] = Experiments;
            cly.RemoteConfigs.TestingDownloadExperimentInformation(Note);
            yield return UntilResults(1);
            Assert.AreEqual("Success", _results[0]);
            Dictionary<string, ExperimentInformation> experiments = cly.RemoteConfigs.TestingGetAllExperimentInfo();
            CollectionAssert.AreEquivalent(new[] { "e1", "e2" }, experiments.Keys);
            Assert.AreEqual("e1", experiments["e1"].ExperimentID);
            Assert.AreEqual("Colors", experiments["e1"].ExperimentName);
            Assert.AreEqual("Which color", experiments["e1"].ExperimentDescription);
            Assert.AreEqual("Control", experiments["e1"].CurrentVariant);
            Assert.AreEqual("red", experiments["e1"].Variants["Control"]["color"]);
            Assert.AreEqual(5L, experiments["e1"].Variants["Control"]["size"]);
            Assert.AreEqual("blue", experiments["e1"].Variants["Variant A"]["color"]);
            Assert.IsNull(experiments["e2"].CurrentVariant);
            Assert.IsEmpty(experiments["e2"].Variants);

            _server.Answers["ab_fetch_experiments"] = "{}";
            cly.RemoteConfigs.TestingDownloadExperimentInformation(Note);
            yield return UntilResults(2);
            StringAssert.StartsWith("Error: ", _results[1]);
            Assert.AreEqual(2, cly.RemoteConfigs.TestingGetAllExperimentInfo().Count);

            _server.Answers["ab_fetch_experiments"] = "[]";
            cly.RemoteConfigs.TestingDownloadExperimentInformation(Note);
            yield return UntilResults(3);
            Assert.IsEmpty(cly.RemoteConfigs.TestingGetAllExperimentInfo());
        }

        /// <summary>
        /// With another variant the stored values are no longer right: they are deleted, or marked with value caching, and with
        /// automatic downloads the new ones follow.
        /// </summary>
        [TestCase(false, false, ExpectedResult = null)]
        [TestCase(true, false, ExpectedResult = null)]
        [TestCase(false, true, ExpectedResult = null)]
        [UnityTest]
        public IEnumerator TestingEnrollIntoVariant_ReplacesTheValues(bool isCached, bool isAutomatic)
        {
            _server.RemoteConfig = "{\"color\":\"red\"}";
            _server.Answers["ab_enroll_variant"] = "{\"result\":\"Success\"}";
            Countly cly = InitSDK(config => {
                if (isCached) {
                    config.EnableRemoteConfigValueCaching();
                }
                if (isAutomatic) {
                    config.EnableRemoteConfigAutomaticTriggers();
                }
            });
            yield return cly.RemoteConfigs.Update().AsCoroutine();
            yield return TestUtility.Until(() => _server.Count == (isAutomatic ? 2 : 1), "the first downloads");
            yield return new WaitForSecondsRealtime(0.2f);

            _server.RemoteConfig = "{\"color\":\"blue\"}";
            cly.RemoteConfigs.TestingEnrollIntoVariant("color", "Variant A", Note);
            yield return UntilResults(1);
            Assert.AreEqual("Success", _results[0]);
            NameValueCollection request = _server.Requests().Single(sent => sent["method"] == "ab_enroll_variant");
            Assert.AreEqual("/i", request[MockServer.PathKey]);
            Assert.AreEqual("color", request["key"]);
            Assert.AreEqual("Variant A", request["variant"]);

            if (isAutomatic) {
                yield return TestUtility.Until(() => (string)cly.RemoteConfigs.GetValue("color").Value == "blue", "the new values");
            } else {
                Assert.AreEqual(isCached ? "red" : null, cly.RemoteConfigs.GetValue("color").Value);
                Assert.AreEqual(!isCached, cly.RemoteConfigs.GetValue("color").IsCurrentUsersData);
                Assert.AreEqual(2, _server.Count);
            }
        }

        /// <summary>
        /// A variant that the server does not know, or that the SDK does not ask for, leaves the values as they are and tells the
        /// reason.
        /// </summary>
        [UnityTest]
        public IEnumerator TestingEnrollIntoVariant_TellsWhatIsWrong()
        {
            _server.RemoteConfig = "{\"color\":\"red\"}";
            Countly cly = InitSDK(config => config.SetRequiresConsent(true).GiveConsent(new[] { Consents.RemoteConfig }));
            yield return cly.RemoteConfigs.Update().AsCoroutine();

            cly.RemoteConfigs.TestingEnrollIntoVariant("color", "Variant Z", Note);
            yield return UntilResults(1);
            StringAssert.StartsWith("Error: ", _results[0]);
            StringAssert.Contains("No experiments found", _results[0]);

            _server.Answers["ab_enroll_variant"] = "{\"result\":\"Failed\"}";
            cly.RemoteConfigs.TestingEnrollIntoVariant("color", "Variant Z", Note);
            yield return UntilResults(2);
            StringAssert.Contains("not accepted", _results[1]);

            int sent = _server.Count;
            cly.RemoteConfigs.TestingEnrollIntoVariant("", "Variant A", Note);
            cly.RemoteConfigs.TestingEnrollIntoVariant("color", null, Note);
            cly.RemoteConfigs.TestingEnrollIntoVariant(null, null, null);
            Assert.AreEqual(3, (int)cly.HealthCheck.Snapshot()["lc"]["w700"]);
            cly.Configuration.BehaviorSettings = new BehaviorSettingsModel(JObject.Parse("{\"tracking\":false}"), null);
            cly.RemoteConfigs.TestingEnrollIntoVariant("color", "Variant A", Note);
            cly.Configuration.BehaviorSettings = BehaviorSettingsModel.Empty;
            Assert.AreEqual(1, (int?)cly.HealthCheck.Snapshot()["lc"]["w505"] ?? 0);
            cly.Consents.RemoveConsent(new[] { Consents.RemoteConfig });
            cly.RemoteConfigs.TestingEnrollIntoVariant("color", "Variant A", Note);
            cly.RemoteConfigs.TestingDownloadVariantInformation(Note);
            yield return UntilResults(7);
            Assert.IsTrue(_results.All(result => result.StartsWith("Error: ")), string.Join(", ", _results));
            StringAssert.Contains("tracking", _results[4]);
            StringAssert.Contains("consent", _results[5]);
            Assert.IsTrue(_server.Requests().Skip(sent).All(request => request["consent"] != null));
            Assert.AreEqual("red", cly.RemoteConfigs.GetValue("color").Value);
        }

        [SetUp]
        public void Begin()
        {
            TestUtility.TestCleanup();
            _results.Clear();
            _server = new MockServer();
        }

        [TearDown]
        public void End()
        {
            TestUtility.TestCleanup();
            _server.Dispose();
        }
    }
}
