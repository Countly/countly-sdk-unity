using System.Collections.Generic;
using System.Collections.Specialized;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using Plugins.CountlySDK;
using Plugins.CountlySDK.Models;
using Plugins.CountlySDK.Services;
using UnityEngine;

namespace Assets.Tests.PlayModeTests
{
    /// <summary>
    /// The blacklists and whitelists of the SDK behavior settings. They filter what the app records: its events, their
    /// segmentation, and the custom user properties.
    /// </summary>
    public class BehaviorSettingsFilterTests
    {
        /// <summary>
        /// Events pass by their exact name, before it is cut to the key length limit. The events of the SDK itself always pass.
        /// A list without names counts as missing, and the blacklist applies when both lists have names.
        /// </summary>
        [TestCase("{\"eb\":[\"buy\",\"[CLY]_view\"]}", "Buy,a_long_name,[CLY]_view")]
        [TestCase("{\"ew\":[\"buy\"]}", "buy,[CLY]_view")]
        [TestCase("{\"ew\":[\"a_long_name\"],\"lkl\":6}", "a_long,[CLY]_view")]
        [TestCase("{\"eb\":[\"a_long\"],\"lkl\":6}", "buy,Buy,a_long,[CLY]_view")]
        [TestCase("{\"eb\":[\"buy\"],\"ew\":[\"buy\"]}", "Buy,a_long_name,[CLY]_view")]
        [TestCase("{\"eb\":[],\"ew\":[\"buy\"]}", "buy,[CLY]_view")]
        [TestCase("{\"eb\":[],\"ew\":[]}", "buy,Buy,a_long_name,[CLY]_view")]
        [TestCase("{\"ew\":[5,null]}", "buy,Buy,a_long_name,[CLY]_view")]
        public void Events(string settings, string expected)
        {
            Countly cly = InitSDK(settings);

            _ = cly.Events.RecordEventAsync("buy");
            _ = cly.Events.RecordEventAsync("Buy");
            cly.Events.StartEvent("a_long_name");
            cly.Events.EndEvent("a_long_name");
            cly.Views.StartView("view");

            Assert.AreEqual(expected, string.Join(",", cly.Events._eventRepo.Models.Select(e => e.Key)));
        }

        /// <summary>
        /// Only the events that the SDK records itself are internal. Another name with the same prefix is a custom event.
        /// </summary>
        [TestCase("{\"eb\":[\"[CLY]_other\"]}")]
        [TestCase("{\"cet\":false}")]
        public void Events_ThatOnlyLookInternal(string settings)
        {
            Countly cly = InitSDK(settings);

            _ = cly.Events.RecordEventAsync("[CLY]_other");

            Assert.AreEqual(0, cly.Events._eventRepo.Count);
        }

        /// <summary>
        /// A name that looks like a date is a name like any other.
        /// </summary>
        [Test]
        public void Events_WithADateAsName()
        {
            Countly cly = InitSDK("{\"eb\":[\"2024-12-25T00:00:00Z\"]}");

            _ = cly.Events.RecordEventAsync("2024-12-25T00:00:00Z");

            Assert.AreEqual(0, cly.Events._eventRepo.Count);
        }

        /// <summary>
        /// Older servers send some characters of a name as HTML entities. The name is found in both spellings.
        /// </summary>
        [TestCase("{\"eb\":[\"Level&#39;s end\"],\"esb\":{\"Save &amp; quit\":[\"&lt;slot&gt;\"]}}")]
        [TestCase("{\"eb\":[\"Level's end\"],\"esb\":{\"Save & quit\":[\"<slot>\"]}}")]
        public void Names_WithSpecialCharacters(string settings)
        {
            Countly cly = InitSDK(settings);

            _ = cly.Events.RecordEventAsync("Level's end");
            _ = cly.Events.RecordEventAsync("Save & quit", new Dictionary<string, object> { { "<slot>", 1 }, { "level", 2 } });

            Assert.AreEqual("Save & quit", cly.Events._eventRepo.Models.Single().Key);
            Assert.AreEqual(new[] { "level" }, cly.Events._eventRepo.Models.Single().Segmentation.Keys);
        }

        /// <summary>
        /// The segmentation passes the filter for all events first, then the one for its event. What is filtered out leaves room
        /// for other keys below the limit.
        /// </summary>
        [TestCase("{\"sb\":[\"a\",\"b\"]}", "c", "c")]
        [TestCase("{\"sw\":[\"a\",\"b\"]}", "a,b", "a,b")]
        [TestCase("{\"sb\":[\"a\"],\"sw\":[\"a\"]}", "b,c", "b,c")]
        [TestCase("{\"esb\":{\"buy\":[\"a\",\"b\"]}}", "c", "a,b,c")]
        [TestCase("{\"esw\":{\"buy\":[\"a\",\"b\"]}}", "a,b", "a,b,c")]
        [TestCase("{\"esb\":{\"buy\":[\"a\"]},\"esw\":{\"sell\":[\"a\"]}}", "b,c", "a,b,c")]
        [TestCase("{\"esb\":{\"buy\":[]},\"esw\":{\"sell\":[\"a\"]}}", "a,b,c", "a")]
        [TestCase("{\"sb\":[\"a\"],\"esw\":{\"buy\":[\"a\",\"b\"]}}", "b", "b,c")]
        [TestCase("{\"sb\":[\"a\"],\"lsv\":2}", "b,c", "b,c")]
        [TestCase("{\"sb\":[\"A\"]}", "a,b,c", "a,b,c")]
        public void SegmentationOfEvents(string settings, string ofBuy, string ofSell)
        {
            Countly cly = InitSDK(settings);
            Dictionary<string, object> segmentation = new Dictionary<string, object> { { "a", 1 }, { "b", 2 }, { "c", 3 } };

            _ = cly.Events.RecordEventAsync("buy", segmentation);
            _ = cly.Events.RecordEventAsync("sell", segmentation);

            Assert.AreEqual(new[] { ofBuy, ofSell }, cly.Events._eventRepo.Models.Select(e => string.Join(",", e.Segmentation.Keys)).ToArray());
            Assert.AreEqual(3, segmentation.Count);
        }

