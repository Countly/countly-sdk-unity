using System;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using Plugins.CountlySDK;
using Plugins.CountlySDK.Models;

namespace Assets.Tests.PlayModeTests
{
    /// <summary>
    /// What the server gets when an app changes the same user property several times.
    /// </summary>
    public class UserPropertyChangesTests
    {
        /// <summary>
        /// Repeated calls of the same method are combined, so that one request has the effect of all of them.
        /// </summary>
        [Test]
        public void SameChanges_AreCombined()
        {
            Countly cly = InitSDK();

            cly.UserProfile.Increment("coins");
            cly.UserProfile.IncrementBy("coins", 5);
            cly.UserProfile.IncrementBy("coins", -2);
            cly.UserProfile.Multiply("speed", 2);
            cly.UserProfile.Multiply("speed", 3);
            foreach (double score in new double[] { 5, 9, 7 }) {
                cly.UserProfile.SaveMax("best", score);
                cly.UserProfile.SaveMin("worst", score);
            }
            foreach (string item in new[] { "sword", "bow", "sword" }) {
                cly.UserProfile.SetOnce("first", item);
                cly.UserProfile.Push("bag", item);
                cly.UserProfile.PushUnique("seen", item);
                cly.UserProfile.Pull("lost", item);
            }
            cly.UserProfile.SetProperty("level", 1);
            cly.UserProfile.SetProperty("level", 2);
            cly.UserProfile.Save();

            JObject saved = SavedProperties(cly).Single();
            Assert.AreEqual("{\"$inc\":4.0}", Text(saved["coins"]));
            Assert.AreEqual("{\"$mul\":6.0}", Text(saved["speed"]));
            Assert.AreEqual("{\"$max\":9.0}", Text(saved["best"]));
            Assert.AreEqual("{\"$min\":5.0}", Text(saved["worst"]));
            Assert.AreEqual("{\"$setOnce\":\"sword\"}", Text(saved["first"]));
            Assert.AreEqual("{\"$push\":[\"sword\",\"bow\",\"sword\"]}", Text(saved["bag"]));
            Assert.AreEqual("{\"$addToSet\":[\"sword\",\"bow\",\"sword\"]}", Text(saved["seen"]));
            Assert.AreEqual("{\"$pull\":[\"sword\",\"bow\",\"sword\"]}", Text(saved["lost"]));
            Assert.AreEqual("2", Text(saved["level"]));
        }

        /// <summary>
        /// A calculation in the app can end in a value that is no number. It is ignored, and does not spoil the changes that are
        /// combined with it.
        /// </summary>
        [Test]
        public void ValuesThatAreNoNumbers_AreIgnored()
        {
            Countly cly = InitSDK();

            cly.UserProfile.IncrementBy("coins", 7);
            cly.UserProfile.IncrementBy("coins", double.NaN);
            cly.UserProfile.SaveMax("best", double.PositiveInfinity);
            cly.UserProfile.SaveMax("best", 5);
            cly.UserProfile.Multiply("speed", double.NegativeInfinity);
            cly.UserProfile.Save();

            Assert.AreEqual("{\"coins\":{\"$inc\":7.0},\"best\":{\"$max\":5.0}}", Text(SavedProperties(cly).Single()));
        }

        /// <summary>
        /// The server applies one change per property and request, so different changes go out one after the other.
        /// </summary>
        [Test]
        public void DifferentChanges_AreSentInTheirOrder()
        {
            Countly cly = InitSDK();

            cly.UserProfile.SetProperty("coins", 100);
            cly.UserProfile.IncrementBy("coins", 5);
            cly.UserProfile.Multiply("coins", 2);
            cly.UserProfile.SetProperty("coins", 7);
            cly.UserProfile.Push("bag", "sword");
            cly.UserProfile.Pull("bag", "bow");
            cly.UserProfile.Save();

            Assert.AreEqual(new[] {
                "{\"coins\":100}",
                "{\"coins\":{\"$inc\":5.0}}",
                "{\"coins\":{\"$mul\":2.0}}",
                "{\"coins\":7,\"bag\":{\"$push\":[\"sword\"]}}",
                "{\"bag\":{\"$pull\":[\"bow\"]}}"
            }, SavedProperties(cly).Select(Text).ToArray());
        }

