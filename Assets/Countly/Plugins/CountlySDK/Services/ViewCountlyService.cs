using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Plugins.CountlySDK.Enums;
using Plugins.CountlySDK.Helpers;
using Plugins.CountlySDK.Models;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Plugins.CountlySDK.Services
{
    public class ViewCountlyService : AbstractBaseService, IViewModule, IViewIDProvider
    {
        private class ViewData
        {
            public string ViewID;
            public long ViewStartTimeMs; // If this is 0, the view is not started yet or was paused
            public string ViewName;
            public string FullViewName; // The name as the app gave it, before it was cut to the key length limit
            public bool IsAutoStoppedView; // Views started with "startAutoStoppedView" would have this as "true".
            public Scene? Scene; // The scene the SDK started the view for, or null for a view of the app
            public bool WaitsForApp; // The view was stopped, or not started yet, because the app is in the background. It starts when the app comes back
            public int StartOrder; // The place of the view among the ones the app started
            public Dictionary<string, object> StartSegmentation; // The segmentation the view was started with
            public Dictionary<string, object> ViewSegmentation;
        }
        private string currentViewID;
        private string previousViewID;
        private readonly string viewEventKey = "[CLY]_view";
        // By the ID the start call returned. The ID in the view data is the one of the latest start event, or null before the first one.
        readonly Dictionary<string, ViewData> viewDataMap = new Dictionary<string, ViewData>();
        readonly Dictionary<string, object> automaticViewSegmentation = new Dictionary<string, object>();
        internal bool _isFirstView = true;
        private bool _isAppInBackground;
        private int _startedViews;
        internal readonly EventCountlyService _eventService;
        internal readonly Countly _cly;
        internal readonly CountlyUtils _utils;
        internal ISafeIDGenerator safeViewIDGenerator;
        readonly string[] reservedSegmentationKeysViews = CountlyEventModel.ReservedViewSegmentationKeys;
        private readonly Dictionary<string, DateTime> _viewToLastViewStartTime = new Dictionary<string, DateTime>();
        internal ViewCountlyService(Countly countly, CountlyUtils utils, CountlyConfiguration configuration, CountlyLogHelper logHelper, EventCountlyService eventService, ConsentCountlyService consentService) : base(configuration, logHelper, consentService)
        {
            Log.Debug("[ViewCountlyService] Initializing.");
            _cly = countly;
            _utils = utils;
            eventService.viewIDProvider = this;
            _eventService = eventService;
            safeViewIDGenerator = configuration.SafeViewIDGenerator;
        }

        #region PublicAPI
        /// <summary>
        /// Returns the current ViewID
        /// </summary>
        public string GetCurrentViewId()
        {
            return currentViewID == null ? "" : currentViewID;
        }

        /// <summary>
        /// Returns the previous ViewID
        /// </summary>
        public string GetPreviousViewId()
        {
            return previousViewID == null ? "" : previousViewID;
        }

        /// <summary>
        /// Manually starts a view with the given name.
        /// It can be used to open multiple views in parallel.
        /// </summary>
        /// <param name="viewName">Name of the view</param>
        /// <returns>ViewId</returns>
        public string StartView(string viewName)
        {
            lock (LockObj) {
                Log.Info($"[ViewCountlyService] StartView, viewName: [{viewName}]");
                Log.RecordUsage(HealthCheckCountlyService.AreaViews, "start");
                if (IgnoreWhileScenesAreTracked(nameof(StartView))) {
                    return null;
                }
                return StartViewInternal(viewName, null, false);
            }
        }

        /// <summary>
        /// Manually starts a view with the given name.
        /// It can be used to open multiple views in parallel.
        /// </summary>
        /// <param name="viewName">Name of the view</param>
        /// <param name="viewSegmentation">Segmentation that will be added to the view, set 'null' if none should be added</param>
        /// <returns>ViewId</returns>
        public string StartView(string viewName, Dictionary<string, object> viewSegmentation)
        {
            lock (LockObj) {
                LogSegmentation(viewSegmentation, $"[ViewCountlyService] StartView, viewName: [{viewName}], segmentation: ");
                Log.RecordUsage(HealthCheckCountlyService.AreaViews, "start");
                if (IgnoreWhileScenesAreTracked(nameof(StartView))) {
                    return null;
                }
                return StartViewInternal(viewName, viewSegmentation, false);
            }
        }

        /// <summary>
        /// Manually starts a view with the given name. Starting any other view or calling this again, 
        /// closes the one that's opened automatically. <br/>
        /// This ensures a 'one view at a time' flow.
        /// </summary>
        /// <param name="viewName">Name of the view</param>
        /// <returns>ViewId</returns>
        public string StartAutoStoppedView(string viewName)
        {
            lock (LockObj) {
                Log.Info($"[ViewCountlyService] StartAutoStoppedView, viewName: [{viewName}]");
                return StartAutoStoppedView(viewName, null);
            }
        }

        /// <summary>
        /// Manually starts a view with the given name. Starting any other view or calling this again, 
        /// closes the one that's opened automatically. <br/>
        /// This ensures a 'one view at a time' flow.
        /// </summary>
        /// <param name="viewName">Name of the view</param>
        /// <param name="viewSegmentation">Segmentation that will be added to the view, set 'null' if none should be added</param>
        /// <returns>ViewId</returns>
        public string StartAutoStoppedView(string viewName, Dictionary<string, object> viewSegmentation)
        {
            lock (LockObj) {
                LogSegmentation(viewSegmentation, $"[ViewCountlyService] StartAutoStoppedView, viewName: [{viewName}], segmentation: ");
                Log.RecordUsage(HealthCheckCountlyService.AreaViews, "startAuto");
                if (IgnoreWhileScenesAreTracked(nameof(StartAutoStoppedView))) {
                    return null;
                }
                return StartViewInternal(viewName, viewSegmentation, true);
            }
        }

        /// <summary>
        /// Stops a view with the given name if it is open
        /// If multiple views with same name are open, last opened view will be closed.
        /// </summary>
        /// <param name="viewName">Name of the view</param>
        public void StopViewWithName(string viewName)
        {
            lock (LockObj) {
                Log.Info($"[ViewCountlyService] StopViewWithName, viewName: [{viewName}]");
                Log.RecordUsage(HealthCheckCountlyService.AreaViews, "stop");
                if (IgnoreWhileScenesAreTracked(nameof(StopViewWithName))) {
                    return;
                }
                StopViewWithNameInternal(viewName, null);
            }
        }

        /// <summary>
        /// Stops a view with the given name if it is open
        /// If multiple views with same name are open, last opened view will be closed.
        /// </summary>
        /// <param name="viewName">Name of the view</param>
        /// <param name="viewSegmentation">Segmentation that will be added to the view, set 'null' if none should be added</param>
        public void StopViewWithName(string viewName, Dictionary<string, object> viewSegmentation)
        {
            lock (LockObj) {
                LogSegmentation(viewSegmentation, $"[ViewCountlyService] StopViewWithName, viewName: [{viewName}], segmentation: ");
                Log.RecordUsage(HealthCheckCountlyService.AreaViews, "stop");
                if (IgnoreWhileScenesAreTracked(nameof(StopViewWithName))) {
                    return;
                }
                StopViewWithNameInternal(viewName, viewSegmentation);
            }
        }

        /// <summary>
        /// Stops a view with the given ID if it is open
        /// </summary>
        /// <param name="viewID">ID of the view</param>
        public void StopViewWithID(string viewID)
        {
            lock (LockObj) {
                Log.Info($"[ViewCountlyService] StopViewWithID, viewID: [{viewID}]");
                Log.RecordUsage(HealthCheckCountlyService.AreaViews, "stop");
                if (IgnoreWhileScenesAreTracked(nameof(StopViewWithID))) {
                    return;
                }
                StopViewWithIDInternal(viewID, null);
            }
        }

        /// <summary>
        /// Stops a view with the given ID if it is open
        /// </summary>
        /// <param name="viewID">ID of the view</param>
        /// <param name="viewSegmentation">Segmentation that will be added to the view, set 'null' if none should be added</param>
        public void StopViewWithID(string viewID, Dictionary<string, object> viewSegmentation)
        {
            lock (LockObj) {
                LogSegmentation(viewSegmentation, $"[ViewCountlyService] StopViewWithID, viewID: [{viewID}], segmentation: ");
                Log.RecordUsage(HealthCheckCountlyService.AreaViews, "stop");
                if (IgnoreWhileScenesAreTracked(nameof(StopViewWithID))) {
                    return;
                }
                StopViewWithIDInternal(viewID, viewSegmentation);
            }
        }

        /// <summary>
        /// Pauses a view with the given ID
        /// </summary>
        /// <param name="viewID">ID of the view</param>
        public void PauseViewWithID(string viewID)
        {
            lock (LockObj) {
                Log.Info($"[ViewCountlyService] PauseViewWithID, viewID: [{viewID}]");
                Log.RecordUsage(HealthCheckCountlyService.AreaViews, "pause");
                if (IgnoreWhileScenesAreTracked(nameof(PauseViewWithID))) {
                    return;
                }
                PauseViewWithIDInternal(viewID);
            }
        }

        /// <summary>
        /// Resumes a view with the given ID
        /// </summary>
        /// <param name="viewID">ID of the view</param>
        public void ResumeViewWithID(string viewID)
        {
            lock (LockObj) {
                Log.Info($"[ViewCountlyService] ResumeViewWithID, viewID: [{viewID}]");
                Log.RecordUsage(HealthCheckCountlyService.AreaViews, "resume");
                if (IgnoreWhileScenesAreTracked(nameof(ResumeViewWithID))) {
                    return;
                }
                ResumeViewWithIDInternal(viewID);
            }
        }

        /// <summary>
        /// Stops all views and records a segmentation if set
        /// </summary>
        /// <param name="viewSegmentation">Segmentation that will be added, set 'null' if none should be added</param>
        public void StopAllViews(Dictionary<string, object> viewSegmentation)
        {
            lock (LockObj) {
                LogSegmentation(viewSegmentation, $"[ViewCountlyService] StopAllViews, segmentation: ");
                Log.RecordUsage(HealthCheckCountlyService.AreaViews, "stopAll");
                if (IgnoreWhileScenesAreTracked(nameof(StopAllViews))) {
                    return;
                }
                StopAllViewsInternal(viewSegmentation);
            }
        }

        /// <summary>
        /// Set a segmentation to be recorded with all views
        /// </summary>
        /// <param name="viewSegmentation">Global View Segmentation</param>
        public void SetGlobalViewSegmentation(Dictionary<string, object> viewSegmentation)
        {
            lock (LockObj) {
                LogSegmentation(viewSegmentation, $"[ViewCountlyService] SetGlobalViewSegmentation, segmentation: ");
                SetGlobalViewSegmentationInternal(viewSegmentation);
            }
        }

        /// <summary>
        /// Updates the segmentation of a view with view id.
        /// </summary>
        /// <param name="viewID">ID of the view</param>
        /// <param name="viewSegmentation">Segmentation that will be added to the view</param>
        public void AddSegmentationToViewWithID(string viewID, Dictionary<string, object> viewSegmentation)
        {
            lock (LockObj) {
                LogSegmentation(viewSegmentation, $"[ViewCountlyService] AddSegmentationToViewWithID, for view ID: [{viewID}]");
                AddSegmentationToViewWithIDInternal(viewID, viewSegmentation);
            }
        }

        /// <summary>
        /// Updates the segmentation of a view with view name.
        /// If multiple views with same name are open, last opened view will be updated.
        /// </summary>
        /// <param name="viewName">Name of the view</param>
        /// <param name="viewSegmentation">Segmentation that will be added to the view</param>
        public void AddSegmentationToViewWithName(string viewName, Dictionary<string, object> viewSegmentation)
        {
            lock (LockObj) {
                LogSegmentation(viewSegmentation, $"[ViewCountlyService] AddSegmentationToViewWithName, for viewName: [{viewName}]");
                AddSegmentationToViewWithNameInternal(viewName, viewSegmentation);
            }
        }

        /// <summary>
        /// Updates the global segmentation
        /// </summary>
        /// <param name="viewSegmentation">Segmentation that will be added to the view</param>
        public void UpdateGlobalViewSegmentation(Dictionary<string, object> viewSegmentation)
        {
            lock (LockObj) {
                LogSegmentation(viewSegmentation, $"[ViewCountlyService] UpdateGlobalViewSegmentation, segmentation: ");
                UpdateGlobalViewSegmentationInternal(viewSegmentation);
            }
        }
        #endregion
        #region InternalMethods
        /// <summary>
        /// Ignores a call of the app that starts, stops, pauses or resumes a view while the SDK tracks the scenes, so that the two do
        /// not record the same screen.
        /// </summary>
        /// <param name="call">name of the call, for the log</param>
        /// <returns>whether the call has to be ignored</returns>
        private bool IgnoreWhileScenesAreTracked(string call)
        {
            if (!_configuration.IsAutomaticViewTrackingEnabled) {
                return false;
            }

            Log.Warning($"[ViewCountlyService] {call}, automatic view tracking is active, ignoring the call.");
            Log.RecordLogCode("w740", HealthCheckCountlyService.AreaViews);
            return true;
        }

        /// <summary>
        /// Starts the view of the active scene, unless it runs already. Does nothing without automatic view tracking.
        /// </summary>
        internal void StartViewOfScene()
        {
            // Unity lets only the main thread ask for the scene
            CountlyMainThreadHandler.Instance.RunOnMainThread(() => {
                lock (LockObj) {
                    if (!viewDataMap.Values.Any(view => view.Scene != null)) {
                        StartViewOfScene(SceneManager.GetActiveScene());
                    }
                }
            });
        }

        private void StartViewOfScene(Scene scene)
        {
            if (!_configuration.IsAutomaticViewTrackingEnabled || !_consentService.CheckConsentInternal(Consents.Views)) {
                return;
            }

            if (string.IsNullOrEmpty(scene.name) || _configuration.AutomaticViewTrackingExclusions.Contains(scene.name)) {
                Log.Debug($"[ViewCountlyService] StartViewOfScene, the scene is excluded or has no name: [{scene.name}]");
                return;
            }

            Log.RecordUsage(HealthCheckCountlyService.AreaViews, "start:a");
            StartViewInternal(scene.name, null, true, scene);
        }

        private void ActiveSceneChanged(Scene previous, Scene next)
        {
            lock (LockObj) {
                Log.Debug($"[ViewCountlyService] ActiveSceneChanged, from: [{previous.name}], to: [{next.name}]");
                // The view goes on while an excluded scene is shown, and can still run when its scene is back
                if (!viewDataMap.Values.Any(view => view.Scene == next)) {
                    StartViewOfScene(next);
                }
            }
        }

        /// <summary>
        /// Goes over to automatic view tracking or back to the views of the app, when the server changes this. The views of the
        /// other way end.
        /// </summary>
        internal void AutomaticViewTrackingChanged()
        {
            StopAllViewsInternal(null);
            StartViewOfScene();
        }

        /// <summary>
        /// Ends the watch of the scenes, which would go on without the SDK.
        /// </summary>
        internal void StopWatchingScenes()
        {
            SceneManager.activeSceneChanged -= ActiveSceneChanged;
        }

        /// <summary>
        /// Starts the view with given viewName, segmentation
        /// </summary>
        /// <param name="viewName">name of the view</param>
        /// <param name="customViewSegmentation">segmentation that will be added to the view, set 'null' if none should be added</param>
        /// <param name="viewShouldBeAutomaticallyStopped"></param>
        /// <param name="scene">the scene the SDK starts the view for, or null for a view of the app</param>
        /// <returns></returns>
        private string StartViewInternal(string viewName, Dictionary<string, object> customViewSegmentation, bool viewShouldBeAutomaticallyStopped, Scene? scene = null)
        {
            if (!_cly.IsSDKInitialized) {
                Log.Warning("[ViewCountlyService] StartViewInternal, Countly.Instance.Init() must be called before 'StartViewInternal'");
                Log.RecordLogCode("w101");
                return null;
            }

            if (IgnoreWhileTrackingIsOff("StartView", Consents.Views) || !_consentService.CheckConsentInternal(Consents.Views)) {
                Log.Debug("[ViewCountlyService] StartView, consent is not given, ignoring the request.");
                return null;
            }

            if (_utils.IsNullEmptyOrWhitespace(viewName)) {
                Log.Warning("[ViewCountlyService] StartViewInternal, trying to record view with null or empty view name, ignoring request");
                Log.RecordLogCode("w710", HealthCheckCountlyService.AreaViews);
                return null;
            }

            string fullViewName = viewName;
            if (viewName.Length > _configuration.GetMaxKeyLength()) {
                Log.Verbose($"[ViewCountlyService] StartViewInternal, max allowed key length is [{_configuration.GetMaxKeyLength()}]");
                viewName = viewName.Substring(0, _configuration.GetMaxKeyLength());
            }

            _utils.TruncateSegmentationValues(customViewSegmentation, _configuration.GetMaxSegmentationValues(), "[ViewCountlyService] StartViewInternal, ", Log);
            _utils.RemoveReservedKeysFromSegmentation(customViewSegmentation, reservedSegmentationKeysViews, "[ViewCountlyService] StartViewInternal, ", Log);

            LogSegmentation(customViewSegmentation, $"[ViewCountlyService] StartViewInternal, recording view with name: [{viewName}], previous view ID: [{currentViewID}], first: [{_isFirstView}], autoStop: [{viewShouldBeAutomaticallyStopped}], custom view segmentation: ");

            AutoCloseRequiredViews(false, null);

            ViewData currentViewData = new ViewData();
            currentViewData.ViewName = viewName;
            currentViewData.FullViewName = fullViewName;
            currentViewData.IsAutoStoppedView = viewShouldBeAutomaticallyStopped;
            currentViewData.Scene = scene;
            currentViewData.StartSegmentation = customViewSegmentation == null ? null : new Dictionary<string, object>(customViewSegmentation);
            currentViewData.StartOrder = ++_startedViews;

            if (_isAppInBackground && (_configuration.RestartViews || scene != null)) {
                // The user sees the view when the app comes back, so it starts then
                currentViewData.WaitsForApp = true;
                string waitingViewID = safeViewIDGenerator.GenerateValue();
                viewDataMap.Add(waitingViewID, currentViewData);
                return waitingViewID;
            }

            RecordViewStartEvent(currentViewData);
            viewDataMap.Add(currentViewData.ViewID, currentViewData);

            return currentViewData.ViewID;
        }

        /// <summary>
        /// Starts the time of a view and records its start event, with a new ID.
        /// </summary>
        /// <param name="vd"></param>
        private void RecordViewStartEvent(ViewData vd)
        {
            vd.ViewID = safeViewIDGenerator.GenerateValue();
            vd.ViewStartTimeMs = CurrentTimestampMs();
            previousViewID = currentViewID;
            currentViewID = vd.ViewID;

            Dictionary<string, object> accumulatedEventSegm = new Dictionary<string, object>(automaticViewSegmentation);

            if (vd.StartSegmentation != null) {
                _utils.CopyDictionaryToDestination(accumulatedEventSegm, vd.StartSegmentation, Log);
            }

            bool isFirstInSession = _isFirstView && Countly.Instance.Session.HasSession;
            Dictionary<string, object> viewSegmentation = CreateViewEventSegmentation(vd, isFirstInSession, true, accumulatedEventSegm);

            if (isFirstInSession) {
                Log.Debug($"[ViewCountlyService] RecordViewStartEvent, recording first view in the session, with the viewName: [{vd.ViewName}]");
                _isFirstView = false;
            }
            _ = _eventService.RecordEventInternal(viewEventKey, viewSegmentation, 1, 0, null, vd.ViewID);
        }

        /// <summary>
        /// Stops the running views when the app goes to the background, so that this time does not count for them. A view the app
        /// paused itself stays paused.
        /// </summary>
        internal void StopViewsForBackground()
        {
            lock (LockObj) {
                _isAppInBackground = true;
                foreach (KeyValuePair<string, ViewData> view in viewDataMap.Where(v => v.Value.ViewStartTimeMs > 0).ToList()) {
                    RecordViewEndEvent(view.Value, null, "StopViewsForBackground");
                    view.Value.ViewStartTimeMs = 0;
                    view.Value.WaitsForApp = true;

                    if (!_configuration.RestartViews && view.Value.Scene == null) {
                        viewDataMap.Remove(view.Key);
                    }
                }
            }
        }

        /// <summary>
        /// Starts the views that were stopped or started while the app was in the background, in the order in which the app
        /// started them. The last one is the current view then, as before.
        /// </summary>
        internal void StartStoppedViews()
        {
            lock (LockObj) {
                _isAppInBackground = false;
                if (!_consentService.CheckConsentInternal(Consents.Views)) {
                    Log.Debug("[ViewCountlyService] StartStoppedViews, consent is not given, ignoring the request.");
                    return;
                }

                foreach (ViewData vd in viewDataMap.Values.Where(v => v.WaitsForApp).OrderBy(v => v.StartOrder).ToList()) {
                    vd.WaitsForApp = false;
                    RecordViewStartEvent(vd);
                }
            }
        }

        /// <summary>
        /// Finds a view by the ID that the app got when it started the view, or by the one of its latest start event.
        /// </summary>
        /// <returns>the key of the view in the map, or the given ID when there is no such view</returns>
        private string FindKey(string viewID)
        {
            return viewDataMap.ContainsKey(viewID) ? viewID : viewDataMap.FirstOrDefault(v => v.Value.ViewID == viewID).Key ?? viewID;
        }

        /// <summary>
        /// Finds a view by the name that the app gave it. The key length limit can change while a view is open, so it does not
        /// matter here.
        /// </summary>
        /// <returns>the key of the view in the map, of the one that started last when there are several, or null when there is none</returns>
        private string FindKeyByName(string viewName)
        {
            return viewDataMap.Where(v => v.Value.FullViewName == viewName).OrderBy(v => v.Value.StartOrder).LastOrDefault().Key;
        }

        /// <summary>
        /// The next view is the first one of its session.
        /// </summary>
        internal void SessionEnded()
        {
            _isFirstView = true;
        }

        /// <summary>
        /// Stops a view with the given name if it was open.
        /// </summary>
        /// <param name="viewName">name of the view</param>
        /// <param name="customViewSegmentation"></param>
        private void StopViewWithNameInternal(string viewName, Dictionary<string, object> customViewSegmentation)
        {
            if (!_consentService.CheckConsentInternal(Consents.Views)) {
                Log.Debug("[ViewCountlyService] StopViewWithNameInternal, consent is not given, ignoring the request.");
                return;
            }

            if (_utils.IsNullEmptyOrWhitespace(viewName)) {
                Log.Warning("[ViewCountlyService] StopViewWithNameInternal, trying to record view with null or empty view name, ignoring request");
                Log.RecordLogCode("w700", HealthCheckCountlyService.AreaViews);
                return;
            }

            customViewSegmentation = (Dictionary<string, object>)RemoveSegmentInvalidDataTypes(customViewSegmentation);

            string viewID = FindKeyByName(viewName);
            if (viewID == null) {
                Log.Warning($"[ViewCountlyService] StopViewWithNameInternal, no view entry found with the provided name: [{viewName}]");
                Log.RecordLogCode("w730", HealthCheckCountlyService.AreaViews);
                return;
            }

            StopViewWithIDInternal(viewID, customViewSegmentation);
        }

        /// <summary>
        /// Closes given views or all views.
        /// </summary>
        /// <param name="closeAllViews"></param>
        /// <param name="customViewSegmentation"></param>
        private void AutoCloseRequiredViews(bool closeAllViews, Dictionary<string, object> customViewSegmentation)
        {
            if (!_consentService.CheckConsentInternal(Consents.Views)) {
                Log.Debug("[ViewCountlyService] AutoCloseRequiredViews, consent is not given, ignoring the request.");
                return;
            }

            Log.Debug("[ViewCountlyService] AutoCloseRequiredViews, closing required views.");
            List<string> viewsToRemove = new List<string>(1);

            foreach (var entry in viewDataMap) {
                ViewData vd = entry.Value;
                if (closeAllViews || vd.IsAutoStoppedView) {
                    viewsToRemove.Add(entry.Key);
                }
            }

            if (viewsToRemove.Count > 0) {
                Log.Debug($"[ViewCountlyService] AutoCloseRequiredViews, about to close [{viewsToRemove.Count}] views");
            }

            _utils.RemoveReservedKeysFromSegmentation(customViewSegmentation, reservedSegmentationKeysViews, "[ViewCountlyService] AutoCloseRequiredViews, ", Log);

            for (int i = 0; i < viewsToRemove.Count; i++) {
                StopViewWithIDInternal(viewsToRemove[i], customViewSegmentation);
            }
        }

        /// <summary>
        /// Stops a view with the given ID if it was open.
        /// </summary>
        /// <param name="viewID">ID of the view</param>
        /// <param name="viewSegmentation">view segmentation</param>
        private void StopViewWithIDInternal(string viewID, Dictionary<string, object> customViewSegmentation)
        {
            if (!_consentService.CheckConsentInternal(Consents.Views)) {
                Log.Debug("[ViewCountlyService] StopViewWithIDInternal, consent is not given, ignoring the request.");
                return;
            }

            if (_utils.IsNullEmptyOrWhitespace(viewID)) {
                Log.Warning("[ViewCountlyService] StopViewWithIDInternal, trying to record view with null or empty view ID, ignoring request");
                Log.RecordLogCode("w700", HealthCheckCountlyService.AreaViews);
                return;
            }

            viewID = FindKey(viewID);
            if (!viewDataMap.ContainsKey(viewID)) {
                Log.Warning("[ViewCountlyService] StopViewWithIDInternal, there is no view with the provided view id to close");
                Log.RecordLogCode("w730", HealthCheckCountlyService.AreaViews);
                return;
            }

            ViewData vd = viewDataMap[viewID];
            if (vd == null) {
                Log.Warning($"[ViewCountlyService] StopViewWithIDInternal, view id: [{viewID}] has a 'null' value. This should not be happening");
                return;
            }
            customViewSegmentation = (Dictionary<string, object>)RemoveSegmentInvalidDataTypes(customViewSegmentation);
            _utils.RemoveReservedKeysFromSegmentation(customViewSegmentation, reservedSegmentationKeysViews, "[ViewCountlyService] StopViewWithIDInternal, ", Log);

            Log.Debug($"[ViewCountlyService] View [{vd.ViewName}], id: [{vd.ViewID}] is getting closed, start timestamp: [{vd.ViewStartTimeMs}] ms, current timestamp: [{CurrentTimestampMs()}] ms");
            _utils.TruncateSegmentationValues(customViewSegmentation, _configuration.GetMaxSegmentationValues(), "[ViewCountlyService] StopViewWithIDInternal", Log);
            // A view that waits for the app has already ended, or has not started yet. The segmentation of a late stop is still sent
            if (vd.ViewID != null && (!vd.WaitsForApp || customViewSegmentation?.Count > 0)) {
                RecordViewEndEvent(vd, customViewSegmentation, "StopViewWithIDInternal");
            }
            viewDataMap.Remove(viewID);
        }

        /// <summary>
        /// Pauses a view with the given ID.
        /// </summary>
        /// <param name="viewID"></param>
        private void PauseViewWithIDInternal(string viewID)
        {
            if (!_consentService.CheckConsentInternal(Consents.Views)) {
                Log.Debug("[ViewCountlyService] PauseViewWithIDInternal, consent is not given, ignoring the request.");
                return;
            }

            if (_utils.IsNullEmptyOrWhitespace(viewID)) {
                Log.Warning("[ViewCountlyService] PauseViewWithIDInternal, trying to record view with null or empty view ID, ignoring request");
                Log.RecordLogCode("w700", HealthCheckCountlyService.AreaViews);
                return;
            }

            viewID = FindKey(viewID);
            if (!viewDataMap.ContainsKey(viewID)) {
                Log.Warning("[ViewCountlyService] PauseViewWithIDInternal, there is no view with the provided view id to close");
                Log.RecordLogCode("w730", HealthCheckCountlyService.AreaViews);
                return;
            }

            ViewData vd = viewDataMap[viewID];
            if (vd == null) {
                Log.Warning($"[ViewCountlyService] PauseViewWithIDInternal, view id: [{viewID}] has a 'null' value. This should not be happening");
                return;
            }

            Log.Debug($"[ViewCountlyService] PauseViewWithIDInternal, pausing view for ID: [{viewID}], name: [{vd.ViewName}]");

            if (vd.WaitsForApp) {
                // The view does not run in the background, and now waits for the app to resume it
                vd.WaitsForApp = false;
                return;
            }

            if (vd.ViewStartTimeMs == 0) {
                Log.Warning($"[ViewCountlyService] PauseViewWithIDInternal, pausing a view that is already paused. ID: [{viewID}], name: [{vd.ViewName}]");
                Log.RecordLogCode("w731", HealthCheckCountlyService.AreaViews);
                return;
            }

            RecordViewEndEvent(vd, null, "PauseViewWithIDInternal");
            vd.ViewStartTimeMs = 0;
        }

        /// <summary>
        /// Records event with given ViewData and filtered segmentation.
        /// </summary>
        /// <param name="vd"></param>
        /// <param name="filteredCustomViewSegmentation"></param>
        /// <param name="viewRecordingSource"></param>
        private void RecordViewEndEvent(ViewData vd, Dictionary<string, object> filteredCustomViewSegmentation, string viewRecordingSource)
        {
            long lastElapsedDurationSeconds = 0;

            if (vd.ViewStartTimeMs < 0) {
                Log.Warning($"[ViewCountlyService] {viewRecordingSource}, view start time value is not normal: [{vd.ViewStartTimeMs}], ignoring that duration");
            } else if (vd.ViewStartTimeMs == 0) {
                Log.Info($"[ViewCountlyService] {viewRecordingSource}, view is either paused or didn't run, ignoring start timestamp");
            } else {
                lastElapsedDurationSeconds = (long)Math.Round((CurrentTimestampMs() - vd.ViewStartTimeMs) / 1000d, MidpointRounding.AwayFromZero);
            }

            if (vd.ViewName == null) {
                Log.Warning("[ViewCountlyService] StopViewWithIDInternal, view has no internal name, ignoring it");
                return;
            }

            Dictionary<string, object> accumulatedEventSegm = new Dictionary<string, object>(automaticViewSegmentation);
            if (filteredCustomViewSegmentation != null) {
                _utils.CopyDictionaryToDestination(accumulatedEventSegm, filteredCustomViewSegmentation, Log);
            }

            if (vd.ViewSegmentation != null) {
                _utils.CopyDictionaryToDestination(accumulatedEventSegm, vd.ViewSegmentation, Log);
            }

            long viewDurationSeconds = lastElapsedDurationSeconds;
            Dictionary<string, object> segments = CreateViewEventSegmentation(vd, false, false, accumulatedEventSegm);
            _ = _eventService.RecordEventInternal(CountlyEventModel.ViewEvent, segments, duration: viewDurationSeconds, eventIDOverride: vd.ViewID);
        }

        /// <summary>
        /// Creates view event segmentation
        /// </summary>
        /// <param name="vd"></param>
        /// <param name="firstView"></param>
        /// <param name="visit"></param>
        /// <param name="customViewSegmentation"></param>
        /// <returns></returns>
        private Dictionary<string, object> CreateViewEventSegmentation(ViewData vd, bool firstView, bool visit, Dictionary<string, object> customViewSegmentation)
        {
            Dictionary<string, object> viewSegmentation = new Dictionary<string, object>();
            if (customViewSegmentation != null) {
                _utils.CopyDictionaryToDestination(viewSegmentation, customViewSegmentation, Log);
            }

            viewSegmentation.Add("name", vd.ViewName);
            if (visit) {
                viewSegmentation.Add("visit", 1);
            }
            if (firstView) {
                viewSegmentation.Add("start", 1);
            }
            viewSegmentation.Add("segment", _configuration.metricHelper.OS);

            return viewSegmentation;
        }

        /// <summary>
        /// Resumes a paused view with the given ID. 
        /// </summary>
        /// <param name="viewID"></param>
        private void ResumeViewWithIDInternal(string viewID)
        {
            if (!_consentService.CheckConsentInternal(Consents.Views)) {
                Log.Debug("[ViewCountlyService] ResumeViewWithIDInternal, consent is not given, ignoring the request.");
                return;
            }

            if (_utils.IsNullEmptyOrWhitespace(viewID)) {
                Log.Warning("[ViewCountlyService] ResumeViewWithIDInternal, trying to record view with null or empty view ID, ignoring request");
                Log.RecordLogCode("w700", HealthCheckCountlyService.AreaViews);
                return;
            }

            viewID = FindKey(viewID);
            if (!viewDataMap.ContainsKey(viewID)) {
                Log.Warning("[ViewCountlyService] ResumeViewWithIDInternal, there is no view with the provided view id to close");
                Log.RecordLogCode("w730", HealthCheckCountlyService.AreaViews);
                return;
            }

            ViewData vd = viewDataMap[viewID];
            if (vd == null) {
                Log.Warning($"[ViewCountlyService] ResumeViewWithIDInternal, view id: [{viewID}] has a 'null' value. This should not be happening");
                return;
            }

            Log.Debug($"[ViewCountlyService] ResumeViewWithIDInternal, resuming view for ID: [{viewID}], name: [{vd.ViewName}]");

            if (vd.ViewStartTimeMs > 0) {
                Log.Warning($"[ViewCountlyService] ResumeViewWithIDInternal, resuming a view that is already running. ID: [{viewID}], name: [{vd.ViewName}]");
                Log.RecordLogCode("w731", HealthCheckCountlyService.AreaViews);
                return;
            }

            if (vd.ViewID != null) {
                vd.WaitsForApp = false;
                vd.ViewStartTimeMs = CurrentTimestampMs();
            } else if (_isAppInBackground) {
                vd.WaitsForApp = true;
            } else {
                RecordViewStartEvent(vd);
            }
        }

        /// <summary>
        /// Returns the current Unix timestamp in milliseconds. A view that is timed in whole seconds could count a second more
        /// or less than it was shown.
        /// </summary>
        private static long CurrentTimestampMs()
        {
            return DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        }

        /// <summary>
        /// Stops all open views and records a segmentation if set.
        /// </summary>
        /// <param name="viewSegmentation"></param>
        internal void StopAllViewsInternal(Dictionary<string, object> viewSegmentation)
        {
            if (!_consentService.CheckConsentInternal(Consents.Views)) {
                Log.Debug("[ViewCountlyService] StopAllViewsInternal, consent is not given, ignoring the request.");
                return;
            }

            Log.Debug("[ViewCountlyService] StopAllViewsInternal");

            viewSegmentation = (Dictionary<string, object>)RemoveSegmentInvalidDataTypes(viewSegmentation);

            AutoCloseRequiredViews(true, viewSegmentation);
        }

        /// <summary>
        /// Set a segmentation to be recorded with all views
        /// </summary>
        /// <param name="viewSegmentation"></param>
        private void SetGlobalViewSegmentationInternal(Dictionary<string, object> viewSegmentation)
        {
            if (!_consentService.HasConsent(Consents.Views)) {
                Log.Debug("[ViewCountlyService] SetGlobalViewSegmentation, consent is not given, ignoring the request.");
                return;
            }

            Log.Debug($"[ViewCountlyService] SetGlobalViewSegmentationInternal, with [{(viewSegmentation == null ? "null" : viewSegmentation.Count.ToString())}] entries");
            automaticViewSegmentation.Clear();

            if (viewSegmentation != null) {
                _utils.RemoveReservedKeysFromSegmentation(viewSegmentation, reservedSegmentationKeysViews, "[ViewCountlyService] SetGlobalViewSegmentationInternal, ", Log);
                viewSegmentation = (Dictionary<string, object>)RemoveSegmentInvalidDataTypes(viewSegmentation);
                _utils.CopyDictionaryToDestination(automaticViewSegmentation, viewSegmentation, Log);
            }
        }

        /// <summary>
        /// Updates the segmentation of a view.
        /// </summary>
        /// <param name="viewID"></param>
        /// <param name="viewSegmentation"></param>
        private void AddSegmentationToViewWithIDInternal(string viewID, Dictionary<string, object> viewSegmentation)
        {
            if (!_consentService.CheckConsentInternal(Consents.Views)) {
                Log.Debug("[ViewCountlyService] AddSegmentationToViewWithIDInternal, consent is not given, ignoring the request.");
                return;
            }

            if (_utils.IsNullEmptyOrWhitespace(viewID) || viewSegmentation == null) {
                Log.Warning("[ViewsCountlyService] AddSegmentationToViewWithIDInternal, null or empty parameters provided");
                Log.RecordLogCode("w700", HealthCheckCountlyService.AreaViews);
                return;
            }

            viewID = FindKey(viewID);
            if (!viewDataMap.ContainsKey(viewID)) {
                Log.Warning("[ViewsCountlyService] AddSegmentationToViewWithIDInternal, there is no view with the provided view id");
                Log.RecordLogCode("w730", HealthCheckCountlyService.AreaViews);
                return;
            }

            ViewData vd = viewDataMap[viewID];
            if (vd == null) {
                Log.Warning($"[ViewsCountlyService] AddSegmentationToViewWithIDInternal, view id: [{viewID}] has a 'null' view data. This should not be happening");
                return;
            }

            _utils.TruncateSegmentationValues(viewSegmentation, _cly.Configuration.GetMaxSegmentationValues(), "[ViewsCountlyService] AddSegmentationToViewWithIDInternal", Log);
            _utils.RemoveReservedKeysFromSegmentation(viewSegmentation, reservedSegmentationKeysViews, "[ViewsCountlyService] AddSegmentationToViewWithIDInternal, ", Log);

            if (vd.ViewSegmentation == null) {
                vd.ViewSegmentation = new Dictionary<string, object>(viewSegmentation);
            } else {
                _utils.CopyDictionaryToDestination(vd.ViewSegmentation, viewSegmentation, Log);
            }
        }

        /// <summary>
        /// Updates the segmentation of a view.
        /// </summary>
        /// <param name="viewName"></param>
        /// <param name="viewSegmentation"></param>
        private void AddSegmentationToViewWithNameInternal(string viewName, Dictionary<string, object> viewSegmentation)
        {
            if (!_consentService.CheckConsentInternal(Consents.Views)) {
                Log.Debug("[ViewCountlyService] AddSegmentationToViewWithNameInternal, consent is not given, ignoring the request.");
                return;
            }

            string viewID = FindKeyByName(viewName);
            if (viewID == null) {
                Log.Warning($"[ViewsCountlyService] AddSegmentationToViewWithNameInternal, no view entry found with the provided name: [{viewName}]");
                Log.RecordLogCode("w730", HealthCheckCountlyService.AreaViews);
                return;
            }

            Log.Info($"[ViewsCountlyService] AddSegmentationToViewWithNameInternal, will add segmentation for view: [{viewName}] with ID: [{viewID}]");

            AddSegmentationToViewWithIDInternal(viewID, viewSegmentation);
        }

        /// <summary>
        /// Updates the global segmentation
        /// </summary>
        /// <param name="viewSegmentation"></param>
        private void UpdateGlobalViewSegmentationInternal(Dictionary<string, object> viewSegmentation)
        {
            if (!_consentService.HasConsent(Consents.Views)) {
                Log.Debug("[ViewCountlyService] UpdateGlobalViewSegmentationInternal, consent is not given, ignoring the request.");
                return;
            }

            if (viewSegmentation == null) {
                Log.Warning("[ViewCountlyService] UpdateGlobalViewSegmentationInternal, when updating segmentation values, they can't be 'null'. Ignoring request.");
                Log.RecordLogCode("w700", HealthCheckCountlyService.AreaViews);
                return;
            }

            viewSegmentation = (Dictionary<string, object>)RemoveSegmentInvalidDataTypes(viewSegmentation);
            _utils.RemoveReservedKeysFromSegmentation(viewSegmentation, reservedSegmentationKeysViews, "[ViewsCountlyService] UpdateGlobalViewSegmentationInternal, ", Log);
            _utils.CopyDictionaryToDestination(automaticViewSegmentation, viewSegmentation, Log);
        }
        #endregion
        #region Deprecated Methods
        /// <summary>
        /// Records the opening of a view. This method is deprecated.
        /// </summary>
        /// <remarks>
        /// This method must be used in conjunction with <see cref="RecordCloseViewAsync"/>.
        /// Do not use with <see cref="StopView"/> as it will not function correctly.
        /// Please use <see cref="StartView"/> and <see cref="StopView"/> for new implementations.
        /// </remarks>
        /// <param name="name">The name of the view to open.</param>
        /// <param name="segmentation">Optional segmentation data for the view.</param>
        /// <returns>A task representing the asynchronous operation.</returns>
        [Obsolete("RecordOpenViewAsync(string name, IDictionary<string, object> segmentation = null) is deprecated and will be removed in the future. Please use StartView instead.")]
        public async Task RecordOpenViewAsync(string name, IDictionary<string, object> segmentation = null)
        {
            int visit = _consentService.Visit;
            if (!_consentService.CheckConsentInternal(Consents.Views)) {
                Log.Debug("[ViewCountlyService] RecordOpenViewAsync, consent is not given, ignoring the request.");
                return;
            }

            lock (LockObj) {
                if (visit != _consentService.Visit) {
                    return;
                }

                Log.Info($"[ViewCountlyService] RecordOpenViewAsync, name: [{name}]");
                Log.Warning("[ViewCountlyService] RecordOpenViewAsync, this function is deprecated, use 'StartView' instead");
                Log.RecordLogCode("w120");
                Log.RecordUsage(HealthCheckCountlyService.AreaViews, "RecordOpenViewAsync:d");
                if (IgnoreWhileScenesAreTracked(nameof(RecordOpenViewAsync))) {
                    return;
                }
                StartViewInternal(name, (Dictionary<string, object>)segmentation, false);
            }

            await Task.CompletedTask;
        }

        /// <summary>
        /// Records the closing of a view. This method is deprecated.
        /// </summary>
        /// <remarks>
        /// This method should only be used to close views that were opened using <see cref="RecordOpenViewAsync"/>.
        /// Do not use to close views started with <see cref="StartView"/>.
        /// </remarks>
        /// <param name="name">The name of the view to close.</param>
        /// <returns>A task representing the asynchronous operation.</returns>
        [Obsolete("RecordCloseViewAsync(string name) is deprecated and will be removed in the future. Please use StopView instead.")]
        public async Task RecordCloseViewAsync(string name)
        {
            if (!_consentService.CheckConsentInternal(Consents.Views)) {
                Log.Debug("[ViewCountlyService] RecordCloseViewAsync, consent is not given, ignoring the request.");
                return;
            }

            lock (LockObj) {
                Log.Info($"[ViewCountlyService] RecordCloseViewAsync, name: [{name}]");
                Log.Warning("[ViewCountlyService] RecordCloseViewAsync, this function is deprecated, use 'StopViewWithName' instead");
                Log.RecordLogCode("w120");
                Log.RecordUsage(HealthCheckCountlyService.AreaViews, "RecordCloseViewAsync:d");
                if (IgnoreWhileScenesAreTracked(nameof(RecordCloseViewAsync))) {
                    return;
                }
                StopViewWithNameInternal(name, null);
            }

            await Task.CompletedTask;
        }

        /// <summary>
        /// Reports a particular action with the specified details.
        /// </summary>
        /// <remarks>
        /// <para>This method is deprecated and will be removed in a future release. There is no direct replacement for this method.</para>
        /// <para>Consider re-evaluating the need for this functionality or implementing a custom solution as needed.</para>
        /// </remarks>
        /// <param name="type">The type of action.</param>
        /// <param name="x">The x-coordinate.</param>
        /// <param name="y">The y-coordinate.</param>
        /// <param name="width">The width of the screen.</param>
        /// <param name="height">The height of the screen.</param>
        /// <returns>A task representing the asynchronous operation.</returns>
        [Obsolete("ReportActionAsync(string type, int x, int y, int width, int height) is deprecated and will be removed in the future.")]
        public async Task ReportActionAsync(string type, int x, int y, int width, int height)
        {
            lock (LockObj) {
                Log.Info($"[ViewCountlyService] ReportActionAsync, type: [{type}], x: [{x}], y: [{y}], width: [{width}], height: [{height}]");

                if (!_consentService.CheckConsentInternal(Consents.Views)) {
                    Log.Debug("[ViewCountlyService] ReportActionAsync, consent is not given, ignoring the request.");
                    return;
                }

                IDictionary<string, object> segmentation = new Dictionary<string, object>()
                {
                    {"type", type},
                    {"x", x},
                    {"y", y},
                    {"width", width},
                    {"height", height},
                };
                CountlyEventModel currentView = new CountlyEventModel(CountlyEventModel.ViewActionEvent, segmentation);
                _ = _eventService.RecordEventAsync(currentView);
            }
            await Task.CompletedTask;
        }

        #region override Methods
        internal override void OnInitializationCompleted()
        {
            SceneManager.activeSceneChanged += ActiveSceneChanged;
            StartViewOfScene();
        }

        internal override void DeviceIdWillChange()
        {
            StopAllViewsInternal(null);
        }

        internal override void ConsentWillChange(List<Consents> updatedConsents, bool newConsentValue)
        {
            if (updatedConsents.Contains(Consents.Views) && !newConsentValue) {
                StopAllViewsInternal(null);
            }
        }

        internal override void ConsentChanged(List<Consents> updatedConsents, bool newConsentValue, ConsentChangedAction action)
        {
            if (updatedConsents.Contains(Consents.Views) && newConsentValue) {
                StartViewOfScene();
            }
        }

        internal override void DeviceIdChanged(string deviceId, bool merged)
        {
            if (!merged) {
                _isFirstView = true;
                StartViewOfScene();
            }
        }

        internal override void ForgetUser()
        {
            currentViewID = null;
            _isFirstView = true;
        }
        #endregion
        #endregion
    }
}