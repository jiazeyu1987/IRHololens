using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using UnityEngine;

namespace MRRegisterBridge
{
    public sealed class MRRegisterBridgeClient : MonoBehaviour
    {
        private const string MessageTypeCommand = "Command";
        private const string MessageTypeHeartbeat = "Heartbeat";
        private const string MessageTypeDevicePose = "DevicePose";
        private const string MessageTypeTransformFrame = "TransformFrame";
        private const string MessageTypeSystemState = "SystemState";
        private const string MessageTypeAck = "Ack";

        private const string CommandStartStream = "start_stream";
        private const string CommandStopStream = "stop_stream";
        private const string CommandPause = "pause";
        private const string CommandResume = "resume";

        private const string SourceUnity = "Unity";

        [Header("Connection")]
        public string host = "127.0.0.1";
        public int port = 18944;
        public bool autoConnect = true;
        public float reconnectIntervalSeconds = 2.0f;
        public float connectTimeoutSeconds = 3.0f;
        public int maxIncomingQueue = 4096;
        public bool autoRequestStartStreamAfterConnect = false;
        public float startStreamDelaySeconds = 0.2f;
        public bool debugLog = true;

        [Header("Outbound")]
        public bool autoSendDevicePose = true;
        public Transform devicePoseTransform;
        public int devicePoseHz = 20;
        public string devicePoseCoordFrom = "HMD_WORLD";
        public string devicePoseCoordTo = "MAIN_WORLD";
        public string trackingState = "Tracked";
        public bool convertPositionMetersToMillimeters = true;

        [Header("Heartbeat")]
        public bool autoHeartbeat = true;
        public float heartbeatIntervalSeconds = 1.0f;

        public bool IsConnected => _client != null && _client.Connected && _running;
        public long LastRxUnixMs => _lastRxUnixMs;
        public long LastTxUnixMs => _lastTxUnixMs;
        public long LastDevicePoseTxUnixMs => _lastDevicePoseTxUnixMs;
        public string LastConnectionError => _lastConnectionError;
        public int RxMessageCount => _rxMessageCount;
        public int TxMessageCount => _txMessageCount;
        public int DroppedIncomingCount => _droppedIncomingCount;
        public float EstimatedServerClockOffsetMs => _estimatedServerClockOffsetMs;
        public float EstimatedOneWayLatencyMs => _estimatedOneWayLatencyMs;
        public SystemStateMessage LastSystemState { get; private set; }
        public TransformFrameMessage LastTransformFrame { get; private set; }

        public event Action<TransformFrameMessage> TransformFrameReceived;
        public event Action<SystemStateMessage> SystemStateReceived;
        public event Action<AckMessage> AckReceived;
        public event Action<HeartbeatMessage> HeartbeatReceived;
        public event Action<bool, string> ConnectionStateChanged;
        public event Action<string> RawMessageReceived;

        private TcpClient _client;
        private NetworkStream _stream;
        private Thread _recvThread;
        private readonly object _sendLock = new object();
        private readonly object _queueLock = new object();
        private readonly object _connectionEventLock = new object();
        private readonly Queue<string> _incomingQueue = new Queue<string>();
        private volatile bool _running;
        private float _nextReconnectTime;
        private float _nextHeartbeatTime;
        private float _nextPoseTime;
        private float _nextAutoStartStreamTime;
        private bool _pendingAutoStartStream;
        private long _lastRxUnixMs;
        private long _lastTxUnixMs;
        private long _lastDevicePoseTxUnixMs;
        private long _poseSequence;
        private int _rxMessageCount;
        private int _txMessageCount;
        private int _droppedIncomingCount;
        private string _lastConnectionError = "";
        private float _estimatedServerClockOffsetMs = float.NaN;
        private float _estimatedOneWayLatencyMs = float.NaN;
        private int _incomingQueueCapacity = 32;
        private bool _hasPendingConnectionEvent;
        private bool _pendingConnectionUp;
        private string _pendingConnectionReason = "";
        private readonly string _sessionId = Guid.NewGuid().ToString("N");

        private void Start()
        {
            RefreshQueueCapacity();
            if (autoConnect)
            {
                Connect();
            }
        }

