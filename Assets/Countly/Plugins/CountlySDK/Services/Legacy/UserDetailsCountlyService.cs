using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Plugins.CountlySDK.Enums;
using Plugins.CountlySDK.Helpers;
using Plugins.CountlySDK.Models;

namespace Plugins.CountlySDK.Services
{
    public class UserDetailsCountlyService : AbstractBaseService
    {
        internal Dictionary<string, object> CustomDataProperties { get; private set; }
        private readonly CountlyUtils _countlyUtils;
        internal readonly RequestCountlyHelper _requestCountlyHelper;
        internal UserDetailsCountlyService(CountlyConfiguration configuration, CountlyLogHelper logHelper, RequestCountlyHelper requestCountlyHelper, CountlyUtils countlyUtils, ConsentCountlyService consentService) : base(configuration, logHelper, consentService)
        {
            Log.Debug("[UserDetailsCountlyService] Initializing.");

            _countlyUtils = countlyUtils;
            _requestCountlyHelper = requestCountlyHelper;
            CustomDataProperties = new Dictionary<string, object>();
        }

        #region PublicAPI
        /// <summary>
        /// Add user custom detail to request queue.
        /// </summary>
        /// <param name="userDetailsModel">User Model with the specified params</param>
        public async Task SetUserDetailsAsync(CountlyUserDetailsModel userDetailsModel)
        {
            Log.Info("[UserDetailsCountlyService] SetUserDetailsAsync");
            await SetUserDetailsInternal(userDetailsModel);
        }

        /// <summary>
        /// Sets information about user with custom properties.
        /// In custom properties you can provide any string key values to be stored with user.
        /// </summary>
        /// <param name="customDetail">User custom detail</param>
        public void SetCustomUserDetails(Dictionary<string, object> customDetail)
        {
            Log.Info("[UserDetailsCountlyService] SetCustomUserDetails," + (customDetail != null));
            lock (LockObj) {
                AddCustomDetailToRequestQueue(_configuration.BehaviorSettings.FilterUserProperties(customDetail));
            }
        }

        /// <summary>
        /// Send provided values to server.
        /// </summary>
        public async Task SaveAsync()
        {
            Log.Info("[UserDetailsCountlyService] SaveAsync");
            await SaveAsyncInternal();
        }

        /// <summary>
        /// Sets custom provide key/value as custom property.
        /// </summary>
        /// <param name="key">string with key for the property</param>
        /// <param name="value">string with value for the property</param>
        public void Set(string key, string value)
        {
            Log.Info("[UserDetailsCountlyService] Set," + "key:[" + key + "]" +  " value:[" + value + "]");
            lock (LockObj) {
                SetInternal(key, value);
            }
        }

        /// <summary>
        /// Set value only if property does not exist yet.
        /// </summary>
        /// <param name="key">string with property name to set</param>
        /// <param name="value">string value to set</param>
        public void SetOnce(string key, string value)
        {
            Log.Info("[UserDetailsCountlyService] SetOnce," + "key:[" + key + "]" +  " value:[" + value + "]");
            lock (LockObj) {
                SetOnceInternal(key, value);
            }
        }

        /// <summary>
        /// Increment custom property value by 1.
        /// </summary>
        /// <param name="key">string with property name to increment</param>
        public void Increment(string key)
        {
            Log.Info("[UserDetailsCountlyService] Increment," + "key:[" + key + "]");
            lock (LockObj) {
                IncrementInternal(key, 1);
            }
        }

        /// <summary>
        /// Increment custom property value by provided value.
        /// </summary>
        /// <param name="key">string with property name to increment</param>
        /// <param name="value">double value by which to increment</param>
        public void IncrementBy(string key, double value)
        {
            Log.Info("[UserDetailsCountlyService] IncrementBy," + "key:[" + key + "]" +  " value:[" + value + "]");
            lock (LockObj) {
                IncrementInternal(key, value);
            }
        }

