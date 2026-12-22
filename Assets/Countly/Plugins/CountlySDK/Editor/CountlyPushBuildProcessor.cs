#if UNITY_EDITOR && COUNTLY_ENABLE_ANDROID_PUSH
using System.IO;
using UnityEditor.Android;

namespace Plugins.CountlySDK.Editor
{
    /// <summary>
    /// Turns AndroidX on in the Gradle project Unity generates, as Firebase needs it. Newer Unity versions do this
    /// themselves, Unity 2020.3 does not.
    /// </summary>
    internal class CountlyPushBuildProcessor : IPostGenerateGradleAndroidProject
    {
        private const string AndroidX = "android.useAndroidX";

        public int callbackOrder { get { return 0; } }

        /// <summary>
        /// Called by Unity before it runs Gradle.
        /// </summary>
        /// <param name="path">folder of the Unity library module, next to which the Gradle properties are</param>
        public void OnPostGenerateGradleAndroidProject(string path)
        {
            string file = Path.Combine(path, "..", "gradle.properties");
            string properties = File.Exists(file) ? File.ReadAllText(file) : "";
            if (!properties.Contains(AndroidX)) {
                File.WriteAllText(file, properties.TrimEnd() + "\n" + AndroidX + "=true\n");
            }
        }
    }
}
#endif
