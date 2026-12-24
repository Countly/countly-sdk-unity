using System;
using System.IO;
using System.Reflection;
using UnityEditor;
using UnityEditor.Build;

/// <summary>
/// Sets a new project up with the SDK, the way its documentation tells a developer to.
/// </summary>
public static class SetUpProject
{
    private const string Dependencies = "\"dependencies\": {";

    /// <summary>
    /// Adds Newtonsoft Json, imports the package with all of its files, switches push notifications on for Android and
    /// takes the example scene into the build.
    /// </summary>
    public static void Run()
    {
        string manifest = File.ReadAllText("Packages/manifest.json");
        File.WriteAllText("Packages/manifest.json", manifest.Replace(Dependencies, Dependencies + "\n    \"com.unity.nuget.newtonsoft-json\": \"3.0.2\","));

        // The public ImportPackage only starts the import, and Unity would quit before it is done.
        MethodInfo import = typeof(AssetDatabase).GetMethod("ImportPackageImmediately", BindingFlags.NonPublic | BindingFlags.Static);
        if (!(bool)import.Invoke(null, new object[] { "countly.unitypackage" })) {
            throw new InvalidOperationException("Unity could not import the package.");
        }

        PlayerSettings.SetScriptingDefineSymbols(NamedBuildTarget.Android, "COUNTLY_ENABLE_ANDROID_PUSH");
        EditorBuildSettings.scenes = new[] { new EditorBuildSettingsScene("Assets/Countly/Example/Scenes/ExampleUsageScene.unity", true) };
        AssetDatabase.SaveAssets();
    }
}
