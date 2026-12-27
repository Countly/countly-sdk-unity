using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Plugins.CountlySDK.Enums;
using Plugins.CountlySDK.Helpers;
using Plugins.CountlySDK.Models;
using Plugins.CountlySDK.Persistance.Repositories.Impls;

namespace Plugins.CountlySDK.Services
{
    public class EventCountlyService : AbstractBaseService
    {
        private bool isQueueBeingProcessed = false;
        private const int MinEventsPerRequest = 100;
        private const int MaxEventsInQueue = 1000;
        string previousEventID = "";
        internal readonly NonViewEventRepository _eventRepo;
        private readonly NonViewEventRepository _heldEvents;
        internal readonly IDictionary<string, DateTime> _timedEvents;
        internal ISafeIDGenerator safeEventIDGenerator;
        internal IViewIDProvider viewIDProvider;
        private readonly RequestCountlyHelper _requestCountlyHelper;
        private readonly CountlyUtils _utils;
        internal EventCountlyService(CountlyConfiguration configuration, CountlyLogHelper logHelper, RequestCountlyHelper requestCountlyHelper, NonViewEventRepository nonViewEventRepo, ConsentCountlyService consentService, CountlyUtils utils) : base(configuration, logHelper, consentService)
        {
            Log.Debug("[EventCountlyService] Initializing.");

            _eventRepo = nonViewEventRepo;
            _heldEvents = new NonViewEventRepository(null, null, logHelper);
            _requestCountlyHelper = requestCountlyHelper;
            _timedEvents = new Dictionary<string, DateTime>();
            safeEventIDGenerator = configuration.SafeEventIDGenerator;
            _utils = utils;
        }

        /// <summary>
        /// The number of recorded events at which they are moved into a request.
        /// </summary>
        private int EventQueueSize => Math.Min(_configuration.GetEventQueueSizeToSend(), MaxEventsInQueue);

        /// <summary>
        /// The queue that new events go to. It exists only in memory while the user has not decided about the consent.
        /// </summary>
        private NonViewEventRepository CurrentQueue => _consentService.IsUndecided ? _heldEvents : _eventRepo;

        /// <summary>
        /// Add all recorded events to request queue
        /// </summary>
        internal void CancelAllTimedEvents()
        {
            _timedEvents.Clear();
        }

        /// <summary>
        /// Moves the recorded events into a request. Usually there are not more than fit into one. When an earlier version could
        /// not send the events of a player, there can be many thousands. Each call moves only a part of them then, so that the app
        /// does not stand still.
        /// </summary>
        /// <param name="all">true to move all of them, for example before the device ID changes</param>
        internal void AddEventsToRequestQueue(bool all = false)
        {
            Log.Debug("[EventCountlyService] AddEventsToRequestQueue, Start");

            NonViewEventRepository queue = CurrentQueue;
            if (queue.Models.Count == 0) {
                Log.Debug("[EventCountlyService] AddEventsToRequestQueue, Event queue is empty!");
                return;
            }

            if (isQueueBeingProcessed) {
                Log.Verbose("[EventCountlyService] AddEventsToRequestQueue, Event queue being processed!");
                return;
            }
            isQueueBeingProcessed = true;

            try {
                int eventsPerRequest = Math.Max(MinEventsPerRequest, EventQueueSize);
                do {
                    List<CountlyEventModel> events = queue.Models.Take(eventsPerRequest).ToList();
                    Dictionary<string, object> requestParams = new Dictionary<string, object>
                    {
                        {
                            "events", JsonConvert.SerializeObject(events, Formatting.None,
                                new JsonSerializerSettings { NullValueHandling = NullValueHandling.Ignore })
                        }
                    };

                    _requestCountlyHelper.AddToRequestQueue(requestParams, isRecordedBefore: true);

                    Log.Debug($"[EventCountlyService] AddEventsToRequestQueue, Remove events from event queue, count: [{events.Count}]");
                    queue.DequeueMany(events.Count);
                } while (all && queue.Models.Count > 0);
            } finally {
                isQueueBeingProcessed = false;
            }

            Log.Debug("[EventCountlyService] AddEventsToRequestQueue, End");
        }

