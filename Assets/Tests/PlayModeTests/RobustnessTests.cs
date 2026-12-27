using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using NUnit.Framework;
using Plugins.CountlySDK;
using Plugins.CountlySDK.Helpers;
using Plugins.CountlySDK.Models;
using Plugins.CountlySDK.Persistance.Entities;
using Plugins.CountlySDK.Services;
using UnityEngine;
using UnityEngine.TestTools;

namespace Assets.Tests.PlayModeTests
{
    /// <summary>
    /// A mistake in the app or a problem on the device must not throw into the app.
    /// </summary>
    public class RobustnessTests
    {
        /// <summary>
        /// Every public call of every feature, before init. None throws or leaves something behind for the time after init.
        /// </summary>
        [Test]
        public void CallsBeforeInit_AreIgnored()
        {
            Countly cly = Countly.Instance;
            List<string> problems = new List<string>();
            int calls = 0;

            foreach (PropertyInfo feature in typeof(Countly).GetProperties(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)) {
                if (feature.PropertyType.IsValueType) {
                    continue;
                }

                object module = feature.GetValue(cly);
                foreach (MethodInfo call in feature.PropertyType.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly).Where(m => !m.IsSpecialName)) {
                    calls++;
                    string problem = ProblemOf(module, call);
                    if (problem != null) {
                        problems.Add($"{feature.Name}.{call.Name}: {problem}");
                    }
                }
            }

            Assert.AreEqual("", string.Join("\n", problems));
            Assert.Greater(calls, 60);

            cly.Init(Config());
            Assert.AreEqual("robust_device", cly.Device.DeviceId);
            TestUtility.ValidateRQEQSize(cly, 0, 0);
        }

        /// <summary>
        /// The developer sees why a call before init does nothing, although logging is not enabled yet.
        /// </summary>
        [Test]
        public void CallBeforeInit_LogsAWarning()
        {
            Countly cly = Countly.Instance;

            LogAssert.Expect(LogType.Warning, new Regex("Countly.Instance.Init.*Events"));
            _ = cly.Events.RecordEventAsync("too_early");
            LogAssert.Expect(LogType.Warning, new Regex("Countly.Instance.Init.*device id"));
            cly.Device.SetId("too_early");
            LogAssert.Expect(LogType.Warning, new Regex("Countly.Instance.Init.*AddNotificationListener"));
            cly.Notifications.AddListener(null);
        }

        /// <summary>
        /// An app can load the scene with the prefab again. The SDK that already works goes on, and the new one goes away.
        /// </summary>
        [UnityTest]
        public IEnumerator SecondInstance_LeavesTheFirstOneWorking()
        {
            Countly first = Countly.Instance;
            first.Init(Config());
            GameObject reloadedScene = new GameObject("reloaded scene");
            try {
                Countly second = reloadedScene.AddComponent<Countly>();
                yield return null;

                Assert.AreSame(first, Countly.Instance);
                Assert.IsTrue(second == null);
                _ = Countly.Instance.Events.RecordEventAsync("still_works");
                TestUtility.ValidateRQEQSize(first, 0, 1);
            } finally {
                Countly.Instance = first;
                UnityEngine.Object.DestroyImmediate(reloadedScene);
            }
        }

        /// <summary>
        /// A script can use the shared instance before the scene with the prefab is ready. The prefab then takes over.
        /// </summary>
        [Test]
        public void SecondInstance_TakesOverFromOneThatWasNeverInitialized()
        {
            Countly first = Countly.Instance;

            Countly prefab = new GameObject("prefab").AddComponent<Countly>();

            Assert.AreNotSame(first, prefab);
            Assert.AreSame(prefab, Countly.Instance);
        }

        /// <summary>
        /// The database file can be damaged, for example when the device lost its power. The SDK works in memory then, and
        /// remembers the damage for the next start.
        /// </summary>
        [TestCase("random")]
        [TestCase("zeros")]
        [TestCase("short")]
        [TestCase("overwritten")]
        public void DamagedDatabase_IsNotNeeded(string damage)
        {
            byte[] content = DatabaseWithAnEvent();
            File.WriteAllBytes(UseFolder(damage), Damaged(content, damage));

            Countly cly = Countly.Instance;
            cly.Init(Config());
            _ = cly.Events.RecordEventAsync("recorded");
            cly.UserProfile.SetProperty("level", 5);
            cly.UserProfile.Save();

            TestUtility.ValidateRQEQSize(cly, 2, 0);
            Assert.AreEqual(2, cly.StorageHelper.RequestDao.LoadAll().Count);
            Assert.IsTrue(PlayerPrefs.HasKey("Countly.DatabaseDamaged"));
        }

