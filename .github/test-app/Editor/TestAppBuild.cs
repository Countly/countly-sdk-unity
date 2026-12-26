using System;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEditor.TestTools;
using UnityEngine.TestTools;

[assembly: TestPlayerBuildModifier(typeof(TestAppBuild))]
[assembly: PostBuildCleanup(typeof(TestAppBuild))]

/// <summary>
/// Lets the test runner of Unity build the tests as an app without starting it, because the app is for another system.
/// </summary>
public class TestAppBuild : ITestPlayerBuildModifier, IPostBuildCleanup
{
    /// <summary>
    /// Sets the project up for the virtual phones of GitHub's computers. It builds nothing, as "-runTests" starts the build.
    /// </summary>
    public static void SetUp()
    {
        PlayerSettings.Android.targetArchitectures = AndroidArchitecture.X86_64;
        PlayerSettings.iOS.sdkVersion = iOSSdkVersion.SimulatorSDK;
        PlayerSettings.iOS.simulatorSdkArchitecture = AppleMobileArchitectureSimulator.ARM64;
    }

    /// <summary>
    /// Builds the app at the path that the build action asks for, and neither starts it nor waits for it.
    /// </summary>
    /// <param name="options">the options of the test runner</param>
    /// <returns>the options to build with</returns>
    public BuildPlayerOptions ModifyOptions(BuildPlayerOptions options)
    {
        options.options &= ~(BuildOptions.AutoRunPlayer | BuildOptions.ConnectToHost | BuildOptions.WaitForPlayerConnection);
        string[] arguments = Environment.GetCommandLineArgs();
        options.locationPathName = arguments[Array.IndexOf(arguments, "-customBuildPath") + 1];
        return options;
    }

    /// <summary>
    /// Ends Unity after the build. The test runner calls this after a failed build too.
    /// </summary>
    public void Cleanup()
    {
        bool isBuilt = BuildReport.GetLatestReport().summary.result == BuildResult.Succeeded;
        EditorApplication.update += () => EditorApplication.Exit(isBuilt ? 0 : 1);
    }
}
