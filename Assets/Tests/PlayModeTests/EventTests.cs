using System.Collections;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine.TestTools;
using Plugins.CountlySDK.Models;
using Plugins.CountlySDK;
using System.Collections;
using System.Threading.Tasks;
using Plugins.CountlySDK.Enums;
using Newtonsoft.Json.Linq;
using System;

namespace Assets.Tests.PlayModeTests
{
    public class EventTests
    {
        private void AssertAnEvent(CountlyEventModel model, string name, double? sum, double count, double? duration, IDictionary<string, object> segmentation)
        {
            Assert.AreEqual(name, model.Key);
            Assert.AreEqual(sum, model.Sum);
            Assert.AreEqual(count, model.Count);

            if (duration != null) {
                Assert.IsTrue(duration <= model.Duration);
            } else {
                Assert.IsNull(model.Duration);
            }

            if (segmentation != null) {
                Assert.AreEqual(segmentation.Count, model.Segmentation.Count);

                foreach (KeyValuePair<string, object> entry in segmentation) {
                    string key = entry.Key;
                    object expectedValue = entry.Value;

                    // Check if key exists in model.Segmentation
                    Assert.IsTrue(model.Segmentation.ContainsKey(key), $"Key '{key}' not found in segmentation");

                    // Get actual value from model.Segmentation
                    object actualValue = model.Segmentation[key];

                    // Compare expected and actual values
                    if (expectedValue is Array || expectedValue is IList) {
                        // Convert expected value to JArray for comparison
                        JArray expectedArray = JArray.FromObject(expectedValue);
                        JArray actualArray = JArray.FromObject(actualValue);

                        Assert.AreEqual(expectedArray.Count, actualArray.Count, $"Mismatch in array/list size for key '{key}'");

                        for (int i = 0; i < expectedArray.Count; i++) {
                            Assert.AreEqual(expectedArray[i].ToString(), actualArray[i].ToString(), $"Mismatch in array/list element at index {i} for key '{key}'");
                        }
                    } else {
                        // Compare single values as strings
                        Assert.AreEqual(expectedValue.ToString(), actualValue.ToString(), $"Mismatch for key '{key}'");
                    }
                }
            }
        }

        /// <summary>
        /// It validates the event repository initial state.
        /// </summary>
        [Test]
        public void TestEventRepoInitialState()
        {
            Countly.Instance.Init(TestUtility.CreateBaseConfig());
            Assert.IsNotNull(Countly.Instance.Events);
            Assert.AreEqual(0, Countly.Instance.Events._eventRepo.Count);
        }

        /// <summary>
        /// It checks the working of event service if no event consent is given.
        /// </summary>
        [UnityTest]
        public IEnumerator TestEventConsent()
        {
            CountlyConfiguration configuration = TestUtility.CreateBaseConfig()
                .SetRequiresConsent(true);

            Countly.Instance.Init(configuration);

            Assert.IsNotNull(Countly.Instance.Events);
            Assert.AreEqual(0, Countly.Instance.Events._eventRepo.Count);
            Assert.AreEqual(0, Countly.Instance.Events._timedEvents.Count);

            yield return Countly.Instance.Events.RecordEventAsync("test_event").AsCoroutine();
            Assert.AreEqual(0, Countly.Instance.Events._eventRepo.Count);
            Assert.AreEqual(0, Countly.Instance.Events._timedEvents.Count);

            yield return Countly.Instance.Events.RecordEventAsync("test_event", segmentation: null, sum: 23, duration: 5).AsCoroutine();
            Assert.AreEqual(0, Countly.Instance.Events._eventRepo.Count);
            Assert.AreEqual(0, Countly.Instance.Events._timedEvents.Count);

            Countly.Instance.Events.StartEvent("test_event");
            Assert.AreEqual(0, Countly.Instance.Events._eventRepo.Count);
            Assert.AreEqual(0, Countly.Instance.Events._timedEvents.Count);
        }

        /// <summary>
        /// It validates the cancelation of timed events on consent removal.
        /// </summary>
        [Test]
        public void TestTimedEventsCancelationOnConsentRemoval()
        {
            CountlyConfiguration configuration = TestUtility.CreateBaseConfig()
                .SetRequiresConsent(true);

            Countly.Instance.Init(configuration);

            Assert.IsNotNull(Countly.Instance.Events);
            Assert.AreEqual(0, Countly.Instance.Events._eventRepo.Count);

            Countly.Instance.Events.StartEvent("test_event");
            Assert.AreEqual(0, Countly.Instance.Events._eventRepo.Count);
            Assert.AreEqual(0, Countly.Instance.Events._timedEvents.Count);

            Countly.Instance.Consents.GiveConsent(new Consents[] { Consents.Events });

            Countly.Instance.Events.StartEvent("test_event");
            Assert.AreEqual(0, Countly.Instance.Events._eventRepo.Count);
            Assert.AreEqual(1, Countly.Instance.Events._timedEvents.Count);

            Countly.Instance.Events.StartEvent("test_event_1");
            Assert.AreEqual(0, Countly.Instance.Events._eventRepo.Count);
            Assert.AreEqual(2, Countly.Instance.Events._timedEvents.Count);

            Countly.Instance.Consents.RemoveConsent(new Consents[] { Consents.Events });
            Assert.AreEqual(0, Countly.Instance.Events._eventRepo.Count);
            Assert.AreEqual(0, Countly.Instance.Events._timedEvents.Count);

            Countly.Instance.Events.StartEvent("test_event");
            Assert.AreEqual(0, Countly.Instance.Events._eventRepo.Count);
            Assert.AreEqual(0, Countly.Instance.Events._timedEvents.Count);
        }

