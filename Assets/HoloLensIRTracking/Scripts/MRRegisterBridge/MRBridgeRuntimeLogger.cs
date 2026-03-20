using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEngine;

namespace MRRegisterBridge
{
    /// <summary>
    /// Captures bridge runtime events on Unity side and exports JSONL + CSV.
    /// </summary>
    public sealed class MRBridgeRuntimeLogger : MonoBehaviour
    {
        [Serializable]
        private sealed class RuntimeEvent
        {
            public long timestampUnixMs;
            public string timestampIso;
            public string eventType;
            public Dictionary<string, object> payload;
        }

        [Header("Dependencies")]
        public MRRegisterBridgeClient bridgeClient;

        [Header("Capture")]
        public bool captureRawMessages = false;
        public bool capturePeriodicClientStats = true;
        public float clientStatsIntervalSeconds = 1.0f;
        public int maxEntries = 50000;
        public bool verboseLog = false;

        private readonly List<RuntimeEvent> _events = new List<RuntimeEvent>();
        private float _nextClientStatsTime;
        private bool _subscribed;
        private int _eventCapacity = 100;

        public int EventCount => _events.Count;

        private void OnEnable()
        {
            RefreshEventCapacity();
            EnsureBridgeClient();
            SubscribeIfNeeded();
            _nextClientStatsTime = Time.unscaledTime + Mathf.Max(0.2f, clientStatsIntervalSeconds);
        }

        private void OnDisable()
        {
            UnsubscribeIfNeeded();
        }

        private void OnDestroy()
        {
            UnsubscribeIfNeeded();
        }

        private void Update()
        {
            RefreshEventCapacity();
            EnsureBridgeClient();
            SubscribeIfNeeded();

            if (!capturePeriodicClientStats || bridgeClient == null)
            {
                return;
            }

            if (Time.unscaledTime < _nextClientStatsTime)
            {
                return;
            }

            _nextClientStatsTime = Time.unscaledTime + Mathf.Max(0.2f, clientStatsIntervalSeconds);
            AppendEvent("client_stats", new Dictionary<string, object>
            {
                ["connected"] = bridgeClient.IsConnected,
                ["rx_count"] = bridgeClient.RxMessageCount,
                ["tx_count"] = bridgeClient.TxMessageCount,
                ["dropped_incoming_count"] = bridgeClient.DroppedIncomingCount,
                ["last_rx_unix_ms"] = bridgeClient.LastRxUnixMs,
                ["last_tx_unix_ms"] = bridgeClient.LastTxUnixMs,
                ["last_device_pose_tx_unix_ms"] = bridgeClient.LastDevicePoseTxUnixMs,
                ["last_error"] = bridgeClient.LastConnectionError ?? "",
                ["estimated_server_clock_offset_ms"] = bridgeClient.EstimatedServerClockOffsetMs,
                ["estimated_one_way_latency_ms"] = bridgeClient.EstimatedOneWayLatencyMs,
            });
        }

        public void Clear()
        {
            _events.Clear();
        }

        private void RefreshEventCapacity()
        {
            _eventCapacity = Mathf.Max(100, maxEntries);
        }

        private void EnsureBridgeClient()
        {
            if (bridgeClient == null)
            {
                bridgeClient = FindObjectOfType<MRRegisterBridgeClient>();
            }
        }

        public bool ExportToPersistentDataPath(out string jsonlPath, out string csvPath)
        {
            string dir = Path.Combine(Application.persistentDataPath, "MRBridgeRuntime");
            return ExportToDirectory(dir, out jsonlPath, out csvPath);
        }

        public bool ExportToDirectory(string directory, out string jsonlPath, out string csvPath)
        {
            jsonlPath = string.Empty;
            csvPath = string.Empty;

            try
            {
                if (string.IsNullOrWhiteSpace(directory))
                {
                    directory = Application.persistentDataPath;
                }
                Directory.CreateDirectory(directory);

                string tag = DateTime.Now.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture);
                jsonlPath = Path.Combine(directory, $"mrbridge_runtime_{tag}.jsonl");
                csvPath = Path.Combine(directory, $"mrbridge_runtime_{tag}.csv");

                List<RuntimeEvent> snapshot = new List<RuntimeEvent>(_events);
                using (var jf = new StreamWriter(jsonlPath, false, Encoding.UTF8))
                {
                    foreach (var e in snapshot)
                    {
                        var row = new Dictionary<string, object>
                        {
                            ["timestamp_unix_ms"] = e.timestampUnixMs,
                            ["timestamp_iso"] = e.timestampIso ?? "",
                            ["event_type"] = e.eventType ?? "",
                            ["payload"] = e.payload ?? new Dictionary<string, object>()
                        };
                        jf.WriteLine(MRMiniJson.Serialize(row));
                    }
                }

                using (var cf = new StreamWriter(csvPath, false, Encoding.UTF8))
                {
                    cf.WriteLine("timestamp_unix_ms,timestamp_iso,event_type,payload_json");
                    foreach (var e in snapshot)
                    {
                        string payloadJson = MRMiniJson.Serialize(e.payload ?? new Dictionary<string, object>());
                        string line = string.Join(",",
                            CsvEscape(e.timestampUnixMs.ToString(CultureInfo.InvariantCulture)),
                            CsvEscape(e.timestampIso ?? ""),
                            CsvEscape(e.eventType ?? ""),
                            CsvEscape(payloadJson));
                        cf.WriteLine(line);
                    }
                }

                if (verboseLog)
                {
                    Debug.Log($"[MRBridgeRuntimeLogger] Exported logs. count={snapshot.Count}, jsonl={jsonlPath}, csv={csvPath}");
                }

                return true;
            }
            catch (Exception ex)
            {
                Debug.LogError($"[MRBridgeRuntimeLogger] Export failed: {ex}");
                return false;
            }
        }