        /// <summary>
        /// Multiply custom property value by provided value.
        /// </summary>
        /// <param name="key">string with property name to multiply</param>
        /// <param name="value">double value by which to multiply</param>
        public void Multiply(string key, double value)
        {
            Log.Info("[UserDetailsCountlyService] Multiply," + "key:[" + key + "]" +  " value:[" + value + "]");
            lock (LockObj) {
                MultiplyInternal(key, value);
            }
        }

        /// <summary>
        /// Save maximal value between existing and provided.
        /// </summary>
        /// <param name="key">String with property name to check for max</param>
        /// <param name="value">double value to check for max</param>
        public void Max(string key, double value)
        {
            Log.Info("[UserDetailsCountlyService] Max," + "key:[" + key + "]" +  " value:[" + value + "]");
            lock (LockObj) {
                MaxInternal(key, value);
            }
        }

        /// <summary>
        /// Save minimal value between existing and provided.
        /// </summary>
        /// <param name="key">string with property name to check for min</param>
        /// <param name="value">double value to check for min</param>
        public void Min(string key, double value)
        {
            Log.Info("[UserDetailsCountlyService] Min," + "key:[" + key + "]" +  " value:[" + value + "]");
            lock (LockObj) {
                MinInternal(key, value);
            }
        }

        /// <summary>
        /// Create array property, if property does not exist and add value to array
        /// You can only use it on array properties or properties that do not exist yet.
        /// </summary>
        /// <param name="key">string with property name for array property</param>
        /// <param name="value">array with values to add</param>
        public void Push(string key, string[] value)
        {
            Log.Info("[UserDetailsCountlyService] Push," + "key:[" + key + "]" +  " value:[" + value + "]");
            lock (LockObj) {
                PushInternal(key, value);
            }
        }

        /// <summary>
        /// Create array property, if property does not exist and add value to array, only if value is not yet in the array
        /// You can only use it on array properties or properties that do not exist yet.
        /// </summary>
        /// <param name="key">string with property name for array property</param>
        /// <param name="value">array with values to add</param>
        public void PushUnique(string key, string[] value)
        {
            Log.Info("[UserDetailsCountlyService] PushUnique," + "key:[" + key + "]" +  " value:[" + value + "]");
            lock (LockObj) {
                PushUniqueInternal(key, value);
            }
        }

        /// <summary>
        /// Create array property, if property does not exist and remove value from array.
        /// </summary>
        /// <param name="key">String with property name for array property</param>
        /// <param name="value">array with values to remove from array</param>
        public void Pull(string key, string[] value)
        {
            Log.Info("[UserDetailsCountlyService] Pull," + "key:[" + key + "]" +  " value:[" + value + "]");
            lock (LockObj) {
                PullInternal(key, value);
            }
        }

        /// <summary>
        /// Checks if the specified key exists in the CustomDataProperties dictionary.
        /// </summary>
        public bool ContainsCustomDataKey(string key)
        {
            return CustomDataProperties.ContainsKey(key);
        }

