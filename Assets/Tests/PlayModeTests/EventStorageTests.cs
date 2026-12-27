using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using Plugins.CountlySDK;
using Plugins.CountlySDK.Models;
using Plugins.CountlySDK.Persistance.Entities;
using UnityEngine;

namespace Assets.Tests.PlayModeTests
{
    /// <summary>
    /// What recorded events leave in the local database, before and after they are packed into a request.
    /// </summary>
    public class EventStorageTests
    {
        /// <summary>
        /// Initializes the SDK without a session, so that only the events of the test are stored.
        /// </summary>
        private Countly InitSDK()
        {
            CountlyConfiguration config = TestUtility.CreateBaseConfig();
            config.DisableAutomaticSessionTracking();
            Countly.Instance.Init(config);
            return Countly.Instance;
        }

        /// <summary>
        /// Closes the SDK and initializes it again with the data it stored.
        /// </summary>
        private Countly RestartSDK()
        {
            Countly.Instance.Session.StopSessionTimer();
            Countly.Instance.CloseDBConnection();
            Object.DestroyImmediate(Countly.Instance);
            return InitSDK();
        }

        /// <summary>
        /// The number of rows of recorded events and of their segmentation in the database.
        /// </summary>
        private int StoredRows(Countly cly)
        {
            return cly.StorageHelper.EventDao.LoadAll().Count + cly.StorageHelper.EventSegmentDao.LoadAll().Count;
        }

        /// <summary>
        /// Stores segmentation rows the way earlier versions did, which never removed them.
        /// </summary>
        private void AddLeftoverRows(Countly cly, int count)
        {
            for (int i = 0; i < count; i++) {
                cly.StorageHelper.EventSegmentDao.Save(new SegmentEntity {
                    Id = cly.StorageHelper.EventSegmentDao.GenerateNewId(),
                    EventId = -1 - i,
                    Json = "{\"level\":" + i + "}"
                });
            }
        }

        /// <summary>
        /// Once the recorded events are in a request, the database holds nothing of them outside the request queue.
        /// </summary>
        [Test]
        public void PackedEvents_LeaveNoRowsBehind()
        {
            Countly cly = InitSDK();
            for (int i = 0; i < 20; i++) {
                _ = cly.Events.RecordEventAsync("level_end", new Dictionary<string, object> { { "level", i }, { "result", "win" } });
            }
            _ = cly.Events.RecordEventAsync("no_segmentation");
            Assert.AreEqual(21, cly.StorageHelper.EventDao.LoadAll().Count);

            cly.Events.AddEventsToRequestQueue();

            Assert.AreEqual(0, StoredRows(cly));
            JArray events = JArray.Parse(CountlyUtils.ParseQueryString(cly.RequestHelper._requestRepo.Models.Single().RequestData)["events"]);
            Assert.AreEqual(21, events.Count);
            Assert.AreEqual(19, (int)events[19]["segmentation"]["level"]);
            Assert.AreEqual("win", (string)events[19]["segmentation"]["result"]);
        }

        /// <summary>
        /// Events recorded before the app closed are sent after the next start with all of their segmentation.
        /// </summary>
        [Test]
        public void StoredEvent_KeepsItsSegmentationForTheNextStart()
        {
            Dictionary<string, object> segmentation = new Dictionary<string, object> {
                { "text", "win" }, { "number", 5 }, { "decimal", 1.5 }, { "flag", true }, { "list", new List<string> { "a", "b" } }
            };
            _ = InitSDK().Events.RecordEventAsync("level_end", segmentation, 2, 3.5, 4);

            CountlyEventModel stored = RestartSDK().Events._eventRepo.Models.Single();

            Assert.AreEqual("level_end", stored.Key);
            Assert.AreEqual(2, stored.Count);
            Assert.AreEqual(3.5, stored.Sum);
            Assert.AreEqual(4, stored.Duration);
            Assert.IsTrue(JToken.DeepEquals(JObject.FromObject(segmentation), JObject.FromObject(stored.Segmentation)));
        }

        /// <summary>
        /// A start removes the segmentation rows that earlier versions left behind, and keeps the events that are not
        /// sent yet with their segmentation.
        /// </summary>
        [Test]
        public void LeftoverRows_AreRemovedAtTheNextStart()
        {
            Countly cly = InitSDK();
            _ = cly.Events.RecordEventAsync("level_end", new Dictionary<string, object> { { "level", 7 } });
            AddLeftoverRows(cly, 25);

            cly = RestartSDK();

            Assert.AreEqual(0, cly.StorageHelper.EventSegmentDao.LoadAll().Count);
            Assert.AreEqual(7, cly.Events._eventRepo.Models.Single().Segmentation["level"]);
        }

        /// <summary>
        /// The rows are removed in portions, so that a database with many of them does not hold up the start of the app.
        /// </summary>
        [Test]
        public void RemoveSome_RemovesUpToTheGivenNumberOfRows()
        {
            Countly cly = InitSDK();
            AddLeftoverRows(cly, 25);

            Assert.AreEqual(10, cly.StorageHelper.EventSegmentDao.RemoveSome(10));
            Assert.AreEqual(15, cly.StorageHelper.EventSegmentDao.LoadAll().Count);
            Assert.AreEqual(10, cly.StorageHelper.EventSegmentDao.RemoveSome(10));
            Assert.AreEqual(5, cly.StorageHelper.EventSegmentDao.RemoveSome(10));
            Assert.AreEqual(0, cly.StorageHelper.EventSegmentDao.RemoveSome(10));
            Assert.AreEqual(0, cly.StorageHelper.EventSegmentDao.LoadAll().Count);
        }

        [SetUp]
        [TearDown]
        public void End()
        {
            TestUtility.TestCleanup();
        }
    }
}
