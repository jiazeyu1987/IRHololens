using System;
using System.Collections.Generic;
using System.Collections;
using UnityEngine;

namespace MRRegisterBridge
{
    /// <summary>
    /// Receives MRRegister bridge command: Command/load_export_assets
    /// and triggers ModelReceiverServer to load step9 exported assets.
    /// </summary>
    public sealed class MRBridgeAssetLoadReceiver : MonoBehaviour
    {
        [Header("References")]
        public MRRegisterBridgeClient bridgeClient;
        public ModelReceiverServer modelReceiverServer;

        [Header("Debug")]
        public bool debugLog = true;

        private bool _subscribed;
        private Coroutine _snapshotCoroutine;

        private void Start()
        {
            EnsureReferences();
            SubscribeIfPossible();
        }

        private void OnEnable()
        {
            EnsureReferences();
            SubscribeIfPossible();
        }

        private void Update()
        {
            if (_subscribed)
            {
                return;
            }
            EnsureReferences();
            SubscribeIfPossible();
        }

        private void OnDisable()
        {
            if (_snapshotCoroutine != null)
            {
                StopCoroutine(_snapshotCoroutine);
                _snapshotCoroutine = null;
            }
            Unsubscribe();
        }

        private void OnDestroy()
        {
            if (_snapshotCoroutine != null)
            {
                StopCoroutine(_snapshotCoroutine);
                _snapshotCoroutine = null;
            }
            Unsubscribe();
        }

        private void EnsureReferences()
        {
            if (bridgeClient == null)
            {
                bridgeClient = FindObjectOfType<MRRegisterBridgeClient>();
            }
            if (modelReceiverServer == null)
            {
                modelReceiverServer = FindObjectOfType<ModelReceiverServer>();
            }
        }

        private void SubscribeIfPossible()
        {
            if (_subscribed)
            {
                return;
            }
            if (bridgeClient == null)
            {
                return;
            }
            bridgeClient.RawMessageReceived += OnBridgeRawMessageReceived;
            _subscribed = true;
            if (debugLog)
            {
                Debug.Log("[MRBridgeAssetLoadReceiver] Subscribed to bridge raw messages.");
            }
        }

        private void Unsubscribe()
        {
            if (!_subscribed)
            {
                return;
            }
            if (bridgeClient != null)
            {
                bridgeClient.RawMessageReceived -= OnBridgeRawMessageReceived;
            }
            _subscribed = false;
        }

