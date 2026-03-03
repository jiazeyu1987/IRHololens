using System.Collections.Generic;
using System;
using UnityEngine;
public class UnityMainThreadDispatcher : MonoBehaviour
{
    private static readonly Queue<Action> executionQueue = new Queue<Action>();
    private static UnityMainThreadDispatcher instance;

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
        if (action == null)
        {
            Debug.LogWarning("⚠️ UnityMainThreadDispatcher.Enqueue received null action");
            return;
        }
        lock (executionQueue)
        {
            executionQueue.Enqueue(action);
        }
    }

    void Update()
    {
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
        }
    }
}
