using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Notifications;
using Plugins.CountlySDK.Enums;
using Plugins.CountlySDK.Helpers;
using Plugins.CountlySDK.Models;
using UnityEngine;

namespace Plugins.CountlySDK.Services
{
    public class PushCountlyService : AbstractBaseService
    {
        private string _token;
        private TestMode? _mode;
        private bool _isDeviceRegistered;

        /// <summary>
        /// The base parameters of the user for whom the server has the token, with the temporary consent mode only. Null while the
        /// server has no token of this run.
        /// </summary>
        private Dictionary<string, object> _tokenOwner;
        private readonly RequestCountlyHelper _requestCountlyHelper;
        private readonly INotificationsService _notificationsService;
        private readonly NotificationsCallbackService _notificationsCallbackService;

        internal PushCountlyService(CountlyConfiguration configuration, CountlyLogHelper logHelper, RequestCountlyHelper requestCountlyHelper, INotificationsService notificationsService, NotificationsCallbackService notificationsCallbackService, ConsentCountlyService consentService) : base(configuration, logHelper, consentService)
        {
            Log.Debug("[PushCountlyService] Initializing.");
            if (configuration.NotificationEventListeners.Count > 0) {
                Log.Debug($"[PushCountlyService] Registering [{configuration.NotificationEventListeners.Count}] notification event listeners,");
            }

            _requestCountlyHelper = requestCountlyHelper;
            _notificationsService = notificationsService;
            _notificationsCallbackService = notificationsCallbackService;
        }

        /// <summary>
        /// A private method to register device for receiving Push Notifications.
        /// </summary>
        private void EnableNotification()
        {
            Log.Debug("[PushCountlyService] EnableNotification");

            //Enables push notification on start
            if (_configuration.EnableTestMode || !_consentService.CheckConsentInternal(Consents.Push) || _configuration.GetNotificationMode() == TestMode.None) {
                return;
            }

            EnablePushNotificationAsync(_configuration.GetNotificationMode());
        }

        /// <summary>
        /// Registers device for receiving Push Notifications
        /// </summary>
        /// <param name="mode">Application mode</param>
        private void EnablePushNotificationAsync(TestMode mode)
        {
            Log.Debug($"[PushCountlyService] EnablePushNotificationAsync, mode: [{mode}]");

            _mode = mode;
            _isDeviceRegistered = true;
            _notificationsService.GetToken(async result => {
                /*
                 * When the push notification service gets enabled successfully for the device, 
                 * we send a request to the Countly server that the user is ready to receive push notifications.
                 * The service can hand over the same token more than once.
               */
                if (_token != result) {
                    _token = result;
                    await PostToCountlyAsync(_mode, _token);
                }
                await ReportPushActionAsync();
            });

            _notificationsService.OnNotificationClicked(async (data, index) => {
                _notificationsCallbackService.NotifyOnNotificationClicked(data, index);
                await ReportPushActionAsync();
            });

            _notificationsService.OnNotificationReceived(data => {
                _notificationsCallbackService.NotifyOnNotificationReceived(data);
            });
        }

        /// <summary>
        /// Notifies Countly that the device is capable of receiving Push Notifications
        /// </summary>
        /// <returns></returns>
        private async Task PostToCountlyAsync(TestMode? mode, string token)
        {
            Log.Debug($"[PushCountlyService] PostToCountlyAsync, token: [{token}]");

            if (!_mode.HasValue || !_consentService.CheckConsentInternal(Consents.Push)) {
                return;
            }

            _requestCountlyHelper.AddToRequestQueue(TokenParams(Application.platform, mode.Value, token));
            if (_consentService.IsTempConsentMode) {
                _tokenOwner = Countly.Instance.Utils.GetBaseParams();
            }
            await _requestCountlyHelper.ProcessQueue();
        }