        private void OnBridgeRawMessageReceived(string json)
        {
            if (string.IsNullOrWhiteSpace(json))
            {
                return;
            }

            // Fast path: ignore non-command high-frequency stream frames.
            if (json.IndexOf("load_export_assets", StringComparison.OrdinalIgnoreCase) < 0 &&
                json.IndexOf("request_models_snapshot", StringComparison.OrdinalIgnoreCase) < 0 &&
                json.IndexOf("set_child_color", StringComparison.OrdinalIgnoreCase) < 0 &&
                json.IndexOf("cycle_child_opacity", StringComparison.OrdinalIgnoreCase) < 0 &&
                json.IndexOf("set_mark_radius", StringComparison.OrdinalIgnoreCase) < 0)
            {
                return;
            }

            var root = MRMiniJson.Deserialize(json) as Dictionary<string, object>;
            if (root == null)
            {
                return;
            }

            string type = ReadString(root, "type");
            if (!string.Equals(type, "Command", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            string cmd = ReadString(root, "cmd");
            if (!string.Equals(cmd, "load_export_assets", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(cmd, "request_models_snapshot", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(cmd, "set_child_color", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(cmd, "cycle_child_opacity", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(cmd, "set_mark_radius", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            EnsureReferences();
            if (modelReceiverServer == null)
            {
                Debug.LogError("[MRBridgeAssetLoadReceiver] ModelReceiverServer not found, cannot load export assets.");
                return;
            }

            if (string.Equals(cmd, "request_models_snapshot", StringComparison.OrdinalIgnoreCase))
            {
                SendModelsSnapshot("request_models_snapshot", true, "ok");
                return;
            }

            if (string.Equals(cmd, "set_child_color", StringComparison.OrdinalIgnoreCase))
            {
                var args = ExtractArgsMap(root);
                string modelName = ReadString(args, "model_name");
                string childName = ReadString(args, "child_name");
                float r = ReadFloat(args, "colorR", ReadFloat(args, "r", 1f));
                float g = ReadFloat(args, "colorG", ReadFloat(args, "g", 1f));
                float b = ReadFloat(args, "colorB", ReadFloat(args, "b", 1f));
                bool setColorOk = modelReceiverServer.SetNamedChildColor(modelName, childName, r, g, b, out string setColorMsg);
                SendModelsSnapshot("set_child_color", setColorOk, setColorMsg);
                return;
            }

            if (string.Equals(cmd, "cycle_child_opacity", StringComparison.OrdinalIgnoreCase))
            {
                var args = ExtractArgsMap(root);
                string modelName = ReadString(args, "model_name");
                string childName = ReadString(args, "child_name");
                bool cycleOpacityOk = modelReceiverServer.CycleChildOpacityByName(modelName, childName, out float alpha, out string cycleMsg);
                string cycleMessage = cycleOpacityOk ? $"{cycleMsg}, next_alpha={alpha:F3}" : cycleMsg;
                SendModelsSnapshot("cycle_child_opacity", cycleOpacityOk, cycleMessage);
                return;
            }

            if (string.Equals(cmd, "set_mark_radius", StringComparison.OrdinalIgnoreCase))
            {
                var args = ExtractArgsMap(root);
                string modelName = ReadString(args, "model_name");
                string childName = ReadString(args, "child_name");
                float radiusMm = ReadFloat(args, "radius_mm", ReadFloat(args, "radius", 3f));
                bool radiusOk = modelReceiverServer.SetMarkPointRadiusMm(radiusMm, modelName, childName, out string radiusMsg);
                SendModelsSnapshot("set_mark_radius", radiusOk, radiusMsg);
                return;
            }

            string folder = ExtractFolder(root);
            if (string.IsNullOrWhiteSpace(folder))
            {
                Debug.LogError("[MRBridgeAssetLoadReceiver] load_export_assets missing args.folder.");
                SendModelsSnapshot("load_export_assets", false, "missing_folder");
                return;
            }

            bool loadOk = modelReceiverServer.LoadExportAssetsFromDirectory(folder, out string message);
            if (loadOk)
            {
                if (debugLog)
                {
                    Debug.Log($"[MRBridgeAssetLoadReceiver] load_export_assets done. folder={folder}, msg={message}");
                }
                ScheduleModelsSnapshotPush("load_export_assets_done");
            }
            else
            {
                Debug.LogError($"[MRBridgeAssetLoadReceiver] load_export_assets failed. folder={folder}, err={message}");
                SendModelsSnapshot("load_export_assets", false, message);
            }
        }

        private void ScheduleModelsSnapshotPush(string source)
        {
            if (_snapshotCoroutine != null)
            {
                StopCoroutine(_snapshotCoroutine);
                _snapshotCoroutine = null;
            }
            _snapshotCoroutine = StartCoroutine(PushModelsSnapshotWhenReady(source));
        }

        private IEnumerator PushModelsSnapshotWhenReady(string source)
        {
            const int maxRetry = 10;
            for (int i = 0; i < maxRetry; i++)
            {
                // OBJ load runs in coroutine (DelayedLoadModel), wait until loaded models are ready.
                yield return new WaitForSeconds(0.2f);
                EnsureReferences();
                if (bridgeClient == null || modelReceiverServer == null || !bridgeClient.IsConnected)
                {
                    continue;
                }

                var children = modelReceiverServer.GetModelChildrenSnapshot();
                if (children.Count > 0 || i == maxRetry - 1)
                {
                    SendModelsSnapshot(source, true, "ok", children);
                    _snapshotCoroutine = null;
                    yield break;
                }
            }
            _snapshotCoroutine = null;
        }

        private void SendModelsSnapshot(string source, bool ok, string message)
        {
            SendModelsSnapshot(source, ok, message, null);
        }

        private void SendModelsSnapshot(string source, bool ok, string message, List<Dictionary<string, object>> children)
        {
            EnsureReferences();
            if (bridgeClient == null || !bridgeClient.IsConnected)
            {
                if (debugLog)
                {
                    Debug.LogWarning("[MRBridgeAssetLoadReceiver] Bridge not connected, skip models_snapshot.");
                }
                return;
            }

            if (children == null)
            {
                children = modelReceiverServer != null
                    ? modelReceiverServer.GetModelChildrenSnapshot()
                    : new List<Dictionary<string, object>>();
            }

            var args = new Dictionary<string, object>
            {
                ["source"] = source ?? string.Empty,
                ["ok"] = ok,
                ["message"] = message ?? string.Empty,
                ["count"] = children.Count,
                ["children"] = children,
            };
            string cmdId = "unity_models_" + DateTimeOffset.UtcNow.ToUnixTimeMilliseconds().ToString();
            bridgeClient.SendCommand("models_snapshot", args, cmdId);

            if (debugLog)
            {
                Debug.Log($"[MRBridgeAssetLoadReceiver] Sent models_snapshot: count={children.Count}, ok={ok}, source={source}");
            }
        }

        private static string ExtractFolder(Dictionary<string, object> root)
        {
            var argsMap = ExtractArgsMap(root);
            if (argsMap != null)
            {
                string folderInArgs = ReadString(argsMap, "folder");
                if (!string.IsNullOrWhiteSpace(folderInArgs))
                {
                    return folderInArgs.Trim();
                }
            }
            return ReadString(root, "folder").Trim();
        }

        private static Dictionary<string, object> ExtractArgsMap(Dictionary<string, object> root)
        {
            if (root != null &&
                root.TryGetValue("args", out var argsObj) &&
                argsObj is Dictionary<string, object> argsMap)
            {
                return argsMap;
            }
            return null;
        }

        private static float ReadFloat(Dictionary<string, object> map, string key, float defaultValue = 0f)
        {
            if (map == null || !map.TryGetValue(key, out var value) || value == null)
            {
                return defaultValue;
            }

            try
            {
                if (value is double d) return (float)d;
                if (value is float f) return f;
                if (value is long l) return l;
                if (value is int i) return i;
                if (float.TryParse(value.ToString(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var parsed))
                {
                    return parsed;
                }
            }
            catch
            {
            }
            return defaultValue;
        }

        private static string ReadString(Dictionary<string, object> map, string key, string defaultValue = "")
        {
            if (map != null && map.TryGetValue(key, out var value) && value != null)
            {
                return value.ToString();
            }
            return defaultValue;
        }
    }
}
