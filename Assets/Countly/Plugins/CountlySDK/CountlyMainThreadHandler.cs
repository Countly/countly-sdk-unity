using System;
using System.Collections.Concurrent;
using System.Threading;
using Plugins.CountlySDK;
using UnityEngine;

public class CountlyMainThreadHandler : MonoBehaviour
{
    private static CountlyMainThreadHandler _instance;
    private Thread mainThread;
    private readonly ConcurrentQueue<Action> _queuedActions = new ConcurrentQueue<Action>();

    public static CountlyMainThreadHandler Instance
    {
        get {
            if (_instance == null) {
                // If instance is null, add this script to the created Countly object
                GameObject gameObject = Countly.Instance.gameObject;
                _instance = gameObject.AddComponent<CountlyMainThreadHandler>();
            }
            return _instance;
        }
        internal set {
            // Allow internal setting of the instance (used during cleanup)
            _instance = value;
        }
    }

    private void Awake()
    {
        // Record the main thread when the script is first initialized
        mainThread = Thread.CurrentThread;
    }

    /// <summary>
    /// Checks if the current thread is the main thread
    /// </summary>
    /// <returns></returns>
    public bool IsMainThread()
    {
        return Thread.CurrentThread.ManagedThreadId == mainThread.ManagedThreadId;
    }

    /// <summary>
    /// Runs an action on the main thread: at once when called there, otherwise in the next frame, in the order of the calls
    /// </summary>
    /// <param name="action">action to run</param>
    public void RunOnMainThread(Action action)
    {
        // Check if we are on the main thread
        if (IsMainThread()) {
            // If on the main thread, invoke the action immediately
            action.Invoke();
        } else {
            // If on a different thread, queue the action to be executed on the main thread
            _queuedActions.Enqueue(action);
        }
    }

    /// <summary>
    /// Runs an action on the main thread in the next frame, also when called there. Callbacks of the app run this way, so that
    /// none runs inside a call to the SDK.
    /// </summary>
    /// <param name="action">action to run</param>
    internal void RunInNextFrame(Action action)
    {
        _queuedActions.Enqueue(action);
    }

    private void Update()
    {
        // An action that is queued by one of these runs in the next frame, so that a callback which repeats its failed call
        // does not stop the app
        for (int count = _queuedActions.Count; count > 0 && _queuedActions.TryDequeue(out Action action); count--) {
            action.Invoke();
        }
    }
}