        /// <summary>
        /// The start after one with a damaged database replaces the file.
        /// </summary>
        [Test]
        public void DamagedDatabase_IsReplacedAtTheNextStart()
        {
            string file = UseFolder("replaced");
            File.WriteAllBytes(file, new byte[5000]);
            PlayerPrefs.SetInt("Countly.DatabaseDamaged", 1);

            Countly.Instance.Init(Config());
            _ = Countly.Instance.Events.RecordEventAsync("recorded");

            Assert.IsFalse(PlayerPrefs.HasKey("Countly.DatabaseDamaged"));
            Assert.Greater(new FileInfo(file).Length, 5000);
            Assert.AreEqual(1, Countly.Instance.StorageHelper.EventDao.LoadAll().Count);
        }

        /// <summary>
        /// A second copy of a desktop app cannot open the database of the first one. It works in memory, and the file stays.
        /// </summary>
        [Test]
        public void DatabaseOfAnotherCopy_StaysAsItIs()
        {
            string file = UseFolder("used");
            byte[] content = { 1, 2, 3 };
            File.WriteAllBytes(file, content);

            using (new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) {
                Countly.Instance.Init(Config());
                _ = Countly.Instance.Events.RecordEventAsync("recorded");
                TestUtility.ValidateRQEQSize(Countly.Instance, 0, 1);
            }

            Assert.IsFalse(PlayerPrefs.HasKey("Countly.DatabaseDamaged"));
            Assert.AreEqual(content, File.ReadAllBytes(file));
        }

        /// <summary>
        /// The database has a second file while it is open. When a copy of the app starts at the same moment, or a virus scanner
        /// reads that file, the database cannot be opened. It is not damaged, so it stays for the next start.
        /// </summary>
        [Test]
        public void DatabaseThatCannotBeOpenedNow_StaysForTheNextStart()
        {
            byte[] content = DatabaseWithAnEvent();
            string file = UseFolder("busy");
            File.WriteAllBytes(file, content);

            using (new FileStream(file + ".swp", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None)) {
                Countly.Instance.Init(Config());
                _ = Countly.Instance.Events.RecordEventAsync("recorded");
                TestUtility.ValidateRQEQSize(Countly.Instance, 0, 1);
            }
            Assert.IsFalse(PlayerPrefs.HasKey("Countly.DatabaseDamaged"));

            // Within the same process, the database library refuses a file that it could not open before
            TestUtility.TestCleanup();
            StorageAndMigrationHelper.DatabaseFolder = Path.GetDirectoryName(file);
            Countly.Instance.Init(Config());
            Assert.IsFalse(PlayerPrefs.HasKey("Countly.DatabaseDamaged"));
            Assert.AreEqual(content.Length, new FileInfo(file).Length);
        }

        /// <summary>
        /// A database can open although some of its rows are damaged. These rows are removed, and all others are used.
        /// </summary>
        [Test]
        public void DamagedRows_AreRemoved()
        {
            UseFolder("rows");
            Countly cly = Countly.Instance;
            cly.Init(Config());
            string[] names = { "first", "second", "third" };
            foreach (string name in names) {
                cly.UserProfile.SetProperty("name", name);
                cly.UserProfile.Save();
            }
            foreach (string name in names) {
                _ = cly.Events.RecordEventAsync(name);
            }
            cly.StorageHelper.EventDao.Update(new EventEntity { Id = cly.StorageHelper.EventDao.LoadAll()[1].Id, Json = "{\"key\": \"sec" });
            cly.StorageHelper.RequestDao.Update(new RequestEntity { Id = cly.StorageHelper.RequestDao.LoadAll()[0].Id, Json = null });
            cly.StorageHelper.ConfigDao.Save(new ConfigEntity { Id = 1, Json = "{\"level_speed\": " });

            cly.CloseDBConnection();
            UnityEngine.Object.DestroyImmediate(cly);
            cly = Countly.Instance;
            cly.Init(Config());

            Assert.AreEqual(new[] { "first", "third" }, cly.Events._eventRepo.Models.Select(e => e.Key).ToArray());
            Assert.AreEqual(2, cly.StorageHelper.EventDao.LoadAll().Count);
            TestUtility.ValidateRQEQSize(cly, 2, 2);
            Assert.AreEqual(2, cly.StorageHelper.RequestDao.LoadAll().Count);
        }