        /// <summary>
        /// Stores the held events behind the stored ones.
        /// </summary>
        internal void StoreHeldEvents()
        {
            _eventRepo.TakeOver(_heldEvents, int.MaxValue);
        }

        /// <summary>
        /// Deletes the held events.
        /// </summary>
        internal void DropHeldEvents()
        {
            _heldEvents.Clear();
        }

        // <summary>
        /// An internal method to record an event to the server with segmentation.
        /// </summary>
        /// <param name="key">event key</param>
        /// <param name="segmentation">custom segmentation you want to set, leave null if you don't want to add anything</param>
        /// <param name="count">how many of these events have occurred, default value is "1"</param>
        /// <param name="sum">set sum if needed, default value is "0"</param>
        /// <param name="duration">set sum if needed, default value is "0"</param>
        /// <returns></returns>
        internal async Task RecordEventInternal(string key, IDictionary<string, object> segmentation = null,
            int? count = 1, double? sum = 0, double? duration = null, string eventIDOverride = null)
        {
            Consents consent = ConsentOf(key);
            if (IgnoreWhileTrackingIsOff("RecordEventInternal", consent) || !_consentService.CheckConsentInternal(consent)) {
                return;
            }

            if (string.IsNullOrEmpty(key) || string.IsNullOrWhiteSpace(key)) {
                Log.Warning($"[EventCountlyService] RecordEventInternal, Event key ['{key}'] isn't valid.");
                Log.RecordLogCode("w701", HealthCheckCountlyService.AreaEvents);
                return;
            }

            if (_configuration.EnableTestMode) {
                return;
            }

            BehaviorSettingsModel settings = _configuration.BehaviorSettings;
            if (!settings.AllowsEvent(key)) {
                Log.Debug($"[EventCountlyService] RecordEventInternal, the server's settings filter out the event: [{key}]");
                return;
            }
            segmentation = settings.FilterSegmentation(key, segmentation);

            bool isInternalEvent = CountlyEventModel.IsInternalEvent(key);
            if (!isInternalEvent && key.Length > _configuration.GetMaxKeyLength()) {
                Log.Warning($"[EventCountlyService] RecordEventInternal, Max allowed key length is [{_configuration.GetMaxKeyLength()}]");
                Log.RecordLogCode("w201");
                key = key.Substring(0, _configuration.GetMaxKeyLength());
            }

            if (count < 1) {
                Log.Warning($"[EventCountlyService] RecordEventInternal, the count: [{count}] of the event: [{key}] is below 1, 1 is used.");
                Log.RecordLogCode("w750", HealthCheckCountlyService.AreaEvents);
                count = 1;
            }
            if (sum.HasValue && !IsFinite(sum.Value)) {
                Log.Warning($"[EventCountlyService] RecordEventInternal, the sum: [{sum}] of the event: [{key}] is not a number, it is ignored.");
                Log.RecordLogCode("w750", HealthCheckCountlyService.AreaEvents);
                sum = 0;
            }
            if (duration.HasValue && (duration < 0 || !IsFinite(duration.Value))) {
                Log.Warning($"[EventCountlyService] RecordEventInternal, the duration: [{duration}] of the event: [{key}] is negative or not a number, it is ignored.");
                Log.RecordLogCode("w750", HealthCheckCountlyService.AreaEvents);
                duration = null;
            }

            string pvid = null; // previous view id
            string cvid = null; // current view id
            string eventID;

            if (_utils.IsNullEmptyOrWhitespace(eventIDOverride)) {
                Log.Info("[EventCountlyService] RecordEventInternal, provided eventIDOverride value is null, empty or whitespace. Will generate a new one.");
                eventID = safeEventIDGenerator.GenerateValue();
            } else {
                eventID = eventIDOverride;
            }

            if (viewIDProvider != null) {
                if (key.Equals(CountlyEventModel.ViewEvent)) {
                    pvid = viewIDProvider.GetPreviousViewId();
                } else {
                    cvid = viewIDProvider.GetCurrentViewId();
                }
            }

            // The server needs the SDK's own segmentation keys, so the limits do not apply to them. View events have keys of the app too.
            ICollection<string> reservedKeys = isInternalEvent ? segmentation?.Keys : null;
            if (key.Equals(CountlyEventModel.ViewEvent)) {
                reservedKeys = CountlyEventModel.ReservedViewSegmentationKeys;
            }
            IDictionary<string, object> segments = RemoveSegmentInvalidDataTypes(segmentation, reservedKeys);
            segments = FixSegmentKeysAndValues(segments, reservedKeys, key.Equals(CountlyEventModel.ViewEvent));

            //before each event is recorded, check if user profile data needs to be saved
            Countly.Instance.UserProfile.Save();

            if (isInternalEvent) {
                CountlyEventModel @event = new CountlyEventModel(key, segments, count, sum, duration, eventID, pvid, cvid, null);
                await RecordEventAsync(@event);
            } else {
                CountlyEventModel @event = new CountlyEventModel(key, segments, count, sum, duration, eventID, pvid, cvid, previousEventID);
                previousEventID = eventID;
                await RecordEventAsync(@event);
            }
        }