        private void Update()
        {
            RefreshQueueCapacity();
            FlushPendingConnectionEvent();

            TickAutoReconnect();

            DrainIncomingQueue();

            TickHeartbeat();
            TickDevicePose();
            TickAutoStartStream();
        }

        private void OnDestroy()
        {
            Disconnect();
        }

        private void OnApplicationQuit()
        {
            Disconnect();
        }

        public void Connect()
        {
            Disconnect();

            try
            {
                var client = new TcpClient();
                IAsyncResult ar = client.BeginConnect(host, port, null, null);
                bool connected = ar.AsyncWaitHandle.WaitOne(TimeSpan.FromSeconds(Mathf.Max(0.5f, connectTimeoutSeconds)));
                if (!connected)
                {
                    client.Close();
                    throw new TimeoutException("TCP connect timed out.");
                }
                client.EndConnect(ar);
                client.NoDelay = true;

                MarkConnectedAndStartReceive(client);
                QueueConnectionStateChange(true, "connected");
                if (debugLog)
                {
                    Debug.Log($"[MRBridge] Connected to {host}:{port}");
                }
            }
            catch (Exception ex)
            {
                _lastConnectionError = ex.Message;
                if (debugLog)
                {
                    Debug.LogWarning($"[MRBridge] Connect failed: {ex.Message}");
                }
                QueueConnectionStateChange(false, $"connect_failed: {ex.Message}");
                _nextReconnectTime = Time.unscaledTime + Mathf.Max(0.2f, reconnectIntervalSeconds);
            }
        }

        public void Disconnect()
        {
            bool wasConnected = IsConnected;
            _running = false;
            _pendingAutoStartStream = false;

            CloseStreamSafe();
            CloseClientSafe();
            JoinReceiveThreadSafe();
            ClearIncomingQueue();

            if (wasConnected)
            {
                QueueConnectionStateChange(false, "disconnected");
            }
        }

        private void RefreshQueueCapacity()
        {
            _incomingQueueCapacity = Math.Max(32, maxIncomingQueue);
        }

        private void TickAutoReconnect()
        {
            if (!IsConnected && autoConnect && Time.unscaledTime >= _nextReconnectTime)
            {
                Connect();
            }
        }

        private void TickHeartbeat()
        {
            if (!IsConnected || !autoHeartbeat)
            {
                return;
            }
            if (Time.unscaledTime < _nextHeartbeatTime)
            {
                return;
            }

            _nextHeartbeatTime = Time.unscaledTime + Mathf.Max(0.1f, heartbeatIntervalSeconds);
            SendHeartbeat();
        }

        private void TickDevicePose()
        {
            if (!IsConnected || !autoSendDevicePose || devicePoseTransform == null)
            {
                return;
            }

            float interval = 1.0f / Mathf.Max(1, devicePoseHz);
            if (Time.unscaledTime < _nextPoseTime)
            {
                return;
            }

            _nextPoseTime = Time.unscaledTime + interval;
            SendDevicePose(devicePoseTransform, devicePoseCoordFrom, devicePoseCoordTo, trackingState);
        }

        private void TickAutoStartStream()
        {
            if (!IsConnected || !_pendingAutoStartStream || Time.unscaledTime < _nextAutoStartStreamTime)
            {
                return;
            }

            _pendingAutoStartStream = false;
            StartStream();
        }

        private void MarkConnectedAndStartReceive(TcpClient client)
        {
            _client = client;
            _stream = client.GetStream();
            _running = true;
            _recvThread = new Thread(ReceiveLoop)
            {
                IsBackground = true,
                Name = "MRRegisterBridgeClient.Receive"
            };
            _recvThread.Start();
            _lastConnectionError = string.Empty;

            _nextHeartbeatTime = Time.unscaledTime + 0.1f;
            _nextPoseTime = Time.unscaledTime + 0.1f;
            if (autoRequestStartStreamAfterConnect)
            {
                _pendingAutoStartStream = true;
                _nextAutoStartStreamTime = Time.unscaledTime + Mathf.Max(0.0f, startStreamDelaySeconds);
            }
        }

