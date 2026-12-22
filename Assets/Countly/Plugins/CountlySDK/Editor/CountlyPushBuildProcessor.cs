#if UNITY_EDITOR
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.Android;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;

namespace Plugins.CountlySDK.Editor
{
    /// <summary>
    /// Adds the push library, and Firebase with it, only to the Android builds of projects that define
    /// COUNTLY_ENABLE_ANDROID_PUSH. Define constraints in the import settings of the library cannot do this, as Unity
    /// applies them to managed plugins only.
    /// </summary>
    internal class CountlyPushBuildProcessor : IPreprocessBuildWithReport, IPostGenerateGradleAndroidProject
    {
        private const string Library = "/Plugins/Android/Notifications.androidlib";
        private const string AndroidX = "android.useAndroidX";

        public int callbackOrder { get { return 0; } }

        /// <summary>
        /// Called by Unity at the start of a build, before it collects the plugins.
        /// </summary>
        /// <param name="report">not used</param>
        public void OnPreprocessBuild(BuildReport report)
        {
            bool enabled = IsPushEnabled();
            foreach (PluginImporter plugin in PluginImporter.GetAllImporters().Where(p => p.assetPath.EndsWith(Library))) {
                plugin.SetIncludeInBuildDelegate(path => enabled);
            }
        }

        /// <summary>
        /// Called by Unity before it runs Gradle. Turns AndroidX on, as Firebase needs it. Newer Unity versions do this
        /// themselves, Unity 2020.3 does not.
        /// </summary>
        /// <param name="path">folder of the Unity library module, next to which the Gradle properties are</param>
        public void OnPostGenerateGradleAndroidProject(string path)
        {
            if (!IsPushEnabled()) {
                return;
            }

            string file = Path.Combine(path, "..", "gradle.properties");
            string properties = File.Exists(file) ? File.ReadAllText(file) : "";
            if (!properties.Contains(AndroidX)) {
                File.WriteAllText(file, properties.TrimEnd() + "\n" + AndroidX + "=true\n");
            }
        }

        /// <summary>
        /// Whether the project defines the symbol for Android. This code is compiled with the symbols of the active
        /// platform, so the player settings tell it when a script builds for Android while another platform is active.
        /// </summary>
        private static bool IsPushEnabled()
        {
#if COUNTLY_ENABLE_ANDROID_PUSH
            return true;
#else
            return PlayerSettings.GetScriptingDefineSymbolsForGroup(BuildTargetGroup.Android).Split(';').Contains("COUNTLY_ENABLE_ANDROID_PUSH");
#endif
        }
    }
}
#endif