        /// <summary>
        /// Retrieves the value for the specified key from the CustomDataProperties dictionary, or null if the key is not found.
        /// </summary>
        public object RetrieveCustomDataValue(string key)
        {
            return CustomDataProperties.ContainsKey(key) ? CustomDataProperties[key] : null;
        }
        #endregion
        #region Internal Calls
        /// <summary>
        /// Sets information about user.
        /// </summary>
        /// <param name="userDetailsModel">User Model with the specified params</param>
        private async Task SetUserDetailsInternal(CountlyUserDetailsModel userDetailsModel)
        {
            lock (LockObj) {
                Log.Info("[UserDetailsCountlyService] SetUserDetailsInternal, " + (userDetailsModel != null));

                if (IgnoreWhileTrackingIsOff("SetUserDetailsInternal", Consents.Users) || !_consentService.CheckConsentInternal(Consents.Users)) {
                    Log.Debug("[UserDetailsCountlyService] SetUserDetailsInternal, consent is not given, ignoring the request.");
                    return;
                }

                if (userDetailsModel == null) {
                    Log.Warning("[UserDetailsCountlyService] SetUserDetailsInternal, The parameter 'userDetailsModel' can't be null.");
                    return;
                }

                if (!_countlyUtils.IsPictureValid(userDetailsModel.PictureUrl)) {
                    Log.Warning($"[UserDetailsCountlyService] SetUserDetailsInternal, Picture format for URL '{userDetailsModel.PictureUrl}' is not as expected. Expected formats are .png, .gif, or .jpeg");
                }

                userDetailsModel.Name = TrimValue("Name", userDetailsModel.Name);
                userDetailsModel.Phone = TrimValue("Phone", userDetailsModel.Phone);
                userDetailsModel.Email = TrimValue("Email", userDetailsModel.Email);
                userDetailsModel.Gender = TrimValue("Gender", userDetailsModel.Gender);
                userDetailsModel.Username = TrimValue("Username", userDetailsModel.Username);
                userDetailsModel.BirthYear = TrimValue("BirthYear", userDetailsModel.BirthYear);
                userDetailsModel.Organization = TrimValue("Organization", userDetailsModel.Organization);

                if (userDetailsModel.PictureUrl != null && userDetailsModel.PictureUrl.Length > 4096) {
                    Log.Warning("[" + GetType().Name + "] TrimValue : Max allowed length of 'PictureUrl' is " + _configuration.GetMaxValueSize());
                    userDetailsModel.PictureUrl = userDetailsModel.PictureUrl.Substring(0, 4096);
                }

                userDetailsModel.Custom = FixSegmentKeysAndValues(_configuration.BehaviorSettings.FilterUserProperties(userDetailsModel.Custom));
                AddToRequestQueue(userDetailsModel, Formatting.Indented);
            }

            await Task.CompletedTask;
        }

        /// <summary>
        /// Add user custom detail to request queue.
        /// </summary>
        /// <returns></returns>
        private void AddCustomDetailToRequestQueue(IDictionary<string, object> segments)
        {
            if (IgnoreWhileTrackingIsOff("AddCustomDetailToRequestQueue", Consents.Users) || !_consentService.CheckConsentInternal(Consents.Users)) {
                Log.Debug("[UserDetailsCountlyService] AddCustomDetailToRequestQueue, consent is not given, ignoring the request.");
                return;
            }

            if (segments == null || segments.Count == 0) {
                Log.Warning("[UserDetailsCountlyService] AddCustomDetailToRequestQueue, Provided custom detail 'customDetail' can't be null or empty.");
                return;
            }

            IDictionary<string, object> customDetail = FixSegmentKeysAndValues(segments);

            AddToRequestQueue(new Dictionary<string, object> { { "custom", customDetail } }, Formatting.None);
        }

        /// <summary>
        /// Adds user details to the request queue. They are ignored when a value has no JSON form, such as a Vector3.
        /// </summary>
        /// <param name="userDetails">the user details</param>
        /// <param name="formatting">formatting of the JSON</param>
        private void AddToRequestQueue(object userDetails, Formatting formatting)
        {
            string json;
            try {
                json = JsonConvert.SerializeObject(userDetails, formatting, new JsonSerializerSettings { NullValueHandling = NullValueHandling.Ignore });
            } catch (JsonException ex) {
                Log.Warning($"[UserDetailsCountlyService] AddToRequestQueue, The user details have no JSON form, ignoring the request: [{ex.Message}]");
                return;
            }

            _requestCountlyHelper.AddToRequestQueue(new Dictionary<string, object> { { "user_details", json } });
            _ = _requestCountlyHelper.ProcessQueue();
        }

        /// <summary>
        /// Send provided values to server.
        /// </summary>
        private async Task SaveAsyncInternal()
        {
            if (!_consentService.CheckConsentInternal(Consents.Users)) {
                Log.Debug("[UserDetailsCountlyService] SaveAsyncInternal, consent is not given, ignoring the request.");
                return;
            }

            lock (LockObj) {
                if (!CustomDataProperties.Any()) {
                    return;
                }

                Log.Info("[UserDetailsCountlyService] SaveAsyncInternal");
                AddCustomDetailToRequestQueue(CustomDataProperties);
                CustomDataProperties = new Dictionary<string, object> { };
            }

            await Task.CompletedTask;
        }