        private void CloseStreamSafe()
        {
            try
            {
                _stream?.Close();
            }
            catch (Exception ex)
            {
                if (debugLog)
                {
                    Debug.LogWarning($"[MRBridge] Close stream failed: {ex.Message}");
                }
            }
            _stream = null;
        }

        private void CloseClientSafe()
        {
            try
            {
                _client?.Close();
            }
            catch (Exception ex)
            {
                if (debugLog)
                {
                    Debug.LogWarning($"[MRBridge] Close client failed: {ex.Message}");
                }
            }
            _client = null;
        }

        private void JoinReceiveThreadSafe()
        {
            try
            {
                if (_recvThread != null && _recvThread.IsAlive && Thread.CurrentThread != _recvThread)
                {
                    _recvThread.Join(150);
                }
            }
            catch (Exception ex)
            {
                if (debugLog)
                {
                    Debug.LogWarning($"[MRBridge] Join receive thread failed: {ex.Message}");
                }
            }
            _recvThread = null;
        }

        private void ClearIncomingQueue()
        {
            lock (_queueLock)
            {
                _incomingQueue.Clear();
            }
        }

        public void SendCommand(string cmd, Dictionary<string, object> args = null, string cmdId = null)
        {
            if (string.IsNullOrEmpty(cmd))
            {
                return;
            }

            var msg = new Dictionary<string, object>
            {
                ["type"] = MessageTypeCommand,
                ["timestamp_unix_ms"] = NowUnixMs(),
                ["cmd_id"] = string.IsNullOrEmpty(cmdId) ? Guid.NewGuid().ToString("N") : cmdId,
                ["cmd"] = cmd,
                ["args"] = args ?? new Dictionary<string, object>()
            };
            SendJson(msg);
        }

        public void StartStream()
        {
            SendCommand(CommandStartStream, new Dictionary<string, object>());
        }

        public void StopStream()
        {
            SendCommand(CommandStopStream, new Dictionary<string, object>());
        }

        public void PauseStream()
        {
            SendCommand(CommandPause, new Dictionary<string, object>());
        }

        public void ResumeStream()
        {
            SendCommand(CommandResume, new Dictionary<string, object>());
        }

        public void SendHeartbeat()
        {
            long nowMs = NowUnixMs();
            var msg = new Dictionary<string, object>
            {
                ["type"] = MessageTypeHeartbeat,
                ["timestamp_unix_ms"] = nowMs,
                ["client_unix_ms"] = nowMs,
                ["session_id"] = _sessionId,
                ["source"] = SourceUnity
            };
            SendJson(msg);
        }

        public void SendDevicePose(Transform source, string coordFrom = "HMD_WORLD", string coordTo = "MAIN_WORLD", string currentTrackingState = "Tracked")
        {
            if (source == null)
            {
                return;
            }
            long nowMs = NowUnixMs();
            long seq = ++_poseSequence;

            Matrix4x4 m = source.localToWorldMatrix;
            Matrix4x4 poseForSlicer = m;
            if (convertPositionMetersToMillimeters)
            {
                poseForSlicer.m03 = m.m03 * 1000.0f;
                poseForSlicer.m13 = m.m13 * 1000.0f;
                poseForSlicer.m23 = m.m23 * 1000.0f;
            }
            var msg = new Dictionary<string, object>
            {
                ["type"] = MessageTypeDevicePose,
                ["timestamp_unix_ms"] = nowMs,
                ["capture_unix_ms"] = nowMs,
                ["pose_seq"] = seq,
                ["coord_from"] = coordFrom,
                ["coord_to"] = coordTo,
                ["tracking_state"] = currentTrackingState,
                ["matrix4x4"] = MatrixToNestedList(poseForSlicer),
                ["position_m"] = new List<object> { source.position.x, source.position.y, source.position.z },
                ["position_mm"] = new List<object> { source.position.x * 1000.0f, source.position.y * 1000.0f, source.position.z * 1000.0f }
            };
            _lastDevicePoseTxUnixMs = nowMs;
            SendJson(msg);
        }

