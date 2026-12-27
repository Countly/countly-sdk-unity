using System;
using System.IO;
using System.Xml;
using NUnit.Framework.Interfaces;
using UnityEngine;
using UnityEngine.TestRunner;

[assembly: TestRunCallback(typeof(TestAppResults))]

/// <summary>
/// Writes the results of the test app to the file of the option "-testResults", as Unity does for tests in the editor. An
/// app on a phone has no options and writes them to "app-results.xml" in its own folder.
/// </summary>
public class TestAppResults : ITestRunCallback
{
    private ITest _allTests;

    /// <summary>
    /// Remembers the tests of the whole run, as each group of tests ends like a run.
    /// </summary>
    public void RunStarted(ITest testsToRun)
    {
        _allTests = _allTests ?? testsToRun;
    }

    /// <summary>
    /// Writes the results and closes the app. Its exit code tells whether every test passed.
    /// </summary>
    public void RunFinished(ITestResult testResults)
    {
        if (testResults.Test != _allTests) {
            return;
        }

        TNode run = new TNode("test-run");
        run.AddAttribute("passed", testResults.PassCount.ToString());
        run.AddAttribute("failed", testResults.FailCount.ToString());
        run.AddAttribute("skipped", testResults.SkipCount.ToString());
        run.AddAttribute("duration", testResults.Duration.ToString(System.Globalization.CultureInfo.InvariantCulture));
        run.ChildNodes.Add(testResults.ToXml(true));

        string[] arguments = Environment.GetCommandLineArgs();
        int option = Array.IndexOf(arguments, "-testResults");
        string file = option >= 0 ? Path.GetFullPath(arguments[option + 1]) : Path.Combine(Application.persistentDataPath, "app-results.xml");
        using (XmlWriter writer = XmlWriter.Create(file + ".part", new XmlWriterSettings { Indent = true })) {
            run.WriteTo(writer);
        }
        // Who waits for the file of a phone must not see a part of it.
        File.Move(file + ".part", file);
        Application.Quit(testResults.ResultState.Status == TestStatus.Failed ? 2 : 0);
    }

    /// <summary>
    /// Not needed.
    /// </summary>
    public void TestStarted(ITest test)
    {
        // The results have everything about the test
    }

    /// <summary>
    /// Not needed.
    /// </summary>
    public void TestFinished(ITestResult result)
    {
        // The results have everything about the test
    }
}
