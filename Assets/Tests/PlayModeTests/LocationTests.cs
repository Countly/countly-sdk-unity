using System;
using System.Collections.Specialized;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using Plugins.CountlySDK.Enums;
using Plugins.CountlySDK.Models;
using Plugins.CountlySDK;

namespace Assets.Tests.PlayModeTests
{
    public class LocationTests
    {
        private readonly string _serverUrl = "https://xyz.com/";
        private readonly string _appKey = "772c091355076ead703f987fee94490";

        private void AssertLocation(string gpsCoord, string city, string ipAddress, string countryCode, bool IsLocationDisabled)
        {
            Assert.AreNotEqual(Countly.Instance.Location, null);

            Assert.AreEqual(city, Countly.Instance.Location.City);
            Assert.AreEqual(ipAddress, Countly.Instance.Location.IPAddress);
            Assert.AreEqual(countryCode, Countly.Instance.Location.CountryCode);
            Assert.AreEqual(gpsCoord, Countly.Instance.Location.Location);

            Assert.AreEqual(IsLocationDisabled, Countly.Instance.Location.IsLocationDisabled);
        }

        /// <summary>
        /// It matches the user's location values set during configuration with location service values and, it also validates location default values after the location gets disable.
        /// </summary>
        [Test]
        public void TestLocationValuesSetDuringInit()
        {
            CountlyConfiguration configuration = new CountlyConfiguration {
                ServerUrl = _serverUrl,
                AppKey = _appKey,
            };

            string countryCode = "us";
            string city = "Houston";
            string latitude = "29.634933";
            string longitude = "-95.220255";
            string ipAddress = "10.2.33.12";

            configuration.SetLocation(countryCode, city, latitude + "," + longitude, ipAddress);
            Countly.Instance.Init(configuration);



            CountlyConfiguration cc = Countly.Instance.Configuration;
            AssertLocation(cc.Location, cc.City, cc.IPAddress, cc.CountryCode, cc.IsLocationDisabled);

            Countly.Instance.Location.DisableLocation();
            AssertLocation(null, null, null, null, true);

        }

        /// <summary>
        /// It matches the user's location values set during configuration with optional location service values and, it also validates location default values after the location gets disable.
        /// </summary>
        [Test]
        public void TestLocationValuesSetDuringInitOnOptionalLocationService()
        {
            CountlyConfiguration configuration = new CountlyConfiguration {
                ServerUrl = _serverUrl,
                AppKey = _appKey,
            };

            string city = "Houston";
            string countryCode = "us";
            string latitude = "29.634933";
            string longitude = "-95.220255";
            string ipAddress = "10.2.33.12";

            configuration.SetLocation(countryCode, city, latitude + "," + longitude, ipAddress);
            Countly.Instance.Init(configuration);
        }

        /// <summary>
        /// It matches the user's location values set after init.
        /// </summary>
        [Test]
        public void TestLocationValuesSetAfterInit()
        {
            CountlyConfiguration configuration = new CountlyConfiguration {
                ServerUrl = _serverUrl,
                AppKey = _appKey,
            };

            string countryCode = "us";
            string city = "Houston";
            string latitude = "29.634933";
            string longitude = "-95.220255";
            string ipAddress = "10.2.33.12";

            Countly.Instance.Init(configuration);

            Countly.Instance.Location.SetLocation(countryCode, city, latitude + "," + longitude, ipAddress);
            AssertLocation(latitude + "," + longitude, city, ipAddress, countryCode, Countly.Instance.Configuration.IsLocationDisabled);
        }