        private void SendJson(Dictionary<string, object> payload)
        {
            if (!IsConnected || _stream == null)
            {
                return;
            }

            string json = MRMiniJson.Serialize(payload) + "\n";
            byte[] data = Encoding.UTF8.GetBytes(json);
            try
            {
                lock (_sendLock)
                {
                    _stream.Write(data, 0, data.Length);
                    _stream.Flush();
                }
                _lastTxUnixMs = NowUnixMs();
                _txMessageCount++;
            }
            catch (Exception ex)
            {
                _lastConnectionError = ex.Message;
                if (debugLog)
                {
                    Debug.LogWarning($"[MRBridge] Send failed: {ex.Message}");
                }
                Disconnect();
                QueueConnectionStateChange(false, $"send_failed: {ex.Message}");
                _nextReconnectTime = Time.unscaledTime + Mathf.Max(0.2f, reconnectIntervalSeconds);
            }
        }

        private void ReceiveLoop()
        {
            try
            {
                using (var reader = new StreamReader(_stream, Encoding.UTF8))
                {
                    while (_running)
                    {
                        string line = reader.ReadLine();
                        if (line == null)
                        {
                            break;
                        }
                        if (line.Length == 0)
                        {
                            continue;
                        }
                        EnqueueIncomingMessage(line);
                    }
                }
            }
            catch (Exception ex)
            {
                if (_running && debugLog)
                {
                    Debug.LogWarning($"[MRBridge] Receive loop ended: {ex.Message}");
                }
                _lastConnectionError = ex.Message;
            }

            _running = false;
            QueueConnectionStateChange(false, "receive_loop_ended");
            // ReceiveLoop runs on a background thread. Do not touch UnityEngine.Time here.
            // Set to 0 so Update() on main thread can reconnect immediately.
            _nextReconnectTime = 0f;
        }

        private void EnqueueIncomingMessage(string line)
        {
            lock (_queueLock)
            {
                while (_incomingQueue.Count >= _incomingQueueCapacity)
                {
                    _incomingQueue.Dequeue();
                    _droppedIncomingCount++;
                }
                _incomingQueue.Enqueue(line);
            }
        }

        private void DrainIncomingQueue()
        {
            while (true)
            {
                string msg = null;
                lock (_queueLock)
                {
                    if (_incomingQueue.Count > 0)
                    {
                        msg = _incomingQueue.Dequeue();
                    }
                }

                if (msg == null)
                {
                    return;
                }
                HandleIncoming(msg);
            }
        }

        private void QueueConnectionStateChange(bool up, string reason)
        {
            lock (_connectionEventLock)
            {
                _hasPendingConnectionEvent = true;
                _pendingConnectionUp = up;
                _pendingConnectionReason = reason ?? "";
            }
        }

        private void FlushPendingConnectionEvent()
        {
            bool hasEvent;
            bool up;
            string reason;
            lock (_connectionEventLock)
            {
                hasEvent = _hasPendingConnectionEvent;
                up = _pendingConnectionUp;
                reason = _pendingConnectionReason;
                _hasPendingConnectionEvent = false;
                _pendingConnectionReason = "";
            }
            if (hasEvent)
            {
                ConnectionStateChanged?.Invoke(up, reason);
            }
        }

        private void HandleIncoming(string json)
        {
            _lastRxUnixMs = NowUnixMs();
            _rxMessageCount++;
            RawMessageReceived?.Invoke(json);

            var root = MRMiniJson.Deserialize(json) as Dictionary<string, object>;
            if (root == null)
            {
                return;
            }

            string type = ReadString(root, "type");
            if (string.IsNullOrEmpty(type))
            {
                return;
            }

            if (string.Equals(type, MessageTypeTransformFrame, StringComparison.OrdinalIgnoreCase))
            {
                if (TryParseTransformFrame(root, out var frame))
                {
                    LastTransformFrame = frame;
                    TransformFrameReceived?.Invoke(frame);
                }
                return;
            }

            if (string.Equals(type, MessageTypeSystemState, StringComparison.OrdinalIgnoreCase))
            {
                if (TryParseSystemState(root, out var state))
                {
                    LastSystemState = state;
                    SystemStateReceived?.Invoke(state);
                }
                return;
            }

            if (string.Equals(type, MessageTypeAck, StringComparison.OrdinalIgnoreCase))
            {
                if (TryParseAck(root, out var ack))
                {
                    AckReceived?.Invoke(ack);
                }
                return;
            }

            if (string.Equals(type, MessageTypeHeartbeat, StringComparison.OrdinalIgnoreCase) &&
                TryParseHeartbeat(root, out var hb))
            {
                long nowMs = NowUnixMs();
                _estimatedServerClockOffsetMs = hb.timestampUnixMs - nowMs;
                _estimatedOneWayLatencyMs = Mathf.Abs(_estimatedServerClockOffsetMs);
                HeartbeatReceived?.Invoke(hb);
            }
        }

