using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using Microsoft.MixedReality.Toolkit.UI;
using UnityEngine;

[DefaultExecutionOrder(-10000)]
public class MRTKInteractableGuard : MonoBehaviour
{
    private static MethodInfo ensureInitializedMethod;
    private static bool bootstrapped = false;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void Bootstrap()
    {
        if (bootstrapped)
        {
            return;
        }
        bootstrapped = true;
        var go = new GameObject("MRTKInteractableGuard");
        DontDestroyOnLoad(go);
        go.AddComponent<MRTKInteractableGuard>();
    }

    private void Awake()
    {
        ensureInitializedMethod = typeof(Interactable).GetMethod("EnsureInitialized", BindingFlags.Instance | BindingFlags.NonPublic);
        StartCoroutine(FixInteractablesDeferred());
    }

    private IEnumerator FixInteractablesDeferred()
    {
        yield return null;
        FixAllInteractables();
    }

    private void FixAllInteractables()
    {
        var interactables = FindObjectsOfType<Interactable>(true);
        int fixedCount = 0;
        int disabledCount = 0;

        foreach (var interactable in interactables)
        {
            if (interactable == null)
            {
                continue;
            }

            try
            {
                if (interactable.InteractableEvents == null)
                {
                    interactable.InteractableEvents = new List<InteractableEvent>();
                    fixedCount++;
                }

                if (interactable.States == null)
                {
                    interactable.States = Interactable.GetDefaultInteractableStates();
                    fixedCount++;
                }

                ensureInitializedMethod?.Invoke(interactable, null);
            }
            catch (Exception ex)
            {
                interactable.enabled = false;
                disabledCount++;
                Debug.LogWarning($"⚠️ Disabled broken Interactable on {interactable.gameObject.name}: {ex.Message}");
            }
        }

        if (fixedCount > 0 || disabledCount > 0)
        {
            Debug.Log($"✅ MRTKInteractableGuard fixed={fixedCount}, disabled={disabledCount}, total={interactables.Length}");
        }
    }
}