        /// <summary>
        /// An internal function to add an event to event queue.
        /// </summary>
        /// <param name="event">an event</param>
        /// <returns></returns>
        internal async Task RecordEventAsync(CountlyEventModel @event)
        {
            Log.Debug($"[EventCountlyService] RecordEventAsync, event: [{@event.ToString()}]");

            if (_configuration.EnableTestMode || IgnoreWhileTrackingIsOff("RecordEventAsync", ConsentOf(@event.Key))) {
                return;
            }

            NonViewEventRepository queue = CurrentQueue;
            queue.Enqueue(@event);

            if (queue.Count >= EventQueueSize) {
                AddEventsToRequestQueue();
                await _requestCountlyHelper.ProcessQueue();
            }
        }

        /// <summary>
        /// The consent that an event needs. An event of the SDK itself needs the one of its feature.
        /// </summary>
        private static Consents ConsentOf(string key)
        {
            switch (key) {
                case CountlyEventModel.ViewEvent:
                    return Consents.Views;
                case CountlyEventModel.StarRatingEvent:
                    return Consents.StarRating;
                case CountlyEventModel.PushActionEvent:
                    return Consents.Push;
                case CountlyEventModel.ViewActionEvent:
                    return Consents.Clicks;
                case CountlyEventModel.NPSEvent:
                case CountlyEventModel.SurveyEvent:
                    return Consents.Feedback;
                case CountlyEventModel.OrientationEvent:
                    return Consents.Users;
                default:
                    return Consents.Events;
            }
        }

        /// <summary>
        /// Start a timed event.
        /// </summary>
        /// <param name="key">event key</param>
        /// <returns></returns>
        public void StartEvent(string key)
        {
            lock (LockObj) {
                Log.Info($"[EventCountlyService] StartEvent, key: [{key}]");
                Log.RecordUsage(HealthCheckCountlyService.AreaEvents, "start");

                if (IgnoreWhileTrackingIsOff("StartEvent", Consents.Events) || !_consentService.CheckConsentInternal(Consents.Events)) {
                    return;
                }

                if (string.IsNullOrEmpty(key) || string.IsNullOrWhiteSpace(key)) {
                    Log.Warning($"[EventCountlyService] StartEvent, The event key: [{key}] isn't valid.");
                    Log.RecordLogCode("w700", HealthCheckCountlyService.AreaEvents);
                    return;
                }

                if (_timedEvents.ContainsKey(key)) {
                    Log.Warning($"[EventCountlyService] StartEvent, Event with key: [{key}] has already started.");
                    Log.RecordLogCode("w722", HealthCheckCountlyService.AreaEvents);
                    return;
                }

                TimeMetricModel timeModel = TimeMetricModel.GetTimeZoneInfoForRequest();
                _timedEvents.Add(key, DateTime.UtcNow);
            }
        }