        private static bool TryParseTransformFrame(Dictionary<string, object> root, out TransformFrameMessage frame)
        {
            frame = new TransformFrameMessage
            {
                type = MessageTypeTransformFrame,
                timestampUnixMs = ReadLong(root, "timestamp_unix_ms"),
                frameId = (int)ReadLong(root, "frame_id"),
                coordFrom = ReadString(root, "coord_from"),
                coordTo = ReadString(root, "coord_to"),
                sourceNodeId = ReadString(root, "source_node_id"),
                sourceNodeName = ReadString(root, "source_node_name"),
                path = ReadStringList(root, "path")
            };

            if (!TryReadMatrix(root, "matrix4x4", out frame.matrix4x4))
            {
                return false;
            }
            TryReadMatrix(root, "conversion_matrix4x4", out frame.conversionMatrix4x4);
            frame.translationMm = ReadVector3(root, "translation_mm");
            frame.inputToOutputLatencyMs = (float)ReadDouble(root, "input_to_output_latency_ms");
            return true;
        }

        private static bool TryParseSystemState(Dictionary<string, object> root, out SystemStateMessage state)
        {
            state = new SystemStateMessage
            {
                type = MessageTypeSystemState,
                timestampUnixMs = ReadLong(root, "timestamp_unix_ms"),
                state = ReadString(root, "state"),
                streamingEnabled = ReadBool(root, "streaming_enabled"),
                watchdogEnabled = ReadBool(root, "watchdog_enabled"),
                clientCount = (int)ReadLong(root, "client_count"),
                targetHz = (int)ReadLong(root, "target_hz"),
                effectiveHz = (float)ReadDouble(root, "effective_hz"),
                latencyP95Ms = (float)ReadDouble(root, "latency_p95_ms"),
                watchdogReactionMs = (float)ReadDouble(root, "watchdog_reaction_ms")
            };
            return true;
        }

        private static bool TryParseAck(Dictionary<string, object> root, out AckMessage ack)
        {
            ack = new AckMessage
            {
                type = MessageTypeAck,
                timestampUnixMs = ReadLong(root, "timestamp_unix_ms"),
                cmdId = ReadString(root, "cmd_id"),
                accepted = ReadBool(root, "accepted"),
                message = ReadString(root, "message")
            };
            return true;
        }

        private static bool TryParseHeartbeat(Dictionary<string, object> root, out HeartbeatMessage heartbeat)
        {
            heartbeat = new HeartbeatMessage
            {
                type = MessageTypeHeartbeat,
                timestampUnixMs = ReadLong(root, "timestamp_unix_ms"),
                source = ReadString(root, "source"),
                sessionId = ReadString(root, "session_id"),
                clientUnixMs = ReadLong(root, "client_unix_ms")
            };
            return true;
        }

        private static string ReadString(Dictionary<string, object> root, string key, string defaultValue = "")
        {
            if (root != null && root.TryGetValue(key, out var obj) && obj != null)
            {
                return obj.ToString();
            }
            return defaultValue;
        }

