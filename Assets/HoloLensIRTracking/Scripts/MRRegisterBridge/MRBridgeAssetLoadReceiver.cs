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
        private Coroutine _step11ProgressCoroutine;
        private Coroutine _step14ProgressCoroutine;

        private const string CmdLoadExportAssets = "load_export_assets";
        private const string CmdRequestModelsSnapshot = "request_models_snapshot";
        private const string CmdSetChildColor = "set_child_color";
        private const string CmdCycleChildOpacity = "cycle_child_opacity";
        private const string CmdSetMarkRadius = "set_mark_radius";
        private const string CmdStep11GenerateMockWorldPoints = "step11_generate_mock_world_points";
        private const string CmdStep12Register = "step12_register";
        private const string CmdStep12IcpRefine = "step12_icp_refine";
        private const string CmdStep14SpawnMockReflectiveGroup = "step14_spawn_mock_reflective_group";
        private const string CmdBindHeadReference = "bind_head_reference";
        private const string CmdStartHeadTracking = "start_head_tracking";
        private const string CmdStopHeadTracking = "stop_head_tracking";
        private const string CmdGetHeadTrackingState = "get_head_tracking_state";

        private static readonly string[] InterestedCommands =
        {
            CmdLoadExportAssets,
            CmdRequestModelsSnapshot,
            CmdSetChildColor,
            CmdCycleChildOpacity,
            CmdSetMarkRadius,
            CmdStep11GenerateMockWorldPoints,
            CmdStep12Register,
            CmdStep12IcpRefine,
            CmdStep14SpawnMockReflectiveGroup,
            CmdBindHeadReference,
            CmdStartHeadTracking,
            CmdStopHeadTracking,
            CmdGetHeadTrackingState,
        };

        private static readonly HashSet<string> SupportedCommands =
            new HashSet<string>(InterestedCommands, StringComparer.OrdinalIgnoreCase);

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
            StopBackgroundCoroutines();
            Unsubscribe();
        }

        private void OnDestroy()
        {
            StopBackgroundCoroutines();
            Unsubscribe();
        }

        private void StopBackgroundCoroutines()
        {
            if (_snapshotCoroutine != null)
            {
                StopCoroutine(_snapshotCoroutine);
                _snapshotCoroutine = null;
            }
            if (_step11ProgressCoroutine != null)
            {
                StopCoroutine(_step11ProgressCoroutine);
                _step11ProgressCoroutine = null;
            }
            if (_step14ProgressCoroutine != null)
            {
                StopCoroutine(_step14ProgressCoroutine);
                _step14ProgressCoroutine = null;
            }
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
            Dictionary<string, object> root;
            string cmd;
            if (!TryParseSupportedCommand(json, out root, out cmd))
            {
                return;
            }
            if (!EnsureModelReceiverServer())
            {
                return;
            }

            switch (cmd.ToLowerInvariant())
            {
                case CmdRequestModelsSnapshot:
                    SendModelsSnapshot(CmdRequestModelsSnapshot, true, "ok");
                    return;
                case CmdSetChildColor:
                    HandleSetChildColor(root);
                    return;
                case CmdCycleChildOpacity:
                    HandleCycleChildOpacity(root);
                    return;
                case CmdSetMarkRadius:
                    HandleSetMarkRadius(root);
                    return;
                case CmdStep11GenerateMockWorldPoints:
                    HandleStep11GenerateMockWorldPoints(root);
                    return;
                case CmdStep12Register:
                    HandleStep12Register(root);
                    return;
                case CmdStep12IcpRefine:
                    HandleStep12IcpRefine(root);
                    return;
                case CmdStep14SpawnMockReflectiveGroup:
                    HandleStep14SpawnMockReflectiveGroup(root);
                    return;
                case CmdBindHeadReference:
                    HandleBindHeadReference(root);
                    return;
                case CmdStartHeadTracking:
                    HandleStartHeadTracking(root);
                    return;
                case CmdStopHeadTracking:
                    HandleStopHeadTracking(root);
                    return;
                case CmdGetHeadTrackingState:
                    HandleGetHeadTrackingState(root);
                    return;
                case CmdLoadExportAssets:
                    HandleLoadExportAssets(root);
                    return;
                default:
                    return;
            }
        }

        private bool TryParseSupportedCommand(string json, out Dictionary<string, object> root, out string cmd)
        {
            root = null;
            cmd = string.Empty;

            if (string.IsNullOrWhiteSpace(json))
            {
                return false;
            }
            if (!ContainsInterestedCommandKeyword(json))
            {
                return false;
            }

            root = MRMiniJson.Deserialize(json) as Dictionary<string, object>;
            if (root == null)
            {
                return false;
            }

            string type = ReadString(root, "type");
            if (!string.Equals(type, "Command", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            cmd = ReadString(root, "cmd");
            return SupportedCommands.Contains(cmd);
        }

        private static bool ContainsInterestedCommandKeyword(string json)
        {
            if (string.IsNullOrWhiteSpace(json))
            {
                return false;
            }

            for (int i = 0; i < InterestedCommands.Length; i++)
            {
                if (json.IndexOf(InterestedCommands[i], StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return true;
                }
            }
            return false;
        }

        private bool EnsureModelReceiverServer()
        {
            EnsureReferences();
            if (modelReceiverServer != null)
            {
                return true;
            }

            Debug.LogError("[MRBridgeAssetLoadReceiver] ModelReceiverServer not found, cannot load export assets.");
            return false;
        }

        private void HandleSetChildColor(Dictionary<string, object> root)
        {
            var args = ExtractArgsMap(root);
            string modelName = ReadString(args, "model_name");
            string childName = ReadString(args, "child_name");
            float r = ReadFloat(args, "colorR", ReadFloat(args, "r", 1f));
            float g = ReadFloat(args, "colorG", ReadFloat(args, "g", 1f));
            float b = ReadFloat(args, "colorB", ReadFloat(args, "b", 1f));
            bool setColorOk = modelReceiverServer.SetNamedChildColor(modelName, childName, r, g, b, out string setColorMsg);
            SendModelsSnapshot(CmdSetChildColor, setColorOk, setColorMsg);
        }

        private void HandleCycleChildOpacity(Dictionary<string, object> root)
        {
            var args = ExtractArgsMap(root);
            string modelName = ReadString(args, "model_name");
            string childName = ReadString(args, "child_name");
            bool cycleOpacityOk = modelReceiverServer.CycleChildOpacityByName(modelName, childName, out float alpha, out string cycleMsg);
            string cycleMessage = cycleOpacityOk ? $"{cycleMsg}, next_alpha={alpha:F3}" : cycleMsg;
            SendModelsSnapshot(CmdCycleChildOpacity, cycleOpacityOk, cycleMessage);
        }

        private void HandleSetMarkRadius(Dictionary<string, object> root)
        {
            var args = ExtractArgsMap(root);
            string modelName = ReadString(args, "model_name");
            string childName = ReadString(args, "child_name");
            float radiusMm = ReadFloat(args, "radius_mm", ReadFloat(args, "radius", 3f));
            bool radiusOk = modelReceiverServer.SetMarkPointRadiusMm(radiusMm, modelName, childName, out string radiusMsg);
            SendModelsSnapshot(CmdSetMarkRadius, radiusOk, radiusMsg);
        }

        private void HandleLoadExportAssets(Dictionary<string, object> root)
        {
            string folder = ExtractFolder(root);
            if (string.IsNullOrWhiteSpace(folder))
            {
                Debug.LogError("[MRBridgeAssetLoadReceiver] load_export_assets missing args.folder.");
                SendModelsSnapshot(CmdLoadExportAssets, false, "missing_folder");
                return;
            }

            bool loadOk = modelReceiverServer.LoadExportAssetsFromDirectory(folder, out string message);
            if (loadOk)
            {
                if (debugLog)
                {
                    Debug.Log($"[MRBridgeAssetLoadReceiver] load_export_assets done. folder={folder}, msg={message}");
                }

                var extra = new Dictionary<string, object>();
                MergeDictionary(extra, modelReceiverServer.GetStep11MockStateSnapshot());
                MergeDictionary(extra, modelReceiverServer.GetStep12RegisterStateSnapshot());
                MergeDictionary(extra, modelReceiverServer.GetStep14ReflectiveGroupStateSnapshot());

                SendModelsSnapshot(
                    "load_export_assets_done",
                    true,
                    message,
                    modelReceiverServer.GetModelChildrenSnapshot(),
                    extra
                );
                ScheduleModelsSnapshotPush("load_export_assets_done");
            }
            else
            {
                Debug.LogError($"[MRBridgeAssetLoadReceiver] load_export_assets failed. folder={folder}, err={message}");
                SendModelsSnapshot(CmdLoadExportAssets, false, message);
            }
        }

        private void HandleStep11GenerateMockWorldPoints(Dictionary<string, object> root)
        {
            var args = ExtractArgsMap(root);
            var labels = ReadStringList(args, "labels");
            if (labels.Count <= 0)
            {
                labels = new List<string> { "左眼", "右眼", "鼻尖", "嘴角" };
            }
            float startDelaySec = ReadFloat(args, "start_delay_sec", 1f);
            float intervalSec = ReadFloat(args, "interval_sec", 1f);
            int requiredPoints = ReadInt(args, "required_points", 4);
            string algorithm = ReadString(args, "algorithm", "fixed_offset_fixed_noise_v1");
            string cmdId = ReadString(root, "cmd_id", string.Empty);

            bool startOk = modelReceiverServer.StartStep11GenerateMockWorldPoints(
                labels,
                startDelaySec,
                intervalSec,
                requiredPoints,
                algorithm,
                cmdId,
                out string startMessage
            );

            var extra = modelReceiverServer.GetStep11MockStateSnapshot();
            if (startOk)
            {
                SendModelsSnapshot("step11_generate_mock_world_points", true, startMessage, null, extra);
                if (_step11ProgressCoroutine != null)
                {
                    StopCoroutine(_step11ProgressCoroutine);
                    _step11ProgressCoroutine = null;
                }
                _step11ProgressCoroutine = StartCoroutine(PushStep11ProgressSnapshots("step11_generate_mock_world_points"));
            }
            else
            {
                SendModelsSnapshot("step11_generate_mock_world_points", false, startMessage, null, extra);
            }
        }

        private void HandleStep12Register(Dictionary<string, object> root)
        {
            string cmdId = ReadString(root, "cmd_id", string.Empty);
            bool ok = modelReceiverServer.ExecuteStep12RegisterForBridge(cmdId, out string message);
            var extra = modelReceiverServer.GetStep12RegisterStateSnapshot();
            var children = modelReceiverServer.GetModelChildrenSnapshot();
            SendModelsSnapshot("step12_register", ok, message, children, extra);
        }

        private void HandleStep12IcpRefine(Dictionary<string, object> root)
        {
            string cmdId = ReadString(root, "cmd_id", string.Empty);
            var args = ExtractArgsMap(root);
            int iterations = ReadInt(args, "icp_iterations", ReadInt(args, "iterations", 20));
            float maxCorrMm = ReadFloat(args, "icp_max_corr_mm", ReadFloat(args, "max_corr_mm", 20f));

            bool ok = modelReceiverServer.ExecuteStep12IcpRefineForBridge(cmdId, iterations, maxCorrMm, out string message);
            var extra = modelReceiverServer.GetStep12RegisterStateSnapshot() ?? new Dictionary<string, object>();
            extra["step12_mode"] = "icp_refine";
            extra["step12_icp_iterations"] = iterations;
            extra["step12_icp_max_corr_mm"] = maxCorrMm;
            var children = modelReceiverServer.GetModelChildrenSnapshot();
            SendModelsSnapshot("step12_icp_refine", ok, message, children, extra);
        }

        private void HandleStep14SpawnMockReflectiveGroup(Dictionary<string, object> root)
        {
            var args = ExtractArgsMap(root);
            string cmdId = ReadString(root, "cmd_id", string.Empty);
            float ballRadiusMm = ReadFloat(args, "reflective_group_ball_radius_mm", 3f);
            float edgeMm = ReadFloat(args, "reflective_group_edge_mm", 25f);
            float moveRadiusMm = ReadFloat(args, "reflective_group_move_radius_mm", 40f);
            float updateIntervalSec = ReadFloat(args, "reflective_group_update_interval_sec", 0.2f);

            bool ok = modelReceiverServer.ExecuteStep14SpawnMockReflectiveGroupForBridge(
                cmdId,
                ballRadiusMm,
                edgeMm,
                moveRadiusMm,
                updateIntervalSec,
                out string message
            );
            var extra = modelReceiverServer.GetStep14ReflectiveGroupStateSnapshot();
            var children = modelReceiverServer.GetModelChildrenSnapshot();
            SendModelsSnapshot("step14_spawn_mock_reflective_group", ok, message, children, extra);

            if (_step14ProgressCoroutine != null)
            {
                StopCoroutine(_step14ProgressCoroutine);
                _step14ProgressCoroutine = null;
            }
            if (ok)
            {
                _step14ProgressCoroutine = StartCoroutine(PushStep14ProgressSnapshots("step14_spawn_mock_reflective_group"));
            }
        }

        private void HandleBindHeadReference(Dictionary<string, object> root)
        {
            var args = ExtractArgsMap(root);
            string cmdId = ReadString(root, "cmd_id", string.Empty);
            string headToolId = ReadString(args, "head_tool_id", ReadString(args, "model_name", string.Empty));
            bool includeMark = ReadBool(args, "include_mark", true);
            bool includeSkin = ReadBool(args, "include_skin", true);
            bool includeBrain = ReadBool(args, "include_brain", true);
            bool includeMask = ReadBool(args, "include_mask", true);

            var response = modelReceiverServer.ExecuteBindHeadReferenceForBridge(
                cmdId,
                headToolId,
                includeMark,
                includeSkin,
                includeBrain,
                includeMask
            );
            bool ok = ReadBool(response, "ok", false);
            string message = ok
                ? ReadString(response, "message", "ok")
                : ReadString(response, "error", ReadString(response, "message", "bind_head_reference_failed"));
            var children = modelReceiverServer.GetModelChildrenSnapshot();
            SendModelsSnapshot(CmdBindHeadReference, ok, message, children, response);
        }

        private void HandleStartHeadTracking(Dictionary<string, object> root)
        {
            var args = ExtractArgsMap(root);
            string cmdId = ReadString(root, "cmd_id", string.Empty);
            string headToolId = ReadString(args, "head_tool_id", ReadString(args, "model_name", string.Empty));
            bool includeMark = ReadBool(args, "include_mark", true);
            bool includeSkin = ReadBool(args, "include_skin", true);
            bool includeBrain = ReadBool(args, "include_brain", true);
            bool includeMask = ReadBool(args, "include_mask", true);

            var response = modelReceiverServer.ExecuteStartHeadTrackingForBridge(
                cmdId,
                headToolId,
                includeMark,
                includeSkin,
                includeBrain,
                includeMask
            );
            bool ok = ReadBool(response, "ok", false);
            string message = ok
                ? ReadString(response, "message", "ok")
                : ReadString(response, "error", ReadString(response, "message", "start_head_tracking_failed"));
            var children = modelReceiverServer.GetModelChildrenSnapshot();
            SendModelsSnapshot(CmdStartHeadTracking, ok, message, children, response);
        }

        private void HandleStopHeadTracking(Dictionary<string, object> root)
        {
            var args = ExtractArgsMap(root);
            string cmdId = ReadString(root, "cmd_id", string.Empty);
            string headToolId = ReadString(args, "head_tool_id", ReadString(args, "model_name", string.Empty));

            var response = modelReceiverServer.ExecuteStopHeadTrackingForBridge(
                cmdId,
                headToolId
            );
            bool ok = ReadBool(response, "ok", false);
            string message = ok
                ? ReadString(response, "message", "ok")
                : ReadString(response, "error", ReadString(response, "message", "stop_head_tracking_failed"));
            var children = modelReceiverServer.GetModelChildrenSnapshot();
            SendModelsSnapshot(CmdStopHeadTracking, ok, message, children, response);
        }

        private void HandleGetHeadTrackingState(Dictionary<string, object> root)
        {
            var response = modelReceiverServer.ExecuteGetHeadTrackingStateForBridge();
            bool ok = ReadBool(response, "ok", false);
            string message = ok
                ? ReadString(response, "message", "ok")
                : ReadString(response, "error", ReadString(response, "message", "get_head_tracking_state_failed"));
            var children = modelReceiverServer.GetModelChildrenSnapshot();
            SendModelsSnapshot(CmdGetHeadTrackingState, ok, message, children, response);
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

        private IEnumerator PushStep11ProgressSnapshots(string source)
        {
            const int maxTicks = 120; // 约30秒
            for (int i = 0; i < maxTicks; i++)
            {
                yield return new WaitForSeconds(0.25f);
                EnsureReferences();
                if (bridgeClient == null || modelReceiverServer == null || !bridgeClient.IsConnected)
                {
                    continue;
                }

                var extra = modelReceiverServer.GetStep11MockStateSnapshot();
                string status = ReadString(extra, "step11_status", "idle").Trim().ToLowerInvariant();
                string message = ReadString(extra, "step11_message", "ok");
                bool isFailed = string.Equals(status, "failed", StringComparison.OrdinalIgnoreCase);
                bool isDone = string.Equals(status, "done", StringComparison.OrdinalIgnoreCase);
                bool ok = !isFailed;
                SendModelsSnapshot(source, ok, message, null, extra);
                if (isDone || isFailed)
                {
                    _step11ProgressCoroutine = null;
                    yield break;
                }
            }
            _step11ProgressCoroutine = null;
        }

        private IEnumerator PushStep14ProgressSnapshots(string source)
        {
            const int maxTicks = 160; // 约40秒
            for (int i = 0; i < maxTicks; i++)
            {
                yield return new WaitForSecondsRealtime(0.2f);
                EnsureReferences();
                if (bridgeClient == null || modelReceiverServer == null || !bridgeClient.IsConnected)
                {
                    continue;
                }

                modelReceiverServer.TickMockReflectiveGroupRuntimeForBridge();
                var extra = modelReceiverServer.GetStep14ReflectiveGroupStateSnapshot();
                string status = ReadString(extra, "step14_status", "idle").Trim().ToLowerInvariant();
                string message = ReadString(extra, "step14_message", "ok");
                bool isFailed = string.Equals(status, "failed", StringComparison.OrdinalIgnoreCase);
                bool ok = !isFailed;
                SendModelsSnapshot(source, ok, message, null, extra);
                bool isIdle = string.Equals(status, "idle", StringComparison.OrdinalIgnoreCase);
                if (isFailed || (isIdle && i > 20))
                {
                    _step14ProgressCoroutine = null;
                    yield break;
                }
            }
            _step14ProgressCoroutine = null;
        }

        private void SendModelsSnapshot(string source, bool ok, string message)
        {
            SendModelsSnapshot(source, ok, message, null, null);
        }

        private void SendModelsSnapshot(string source, bool ok, string message, List<Dictionary<string, object>> children)
        {
            SendModelsSnapshot(source, ok, message, children, null);
        }

        private void SendModelsSnapshot(string source, bool ok, string message, List<Dictionary<string, object>> children, Dictionary<string, object> extraArgs)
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
            if (modelReceiverServer != null)
            {
                MergeDictionary(args, modelReceiverServer.GetStep11MockStateSnapshot());
                MergeDictionary(args, modelReceiverServer.GetStep12RegisterStateSnapshot());
                MergeDictionary(args, modelReceiverServer.GetStep14ReflectiveGroupStateSnapshot());
            }
            MergeDictionary(args, extraArgs);
            string cmdId = "unity_models_" + DateTimeOffset.UtcNow.ToUnixTimeMilliseconds().ToString();
            bridgeClient.SendCommand("models_snapshot", args, cmdId);

            if (debugLog)
            {
                Debug.Log($"[MRBridgeAssetLoadReceiver] Sent models_snapshot: count={children.Count}, ok={ok}, source={source}");
            }
        }

        private static void MergeDictionary(Dictionary<string, object> target, Dictionary<string, object> source)
        {
            if (target == null || source == null)
            {
                return;
            }

            foreach (var kv in source)
            {
                target[kv.Key] = kv.Value;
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

        private static int ReadInt(Dictionary<string, object> map, string key, int defaultValue = 0)
        {
            if (map == null || !map.TryGetValue(key, out var value) || value == null)
            {
                return defaultValue;
            }
            try
            {
                if (value is long l) return (int)l;
                if (value is int i) return i;
                if (value is double d) return (int)d;
                if (value is float f) return (int)f;
                if (int.TryParse(value.ToString(), out var parsed))
                {
                    return parsed;
                }
            }
            catch
            {
            }
            return defaultValue;
        }

        private static bool ReadBool(Dictionary<string, object> map, string key, bool defaultValue = false)
        {
            if (map == null || !map.TryGetValue(key, out var value) || value == null)
            {
                return defaultValue;
            }

            if (value is bool b)
            {
                return b;
            }
            if (value is long l)
            {
                return l != 0;
            }
            if (value is int i)
            {
                return i != 0;
            }
            if (value is double d)
            {
                return Math.Abs(d) > double.Epsilon;
            }
            if (bool.TryParse(value.ToString(), out bool parsed))
            {
                return parsed;
            }
            return defaultValue;
        }

        private static List<string> ReadStringList(Dictionary<string, object> map, string key)
        {
            var result = new List<string>();
            if (map == null || !map.TryGetValue(key, out var value) || value == null)
            {
                return result;
            }

            if (value is List<object> objList)
            {
                foreach (var it in objList)
                {
                    string text = it?.ToString()?.Trim() ?? string.Empty;
                    if (!string.IsNullOrWhiteSpace(text))
                    {
                        result.Add(text);
                    }
                }
                return result;
            }

            if (value is object[] objArray)
            {
                foreach (var it in objArray)
                {
                    string text = it?.ToString()?.Trim() ?? string.Empty;
                    if (!string.IsNullOrWhiteSpace(text))
                    {
                        result.Add(text);
                    }
                }
                return result;
            }

            string raw = value.ToString();
            if (!string.IsNullOrWhiteSpace(raw))
            {
                result.Add(raw.Trim());
            }
            return result;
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