        /// <summary>
        /// Sets custom provide key/value as custom property.
        /// </summary>
        /// <param name="key">string with key for the property</param>
        /// <param name="value">string with value for the property</param>
        private void SetInternal(string key, string value)
        {
            if (!ValidateConsentAndKey(key, "SetInternal")) {
                return;
            }

            lock (LockObj) {
                Log.Info("[UserDetailsCountlyService] SetInternal, key:[" + key + "]" +  " value:[" + value + "]");
                AddToCustomData(key, TrimValue(key, value));
            }
        }

        /// <summary>
        /// Set value only if property does not exist yet.
        /// </summary>
        /// <param name="key">string with key for the property</param>
        /// <param name="value">string with value for the property</param>
        private void SetOnceInternal(string key, string value)
        {
            if (!ValidateConsentAndKey(key, "SetOnceInternal")) {
                return;
            }

            lock (LockObj) {
                Log.Info("[UserDetailsCountlyService] SetOnceInternal, key:[" + key + "]" +  " value:[" + value + "]");
                AddToCustomData(key, new Dictionary<string, object> { { "$setOnce", TrimValue(key, value) } });
            }
        }

        /// <summary>
        /// Increments the custom data value by the specified amount.
        /// </summary>
        /// <param name="key">The key for the custom data.</param>
        /// <param name="value">The amount by which to increment.</param>
        private void IncrementInternal(string key, double value)
        {
            if (!ValidateConsentAndKey(key, "IncrementInternal")) {
                return;
            }

            lock (LockObj) {
                Log.Info("[UserDetailsCountlyService] IncrementInternal, key:[" + key + "]" +  " value:[" + value + "]");
                AddToCustomData(key, new Dictionary<string, object> { { "$inc", value } });
            }
        }

        /// <summary>
        /// Multiply custom property value by provided value.
        /// </summary>
        /// <param name="key">string with property name to multiply</param>
        /// <param name="value">double value by which to multiply</param>
        private void MultiplyInternal(string key, double value)
        {
            if (!ValidateConsentAndKey(key, "MultiplyInternal")) {
                return;
            }

            lock (LockObj) {
                Log.Info("[UserDetailsCountlyService] MultiplyInternal, key:[" + key + "]" +  " value:[" + value + "]");
                AddToCustomData(key, new Dictionary<string, object> { { "$mul", value } });
            }
        }

        /// <summary>
        /// Save maximal value between existing and provided.
        /// </summary>
        /// <param name="key">String with property name to check for max</param>
        /// <param name="value">double value to check for max</param>
        private void MaxInternal(string key, double value)
        {
            if (!ValidateConsentAndKey(key, "MaxInternal")) {
                return;
            }

            lock (LockObj) {
                Log.Info("[UserDetailsCountlyService] MaxInternal, key:[" + key + "]" +  " value:[" + value + "]");
                AddToCustomData(key, new Dictionary<string, object> { { "$max", value } });
            }
        }

        /// <summary>
        /// Save minimal value between existing and provided.
        /// </summary>
        /// <param name="key">string with property name to check for min</param>
        /// <param name="value">double value to check for min</param>
        private void MinInternal(string key, double value)
        {
            if (!ValidateConsentAndKey(key, "MinInternal")) {
                return;
            }

            lock (LockObj) {
                Log.Info("[UserDetailsCountlyService] MinInternal, key:[" + key + "]" +  " value:[" + value + "]");
                AddToCustomData(key, new Dictionary<string, object> { { "$min", value } });
            }
        }

        /// <summary>
        /// Adds the values to the custom data array based on the pushUnique flag.
        /// </summary>
        /// <param name="key">The key for the custom data.</param>
        /// <param name="value">The array of values to be added.</param>
        private void PushInternal(string key, string[] value)
        {
            if (!ValidateConsentAndKey(key, "PushInternal")) {
                return;
            }

            AddArrayChange(key, "$push", value);
        }

