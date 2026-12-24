using System;
using System.Net;
using Assets.Tests.PlayModeTests;
using NUnit.Framework.Interfaces;
using UnityEngine.TestRunner;

[assembly: TestRunCallback(typeof(OfflineTestRun))]

namespace Assets.Tests.PlayModeTests
{
    /// <summary>
    /// Keeps a test run off the network: as the proxy of all requests it refuses the ones to another computer, before .NET
    /// opens a connection. .NET blocks a background thread for each request that starts while others to the same server
    /// start. The requests of hundreds of tests would take all threads, and a test with a local server would wait for more
    /// than a minute.
    /// </summary>
    public class OfflineTestRun : ITestRunCallback, IWebProxy
    {
        private IWebProxy _usualProxy;

        public ICredentials Credentials { get; set; }

        public void RunStarted(ITest testsToRun)
        {
            _usualProxy = WebRequest.DefaultWebProxy;
            WebRequest.DefaultWebProxy = this;
        }

        public void RunFinished(ITestResult testResults)
        {
            WebRequest.DefaultWebProxy = _usualProxy;
        }

        public void TestStarted(ITest test)
        {
            // Only the whole run matters.
        }

        public void TestFinished(ITestResult result)
        {
            // Only the whole run matters.
        }

        public bool IsBypassed(Uri host)
        {
            return host.IsLoopback;
        }

        public Uri GetProxy(Uri destination)
        {
            throw new WebException("The tests run without a network.");
        }
    }
}
