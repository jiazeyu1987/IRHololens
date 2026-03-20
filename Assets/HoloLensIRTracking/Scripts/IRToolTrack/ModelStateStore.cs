using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

internal sealed class ModelStateStore
{
    private readonly Dictionary<string, GameObject> models;
    private readonly object gate;

    public ModelStateStore(Dictionary<string, GameObject> models, object gate)
    {
        this.models = models ?? throw new ArgumentNullException(nameof(models));
        this.gate = gate ?? throw new ArgumentNullException(nameof(gate));
    }

    public bool TryGet(string modelName, out GameObject model)
    {
        model = null;
        if (string.IsNullOrWhiteSpace(modelName))
        {
            return false;
        }

        lock (gate)
        {
            return models.TryGetValue(modelName.ToLowerInvariant(), out model);
        }
    }

    public void Upsert(string modelName, GameObject model)
    {
        if (string.IsNullOrWhiteSpace(modelName))
        {
            return;
        }
        lock (gate)
        {
            models[modelName.ToLowerInvariant()] = model;
        }
    }

    public bool Remove(string modelName, out GameObject removed)
    {
        removed = null;
        if (string.IsNullOrWhiteSpace(modelName))
        {
            return false;
        }

        string key = modelName.ToLowerInvariant();
        lock (gate)
        {
            if (!models.TryGetValue(key, out removed))
            {
                return false;
            }
            models.Remove(key);
            return true;
        }
    }

    public List<KeyValuePair<string, GameObject>> Snapshot()
    {
        lock (gate)
        {
            return models.ToList();
        }
    }

    public List<string> SortedNames()
    {
        lock (gate)
        {
            return models.Keys.OrderBy(k => k).ToList();
        }
    }
}
