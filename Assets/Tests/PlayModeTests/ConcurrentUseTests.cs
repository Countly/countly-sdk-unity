using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Linq;
using System.Threading;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using Plugins.CountlySDK;
using Plugins.CountlySDK.Models;
using UnityEngine;
using UnityEngine.TestTools;

namespace Assets.Tests.PlayModeTests
{
    /// <summary>
    /// Uses the SDK from several threads at the same time, while it sends its requests.
    /// </summary>
    public class ConcurrentUseTests
    {
        private const int Threads = 4;
        private const int RoundsPerThread = 150;
        private MockServer _server;

        /// <summary>
        /// Every event and every change of a user property arrives once, no request arrives twice, no call throws, and no
        /// thread waits forever.
        /// </summary>
        [UnityTest]
        public IEnumerator CallsFromManyThreads_ArriveOnce()
        {
            // The queue is long enough for all requests, as a full one drops its oldest request.
            Countly.Instance.Init(new CountlyConfiguration("concurrent_use", _server.Url).SetDeviceId("device").DisableHealthCheck()
                .SetEventQueueSizeToSend(7).SetMaxRequestQueueSize(10 * Threads * RoundsPerThread));
            ConcurrentQueue<Exception> exceptions = new ConcurrentQueue<Exception>();
            List<Thread> threads = Enumerable.Range(0, Threads).Select(number => new Thread(() => {
                try {
                    for (int round = 0; round < RoundsPerThread; round++) {
                        UseEverything(number * RoundsPerThread + round);
                    }
                } catch (Exception ex) {
                    exceptions.Enqueue(ex);
                }
            }) { IsBackground = true }).ToList();
            threads.ForEach(thread => thread.Start());

            // A virtual phone needs about a minute
            float end = Time.realtimeSinceStartup + 150;
            while (threads.Any(thread => thread.IsAlive) && Time.realtimeSinceStartup < end) {
                Countly.Instance.AttemptToSendStoredRequests();
                yield return null;
            }
            Assert.IsEmpty(exceptions);
            Assert.IsFalse(threads.Any(thread => thread.IsAlive), "a thread waits forever");

            Countly.Instance.UserProfile.Save();
            Countly.Instance.Events.AddEventsToRequestQueue();
            while (Countly.Instance.RequestHelper._requestRepo.Count > 0 && Time.realtimeSinceStartup < end) {
                Countly.Instance.AttemptToSendStoredRequests();
                yield return null;
            }
            Assert.AreEqual(0, Countly.Instance.RequestHelper._requestRepo.Count, "requests that still wait");
            List<NameValueCollection> requests = _server.Requests().Where(request => request[MockServer.PathKey] == "/i").ToList();
            CollectionAssert.AllItemsAreUnique(requests.Select(request => request["timestamp"]), "requests");
            List<int> events = requests.Where(request => request["events"] != null).SelectMany(request => JArray.Parse(request["events"]))
                .Where(e => (string)e["key"] == "event").Select(e => (int)e["segmentation"]["id"]).ToList();
            CollectionAssert.IsEmpty(Enumerable.Range(0, Threads * RoundsPerThread).Except(events), "events that did not arrive");
            CollectionAssert.AllItemsAreUnique(events, "events");
            Assert.AreEqual(Threads * RoundsPerThread, requests.Where(request => request["user_details"] != null)
                .Sum(request => (int?)JObject.Parse(request["user_details"])["custom"]["counter"]?["$inc"] ?? 0), "increments of the user property");
        }

        /// <summary>
        /// Calls the features that share the queues and the user profile.
        /// </summary>
        private static void UseEverything(int id)
        {
            Countly cly = Countly.Instance;
            _ = cly.Events.RecordEventAsync("event", new Dictionary<string, object> { { "id", id } });
            cly.UserProfile.Increment("counter");
            cly.CrashReports.AddBreadcrumbs("breadcrumb " + id);
            if (id % 10 == 0) {
                cly.Views.StopViewWithID(cly.Views.StartView("view"));
                cly.UserProfile.Save();
            }
            if (id % 25 == 0) {
                _ = cly.CrashReports.SendCrashReportAsync("crash " + id, "stack trace");
                cly.AttemptToSendStoredRequests();
            }
        }

        [SetUp]
        public void Begin()
        {
            End();
            _server = new MockServer();
        }

        [TearDown]
        public void End()
        {
            TestUtility.TestCleanup();
            PlayerPrefs.DeleteAll();
            _server?.Dispose();
        }
    }
}