        private static long ReadLong(Dictionary<string, object> root, string key, long defaultValue = 0)
        {
            if (root == null || !root.TryGetValue(key, out var obj) || obj == null)
            {
                return defaultValue;
            }
            if (obj is long l)
            {
                return l;
            }
            if (obj is int i)
            {
                return i;
            }
            if (obj is double d)
            {
                return (long)d;
            }
            if (long.TryParse(obj.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
            {
                return parsed;
            }
            return defaultValue;
        }

        private static bool ReadBool(Dictionary<string, object> root, string key, bool defaultValue = false)
        {
            if (root == null || !root.TryGetValue(key, out var obj) || obj == null)
            {
                return defaultValue;
            }
            if (obj is bool b)
            {
                return b;
            }
            if (obj is long l)
            {
                return l != 0;
            }
            if (obj is double d)
            {
                return Math.Abs(d) > double.Epsilon;
            }
            if (bool.TryParse(obj.ToString(), out var parsed))
            {
                return parsed;
            }
            return defaultValue;
        }

        private static double ReadDouble(Dictionary<string, object> root, string key, double defaultValue = 0.0)
        {
            if (root == null || !root.TryGetValue(key, out var obj) || obj == null)
            {
                return defaultValue;
            }
            return ToDouble(obj);
        }

        private static List<string> ReadStringList(Dictionary<string, object> root, string key)
        {
            var result = new List<string>();
            if (root == null || !root.TryGetValue(key, out var obj) || obj == null)
            {
                return result;
            }
            if (!(obj is IList list))
            {
                return result;
            }
            foreach (var item in list)
            {
                if (item != null)
                {
                    result.Add(item.ToString());
                }
            }
            return result;
        }

        private static Vector3 ReadVector3(Dictionary<string, object> root, string key)
        {
            if (root == null || !root.TryGetValue(key, out var obj) || obj == null || !(obj is IList list) || list.Count < 3)
            {
                return Vector3.zero;
            }
            return new Vector3(
                (float)ToDouble(list[0]),
                (float)ToDouble(list[1]),
                (float)ToDouble(list[2]));
        }

        private static bool TryReadMatrix(Dictionary<string, object> root, string key, out Matrix4x4 matrix)
        {
            matrix = Matrix4x4.identity;
            if (root == null || !root.TryGetValue(key, out var obj) || obj == null || !(obj is IList rows) || rows.Count < 4)
            {
                return false;
            }
            for (int r = 0; r < 4; r++)
            {
                if (!(rows[r] is IList cols) || cols.Count < 4)
                {
                    return false;
                }
                for (int c = 0; c < 4; c++)
                {
                    matrix[r, c] = (float)ToDouble(cols[c]);
                }
            }
            return true;
        }

        private static List<object> MatrixToNestedList(Matrix4x4 m)
        {
            var rows = new List<object>(4);
            for (int r = 0; r < 4; r++)
            {
                rows.Add(new List<object> { m[r, 0], m[r, 1], m[r, 2], m[r, 3] });
            }
            return rows;
        }

        private static double ToDouble(object value)
        {
            if (value == null)
            {
                return 0.0;
            }
            if (value is double d)
            {
                return d;
            }
            if (value is float f)
            {
                return f;
            }
            if (value is long l)
            {
                return l;
            }
            if (value is int i)
            {
                return i;
            }
            if (double.TryParse(value.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed))
            {
                return parsed;
            }
            return 0.0;
        }

        private static long NowUnixMs()
        {
            return DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        }
    }

    [Serializable]
    public sealed class TransformFrameMessage
    {
        public string type;
        public long timestampUnixMs;
        public int frameId;
        public string coordFrom;
        public string coordTo;
        public string sourceNodeId;
        public string sourceNodeName;
        public List<string> path;
        public Matrix4x4 matrix4x4 = Matrix4x4.identity;
        public Matrix4x4 conversionMatrix4x4 = Matrix4x4.identity;
        public Vector3 translationMm = Vector3.zero;
        public float inputToOutputLatencyMs;
    }

    [Serializable]
    public sealed class SystemStateMessage
    {
        public string type;
        public long timestampUnixMs;
        public string state;
        public bool streamingEnabled;
        public bool watchdogEnabled;
        public int clientCount;
        public int targetHz;
        public float effectiveHz;
        public float latencyP95Ms;
        public float watchdogReactionMs;
    }

    [Serializable]
    public sealed class AckMessage
    {
        public string type;
        public long timestampUnixMs;
        public string cmdId;
        public bool accepted;
        public string message;
    }

    [Serializable]
    public sealed class HeartbeatMessage
    {
        public string type;
        public long timestampUnixMs;
        public string source;
        public string sessionId;
        public long clientUnixMs;
    }
}