        /// <summary>
        /// Create array property, if property does not exist and add value to array, only if value is not yet in the array
        /// You can only use it on array properties or properties that do not exist yet.
        /// </summary>
        /// <param name="key">The key for the custom data.</param>
        /// <param name="value">The array of values to be added.</param>
        private void PushUniqueInternal(string key, string[] value)
        {
            if (!ValidateConsentAndKey(key)) {
                return;
            }

            AddArrayChange(key, "$addToSet", value);
        }

        /// <summary>
        /// Create array property, if property does not exist and remove value from array.
        /// </summary>
        /// <param name="key">String with property name for array property</param>
        /// <param name="value">array with values to remove from array</param>
        private void PullInternal(string key, string[] value)
        {
            if (!ValidateConsentAndKey(key, "PullInternal")) {
                return;
            }

            AddArrayChange(key, "$pull", value);
        }

        /// <summary>
        /// Adds a change of an array property. Null values are left out.
        /// </summary>
        /// <param name="key">name of the property</param>
        /// <param name="change">kind of the change, for example "$push"</param>
        /// <param name="values">values to add or to remove</param>
        private void AddArrayChange(string key, string change, string[] values)
        {
            lock (LockObj) {
                values = values?.Where(v => v != null).ToArray();
                if (values == null || values.Length == 0) {
                    Log.Warning($"[UserDetailsCountlyService] AddArrayChange, there is no value for key: [{key}]. The change [{change}] is ignored.");
                    return;
                }

                Log.Info($"[UserDetailsCountlyService] AddArrayChange, key: [{key}], change: [{change}], values: [{string.Join(", ", values)}]");
                AddToCustomData(key, new Dictionary<string, object> { { change, TrimValues(values) } });
            }
        }

        /// <summary>
        /// Create a property
        /// </summary>
        /// <param name="key">property name</param>
        /// <param name="value">property value</param>
        private void AddToCustomData(string key, object value)
        {
            Log.Debug("[UserDetailsCountlyService] AddToCustomData, key:[" + key + "]" +  " value:[" + value + "]");

            if (!ValidateConsentAndKey(key, "AddToCustomData")) {
                return;
            }

            if (!_configuration.BehaviorSettings.AllowsUserProperty(key)) {
                Log.Debug("[UserDetailsCountlyService] AddToCustomData, the server's settings filter out the property: [" + key + "]");
                return;
            }

            key = TrimKey(key);

            if (CustomDataProperties.ContainsKey(key)) {
                string item = CustomDataProperties.Select(x => x.Key).FirstOrDefault(x => x.Equals(key, StringComparison.OrdinalIgnoreCase));
                if (item != null) {
                    CustomDataProperties.Remove(item);
                }
            }

            CustomDataProperties.Add(key, value);
        }

        /// <summary>
        /// Checks if an internal call is providing valid key and has consent
        /// </summary>
        /// <param name="key">property name</param>
        private bool ValidateConsentAndKey(string key, string caller = null)
        {
            if (IgnoreWhileTrackingIsOff(caller, Consents.Users) || !_consentService.CheckConsentInternal(Consents.Users)) {
                Log.Debug($"[UserDetailsCountlyService][{caller}] Consent is not given, ignoring the request.");
                return false;
            }

            if (string.IsNullOrEmpty(key)) {
                Log.Warning($"[UserDetailsCountlyService][{caller}] Provided key isn't valid.");
                return false;
            }

            return true;
        }
        #endregion

        #region override Methods
        /// <summary>
        /// Saves the pending custom properties for the leaving user. What cannot be saved, for example without consent, is
        /// dropped, so that it does not reach the next user.
        /// </summary>
        internal override void DeviceIdWillChange()
        {
            _ = SaveAsyncInternal();
            ForgetUser();
        }

        internal override void ForgetUser()
        {
            CustomDataProperties = new Dictionary<string, object>();
        }

        internal override void ConsentWillChange(List<Consents> updatedConsents, bool newConsentValue)
        {
            if (updatedConsents.Contains(Consents.Users) && !newConsentValue) {
                CustomDataProperties = new Dictionary<string, object>();
            }
        }
        #endregion
    }
}