        /// <summary>
        /// The segmentation of views is not filtered.
        /// </summary>
        [Test]
        public void SegmentationOfViews_Passes()
        {
            Countly cly = InitSDK("{\"sb\":[\"a\",\"name\"],\"esb\":{\"[CLY]_view\":[\"a\",\"visit\"]}}");

            cly.Views.StartView("view", new Dictionary<string, object> { { "a", 1 } });

            SegmentModel segmentation = cly.Events._eventRepo.Models.Single().Segmentation;
            Assert.AreEqual(new object[] { 1, "view", 1 }, new[] { segmentation["a"], segmentation["name"], segmentation["visit"] });
        }

        /// <summary>
        /// Custom user properties pass by their exact name, also in modifiers. The named ones, such as the email, always pass.
        /// </summary>
        [TestCase("{\"upb\":[\"level\",\"coins\",\"email\"]}", "{\"email\":\"a@b.c\",\"custom\":{\"Level\":8,\"bag\":{\"$push\":[\"bow\"]}}}")]
        [TestCase("{\"upw\":[\"level\",\"coins\"]}", "{\"email\":\"a@b.c\",\"custom\":{\"level\":7,\"coins\":{\"$inc\":1.0}}}")]
        [TestCase("{\"upb\":[\"bag\"],\"upw\":[\"bag\"]}", "{\"email\":\"a@b.c\",\"custom\":{\"level\":7,\"Level\":8,\"coins\":{\"$inc\":1.0}}}")]
        [TestCase("{\"upb\":[]}", "{\"email\":\"a@b.c\",\"custom\":{\"level\":7,\"Level\":8,\"coins\":{\"$inc\":1.0},\"bag\":{\"$push\":[\"bow\"]}}}")]
        public void UserProperties(string settings, string expected)
        {
            Countly cly = InitSDK(settings);

            cly.UserProfile.SetProperties(new Dictionary<string, object> { { "email", "a@b.c" }, { "level", 7 } });
            cly.UserProfile.SetProperty("Level", 8);
            cly.UserProfile.Increment("coins");
            cly.UserProfile.Push("bag", "bow");
            cly.UserProfile.Save();

            Assert.AreEqual(expected, SavedUserDetails(cly).Single());
        }

        /// <summary>
        /// The user properties of the configuration pass the filter too.
        /// </summary>
        [Test]
        public void UserProperties_OfTheConfiguration()
        {
            CountlyConfiguration config = Config().SetUserProperties(new Dictionary<string, object> { { "name", "Alice" }, { "level", 7 }, { "coins", 5 } });

            Countly cly = InitSDK("{\"upb\":[\"level\"]}", config);

            Assert.AreEqual("{\"name\":\"Alice\",\"custom\":{\"coins\":5}}", SavedUserDetails(cly).Single());
        }

        /// <summary>
        /// The deprecated user details have the same filter.
        /// </summary>
        [Test]
        public void UserProperties_OfTheDeprecatedCalls()
        {
            Countly cly = InitSDK("{\"upb\":[\"level\"]}");
            Dictionary<string, object> properties = new Dictionary<string, object> { { "level", 7 }, { "coins", 5 } };

            cly.UserDetails.SetCustomUserDetails(properties);
            _ = cly.UserDetails.SetUserDetailsAsync(new CountlyUserDetailsModel(properties));
            cly.UserDetails.Set("level", "8");
            cly.UserDetails.Increment("level");
            cly.UserDetails.Set("bag", "bow");
            _ = cly.UserDetails.SaveAsync();

            Assert.AreEqual(new[] { "{\"custom\":{\"coins\":5}}", "{\"custom\":{\"coins\":5}}", "{\"custom\":{\"bag\":\"bow\"}}" }, SavedUserDetails(cly));
            Assert.AreEqual(2, properties.Count);
        }

        private static CountlyConfiguration Config()
        {
            CountlyConfiguration config = TestUtility.CreateBaseConfig();
            config.DisableAutomaticSessionTracking();
            return config;
        }

        private static Countly InitSDK(string settings, CountlyConfiguration config = null)
        {
            PlayerPrefs.SetString(BehaviorSettingsCountlyService.StorageKey, "{\"v\":2,\"t\":1742459739383,\"c\":" + settings + "}");
            Countly.Instance.Init(config ?? Config());
            return Countly.Instance;
        }

        /// <summary>
        /// The user details of all queued requests, without their line breaks.
        /// </summary>
        private static string[] SavedUserDetails(Countly cly)
        {
            return cly.RequestHelper._requestRepo.Models.Select(r => CountlyUtils.ParseQueryString(r.RequestData)["user_details"])
                .Select(details => JObject.Parse(details).ToString(Formatting.None)).ToArray();
        }

        [SetUp]
        [TearDown]
        public void Cleanup()
        {
            TestUtility.TestCleanup();
            PlayerPrefs.DeleteAll();
        }
    }
}