        /// <summary>
        /// When a device ID change without merge takes the consents away, the location goes with them: the next user gives the
        /// consent, but not the location of the user before. No request erases the location of that user. Without a required
        /// consent, the location of the device stays.
        /// </summary>
        [TestCase(true, null)]
        [TestCase(false, "Berlin")]
        public void NextUser_StartsWithoutTheLocation(bool isConsentRequired, string city)
        {
            CountlyConfiguration configuration = TestUtility.CreateBaseConfig().SetRequiresConsent(isConsentRequired);
            configuration.GiveConsent(new[] { Consents.Sessions, Consents.Location });
            Countly cly = Countly.Instance;
            cly.Init(configuration);
            cly.Location.SetLocation("DE", "Berlin", "52.5,13.4", "an IP address");
            _ = cly.Device.ChangeDeviceIdWithoutMerge("next");
            cly.Consents.GiveConsentAll();

            NameValueCollection[] requests = cly.RequestHelper._requestRepo.Models.Select(request => CountlyUtils.ParseQueryString(request.RequestData)).ToArray();
            NameValueCollection begin = requests.Last(request => request["begin_session"] != null);
            Assert.AreEqual("next", begin["device_id"]);
            Assert.AreEqual(city, begin["city"]);
            Assert.AreEqual(city == null, begin["country_code"] == null && begin["location"] == null && begin["ip_address"] == null);
            Assert.IsFalse(requests.Any(request => request["location"] == ""));
        }

        /// <summary>
        /// The location of the configuration waits for its consent, and no request has it before. Then it goes with the session that
        /// begins, or in a request of its own. Without the consent for sessions, none will begin. When the user takes the consent
        /// away, when the app turns the location off, also before the consent, or when another user comes, the SDK forgets it.
        /// </summary>
        [TestCase("Sessions Location", "", "begin Berlin")]
        [TestCase("", "+Sessions Location", "location erased, begin Berlin")]
        [TestCase("Sessions", "+Location", "begin erased, location Berlin")]
        [TestCase("", "+Location", "location erased, location Berlin")]
        [TestCase("", "+Location, +Sessions", "location erased, location Berlin, begin Berlin")]
        [TestCase("manual Sessions", "+Location", "location erased, location Berlin")]
        [TestCase("Sessions", "+Events", "begin erased")]
        [TestCase("Sessions", "+Location, -Location, +Location", "begin erased, location Berlin, location erased")]
        [TestCase("Sessions", "off, +Location", "begin erased, location erased")]
        [TestCase("off Sessions", "+Location", "begin erased")]
        [TestCase("", "next user, +Sessions Location", "location erased, begin without")]
        [TestCase("", "log in, +Sessions Location", "location erased, begin Berlin")]
        public void ConfiguredLocation_WaitsForItsConsent(string start, string calls, string expected)
        {
            CountlyConfiguration configuration = TestUtility.CreateBaseConfig().SetRequiresConsent(true).SetLocation("DE", "Berlin", null, null);
            configuration.GiveConsent(ConsentsIn(start));
            if (start.Contains("manual")) {
                configuration.DisableAutomaticSessionTracking();
            }
            if (start.Contains("off")) {
                configuration.DisableLocation();
            }
            Countly cly = Countly.Instance;
            cly.Init(configuration);

            foreach (string call in calls.Split(new[] { ", " }, StringSplitOptions.RemoveEmptyEntries)) {
                if (call == "off") {
                    cly.Location.DisableLocation();
                } else if (call == "next user") {
                    _ = cly.Device.ChangeDeviceIdWithoutMerge("next");
                } else if (call == "log in") {
                    _ = cly.Device.ChangeDeviceIdWithMerge("player");
                } else if (call[0] == '+') {
                    cly.Consents.GiveConsent(ConsentsIn(call));
                } else {
                    cly.Consents.RemoveConsent(ConsentsIn(call));
                }
            }

            string[] sent = cly.RequestHelper._requestRepo.Models.Select(request => CountlyUtils.ParseQueryString(request.RequestData))
                .Where(request => request["begin_session"] != null || request["city"] != null || request["location"] != null)
                .Select(request => (request["begin_session"] != null ? "begin " : "location ") + (request["city"] ?? (request["location"] == "" ? "erased" : "without")))
                .ToArray();
            Assert.AreEqual(expected, string.Join(", ", sent));
        }

        /// <summary>
        /// The features that a text names.
        /// </summary>
        private static Consents[] ConsentsIn(string text)
        {
            return new[] { Consents.Sessions, Consents.Location, Consents.Events }.Where(consent => text.Contains(consent.ToString())).ToArray();
        }

        [SetUp]
        [TearDown]
        public void End()
        {
            TestUtility.TestCleanup();
        }
    }
}
