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
    private const string Manifest = "Packages/manifest.json";
    private const string Dependencies = "\"dependencies\": {";

    /// <summary>
    /// Adds the packages, imports the SDK with all of its files, switches push notifications on for Android and takes the
    /// example scene into the build.
    /// </summary>
    public static void Run()
    {
        // The first two are in every template of Unity Hub, and the documentation of the SDK asks for the third one.
        AddPackage("com.unity.ugui", "2.0.0");
        AddPackage("com.unity.test-framework", "1.6.0");
        AddPackage("com.unity.nuget.newtonsoft-json", "3.0.2");

        // The public ImportPackage only starts the import, and Unity would quit before it is done.
        MethodInfo import = typeof(AssetDatabase).GetMethod("ImportPackageImmediately", BindingFlags.NonPublic | BindingFlags.Static);
        if (!(bool)import.Invoke(null, new object[] { "countly.unitypackage" })) {
            throw new InvalidOperationException("Unity could not import the package.");
        }

        PlayerSettings.SetScriptingDefineSymbols(NamedBuildTarget.Android, "COUNTLY_ENABLE_ANDROID_PUSH");
        EditorBuildSettings.scenes = new[] { new EditorBuildSettingsScene("Assets/Countly/Example/Scenes/ExampleUsageScene.unity", true) };
        AssetDatabase.SaveAssets();
    }

    /// <summary>
    /// Adds a package to the project, if the project does not have it.
    /// </summary>
    private static void AddPackage(string name, string version)
    {
        string manifest = File.ReadAllText(Manifest);
        if (!manifest.Contains($"\"{name}\"")) {
            File.WriteAllText(Manifest, manifest.Replace(Dependencies, $"{Dependencies}\n    \"{name}\": \"{version}\","));
        }
    }
}