        [ContextMenu("Export Runtime Logs To PersistentDataPath")]
        private void ExportContextMenu()
        {
            if (ExportToPersistentDataPath(out string jsonl, out string csv))
            {
                Debug.Log($"[MRBridgeRuntimeLogger] Export success. jsonl={jsonl}, csv={csv}");
            }
        }

        private void SubscribeIfNeeded()
        {
            if (_subscribed || bridgeClient == null)
            {
                return;
            }

            bridgeClient.TransformFrameReceived += OnTransformFrameReceived;
            bridgeClient.SystemStateReceived += OnSystemStateReceived;
            bridgeClient.AckReceived += OnAckReceived;
            bridgeClient.HeartbeatReceived += OnHeartbeatReceived;
            bridgeClient.ConnectionStateChanged += OnConnectionStateChanged;
            bridgeClient.RawMessageReceived += OnRawMessageReceived;
            _subscribed = true;
        }

        private void UnsubscribeIfNeeded()
        {
            if (!_subscribed)
            {
                return;
            }
            if (bridgeClient == null)
            {
                _subscribed = false;
                return;
            }

            bridgeClient.TransformFrameReceived -= OnTransformFrameReceived;
            bridgeClient.SystemStateReceived -= OnSystemStateReceived;
            bridgeClient.AckReceived -= OnAckReceived;
            bridgeClient.HeartbeatReceived -= OnHeartbeatReceived;
            bridgeClient.ConnectionStateChanged -= OnConnectionStateChanged;
            bridgeClient.RawMessageReceived -= OnRawMessageReceived;
            _subscribed = false;
        }

        private void OnTransformFrameReceived(TransformFrameMessage frame)
        {
            AppendEvent("transform_frame", new Dictionary<string, object>
            {
                ["frame_id"] = frame != null ? frame.frameId : -1,
                ["coord_from"] = frame != null ? frame.coordFrom : "",
                ["coord_to"] = frame != null ? frame.coordTo : "",
                ["latency_ms"] = frame != null ? frame.inputToOutputLatencyMs : 0f,
                ["translation_mm"] = frame != null
                    ? new List<object> { frame.translationMm.x, frame.translationMm.y, frame.translationMm.z }
                    : new List<object> { 0f, 0f, 0f }
            });
        }

        private void OnSystemStateReceived(SystemStateMessage state)
        {
            AppendEvent("system_state", new Dictionary<string, object>
            {
                ["state"] = state != null ? state.state : "",
                ["streaming_enabled"] = state != null && state.streamingEnabled,
                ["watchdog_enabled"] = state != null && state.watchdogEnabled,
                ["client_count"] = state != null ? state.clientCount : 0,
                ["target_hz"] = state != null ? state.targetHz : 0,
                ["effective_hz"] = state != null ? state.effectiveHz : 0f,
                ["latency_p95_ms"] = state != null ? state.latencyP95Ms : 0f,
                ["watchdog_reaction_ms"] = state != null ? state.watchdogReactionMs : -1f,
            });
        }

        private void OnAckReceived(AckMessage ack)
        {
            AppendEvent("ack", new Dictionary<string, object>
            {
                ["cmd_id"] = ack != null ? ack.cmdId : "",
                ["accepted"] = ack != null && ack.accepted,
                ["message"] = ack != null ? ack.message : ""
            });
        }

        private void OnHeartbeatReceived(HeartbeatMessage heartbeat)
        {
            AppendEvent("heartbeat", new Dictionary<string, object>
            {
                ["source"] = heartbeat != null ? heartbeat.source : "",
                ["session_id"] = heartbeat != null ? heartbeat.sessionId : "",
                ["timestamp_unix_ms"] = heartbeat != null ? heartbeat.timestampUnixMs : 0L
            });
        }

        private void OnConnectionStateChanged(bool up, string reason)
        {
            AppendEvent("connection_state", new Dictionary<string, object>
            {
                ["up"] = up,
                ["reason"] = reason ?? ""
            });
        }

        private void OnRawMessageReceived(string message)
        {
            if (!captureRawMessages)
            {
                return;
            }
            AppendEvent("raw_message", new Dictionary<string, object>
            {
                ["message"] = message ?? ""
            });
        }

        private void AppendEvent(string eventType, Dictionary<string, object> payload)
        {
            var e = new RuntimeEvent
            {
                timestampUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                timestampIso = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture),
                eventType = string.IsNullOrWhiteSpace(eventType) ? "unknown" : eventType,
                payload = payload ?? new Dictionary<string, object>()
            };

            _events.Add(e);
            if (_events.Count > _eventCapacity)
            {
                int removeCount = _events.Count - _eventCapacity;
                _events.RemoveRange(0, removeCount);
            }
        }

        private static string CsvEscape(string input)
        {
            if (input == null)
            {
                return "\"\"";
            }
            string escaped = input.Replace("\"", "\"\"");
            return $"\"{escaped}\"";
        }
    }
}
