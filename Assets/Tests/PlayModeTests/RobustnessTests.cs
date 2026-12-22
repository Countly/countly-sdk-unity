using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using NUnit.Framework;
using Plugins.CountlySDK;
using Plugins.CountlySDK.Models;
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

            LogAssert.Expect(LogType.Warning, new Regex("Countly.Instance.Init"));
            _ = cly.Events.RecordEventAsync("too_early");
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
        /// A config without automatic sessions and health check, so that the request queue stays empty.
        /// </summary>
        private CountlyConfiguration Config()
        {
            CountlyConfiguration config = new CountlyConfiguration("772c091355076ead703f987fee94490", "https://robust.example").SetDeviceId("robust_device").DisableHealthCheck();
            config.DisableAutomaticSessionTracking();
            config.DisableLocation();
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
        }
    }
}
