using System;
using System.Collections;
using System.Collections.Generic;
using System.Threading.Tasks;
using NUnit.Framework;
using UnityEngine.TestTools;

namespace Assets.Tests.PlayModeTests
{
    /// <summary>
    /// The actions that background threads hand over to the main thread.
    /// </summary>
    public class MainThreadHandlerTests
    {
        /// <summary>
        /// Several actions can be handed over before the next frame. All of them run, in order.
        /// </summary>
        [UnityTest]
        public IEnumerator EveryActionRunsOnceAndInOrder()
        {
            CountlyMainThreadHandler handler = CountlyMainThreadHandler.Instance;
            List<int> ran = new List<int>();

            Task handOver = Task.Factory.StartNew(() => {
                handler.RunOnMainThread(() => ran.Add(1));
                handler.RunOnMainThread(() => ran.Add(2));
                handler.RunOnMainThread(() => ran.Add(3));
            }, TaskCreationOptions.LongRunning);
            yield return Frames(handOver);

            Assert.AreEqual(new[] { 1, 2, 3 }, ran);
        }

        /// <summary>
        /// An action that throws runs once like any other, and the actions after it still run.
        /// </summary>
        [UnityTest]
        public IEnumerator AnActionThatThrowsHoldsNothingBack()
        {
            CountlyMainThreadHandler handler = CountlyMainThreadHandler.Instance;
            List<string> ran = new List<string>();

            LogAssert.ignoreFailingMessages = true;
            Task handOver = Task.Factory.StartNew(() => {
                handler.RunOnMainThread(() => {
                    ran.Add("throws");
                    throw new InvalidOperationException("thrown on purpose");
                });
                handler.RunOnMainThread(() => ran.Add("next"));
            }, TaskCreationOptions.LongRunning);
            yield return Frames(handOver);
            LogAssert.ignoreFailingMessages = false;

            Assert.AreEqual(new[] { "throws", "next" }, ran);
        }

        /// <summary>
        /// An action for the next frame does not run inside the call, also not on the main thread. One that hands itself over again
        /// runs once per frame.
        /// </summary>
        [UnityTest]
        public IEnumerator AnActionForTheNextFrameRunsOncePerFrame()
        {
            CountlyMainThreadHandler handler = CountlyMainThreadHandler.Instance;
            int ran = 0;
            Action again = null;
            again = () => {
                ran++;
                handler.RunInNextFrame(again);
            };

            handler.RunInNextFrame(again);
            Assert.AreEqual(0, ran);
            for (int frame = 0; frame < 5; frame++) {
                yield return null;
            }
            Assert.That(ran, Is.InRange(4, 6));
        }

        /// <summary>
        /// Waits until the background thread is done, and some frames more.
        /// </summary>
        private IEnumerator Frames(Task handOver)
        {
            while (!handOver.IsCompleted) {
                yield return null;
            }
            for (int frame = 0; frame < 5; frame++) {
                yield return null;
            }
        }

        [SetUp]
        [TearDown]
        public void End()
        {
            TestUtility.TestCleanup();
        }
    }
}