        /// <summary>
        /// Cancel a timed event.
        /// </summary>
        /// <param name="key">event key</param>
        /// <returns></returns>
        public void CancelEvent(string key)
        {
            lock (LockObj) {
                Log.Info($"[EventCountlyService] CancelEvent, key: [{key}]");
                Log.RecordUsage(HealthCheckCountlyService.AreaEvents, "cancel");

                if (!_consentService.CheckConsentInternal(Consents.Events)) {
                    return;
                }

                if (string.IsNullOrEmpty(key) || string.IsNullOrWhiteSpace(key)) {
                    Log.Warning($"[EventCountlyService] CancelEvent, The event key: [{key}] isn't valid.");
                    Log.RecordLogCode("w700", HealthCheckCountlyService.AreaEvents);
                    return;
                }

                if (!_timedEvents.ContainsKey(key)) {
                    Log.Warning($"[EventCountlyService] CancelEvent, Time event with key: [{key}] doesn't exist.");
                    Log.RecordLogCode("w721", HealthCheckCountlyService.AreaEvents);
                    return;
                }

                _timedEvents.Remove(key);
            }
        }

        /// <summary>
        /// End a timed event.
        /// </summary>
        /// <param name="key">event key</param>
        /// <param name="segmentation">custom segmentation you want to set, leave null if you don't want to add anything</param>
        /// <param name="count">how many of these events have occurred, default value is "1"</param>
        /// <param name="sum">set sum if needed, default value is "0"</param>
        /// <returns></returns>
        public void EndEvent(string key, IDictionary<string, object> segmentation = null, int? count = 1, double? sum = 0)
        {
            lock (LockObj) {
                Log.Info($"[EventCountlyService] EndEvent, key: [{key}], segmentation: [{segmentation}], count: [{count}], sum: [{sum}]");
                Log.RecordUsage(HealthCheckCountlyService.AreaEvents, "end");

                if (IgnoreWhileTrackingIsOff("EndEvent", Consents.Events) || !_consentService.CheckConsentInternal(Consents.Events)) {
                    return;
                }

                if (string.IsNullOrEmpty(key) || string.IsNullOrWhiteSpace(key)) {
                    Log.Warning($"[EventCountlyService] EndEvent, The event key: [{key}] isn't valid.");
                    Log.RecordLogCode("w700", HealthCheckCountlyService.AreaEvents);
                    return;
                }

                if (!_timedEvents.ContainsKey(key)) {
                    Log.Warning($"[EventCountlyService] EndEvent, Time event with key: [{key}] doesn't exist.");
                    Log.RecordLogCode("w720", HealthCheckCountlyService.AreaEvents);
                    return;
                }

                DateTime startTime = _timedEvents[key];
                double duration = Math.Max(0, (DateTime.UtcNow - startTime).TotalSeconds);

                // Route through the same pipeline as the normal record path so timed events get
                // segmentation sanitization, key-length truncation, and event-id/peid generation.
                _ = RecordEventInternal(key, segmentation, count, sum, duration);
                _timedEvents.Remove(key);
            }
        }

        /// <summary>
        /// Report an event to the server with segmentation.
        /// </summary>
        /// <param name="key">event key</param>
        /// <param name="segmentation">custom segmentation you want to set, leave null if you don't want to add anything</param>
        /// <param name="count">how many of these events have occurred, default value is "1"</param>
        /// <param name="sum">set sum if needed, default value is "0"</param>
        /// <param name="duration">set duration if needed, default value is "null"</param>
        /// <returns></returns>
        public async Task RecordEventAsync(string key, IDictionary<string, object> segmentation = null,
            int? count = 1, double? sum = 0, double? duration = null)
        {
            lock (LockObj) {
                Log.Info($"[EventCountlyService] RecordEventAsync, key: [{key}], segmentation: [{segmentation}], count: [{count}], sum: [{sum}], duration: [{duration}]");
                Log.RecordUsage(HealthCheckCountlyService.AreaEvents, "record");

                _ = RecordEventInternal(key, segmentation, count, sum, duration);
            }

            await Task.CompletedTask;
        }

        #region override Methods
        internal override void ConsentChanged(List<Consents> updatedConsents, bool newConsentValue, ConsentChangedAction action)
        {
            if (updatedConsents.Contains(Consents.Events) && !newConsentValue) {
                CancelAllTimedEvents();
            }
        }

        internal override void ForgetUser()
        {
            DropHeldEvents();
            previousEventID = "";
        }
        #endregion
    }
}