        /// <summary>
        /// A view can be stopped with a segmentation that uses a name of the SDK. The other values are kept.
        /// </summary>
        [Test]
        public void ReservedKeysAtTheEndOfAView_AreRemoved()
        {
            Countly cly = Countly.Instance;
            cly.Init(Config());
            cly.Views.StopViewWithID(cly.Views.StartView("map"), new Dictionary<string, object> { { "name", "other" }, { "visit", 5 }, { "score", 10 } });
            cly.Views.StartView("level");
            cly.Views.StopViewWithName("level", new Dictionary<string, object> { { "name", "other" }, { "score", 20 } });

            CountlyEventModel[] ends = cly.Events._eventRepo.Models.Where(e => e.Segmentation.ContainsKey("score")).ToArray();
            Assert.AreEqual(new[] { "map 10", "level 20" }, ends.Select(e => $"{e.Segmentation["name"]} {e.Segmentation["score"]}").ToArray());
            Assert.IsFalse(ends[0].Segmentation.ContainsKey("visit"));
        }

        /// <summary>
        /// The older calls for array properties leave null values out, and ignore an array that is null.
        /// </summary>
        [Test]
        public void NullValuesOfAnArrayProperty_AreLeftOut()
        {
            Countly.Instance.Init(Config());
            UserDetailsCountlyService details = Countly.Instance.UserDetails;

            foreach (Action<string, string[]> call in new Action<string, string[]>[] { details.Push, details.PushUnique, details.Pull }) {
                call("nothing", null);
                call("items", new[] { "sword", null });

                Assert.IsFalse(details.ContainsCustomDataKey("nothing"));
                Assert.AreEqual(new[] { "sword" }, ((Dictionary<string, object>)details.RetrieveCustomDataValue("items")).Values.Single());
            }
        }

        /// <summary>
        /// Lets the SDK use its database in a new folder, as a file it could not open is blocked until the end of the app.
        /// </summary>
        /// <returns>path of the database file in that folder</returns>
        private string UseFolder(string name)
        {
            string folder = Path.Combine(Application.persistentDataPath, "countly_" + name + "_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            StorageAndMigrationHelper.DatabaseFolder = folder;
            return Path.Combine(folder, "db3.box");
        }

        /// <summary>
        /// The content of a database with one recorded event. The SDK that made it is closed.
        /// </summary>
        private byte[] DatabaseWithAnEvent()
        {
            string file = UseFolder("healthy");
            Countly.Instance.Init(Config());
            _ = Countly.Instance.Events.RecordEventAsync("stored");
            Countly.Instance.CloseDBConnection();
            UnityEngine.Object.DestroyImmediate(Countly.Instance);
            return File.ReadAllBytes(file);
        }

        private byte[] Damaged(byte[] content, string damage)
        {
            byte[] random = new byte[200000];
            new System.Random(1).NextBytes(random);
            switch (damage) {
                case "random":
                    return random;
                case "zeros":
                    return new byte[content.Length];
                case "short":
                    return content.Take(1000).ToArray();
                default:
                    Array.Copy(random, 0, content, 4096, random.Length);
                    return content;
            }
        }

        /// <summary>
        /// A config without automatic sessions and health check, so that the request queue stays empty.
        /// </summary>
        private CountlyConfiguration Config()
        {
            CountlyConfiguration config = new CountlyConfiguration("772c091355076ead703f987fee94490", "https://robust.example").SetDeviceId("robust_device").DisableHealthCheck();
            config.DisableAutomaticSessionTracking();
            return config;
        }

        /// <summary>
        /// Makes a call with arguments of the right types.
        /// </summary>
        /// <returns>the exception the app gets, or null</returns>
        private string ProblemOf(object module, MethodInfo call)
        {
            if (module == null) {
                return nameof(NullReferenceException);
            }

            try {
                Task task = call.Invoke(module, call.GetParameters().Select(p => ArgumentOf(p.ParameterType)).ToArray()) as Task;
                return task?.Exception?.InnerException.GetType().Name;
            } catch (TargetInvocationException ex) {
                return ex.InnerException.GetType().Name;
            }
        }

        private object ArgumentOf(Type type)
        {
            type = Nullable.GetUnderlyingType(type) ?? type;
            if (type == typeof(string)) {
                return "text";
            }
            if (type.IsArray) {
                Array array = Array.CreateInstance(type.GetElementType(), 1);
                array.SetValue(ArgumentOf(type.GetElementType()), 0);
                return array;
            }
            if (type.IsAssignableFrom(typeof(Dictionary<string, object>))) {
                return new Dictionary<string, object> { { "key", "value" } };
            }
            if (type == typeof(CountlyUserDetailsModel)) {
                return new CountlyUserDetailsModel(new Dictionary<string, object> { { "key", "value" } });
            }
            return type.IsValueType ? Activator.CreateInstance(type) : null;
        }

        [SetUp]
        [TearDown]
        public void End()
        {
            TestUtility.TestCleanup();
            StorageAndMigrationHelper.DatabaseFolder = null;
        }
    }
}