        /// <summary>
        /// The duration of a timed event does not follow a change of the local time, for example to summer time. When the clock of
        /// the device goes back behind the start, the duration is not negative.
        /// </summary>
        [TestCase(-90, 90)]
        [TestCase(3600, 0)]
        public void TimedEvent_DurationFitsAChangedClock(int startsAfterNow, int expected)
        {
            Countly.Instance.Init(TestUtility.CreateBaseConfig());
            Countly.Instance.Events.StartEvent("level");
            DateTime start = Countly.Instance.Events._timedEvents["level"];
            Assert.AreEqual(DateTimeKind.Utc, start.Kind);

            Countly.Instance.Events._timedEvents["level"] = start.AddSeconds(startsAfterNow);
            Countly.Instance.Events.EndEvent("level");
            Assert.AreEqual(expected, Countly.Instance.Events._eventRepo.Dequeue().Duration.Value, 5);
        }

        /// <summary>
        /// It validates the cancelation of timed events on changing device id without merge.
        /// </summary>
        [UnityTest]
        public IEnumerator TestTimedEventsCancelationOnDeviceIdChange()
        {
            Countly.Instance.Init(TestUtility.CreateBaseConfig());

            Countly.Instance.Events.StartEvent("test_event");
            Assert.AreEqual(0, Countly.Instance.Events._eventRepo.Count);
            Assert.AreEqual(1, Countly.Instance.Events._timedEvents.Count);

            Countly.Instance.Events.StartEvent("test_event_1");
            Assert.AreEqual(0, Countly.Instance.Events._eventRepo.Count);
            Assert.AreEqual(2, Countly.Instance.Events._timedEvents.Count);

            yield return Countly.Instance.Device.ChangeDeviceIdWithoutMerge("new_device_id").AsCoroutine();
            Assert.AreEqual(0, Countly.Instance.Events._eventRepo.Count);
            Assert.AreEqual(0, Countly.Instance.Events._timedEvents.Count);
        }

        /// <summary>
        /// It validates functionality of 'Timed Events' methods .
        /// </summary>
        [UnityTest]
        public IEnumerator TestTimedEventMethods()
        {
            Countly.Instance.Init(TestUtility.CreateBaseConfig());
            Assert.IsNotNull(Countly.Instance.Events);
            Assert.AreEqual(0, Countly.Instance.Events._eventRepo.Count);
            Assert.AreEqual(0, Countly.Instance.Events._timedEvents.Count);

            Countly.Instance.Events.StartEvent("test_event");
            Assert.AreEqual(0, Countly.Instance.Events._eventRepo.Count);
            Assert.AreEqual(1, Countly.Instance.Events._timedEvents.Count);

            Countly.Instance.Events.StartEvent("test_event");
            Assert.AreEqual(0, Countly.Instance.Events._eventRepo.Count);
            Assert.AreEqual(1, Countly.Instance.Events._timedEvents.Count);

            Countly.Instance.Events.StartEvent("test_event_1");
            Assert.AreEqual(0, Countly.Instance.Events._eventRepo.Count);
            Assert.AreEqual(2, Countly.Instance.Events._timedEvents.Count);

            Countly.Instance.Events.CancelEvent("test_event_1");
            Assert.AreEqual(0, Countly.Instance.Events._eventRepo.Count);
            Assert.AreEqual(1, Countly.Instance.Events._timedEvents.Count);

            Countly.Instance.Events.CancelEvent("test_event_2");
            Assert.AreEqual(0, Countly.Instance.Events._eventRepo.Count);
            Assert.AreEqual(1, Countly.Instance.Events._timedEvents.Count);

            Countly.Instance.Events.EndEvent("test_event_1");
            Assert.AreEqual(0, Countly.Instance.Events._eventRepo.Count);
            Assert.AreEqual(1, Countly.Instance.Events._timedEvents.Count);

            System.DateTime startTime = System.DateTime.UtcNow;
            do {
                yield return null;
            }
            while ((System.DateTime.UtcNow - startTime).TotalSeconds < 2.1);

            Countly.Instance.Events.EndEvent("test_event");
            Assert.AreEqual(1, Countly.Instance.Events._eventRepo.Count);
            Assert.AreEqual(0, Countly.Instance.Events._timedEvents.Count);

            CountlyEventModel model = Countly.Instance.Events._eventRepo.Dequeue();
            AssertAnEvent(model, "test_event", 0, 1, 2.1, null);
        }

