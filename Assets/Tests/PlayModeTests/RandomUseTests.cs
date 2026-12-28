using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Linq;
using System.Reflection;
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
    /// Plays games of random SDK calls and checks after each call that the requests, the ones the server has and the ones
    /// that still wait, tell what happened in the game. The number of a game decides its calls, so a failed game can be
    /// played again: the failure names the number, and "-firstRandomGame [number]" in the command line of Unity starts there.
    /// </summary>
    public class RandomUseTests
    {
        private const int Games = 25;
        private const int CallsPerGame = 60;
        private static readonly Consents[] UsedConsents = { Consents.Sessions, Consents.Events, Consents.Views, Consents.Location, Consents.Users, Consents.RemoteConfig };

        private MockServer _server;
        private MockServer _brokenServer;
        private Game _game;

        /// <summary>
        /// Every game starts without a server, gets one in the middle, and goes on while the SDK sends what has waited.
        /// </summary>
        [UnityTest]
        public IEnumerator RandomCalls_EndUpInTheRightRequests()
        {
            int first = FirstGame();
            for (int number = first; number < first + Games; number++) {
                Cleanup();
                _server = new MockServer();
                _brokenServer = new MockServer { Down = true };
                _game = new Game(number, _server);
                Play(() => _game.Start(_brokenServer.Url));

                int online = _game.Random.Next(CallsPerGame);
                for (int call = 0; call < CallsPerGame; call++) {
                    if (call == online) {
                        Play(_game.GoOnline);
                    }
                    int id = call;
                    Play(() => _game.MakeRandomCall(id));
                    if (_game.Random.Next(3) == 0) {
                        yield return null;
                        Play(() => { });
                    }
                }

                // Long enough for a request that fails after the time limit of the SDK, 30 seconds, and for its next try
                float end = Time.realtimeSinceStartup + 75;
                float lastArrival = Time.realtimeSinceStartup;
                int arrived = _server.Count;
                while ((Countly.Instance.RequestHelper._requestRepo.Count > 0 || !_game.HasItsConfig) && Time.realtimeSinceStartup < end) {
                    Countly.Instance.AttemptToSendStoredRequests();
                    yield return null;
                    if (_server.Count > arrived) {
                        arrived = _server.Count;
                        lastArrival = Time.realtimeSinceStartup;
                    }
                    if (Time.realtimeSinceStartup - lastArrival > 10) {
                        Debug.LogWarning($"Game {number}: nothing arrived for 10 seconds, {Countly.Instance.RequestHelper._requestRepo.Count} requests wait, health check: {Countly.Instance.HealthCheck.Snapshot().ToString(Newtonsoft.Json.Formatting.None)}");
                        lastArrival = Time.realtimeSinceStartup;
                    }
                }
                Play(_game.CheckThatEverythingArrivedOnce);
            }
        }

        /// <summary>
        /// Does a part of the game and checks the requests after it. A failure tells the game and all of its calls.
        /// </summary>
        private void Play(Action part)
        {
            try {
                part();
                _game.CheckRequests();
            } catch (Exception ex) {
                Assert.Fail($"Game {_game.Number} failed after these calls: {string.Join(", ", _game.Calls)}\n{ex}");
            }
        }

        /// <summary>
        /// The number of the first game: 1, or the one that the command line of Unity asks for.
        /// </summary>
        private static int FirstGame()
        {
            string[] arguments = Environment.GetCommandLineArgs();
            int option = Array.IndexOf(arguments, "-firstRandomGame");
            return option >= 0 && option + 1 < arguments.Length ? int.Parse(arguments[option + 1]) : 1;
        }

        /// <summary>
        /// Leaves no data and no server of a game.
        /// </summary>
        [TearDown]
        public void Cleanup()
        {
            TestUtility.TestCleanup();
            PlayerPrefs.DeleteAll();
            _server?.Dispose();
            _brokenServer?.Dispose();
        }

        /// <summary>
        /// One game: its calls, and what the requests have to tell because of them.
        /// </summary>
        private sealed class Game
        {
            internal readonly int Number;
            internal readonly System.Random Random;
            internal readonly List<string> Calls = new List<string>();

            private readonly MockServer _server;
            private readonly Dictionary<string, int> _playerOfDevice = new Dictionary<string, int>();
            private readonly HashSet<Consents> _consents;
            private readonly bool _requiresConsent;
            private readonly bool _automaticSessions;
            private readonly bool _automaticConfig;
            private bool _locationDisabled;
            private bool _paused;
            private int _player;
            private int _openViews;
            private int _sessions;
            private bool _manualSessionRuns;

            // Each is "[number of the player] [name]", as a request must not carry the data of another player.
            private readonly List<string> _events = new List<string>();
            private readonly List<string> _tests = new List<string>();
            private readonly List<string> _savedProperties = new List<string>();
            private readonly List<string> _unsavedProperties = new List<string>();

            /// <summary>
            /// Decides the settings of the game.
            /// </summary>
            /// <param name="number">number of the game, which decides everything in it</param>
            /// <param name="server">the server that accepts requests</param>
            internal Game(int number, MockServer server)
            {
                Number = number;
                Random = new System.Random(number);
                _server = server;
                _requiresConsent = Random.Next(2) == 0;
                _automaticSessions = Random.Next(4) != 0;
                _automaticConfig = Random.Next(4) != 0;
                _locationDisabled = Random.Next(3) == 0;
                _consents = new HashSet<Consents>(UsedConsents.Where(consent => Random.Next(2) == 0));
            }

            private bool SessionRuns => _automaticSessions && !_paused && Has(Consents.Sessions);

            /// <summary>
            /// Whether the remote config of the current device is there, if the SDK has to download it.
            /// </summary>
            internal bool HasItsConfig => !_automaticConfig || !Has(Consents.RemoteConfig) || Countly.Instance.RemoteConfigs.GetValue("device").Value != null;

            /// <summary>
            /// Initializes the SDK with a server that refuses every request.
            /// </summary>
            internal void Start(string brokenServerUrl)
            {
                CountlyConfiguration config = new CountlyConfiguration("random_use", brokenServerUrl).SetDeviceId("d").DisableHealthCheck()
                    .SetRequiresConsent(_requiresConsent).SetEventQueueSizeToSend(1 + Random.Next(20));
                config.GiveConsent(_consents.ToArray());
                if (!_automaticSessions) {
                    config.DisableAutomaticSessionTracking();
                }
                if (_automaticConfig) {
                    config.EnableRemoteConfigAutomaticTriggers();
                }
                if (_locationDisabled) {
                    config.DisableLocation();
                }
                _server.RemoteConfig = "{\"device\":\"{device_id}\"}";
                _playerOfDevice.Add("d", _player);
                Calls.Add($"init with {(_requiresConsent ? "the consents " + string.Join(" ", _consents) : "all consents")}{(_automaticSessions ? "" : ", no sessions")}{(_automaticConfig ? "" : ", no remote config")}{(_locationDisabled ? ", no location" : "")}");
                Countly.Instance.Init(config);
            }

            /// <summary>
            /// Lets the SDK reach the server that accepts requests.
            /// </summary>
            internal void GoOnline()
            {
                Calls.Add("online");
                Countly.Instance.ChangeServerUrl(_server.Url);
            }

            /// <summary>
            /// Makes a random call, and notes what the requests have to tell after it.
            /// </summary>
            /// <param name="id">number of the call, for a name that no other call uses</param>
            internal void MakeRandomCall(int id)
            {
                Countly cly = Countly.Instance;
                Consents consent = UsedConsents[Random.Next(UsedConsents.Length)];
                // A paused app makes no calls until it is back.
                switch (_paused ? 0 : Random.Next(15)) {
                    case 0:
                        // Unity can also report a state again that it has reported before.
                        _paused = Random.Next(2) == 0;
                        Calls.Add(_paused ? "pause" : "resume");
                        cly.SendMessage("OnApplicationPause", _paused);
                        break;
                    case 1:
                        Give(consent);
                        break;
                    case 2:
                        Calls.Add("remove " + consent);
                        Lose(consent);
                        cly.Consents.RemoveConsent(new[] { consent });
                        if (Random.Next(2) == 0) {
                            Give(consent);
                        }
                        break;
                    case 3:
                        Calls.Add("set location");
                        _locationDisabled &= !Has(Consents.Location);
                        cly.Location.SetLocation("DE", "Berlin", null, null);
                        break;
                    case 4:
                        Calls.Add("disable location");
                        _locationDisabled = true;
                        cly.Location.DisableLocation();
                        break;
                    case 5:
                    case 6:
                        Calls.Add("event e" + id);
                        if (Has(Consents.Events)) {
                            _events.Add($"{_player} e{id}");
                        }
                        _ = cly.Events.RecordEventAsync("e" + id);
                        break;
                    case 7:
                        Calls.Add("start view v" + id);
                        _openViews += Has(Consents.Views) ? 1 : 0;
                        cly.Views.StartView("v" + id);
                        break;
                    case 8:
                        Calls.Add("stop all views");
                        _openViews = 0;
                        cly.Views.StopAllViews(null);
                        break;
                    case 9:
                        Calls.Add("set property p" + id);
                        if (Has(Consents.Users)) {
                            _unsavedProperties.Add($"{_player} p{id}");
                        }
                        cly.UserProfile.SetProperty("p" + id, id);
                        break;
                    case 10:
                        Calls.Add("save");
                        SaveProperties();
                        cly.UserProfile.Save();
                        break;
                    case 11:
                        if (!_automaticSessions && Random.Next(4) > 0) {
                            MakeRandomSessionCall();
                            break;
                        }
                        Calls.Add("session timer");
                        SaveProperties();
                        typeof(SessionCountlyService).GetMethod("SendRequestsAndExtendSession", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(cly.Session, null);
                        break;
                    case 12:
                        Calls.Add("take part in the A/B test t" + id);
                        if (Has(Consents.RemoteConfig)) {
                            _tests.Add($"{_player} [\"t{id}\"]");
                        }
                        cly.RemoteConfigs.EnrollIntoABTestsForKeys(new[] { "t" + id });
                        break;
                    case 13:
                        Calls.Add("the same player is now d" + id);
                        _playerOfDevice.Add("d" + id, _player);
                        _ = cly.Device.ChangeDeviceIdWithMerge("d" + id);
                        break;
                    default:
                        Calls.Add("the next player is d" + id);
                        SaveProperties();
                        _playerOfDevice.Add("d" + id, ++_player);
                        _manualSessionRuns = false;
                        UsedConsents.ToList().ForEach(Lose);
                        _openViews = 0;
                        _ = cly.Device.ChangeDeviceIdWithoutMerge("d" + id);
                        break;
                }
            }

            /// <summary>
            /// Begins, updates or ends a session, also when the call is out of order.
            /// </summary>
            private void MakeRandomSessionCall()
            {
                int call = Random.Next(3);
                Calls.Add(new[] { "begin", "update", "end" }[call] + " session");
                if (call == 0) {
                    _manualSessionRuns |= Has(Consents.Sessions);
                    Countly.Instance.Sessions.BeginSession();
                } else if (call == 1) {
                    Countly.Instance.Sessions.UpdateSession();
                } else {
                    _manualSessionRuns = false;
                    Countly.Instance.Sessions.EndSession();
                }
            }

            /// <summary>
            /// Compares the requests with what happened in the game so far.
            /// </summary>
            internal void CheckRequests()
            {
                // The queue is read first: a request that arrives in between is then in both lists, and not in none.
                List<NameValueCollection> waiting = Countly.Instance.RequestHelper._requestRepo.Models.Select(request => CountlyUtils.ParseQueryString(request.RequestData)).ToList();
                List<NameValueCollection> requests = Arrived();
                HashSet<string> arrived = new HashSet<string>(requests.Select(request => request["timestamp"]));
                requests.AddRange(waiting.Where(request => !arrived.Contains(request["timestamp"])));

                CheckSessions(requests);
                CheckProperties(requests);
                CheckRemoteConfig(requests);
                List<KeyValuePair<int, JObject>> events = requests.Where(request => request["events"] != null)
                    .SelectMany(request => JArray.Parse(request["events"]).Select(e => new KeyValuePair<int, JObject>(PlayerOf(request), (JObject)e)))
                    .Concat(Countly.Instance.Events._eventRepo.Models.Select(e => new KeyValuePair<int, JObject>(_player, JObject.FromObject(e)))).ToList();
                CollectionAssert.AreEqual(_events, events.Where(e => !((string)e.Value["key"]).StartsWith("[CLY]_")).Select(e => $"{e.Key} {e.Value["key"]}"), "events");
                List<JObject> views = events.Where(e => (string)e.Value["key"] == "[CLY]_view").Select(e => e.Value).ToList();
                int started = views.Count(view => view["segmentation"]["visit"] != null);
                Assert.AreEqual(_paused ? 0 : _openViews, started - (views.Count - started), "views that started and did not end");
            }

            /// <summary>
            /// The server has every request once, and nothing waits any more.
            /// </summary>
            internal void CheckThatEverythingArrivedOnce()
            {
                Assert.AreEqual(0, Countly.Instance.RequestHelper._requestRepo.Count, "requests that still wait");
                CollectionAssert.AllItemsAreUnique(Arrived().Select(request => request["timestamp"]), "requests that arrived");
            }

            /// <summary>
            /// Every session begins once and ends once, for the same player, and begins with the location that applies.
            /// </summary>
            private void CheckSessions(List<NameValueCollection> requests)
            {
                bool runs = false;
                int player = 0;
                foreach (NameValueCollection request in requests) {
                    Assert.IsFalse(PlayerOf(request) < player, "request of an earlier player");
                    Assert.IsFalse(PlayerOf(request) > player && runs, "session that goes on for the next player");
                    player = PlayerOf(request);
                    if (request["begin_session"] != null) {
                        Assert.IsFalse(runs, "session that begins in another one");
                        runs = true;
                    } else if (request["end_session"] != null || request["session_duration"] != null) {
                        Assert.IsTrue(runs, "end or update without a session");
                        runs = request["end_session"] == null;
                    }
                }
                Assert.AreEqual(SessionRuns || _manualSessionRuns, runs, "a session runs");

                List<NameValueCollection> begins = requests.Where(request => request["begin_session"] != null).ToList();
                if (begins.Count > _sessions) {
                    _sessions = begins.Count;
                    Assert.AreEqual(_locationDisabled || !Has(Consents.Location), begins.Last()["location"] == "", "the new session erases the location");
                }
            }

            /// <summary>
            /// Every saved user property is there. An unsaved one can be, as the SDK also saves by itself.
            /// </summary>
            private void CheckProperties(List<NameValueCollection> requests)
            {
                List<string> sent = requests.Where(request => request["user_details"] != null)
                    .SelectMany(request => ((JObject)JObject.Parse(request["user_details"])["custom"]).Properties().Select(property => $"{PlayerOf(request)} {property.Name}")).ToList();
                CollectionAssert.IsSubsetOf(_savedProperties, sent, "saved user properties");
                _savedProperties.AddRange(sent.Where(_unsavedProperties.Remove));
                CollectionAssert.AreEquivalent(_savedProperties, sent, "user properties");
            }

            /// <summary>
            /// The app never has the values of an earlier device. The download for a device ID that the player changed to comes after
            /// the request that tells the server about this change. The player takes part in every A/B test once.
            /// </summary>
            private void CheckRemoteConfig(List<NameValueCollection> requests)
            {
                object device = Countly.Instance.RemoteConfigs.GetValue("device").Value;
                Assert.IsTrue(device == null || (string)device == Countly.Instance.Device.DeviceId, "values of the device " + device);
                CollectionAssert.AreEqual(_tests, requests.Where(request => request["method"] == "ab").Select(request => $"{PlayerOf(request)} {request["keys"]}"), "A/B tests");

                List<NameValueCollection> all = _server.Requests();
                foreach (NameValueCollection download in all.Where(request => request["method"] == "rc")) {
                    Assert.IsTrue(_automaticConfig, "download that nobody asked for");
                    int merge = all.FindIndex(request => request["old_device_id"] != null && request["device_id"] == download["device_id"]);
                    bool isKnown = merge >= 0 ? merge < all.IndexOf(download) : !requests.Any(request => request["old_device_id"] != null && request["device_id"] == download["device_id"]);
                    Assert.IsTrue(isKnown, "download before the merge request of " + download["device_id"]);
                }
            }

            /// <summary>
            /// The requests that came through the queue. Only the ones for A/B tests go to another endpoint.
            /// </summary>
            private List<NameValueCollection> Arrived()
            {
                return _server.Requests().Where(request => request[MockServer.PathKey] == "/i" || request["method"] == "ab").ToList();
            }

            private int PlayerOf(NameValueCollection request)
            {
                return _playerOfDevice[request["device_id"]];
            }

            private bool Has(Consents consent)
            {
                return !_requiresConsent || _consents.Contains(consent);
            }

            private void Give(Consents consent)
            {
                Calls.Add("give " + consent);
                if (_requiresConsent) {
                    _consents.Add(consent);
                }
                Countly.Instance.Consents.GiveConsent(new[] { consent });
            }

            /// <summary>
            /// Notes that a consent is gone, and with it what the SDK was about to record for it.
            /// </summary>
            private void Lose(Consents consent)
            {
                if (_requiresConsent && _consents.Remove(consent)) {
                    if (consent == Consents.Users) {
                        _unsavedProperties.Clear();
                    } else if (consent == Consents.Views) {
                        _openViews = 0;
                    } else if (consent == Consents.Sessions) {
                        _manualSessionRuns = false;
                    }
                }
            }

            private void SaveProperties()
            {
                _savedProperties.AddRange(_unsavedProperties);
                _unsavedProperties.Clear();
            }
        }
    }
}
