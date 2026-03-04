using System.Collections.Generic;
using System;
using UnityEngine;
public class UnityMainThreadDispatcher : MonoBehaviour
{
    private static readonly Queue<Action> executionQueue = new Queue<Action>();
    private const int QueueWarnThreshold = 100;
    private const int QueueRejectThreshold = 300;
    private static UnityMainThreadDispatcher instance;

    public static int PendingCount
    {
        get
        {
            lock (executionQueue)
            {
                return executionQueue.Count;
            }
        }
    }

    public static UnityMainThreadDispatcher Instance()
    {
        if (instance == null)
        {
            var obj = new GameObject("MainThreadDispatcher");
            instance = obj.AddComponent<UnityMainThreadDispatcher>();
            DontDestroyOnLoad(obj);
        }
        return instance;
    }

    public void Enqueue(Action action)
    {
        if (!TryEnqueue(action))
        {
            Debug.LogWarning("⚠️ UnityMainThreadDispatcher queue rejected action because queue is full");
        }
    }

    public bool TryEnqueue(Action action)
    {
        if (action == null)
        {
            Debug.LogWarning("⚠️ UnityMainThreadDispatcher.Enqueue received null action");
            return false;
        }
        lock (executionQueue)
        {
            int depth = executionQueue.Count;
            if (depth >= QueueRejectThreshold)
            {
                return false;
            }
            if (depth >= QueueWarnThreshold)
            {
                Debug.LogWarning($"⚠️ UnityMainThreadDispatcher queue depth high: {depth}");
            }
            executionQueue.Enqueue(action);
        }
        return true;
    }

    void Update()
    {
        var frameWatch = System.Diagnostics.Stopwatch.StartNew();
        while (true)
        {
            Action action = null;
            lock (executionQueue)
            {
                if (executionQueue.Count == 0)
                {
                    break;
                }
                action = executionQueue.Dequeue();
            }

            try
            {
                action?.Invoke();
            }
            catch (Exception ex)
            {
                Debug.LogError($"❌ UnityMainThreadDispatcher action exception: {ex}");
            }

            if (frameWatch.ElapsedMilliseconds > 12)
            {
                Debug.LogWarning($"⚠️ MainThreadDispatcher frame budget exceeded: {frameWatch.ElapsedMilliseconds}ms, remaining={PendingCount}");
                break;
            }
        }
    }
}