        /// <summary>
        /// It validates functionality of method 'RecordEventAsync'.
        /// </summary>
        [UnityTest]
        public IEnumerator TestTimedEventWithSegmentation()
        {
            Countly.Instance.Init(TestUtility.CreateBaseConfig());
            Assert.IsNotNull(Countly.Instance.Events);
            Assert.AreEqual(0, Countly.Instance.Events._eventRepo.Count);
            Assert.AreEqual(0, Countly.Instance.Events._timedEvents.Count);

            Countly.Instance.Events.StartEvent("test_event");
            Assert.AreEqual(0, Countly.Instance.Events._eventRepo.Count);
            Assert.AreEqual(1, Countly.Instance.Events._timedEvents.Count);

            Countly.Instance.Events.StartEvent("test_event_1");
            Assert.AreEqual(0, Countly.Instance.Events._eventRepo.Count);
            Assert.AreEqual(2, Countly.Instance.Events._timedEvents.Count);

            System.DateTime startTime = System.DateTime.UtcNow;
            do {
                yield return null;
            }
            while ((System.DateTime.UtcNow - startTime).TotalSeconds < 2.5);

            IDictionary<string, object> segmentation = new Dictionary<string, object>();
            segmentation.Add("key1", "value1");
            segmentation.Add("key2", "value2");

            Countly.Instance.Events.EndEvent("test_event", segmentation, 5, 10);
            Assert.AreEqual(1, Countly.Instance.Events._eventRepo.Count);
            Assert.AreEqual(1, Countly.Instance.Events._timedEvents.Count);

            CountlyEventModel model = Countly.Instance.Events._eventRepo.Dequeue();
            AssertAnEvent(model, "test_event", 10, 5, 2.5, segmentation);
        }

        /// <summary>
        /// It validates functionality of method 'RecordEventAsync'.
        /// </summary>
        [UnityTest]
        public IEnumerator TestEventMethod_RecordEventAsync()
        {
            Countly.Instance.Init(TestUtility.CreateBaseConfig());
            Assert.IsNotNull(Countly.Instance.Events);
            Assert.AreEqual(0, Countly.Instance.Events._eventRepo.Count);

            yield return Countly.Instance.Events.RecordEventAsync("test_event").AsCoroutine();
            Assert.AreEqual(1, Countly.Instance.Events._eventRepo.Count);

            CountlyEventModel model = Countly.Instance.Events._eventRepo.Dequeue();
            AssertAnEvent(model, "test_event", 0, 1, null, null);


            yield return Countly.Instance.Events.RecordEventAsync("test_event1", segmentation: null, count: 5, duration: null, sum: null).AsCoroutine();
            Assert.AreEqual(1, Countly.Instance.Events._eventRepo.Count);

            model = Countly.Instance.Events._eventRepo.Dequeue();
            AssertAnEvent(model, "test_event1", null, 5, null, null);
        }

        /// <summary>
        /// It validates the working of event service if 'EventQueueThreshold' limit reach.
        /// </summary>
        [UnityTest]
        public IEnumerator TestEvent_EventQueueThreshold_Limit()
        {
            CountlyConfiguration configuration = TestUtility.CreateBaseConfig()
                .SetEventQueueSizeToSend(3);
            Countly.Instance.Init(configuration);

            Assert.IsNotNull(Countly.Instance.Events);
            Assert.AreEqual(0, Countly.Instance.Events._eventRepo.Count);

            yield return Countly.Instance.Events.RecordEventAsync("test_event_1").AsCoroutine();
            Assert.AreEqual(1, Countly.Instance.Events._eventRepo.Count);

            yield return Countly.Instance.Events.RecordEventAsync("test_event_2").AsCoroutine();
            Assert.AreEqual(2, Countly.Instance.Events._eventRepo.Count);

            yield return Countly.Instance.Events.RecordEventAsync("test_event_3").AsCoroutine();
            Assert.AreEqual(0, Countly.Instance.Events._eventRepo.Count);
        }

        /// <summary>
        /// It validates functionality of method 'ReportCustomEventAsync'.
        /// </summary>
        [UnityTest]
        public IEnumerator TestEventMethod_ReportCustomEventAsync()
        {
            Countly.Instance.Init(TestUtility.CreateBaseConfig());
            Assert.IsNotNull(Countly.Instance.Events);
            Assert.AreEqual(0, Countly.Instance.Events._eventRepo.Count);

            Dictionary<string, object> segments = new Dictionary<string, object>{
                { "key1", "value1"},
                { "key2", "value2"}
            };

            SegmentModel segmentModel = new SegmentModel(segments);

            yield return Countly.Instance.Events.RecordEventAsync("test_event", segmentation: segmentModel, sum: 23, duration: 5).AsCoroutine();

            CountlyEventModel model = Countly.Instance.Events._eventRepo.Dequeue();
            AssertAnEvent(model, "test_event", 23, 1, 5, segments);
        }

        /// <summary>
        /// It validates the event limits.
        /// </summary>
        [UnityTest]
        public IEnumerator TestEventLimits()
        {
            CountlyConfiguration configuration = TestUtility.CreateBaseConfig()
                .SetMaxKeyLength(4)
                .SetMaxValueSize(6)
                .SetMaxSegmentationValues(2);
            Countly.Instance.Init(configuration);
            Assert.IsNotNull(Countly.Instance.Events);
            Assert.AreEqual(0, Countly.Instance.Events._eventRepo.Count);

            Dictionary<string, object> segments = new Dictionary<string, object>{
                { "key1", "value1"},
                { "key2_00", "value2_00"},
                { "key3_00", "value3"}
            };

            SegmentModel segmentModel = new SegmentModel(segments);

            yield return Countly.Instance.Events.RecordEventAsync("test_event", segmentation: segmentModel, sum: 23, duration: 5).AsCoroutine();

            CountlyEventModel model = Countly.Instance.Events._eventRepo.Dequeue();

            Dictionary<string, object> requireSegments = new Dictionary<string, object>{
                { "key1", "value1"},
                { "key2", "value2"},
            };

            AssertAnEvent(model, "test", 23, 1, 5, requireSegments);
        }

