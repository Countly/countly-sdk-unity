using System.Net;
using System.Net.Sockets;
using System.Threading;
using Assets.Tests.PlayModeTests;
using NUnit.Framework.Interfaces;
using UnityEngine.TestRunner;

[assembly: TestRunCallback(typeof(OfflineTestRun))]

namespace Assets.Tests.PlayModeTests
{
    /// <summary>
    /// Keeps a test run off the network: a request to another computer goes to a local proxy that closes every connection,
    /// so it fails at once. There are only two connections to a server at a time, so the requests of hundreds of tests would
    /// wait for each other, and the tests with a local server behind them.
    /// </summary>
    public class OfflineTestRun : ITestRunCallback
    {
        private TcpListener _proxy;
        private IWebProxy _usualProxy;

        public void RunStarted(ITest testsToRun)
        {
            _proxy = new TcpListener(IPAddress.Loopback, 0);
            _proxy.Start();
            new Thread(CloseConnections) { IsBackground = true }.Start();
            _usualProxy = WebRequest.DefaultWebProxy;
            WebRequest.DefaultWebProxy = new WebProxy("127.0.0.1", ((IPEndPoint)_proxy.LocalEndpoint).Port);
        }

        public void RunFinished(ITestResult testResults)
        {
            WebRequest.DefaultWebProxy = _usualProxy;
            _proxy.Stop();
        }

        public void TestStarted(ITest test)
        {
            // Only the whole run matters.
        }

        public void TestFinished(ITestResult result)
        {
            // Only the whole run matters.
        }

        /// <summary>
        /// Closes each connection as soon as it is there, until the run is finished.
        /// </summary>
        private void CloseConnections()
        {
            try {
                while (true) {
                    _proxy.AcceptTcpClient().Close();
                }
            } catch (SocketException) {
                // The run is finished.
            }
        }
    }
}