        /// <summary>
        /// The server takes a request for a repeated one when it has the content and the timestamp of the one before it. A game
        /// can save the same change several times in one frame, and each of them counts.
        /// </summary>
        [Test]
        public void SavesInOneFrame_HaveTheirOwnTimestamps()
        {
            Countly cly = InitSDK();

            for (int i = 0; i < 50; i++) {
                cly.UserProfile.Increment("coins");
                cly.UserProfile.Save();
            }
            long[] timestamps = cly.RequestHelper._requestRepo.Models.Select(r => long.Parse(CountlyUtils.ParseQueryString(r.RequestData)["timestamp"])).ToArray();

            Assert.AreEqual(50, timestamps.Length);
            Assert.AreEqual(timestamps.Distinct().OrderBy(t => t).ToArray(), timestamps);
        }

        /// <summary>
        /// Events that are recorded in the same millisecond keep their order by their timestamps.
        /// </summary>
        [Test]
        public void EventsInOneFrame_HaveTheirOwnTimestamps()
        {
            Countly cly = InitSDK();

            for (int i = 0; i < 50; i++) {
                _ = cly.Events.RecordEventAsync("coin");
            }
            long[] timestamps = cly.Events._eventRepo.Models.Select(e => e.Timestamp).ToArray();

            Assert.AreEqual(50, timestamps.Length);
            Assert.AreEqual(timestamps.Distinct().OrderBy(t => t).ToArray(), timestamps);
        }

        /// <summary>
        /// Players change the clock of their device. The timestamps follow a clock that is set back, and a small correction of the
        /// clock keeps their order.
        /// </summary>
        [Test]
        public void Timestamps_FollowAClockThatIsSetBack()
        {
            long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            long tomorrow = now + 24 * 60 * 60 * 1000;

            Assert.AreEqual(tomorrow, TimeMetricModel.GetUniqueMilliSecTimeStamp(tomorrow));
            Assert.AreEqual(tomorrow + 1, TimeMetricModel.GetUniqueMilliSecTimeStamp(tomorrow));
            Assert.AreEqual(tomorrow + 2, TimeMetricModel.GetUniqueMilliSecTimeStamp(tomorrow - 500));
            Assert.AreEqual(now, TimeMetricModel.GetUniqueMilliSecTimeStamp(now));
            Assert.AreEqual(now + 1, TimeMetricModel.GetUniqueMilliSecTimeStamp(now));
        }

        /// <summary>
        /// The session timer of the SDK creates its requests on a thread of its own.
        /// </summary>
        [Test]
        public void Timestamps_AreUniqueOnTwoThreads()
        {
            Task<long[]>[] threads = Enumerable.Range(0, 2).Select(_ => Task.Factory.StartNew(
                () => Enumerable.Range(0, 1000).Select(i => TimeMetricModel.GetTimeZoneInfoForRequest().Timestamp).ToArray(), TaskCreationOptions.LongRunning)).ToArray();

            Assert.AreEqual(2000, threads.SelectMany(t => t.Result).Distinct().Count());
        }

        private Countly InitSDK()
        {
            CountlyConfiguration config = TestUtility.CreateBaseConfig();
            config.DisableAutomaticSessionTracking();
            Countly.Instance.Init(config);
            Countly.Instance.RequestHelper._requestRepo.Clear();
            return Countly.Instance;
        }

        /// <summary>
        /// The custom user properties of every queued request.
        /// </summary>
        private JObject[] SavedProperties(Countly cly)
        {
            return cly.RequestHelper._requestRepo.Models.Select(r => (JObject)JObject.Parse(CountlyUtils.ParseQueryString(r.RequestData)["user_details"])["custom"]).ToArray();
        }

        private string Text(JToken value) { return value.ToString(Formatting.None); }

        [SetUp]
        [TearDown]
        public void End()
        {
            TestUtility.TestCleanup();
        }
    }
}