        /// <summary>
        /// It validates the data type of segment items.
        /// We provide segmentation with crash and check every supported data type
        /// string, bool, float, double, string, long and, their list and arrays are supported types
        /// Supported data types should be recorded, unsupported types should be removed correctly
        /// </summary>
        [UnityTest]
        public IEnumerator SegmentationDataTypeValidation()
        {
            Countly.Instance.Init(TestUtility.CreateBaseConfig());
            Assert.IsNotNull(Countly.Instance.Events);
            Assert.AreEqual(0, Countly.Instance.Events._eventRepo.Count);

            Dictionary<string, object> segments = new Dictionary<string, object>{
                { "key1", "value1"},
                { "key2", 1},
                { "key3", 10.0},
                { "key4", true},
                { "key5", null}, // invalid
                { "key6", Countly.Instance}, // invalid
                { "MixedList", new List<object> { 1, "string", 2.3, true, new int[] { 1, 2, 3 }, new object(), Countly.Instance } }, // mixed list
                { "MixedArray", new object[] { 1, "string", 2.3, true, new int[] { 1, 2, 3 }, new object(), Countly.Instance } }, // mixed array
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

            yield return Countly.Instance.Events.RecordEventAsync("test_event", segmentation: segments, sum: 23, duration: 5).AsCoroutine();

            CountlyEventModel model = Countly.Instance.Events._eventRepo.Dequeue();

            Dictionary<string, object> expectedSegm = new Dictionary<string, object>{
                { "key1", "value1"},
                { "key2", 1},
                { "key3", 10.0},
                { "key4", true},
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

            AssertAnEvent(model, "test_event", 23, 1, 5, expectedSegm);
        }

        /// <summary>
        /// It validates the mandatory and optional parameters of events.
        /// </summary>
        [UnityTest]
        public IEnumerator TestEventsParameters()
        {
            Countly.Instance.Init(TestUtility.CreateBaseConfig());

            Assert.IsNotNull(Countly.Instance.Events);
            Assert.AreEqual(0, Countly.Instance.Events._eventRepo.Count);

            Dictionary<string, object> segments = new Dictionary<string, object>{
                { "key1", "value1"},
                { "key2", "value2"}
            };

            yield return Countly.Instance.Events.RecordEventAsync("", segmentation: segments, sum: 23, duration: 5).AsCoroutine();
            Assert.AreEqual(0, Countly.Instance.Events._eventRepo.Count);

            yield return Countly.Instance.Events.RecordEventAsync("").AsCoroutine();
            Assert.AreEqual(0, Countly.Instance.Events._eventRepo.Count);

            yield return Countly.Instance.Events.RecordEventAsync(null, segmentation: segments, sum: 23, duration: 5).AsCoroutine();
            Assert.AreEqual(0, Countly.Instance.Events._eventRepo.Count);

            yield return Countly.Instance.Events.RecordEventAsync(" ").AsCoroutine();
            Assert.AreEqual(0, Countly.Instance.Events._eventRepo.Count);

            yield return Countly.Instance.Events.RecordEventAsync("key", segmentation: null, sum: 23, duration: 5).AsCoroutine();
            Assert.AreEqual(1, Countly.Instance.Events._eventRepo.Count);

            yield return Countly.Instance.Events.RecordEventAsync("key", segmentation: segments, sum: 23, duration: null).AsCoroutine();
            Assert.AreEqual(2, Countly.Instance.Events._eventRepo.Count);
        }


        /// <summary>
        /// It validates specific keys consents.
        /// </summary>
        [UnityTest]
        public IEnumerator TestSpecificKeysConsent()
        {
            CountlyConfiguration configuration = TestUtility.CreateBaseConfig()
                .SetRequiresConsent(true);

            Countly.Instance.Init(configuration);

            Assert.IsNotNull(Countly.Instance.Events);
            Assert.AreEqual(0, Countly.Instance.Events._eventRepo.Count);

            yield return Countly.Instance.Events.RecordEventAsync("event").AsCoroutine();
            Assert.AreEqual(0, Countly.Instance.Events._eventRepo.Count);

            yield return Countly.Instance.Events.RecordEventAsync("[CLY]_view").AsCoroutine();
            Assert.AreEqual(0, Countly.Instance.Events._eventRepo.Count);

            yield return Countly.Instance.Events.RecordEventAsync("[CLY]_nps").AsCoroutine();
            Assert.AreEqual(0, Countly.Instance.Events._eventRepo.Count);

            yield return Countly.Instance.Events.RecordEventAsync("[CLY]_action").AsCoroutine();
            Assert.AreEqual(0, Countly.Instance.Events._eventRepo.Count);

            yield return Countly.Instance.Events.RecordEventAsync("[CLY]_survey").AsCoroutine();
            Assert.AreEqual(0, Countly.Instance.Events._eventRepo.Count);

            yield return Countly.Instance.Events.RecordEventAsync("[CLY]_push_action").AsCoroutine();
            Assert.AreEqual(0, Countly.Instance.Events._eventRepo.Count);

            yield return Countly.Instance.Events.RecordEventAsync("[CLY]_orientation").AsCoroutine();
            Assert.AreEqual(0, Countly.Instance.Events._eventRepo.Count);

            yield return Countly.Instance.Events.RecordEventAsync("[CLY]_star_rating").AsCoroutine();
            Assert.AreEqual(0, Countly.Instance.Events._eventRepo.Count);
        }

        /// <summary>
        /// It validates 'recordEvent' against view specific key '[CLY]_view'.
        /// </summary>
        [UnityTest]
        public IEnumerator TestEventMethod_RecordEventAgainstViewKey()
        {
            CountlyConfiguration configuration = TestUtility.CreateBaseConfig()
                .SetRequiresConsent(true);

            Countly.Instance.Init(configuration);

            Assert.IsNotNull(Countly.Instance.Events);
            Assert.AreEqual(0, Countly.Instance.Events._eventRepo.Count);

            //[CLY]_view
            Countly.Instance.Consents.GiveConsent(new Consents[] { Consents.Views });

            yield return Countly.Instance.Events.RecordEventAsync("event").AsCoroutine();
            Assert.AreEqual(0, Countly.Instance.Events._eventRepo.Count);

            yield return Countly.Instance.Events.RecordEventAsync("[CLY]_action").AsCoroutine();
            Assert.AreEqual(0, Countly.Instance.Events._eventRepo.Count);

            yield return Countly.Instance.Events.RecordEventAsync("[CLY]_push_action").AsCoroutine();
            Assert.AreEqual(0, Countly.Instance.Events._eventRepo.Count);

            yield return Countly.Instance.Events.RecordEventAsync("[CLY]_nps").AsCoroutine();
            Assert.AreEqual(0, Countly.Instance.Events._eventRepo.Count);

            yield return Countly.Instance.Events.RecordEventAsync("[CLY]_orientation").AsCoroutine();
            Assert.AreEqual(0, Countly.Instance.Events._eventRepo.Count);

            yield return Countly.Instance.Events.RecordEventAsync("[CLY]_survey").AsCoroutine();
            Assert.AreEqual(0, Countly.Instance.Events._eventRepo.Count);

            yield return Countly.Instance.Events.RecordEventAsync("[CLY]_star_rating").AsCoroutine();
            Assert.AreEqual(0, Countly.Instance.Events._eventRepo.Count);

            yield return Countly.Instance.Events.RecordEventAsync("[CLY]_view").AsCoroutine();
            Assert.AreEqual(1, Countly.Instance.Events._eventRepo.Count);

            CountlyEventModel model = Countly.Instance.Events._eventRepo.Dequeue();
            yield return Countly.Instance.Events.RecordEventAsync("[CLY]_view", segmentation: null, count: 5, duration: null, sum: 1).AsCoroutine();
            Assert.AreEqual(1, Countly.Instance.Events._eventRepo.Count);

            model = Countly.Instance.Events._eventRepo.Dequeue();
            AssertAnEvent(model, "[CLY]_view", 1, 5, null, null);
        }

        /// <summary>
        /// It validates 'recordEvent' against action specific key '[CLY]_action'.
        /// </summary>
        [UnityTest]
        public IEnumerator TestEventMethod_RecordEventAgainstActionKey()
        {
            CountlyConfiguration configuration = TestUtility.CreateBaseConfig()
                .SetRequiresConsent(true);

            Countly.Instance.Init(configuration);

            Assert.IsNotNull(Countly.Instance.Events);
            Assert.AreEqual(0, Countly.Instance.Events._eventRepo.Count);

            Countly.Instance.Consents.GiveConsent(new Consents[] { Consents.Clicks });

            yield return Countly.Instance.Events.RecordEventAsync("event").AsCoroutine();
            Assert.AreEqual(0, Countly.Instance.Events._eventRepo.Count);

            yield return Countly.Instance.Events.RecordEventAsync("[CLY]_push_action").AsCoroutine();
            Assert.AreEqual(0, Countly.Instance.Events._eventRepo.Count);

            yield return Countly.Instance.Events.RecordEventAsync("[CLY]_nps").AsCoroutine();
            Assert.AreEqual(0, Countly.Instance.Events._eventRepo.Count);

            yield return Countly.Instance.Events.RecordEventAsync("[CLY]_orientation").AsCoroutine();
            Assert.AreEqual(0, Countly.Instance.Events._eventRepo.Count);

            yield return Countly.Instance.Events.RecordEventAsync("[CLY]_survey").AsCoroutine();
            Assert.AreEqual(0, Countly.Instance.Events._eventRepo.Count);

            yield return Countly.Instance.Events.RecordEventAsync("[CLY]_view").AsCoroutine();
            Assert.AreEqual(0, Countly.Instance.Events._eventRepo.Count);

            yield return Countly.Instance.Events.RecordEventAsync("[CLY]_star_rating").AsCoroutine();
            Assert.AreEqual(0, Countly.Instance.Events._eventRepo.Count);

            yield return Countly.Instance.Events.RecordEventAsync("[CLY]_action").AsCoroutine();
            Assert.AreEqual(1, Countly.Instance.Events._eventRepo.Count);

            CountlyEventModel model = Countly.Instance.Events._eventRepo.Dequeue();
            AssertAnEvent(model, "[CLY]_action", 0, 1, null, null);

            yield return Countly.Instance.Events.RecordEventAsync("[CLY]_action", segmentation: null, count: 5, duration: null, sum: 1).AsCoroutine();
            Assert.AreEqual(1, Countly.Instance.Events._eventRepo.Count);

            model = Countly.Instance.Events._eventRepo.Dequeue();
            AssertAnEvent(model, "[CLY]_action", 1, 5, null, null);
        }

        /// <summary>
        /// It validates 'recordEvent' against action specific key '[CLY]_star_rating'.
        /// </summary>
        [UnityTest]
        public IEnumerator TestEventMethod_RecordEventAgainstStarRatingKey()
        {
            CountlyConfiguration configuration = TestUtility.CreateBaseConfig()
                .SetRequiresConsent(true);

            Countly.Instance.Init(configuration);

            Assert.IsNotNull(Countly.Instance.Events);
            Assert.AreEqual(0, Countly.Instance.Events._eventRepo.Count);

            Countly.Instance.Consents.GiveConsent(new Consents[] { Consents.StarRating });

            yield return Countly.Instance.Events.RecordEventAsync("event").AsCoroutine();
            Assert.AreEqual(0, Countly.Instance.Events._eventRepo.Count);

            yield return Countly.Instance.Events.RecordEventAsync("[CLY]_push_action").AsCoroutine();
            Assert.AreEqual(0, Countly.Instance.Events._eventRepo.Count);

            yield return Countly.Instance.Events.RecordEventAsync("[CLY]_nps").AsCoroutine();
            Assert.AreEqual(0, Countly.Instance.Events._eventRepo.Count);

            yield return Countly.Instance.Events.RecordEventAsync("[CLY]_orientation").AsCoroutine();
            Assert.AreEqual(0, Countly.Instance.Events._eventRepo.Count);

            yield return Countly.Instance.Events.RecordEventAsync("[CLY]_survey").AsCoroutine();
            Assert.AreEqual(0, Countly.Instance.Events._eventRepo.Count);

            yield return Countly.Instance.Events.RecordEventAsync("[CLY]_view").AsCoroutine();
            Assert.AreEqual(0, Countly.Instance.Events._eventRepo.Count);

            yield return Countly.Instance.Events.RecordEventAsync("[CLY]_action").AsCoroutine();
            Assert.AreEqual(0, Countly.Instance.Events._eventRepo.Count);

            yield return Countly.Instance.Events.RecordEventAsync("[CLY]_star_rating").AsCoroutine();
            Assert.AreEqual(1, Countly.Instance.Events._eventRepo.Count);

            CountlyEventModel model = Countly.Instance.Events._eventRepo.Dequeue();
            AssertAnEvent(model, "[CLY]_star_rating", 0, 1, null, null);

            yield return Countly.Instance.Events.RecordEventAsync("[CLY]_star_rating", segmentation: null, count: 5, duration: null, sum: 1).AsCoroutine();
            Assert.AreEqual(1, Countly.Instance.Events._eventRepo.Count);

            model = Countly.Instance.Events._eventRepo.Dequeue();
            AssertAnEvent(model, "[CLY]_star_rating", 1, 5, null, null);
        }

        /// <summary>
        /// It validates 'recordEvent' against push specific key '[CLY]_push_action'.
        /// </summary>
        [UnityTest]
        public IEnumerator TestEventMethod_RecordEventAgainstPushActionKey()
        {
            CountlyConfiguration configuration = TestUtility.CreateBaseConfig()
                .SetRequiresConsent(true);

            Countly.Instance.Init(configuration);

            Assert.IsNotNull(Countly.Instance.Events);
            Assert.AreEqual(0, Countly.Instance.Events._eventRepo.Count);

            //[CLY]_push_action
            Countly.Instance.Consents.GiveConsent(new Consents[] { Consents.Push });

            yield return Countly.Instance.Events.RecordEventAsync("event").AsCoroutine();
            Assert.AreEqual(0, Countly.Instance.Events._eventRepo.Count);

            yield return Countly.Instance.Events.RecordEventAsync("[CLY]_nps").AsCoroutine();
            Assert.AreEqual(0, Countly.Instance.Events._eventRepo.Count);

            yield return Countly.Instance.Events.RecordEventAsync("[CLY]_orientation").AsCoroutine();
            Assert.AreEqual(0, Countly.Instance.Events._eventRepo.Count);

            yield return Countly.Instance.Events.RecordEventAsync("[CLY]_survey").AsCoroutine();
            Assert.AreEqual(0, Countly.Instance.Events._eventRepo.Count);

            yield return Countly.Instance.Events.RecordEventAsync("[CLY]_view").AsCoroutine();
            Assert.AreEqual(0, Countly.Instance.Events._eventRepo.Count);

            yield return Countly.Instance.Events.RecordEventAsync("[CLY]_star_rating").AsCoroutine();
            Assert.AreEqual(0, Countly.Instance.Events._eventRepo.Count);

            yield return Countly.Instance.Events.RecordEventAsync("[CLY]_action").AsCoroutine();
            Assert.AreEqual(0, Countly.Instance.Events._eventRepo.Count);

            yield return Countly.Instance.Events.RecordEventAsync("[CLY]_push_action").AsCoroutine();
            Assert.AreEqual(1, Countly.Instance.Events._eventRepo.Count);

            CountlyEventModel model = Countly.Instance.Events._eventRepo.Dequeue();
            AssertAnEvent(model, "[CLY]_push_action", 0, 1, null, null);

            yield return Countly.Instance.Events.RecordEventAsync("[CLY]_push_action", segmentation: null, count: 5, duration: null, sum: 1).AsCoroutine();
            Assert.AreEqual(1, Countly.Instance.Events._eventRepo.Count);

            model = Countly.Instance.Events._eventRepo.Dequeue();
            AssertAnEvent(model, "[CLY]_push_action", 1, 5, null, null);
        }

        /// <summary>
        /// It validates 'recordEvent' against push specific key '[CLY]_orientation'.
        /// </summary>
        [UnityTest]
        public IEnumerator TestEventMethod_RecordEventAgainstOrientationKey()
        {
            CountlyConfiguration configuration = TestUtility.CreateBaseConfig()
                .SetRequiresConsent(true);

            Countly.Instance.Init(configuration);

            Assert.IsNotNull(Countly.Instance.Events);
            Assert.AreEqual(0, Countly.Instance.Events._eventRepo.Count);

            Countly.Instance.Consents.GiveConsent(new Consents[] { Consents.Users });

            yield return Countly.Instance.Events.RecordEventAsync("event").AsCoroutine();
            Assert.AreEqual(0, Countly.Instance.Events._eventRepo.Count);

            yield return Countly.Instance.Events.RecordEventAsync("[CLY]_view").AsCoroutine();
            Assert.AreEqual(0, Countly.Instance.Events._eventRepo.Count);

            yield return Countly.Instance.Events.RecordEventAsync("[CLY]_action").AsCoroutine();
            Assert.AreEqual(0, Countly.Instance.Events._eventRepo.Count);

            yield return Countly.Instance.Events.RecordEventAsync("[CLY]_Push_Action").AsCoroutine();
            Assert.AreEqual(0, Countly.Instance.Events._eventRepo.Count);

            yield return Countly.Instance.Events.RecordEventAsync("[CLY]_push_action").AsCoroutine();
            Assert.AreEqual(0, Countly.Instance.Events._eventRepo.Count);

            yield return Countly.Instance.Events.RecordEventAsync("[CLY]_star_rating").AsCoroutine();
            Assert.AreEqual(0, Countly.Instance.Events._eventRepo.Count);

            yield return Countly.Instance.Events.RecordEventAsync("[CLY]_survey").AsCoroutine();
            Assert.AreEqual(0, Countly.Instance.Events._eventRepo.Count);

            yield return Countly.Instance.Events.RecordEventAsync("[CLY]_orientation").AsCoroutine();
            Assert.AreEqual(1, Countly.Instance.Events._eventRepo.Count);

            CountlyEventModel model = Countly.Instance.Events._eventRepo.Dequeue();
            AssertAnEvent(model, "[CLY]_orientation", 0, 1, null, null);

            yield return Countly.Instance.Events.RecordEventAsync("[CLY]_orientation", segmentation: null, count: 5, duration: null, sum: 1).AsCoroutine();
            Assert.AreEqual(1, Countly.Instance.Events._eventRepo.Count);

            model = Countly.Instance.Events._eventRepo.Dequeue();
            AssertAnEvent(model, "[CLY]_orientation", 1, 5, null, null);
        }

        /// <summary>
        /// It validates 'recordEvent' against nps([CLY]_nps) and survey([CLY]_survey) specific keys.
        /// </summary>
        [UnityTest]
        public IEnumerator TestEventMethod_RecordEventAsyncWithSpecificKeys()
        {
            CountlyConfiguration configuration = TestUtility.CreateBaseConfig()
                .SetRequiresConsent(true);

            Countly.Instance.Init(configuration);

            Assert.IsNotNull(Countly.Instance.Events);
            Assert.AreEqual(0, Countly.Instance.Events._eventRepo.Count);

            Countly.Instance.Consents.GiveConsent(new Consents[] { Consents.Feedback });

            yield return Countly.Instance.Events.RecordEventAsync("event").AsCoroutine();
            Assert.AreEqual(0, Countly.Instance.Events._eventRepo.Count);

            yield return Countly.Instance.Events.RecordEventAsync("[CLY]_view").AsCoroutine();
            Assert.AreEqual(0, Countly.Instance.Events._eventRepo.Count);

            yield return Countly.Instance.Events.RecordEventAsync("[CLY]_action").AsCoroutine();
            Assert.AreEqual(0, Countly.Instance.Events._eventRepo.Count);

            yield return Countly.Instance.Events.RecordEventAsync("[CLY]_Push_Action").AsCoroutine();
            Assert.AreEqual(0, Countly.Instance.Events._eventRepo.Count);

            yield return Countly.Instance.Events.RecordEventAsync("[CLY]_push_action").AsCoroutine();
            Assert.AreEqual(0, Countly.Instance.Events._eventRepo.Count);

            yield return Countly.Instance.Events.RecordEventAsync("[CLY]_star_rating").AsCoroutine();
            Assert.AreEqual(0, Countly.Instance.Events._eventRepo.Count);

            yield return Countly.Instance.Events.RecordEventAsync("[CLY]_orientation").AsCoroutine();
            Assert.AreEqual(0, Countly.Instance.Events._eventRepo.Count);

            yield return Countly.Instance.Events.RecordEventAsync("[CLY]_survey").AsCoroutine();
            Assert.AreEqual(1, Countly.Instance.Events._eventRepo.Count);

            CountlyEventModel model = Countly.Instance.Events._eventRepo.Dequeue();

            Assert.AreEqual("[CLY]_survey", model.Key);
            Assert.AreEqual(0, model.Sum);
            Assert.AreEqual(1, model.Count);
            Assert.IsNull(model.Duration);
            Assert.IsNull(model.Segmentation);

            yield return Countly.Instance.Events.RecordEventAsync("[CLY]_survey", segmentation: null, count: 5, duration: null, sum: 1).AsCoroutine();
            Assert.AreEqual(1, Countly.Instance.Events._eventRepo.Count);

            model = Countly.Instance.Events._eventRepo.Dequeue();
            AssertAnEvent(model, "[CLY]_survey", 1, 5, null, null);

            yield return Countly.Instance.Events.RecordEventAsync("[CLY]_nps").AsCoroutine();
            Assert.AreEqual(1, Countly.Instance.Events._eventRepo.Count);

            model = Countly.Instance.Events._eventRepo.Dequeue();
            AssertAnEvent(model, "[CLY]_nps", 0, 1, null, null);

            yield return Countly.Instance.Events.RecordEventAsync("[CLY]_nps", segmentation: null, count: 5, duration: null, sum: 1).AsCoroutine();
            Assert.AreEqual(1, Countly.Instance.Events._eventRepo.Count);

            model = Countly.Instance.Events._eventRepo.Dequeue();
            AssertAnEvent(model, "[CLY]_nps", 1, 5, null, null);
        }

        /// <summary>
        /// It validates 'recordEvent' against specific event keys.
        /// </summary>
        [UnityTest]
        public IEnumerator TestEventMethod_RecordEventAgainstSpecificEventKeys()
        {
            CountlyConfiguration configuration = TestUtility.CreateBaseConfig()
                .SetRequiresConsent(true);

            Countly.Instance.Init(configuration);

            Assert.IsNotNull(Countly.Instance.Events);
            Assert.AreEqual(0, Countly.Instance.Events._eventRepo.Count);

            Countly.Instance.Consents.GiveConsent(new Consents[] { Consents.Events });

            yield return Countly.Instance.Events.RecordEventAsync("[CLY]_view").AsCoroutine();
            Assert.AreEqual(0, Countly.Instance.Events._eventRepo.Count);

            yield return Countly.Instance.Events.RecordEventAsync("[CLY]_action").AsCoroutine();
            Assert.AreEqual(0, Countly.Instance.Events._eventRepo.Count);

            yield return Countly.Instance.Events.RecordEventAsync("[CLY]_nps").AsCoroutine();
            Assert.AreEqual(0, Countly.Instance.Events._eventRepo.Count);

            yield return Countly.Instance.Events.RecordEventAsync("[CLY]_survey").AsCoroutine();
            Assert.AreEqual(0, Countly.Instance.Events._eventRepo.Count);

            yield return Countly.Instance.Events.RecordEventAsync("[CLY]_orientation").AsCoroutine();
            Assert.AreEqual(0, Countly.Instance.Events._eventRepo.Count);

            yield return Countly.Instance.Events.RecordEventAsync("[CLY]_star_rating").AsCoroutine();
            Assert.AreEqual(0, Countly.Instance.Events._eventRepo.Count);

            yield return Countly.Instance.Events.RecordEventAsync("[CLY]_push_action").AsCoroutine();
            Assert.AreEqual(0, Countly.Instance.Events._eventRepo.Count);

            yield return Countly.Instance.Events.RecordEventAsync("event").AsCoroutine();
            Assert.AreEqual(1, Countly.Instance.Events._eventRepo.Count);

            CountlyEventModel model = Countly.Instance.Events._eventRepo.Dequeue();

            Assert.AreEqual("event", model.Key);
            Assert.AreEqual(0, model.Sum);
            Assert.AreEqual(1, model.Count);
            Assert.IsNull(model.Duration);
            Assert.IsNull(model.Segmentation);

            yield return Countly.Instance.Events.RecordEventAsync("event", segmentation: null, count: 5, duration: null, sum: 1).AsCoroutine();
            Assert.AreEqual(1, Countly.Instance.Events._eventRepo.Count);

            model = Countly.Instance.Events._eventRepo.Dequeue();
            AssertAnEvent(model, "event", 1, 5, null, null);
        }

        [SetUp]
        [TearDown]
        public void End()
        {
            TestUtility.TestCleanup();
        }
    }
}