        /// <summary>
        /// The parameters of a token request. A token of Apple's push service goes with the environment it belongs to,
        /// a Firebase token with the name of its provider.
        /// </summary>
        /// <param name="platform">platform the app runs on</param>
        /// <param name="mode">notification mode of the configuration</param>
        /// <param name="token">push token of the device</param>
        internal static Dictionary<string, object> TokenParams(RuntimePlatform platform, TestMode mode, string token)
        {
            if (platform == RuntimePlatform.IPhonePlayer) {
                return new Dictionary<string, object> { { "token_session", 1 }, { "test_mode", (int)mode }, { "ios_token", token } };
            }

            return new Dictionary<string, object> { { "token_session", 1 }, { "token_provider", "FCM" }, { "android_token", token } };
        }

        /// <summary>
        /// The event of a tap on a notification.
        /// </summary>
        /// <param name="messageId">ID of the message</param>
        /// <param name="index">0 for the notification itself, 1 for its first button, 2 for the second</param>
        /// <param name="platform">push service that delivered the message, "a" for Firebase and "i" for Apple's</param>
        internal static CountlyEventModel PushActionEvent(string messageId, int index, string platform)
        {
            return new CountlyEventModel(CountlyEventModel.PushActionEvent, new Dictionary<string, object> {
                { "i", messageId },
                { "b", index },
                { "p", platform }
            });
        }

        /// <summary>
        /// Sends the push token again, if the SDK has already received one.
        /// </summary>
        internal void ResendToken()
        {
            if (_token == null) {
                return;
            }

            Log.Debug("[PushCountlyService] ResendToken");
            _ = PostToCountlyAsync(_mode, _token);
        }

        /// <summary>
        /// Sends an empty token, with which the server takes the token away from the current user. With the temporary consent
        /// mode the user can change while nothing is sent, so the token is taken away from the user who has it, once the next
        /// one has decided.
        /// </summary>
        private void ClearToken()
        {
            if (_token == null || _consentService.IsUndecided || (_consentService.IsTempConsentMode && _tokenOwner == null)) {
                return;
            }

            Log.Debug("[PushCountlyService] ClearToken");
            Dictionary<string, object> baseParams = null;
            if (_tokenOwner != null) {
                baseParams = Countly.Instance.Utils.GetBaseParams();
                foreach (string param in new[] { "app_key", "device_id", "t" }) {
                    baseParams[param] = _tokenOwner[param];
                }
                _tokenOwner = null;
            }
            _requestCountlyHelper.AddToRequestQueue(TokenParams(Application.platform, _mode.Value, ""), baseParams: baseParams);
            _ = _requestCountlyHelper.ProcessQueue();
        }

        /// <summary>
        /// Report Push Actions stored in local cache to Countly server.,
        /// </summary>
        private async Task<CountlyResponse> ReportPushActionAsync()
        {
            Log.Debug("[PushCountlyService] ReportPushActionAsync");

            if (!_consentService.CheckConsentInternal(Consents.Push)) {
                return new CountlyResponse { IsSuccess = false };
            }

            return await _notificationsService.ReportPushActionAsync();
        }

        #region override Methods
        internal override void OnInitializationCompleted()
        {
            EnableNotification();
        }
        internal override void ConsentChanged(List<Consents> updatedConsents, bool newConsentValue, ConsentChangedAction action)
        {
            if (!updatedConsents.Contains(Consents.Push)) {
                return;
            }

            if (!newConsentValue) {
                //A device ID change without merge has already cleared the token of the leaving user
                if (action != ConsentChangedAction.DeviceIDChangedNotMerged) {
                    ClearToken();
                }
            } else if (_isDeviceRegistered) {
                ResendToken();
            } else {
                EnableNotification();
            }
        }

        /// <summary>
        /// Takes the token away from the leaving user, so that this device gets no more messages for that user.
        /// </summary>
        internal override void DeviceIdWillChange()
        {
            if (_consentService.CheckConsentInternal(Consents.Push)) {
                ClearToken();
            }
        }

        /// <summary>
        /// Sends the token for the new user. After a merge the server moves the token itself.
        /// </summary>
        internal override void DeviceIdChanged(string deviceId, bool merged)
        {
            if (!merged) {
                ResendToken();
            } else if (_tokenOwner != null && !_consentService.IsUndecided) {
                _tokenOwner = Countly.Instance.Utils.GetBaseParams();
            }
        }
        #endregion
    }
}
