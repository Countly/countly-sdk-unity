using Newtonsoft.Json.Linq;
using Plugins.CountlySDK.Helpers;
using Plugins.CountlySDK.Models;
using Plugins.CountlySDK.Services;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.Android;

namespace Notifications.Impls.Android
{
    public class AndroidNotificationsService : INotificationsService
    {
        private readonly Transform _countlyGameObject;
        private const string BridgeName = "[Android] Bridge";
        private const string NotificationPermission = "android.permission.POST_NOTIFICATIONS";
        private const string StorePackageName = "ly.count.unity.push.MessageStore";
        private const string CountlyPushPluginPackageName = "ly.count.unity.push.CountlyPushPlugin";
        private const string NotficationServicePackageName = "ly.count.unity.push.RemoteNotificationsService";

        private readonly CountlyLogHelper Log;
        private readonly AndroidBridge _bridge;
        private readonly EventCountlyService _eventCountlyService;

        public bool IsInitializedWithoutError { get; set; }

        internal AndroidNotificationsService(Transform countlyGameObject, CountlyConfiguration config, CountlyLogHelper log, EventCountlyService eventCountlyService)
        {
            Log = log;

            Log.Debug("[AndroidNotificationsService] Initializing.");

            _countlyGameObject = countlyGameObject;
            _eventCountlyService = eventCountlyService;

            GameObject gameObject = new GameObject(BridgeName);
            gameObject.transform.parent = _countlyGameObject;
            _bridge = gameObject.AddComponent<AndroidBridge>();
            _bridge.Log = Log;

            try {
                AndroidJavaClass countlyPushPlugin = new AndroidJavaClass(CountlyPushPluginPackageName);
                countlyPushPlugin.CallStatic("setEnableLog", config.EnableConsoleLogging);
                IsInitializedWithoutError = true;
            } catch (Exception ex) {
                Log.Error("[AndroidNotificationsService] The push library is not in this build. Add COUNTLY_ENABLE_ANDROID_PUSH to the scripting define symbols of the Android player settings. " + ex.Message);
                IsInitializedWithoutError = false;
            }
        }

        public void GetToken(Action<string> result)
        {

            Log.Debug("[AndroidNotificationsService] GetToken");

#if !UNITY_EDITOR
            _bridge.ListenTokenResult(result);
            AskForPermission();

            using (AndroidJavaObject jc = new AndroidJavaObject(NotficationServicePackageName)) {
                jc.Call("getToken");
            }
#endif
        }

        /// <summary>
        /// Android 13 and later show no notification before the user allows it. Earlier versions do not know this permission.
        /// </summary>
        private void AskForPermission()
        {
            using (AndroidJavaClass version = new AndroidJavaClass("android.os.Build$VERSION")) {
                if (version.GetStatic<int>("SDK_INT") >= 33 && !Permission.HasUserAuthorizedPermission(NotificationPermission)) {
                    Permission.RequestUserPermission(NotificationPermission);
                }
            }
        }

        /// <summary>
        /// The events of the taps the push library stored, as a JSON array.
        /// </summary>
        internal static IEnumerable<CountlyEventModel> PushActions(string data)
        {
            return JArray.Parse(data).Select(tap => PushCountlyService.PushActionEvent((string)tap["messageId"], (int)tap["action_index"], "a"));
        }

        public void OnNotificationClicked(Action<string, int> result)
        {
            Log.Debug("[AndroidNotificationsService] OnNotificationClicked");

            _bridge.ListenClickResult(result);
        }

        public void OnNotificationReceived(Action<string> result)
        {
            Log.Debug("[AndroidNotificationsService] OnNotificationReceived");

            _bridge.ListenReceiveResult(result);
        }

        public async Task<CountlyResponse> ReportPushActionAsync()
        {
            Log.Debug("[AndroidNotificationsService] ReportPushActionAsync");

            AndroidJavaClass store = new AndroidJavaClass(StorePackageName);

            bool isInitialized = store.CallStatic<bool>("isInitialized");
            if (!isInitialized) {
                AndroidJavaClass unityPlayer = new AndroidJavaClass("com.unity3d.player.UnityPlayer");
                AndroidJavaObject activity = unityPlayer.GetStatic<AndroidJavaObject>("currentActivity");
                AndroidJavaObject applicationContext = activity.Call<AndroidJavaObject>("getApplicationContext");

                store.CallStatic("init", applicationContext);
            }

            string data = store.CallStatic<string>("getMessagesData");
            if (string.IsNullOrEmpty(data)) {
                return new CountlyResponse {
                    IsSuccess = false,
                    ErrorMessage = "Key is required."
                };
            }

            foreach (CountlyEventModel eventModel in PushActions(data)) {
                Log.Debug("[AndroidNotificationsService] ReportPushActionAsync, event: " + eventModel);
                await _eventCountlyService.RecordEventAsync(eventModel);
            }
            store.CallStatic("clearMessagesData");

            return new CountlyResponse {
                IsSuccess = true,
            };
        }
    }
}