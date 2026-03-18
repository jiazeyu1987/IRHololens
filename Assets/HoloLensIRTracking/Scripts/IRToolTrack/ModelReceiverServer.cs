// Enhanced server with heartbeats and dual control/data sockets
using System;
using System.Collections.Generic;
using UnityEngine;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Collections;
using System.Linq;
using System.Globalization;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using TMPro;

using UnityEngine.SceneManagement;
#if ENABLE_WINMD_SUPPORT && !UNITY_EDITOR
using Windows.Media.SpeechSynthesis;
using Windows.Media.Playback;
using Windows.Media.Core;
#endif

public class HololensCommand
{
    public string type { get; set; }
    public string action_id { get; set; }
    public string move_frame { get; set; }
    public bool log_enabled { get; set; }
    public string model_name { get; set; }
    public string child_name { get; set; }
    public float opacity { get; set; }
    public float colorR { get; set; }
    public float colorG { get; set; }
    public float colorB { get; set; }
    public float step_mm { get; set; }
    public string head_tool_id { get; set; }
    public bool include_mark { get; set; }
    public bool include_skin { get; set; }
    public bool include_brain { get; set; }
    public bool include_mask { get; set; }
    public bool? mock_enabled { get; set; }
    public bool? mock_seed_points { get; set; }
    public int icp_iterations { get; set; }
    public float icp_max_corr_mm { get; set; }
    public string target_name { get; set; }
    public float position_threshold_mm { get; set; }
    public float angle_threshold_deg { get; set; }
}

public class ModelVisualState
{
    public float r;
    public float g;
    public float b;
    public float a;
}

public class RegisterQualityState
{
    public bool ok;
    public string message;
    public int used_points;
    public float rms_error_m;
    public float max_error_m;
    public List<float> residuals_m;
    public long server_ms;
}

public class HeadTrackedChildPose
{
    public Transform transform;
    public Vector3 bind_position;
    public Quaternion bind_rotation;
    public string model_name;
    public string child_name;
}

public class IcpQualityState
{
    public bool ok;
    public string message;
    public int iterations;
    public int used_points;
    public float rms_error_m;
    public float max_error_m;
    public long server_ms;
    public bool used_mock_target;
}

public class TmsState
{
    public bool ready;
    public bool triggered;
    public string message;
    public string target_name;
    public float position_error_mm;
    public float angle_error_deg;
    public float position_threshold_mm;
    public float angle_threshold_deg;
    public long server_ms;
}

public class ParsedNamedPoint
{
    public string name;
    public Vector3 position_mm;
}

[Serializable]
public class RuntimeModelVisual
{
    public string name;
    public float r;
    public float g;
    public float b;
    public float a;
}

[Serializable]
public class RuntimeChildVisual
{
    public string model_name;
    public string child_name;
    public float r;
    public float g;
    public float b;
    public float a;
}

[Serializable]
public class RuntimeModelFile
{
    public string model_name;
    public string file_name;
    public string source_path;
    public string snapshot_name;
}

[Serializable]
public class RuntimeState
{
    public List<float[]> points = new();
    public float[] probe_offset = new float[] { 0f, 0f, 0f };
    public List<RuntimeModelVisual> model_visuals = new();
    public List<RuntimeChildVisual> child_visuals = new();
    public List<string> model_files = new();
    public List<RuntimeModelFile> model_file_entries = new();
    public long saved_ms = 0;
}

public class ModelReceiverServer : MonoBehaviour
{
    private const string ControlApiVersion = "Control API v2";
    private const float ProbeStepMeters = 0.001f;
    private const int MainThreadWarnDepth = 100;
    private const int MainThreadRejectDepth = 240;
    private const string RuntimeStateFileName = "runtime_state.json";
    private const string RuntimeStateModelsDirName = "runtime_state_models";

    public int port = 9000;
    public int controlPort = 9100;
    public int heartbeatPort = 9200;
    [Header("Legacy TCP Server (Deprecated)")]
    public bool enableLegacyTcpServer = false;
     
    private TcpListener listener;
    private TcpListener controlListener;
    private TcpListener heartbeatListener;

    private Thread listenerThread;
    private Thread controlThread;
    private Thread heartbeatThread;
    private List<string> skinChildNames = new();  // 存储 name.txt 中的名字
    private string persistentRootPath;
    private readonly object connectionLock = new();
    private readonly object modelInfoLock = new();
    private readonly object loadedModelsLock = new();
    private readonly object loadedModelPathLock = new();
    private readonly object modelVisualLock = new();
    private readonly object actionStateLock = new();
    private readonly object registerQualityLock = new();
    private readonly object icpQualityLock = new();
    private readonly object tmsStateLock = new();
    private readonly object probeStateLock = new();
    private readonly object requiredPointsLock = new();
    private readonly object pointCacheLock = new();
    private int controlReqSeq = 0;
    private int activeFileClientCount = 0;
    private int activeControlClientCount = 0;
    private volatile bool verboseControlLogs = true;
    private bool hasProbeStateCache = false;
    private Vector3 probeDisplayPosCache = Vector3.zero;
    private Vector3 probeRawPosCache = Vector3.zero;
    private Vector3 probeOffsetCache = Vector3.zero;
    private int requiredPointsCache = 0;
    private bool markLoadedCache = false;
    private int markChildCountCache = 0;
    private int uploadedMarkPointCountCache = 0;
    private bool uploadedMarkPointsLoadedCache = false;
    private int pointCountCache = 0;
    private List<Vector3> pointPosCache = new();
    int addedPointCount = 0;
    private Stack<GameObject> pointStack = new(); // 添加栈结构记录小球
    private GameObject skinModel;
    private Dictionary<string, GameObject> loadedModels = new();
    private Dictionary<string, string> loadedModelPathCache = new();
    private Dictionary<string, ModelVisualState> modelVisualCache = new();
    private Dictionary<string, ModelVisualState> pendingModelVisualRestore = new();
    private Dictionary<string, Dictionary<string, ModelVisualState>> pendingChildVisualRestore = new();
    private Dictionary<string, Dictionary<string, object>> actionStateCache = new();
    private RegisterQualityState registerQualityCache = new RegisterQualityState
    {
        ok = false,
        message = "not_ready",
        used_points = 0,
        rms_error_m = 0f,
        max_error_m = 0f,
        residuals_m = new List<float>(),
        server_ms = 0
    };
    private IcpQualityState icpQualityCache = new IcpQualityState
    {
        ok = false,
        message = "not_ready",
        iterations = 0,
        used_points = 0,
        rms_error_m = 0f,
        max_error_m = 0f,
        server_ms = 0,
        used_mock_target = false
    };
    private TmsState tmsStateCache = new TmsState
    {
        ready = false,
        triggered = false,
        message = "not_ready",
        target_name = "F3",
        position_error_mm = 0f,
        angle_error_deg = 0f,
        position_threshold_mm = 5f,
        angle_threshold_deg = 10f,
        server_ms = 0
    };
    private Dictionary<string, List<Dictionary<string, object>>> modelInfoCache = new();
    private List<TcpClient> heartbeatClients = new();
    private bool headReferenceBound = false;
    private bool headTrackingEnabled = false;
    private string headToolIdentifier = string.Empty;
    private string headToolObjectName = string.Empty;
    private Vector3 headReferencePosition = Vector3.zero;
    private Quaternion headReferenceRotation = Quaternion.identity;
    private List<HeadTrackedChildPose> headTrackedChildren = new();
    private List<string> headTrackedModelNames = new();
    private int headTrackingAppliedCount = 0;
    private long headReferenceServerMs = 0;
    private long headTrackingLastAppliedServerMs = 0;
    private bool mockModeEnabled = false;
    private float mockHeadMotionAmplitudeM = 0.003f;
    private float mockHeadYawAmplitudeDeg = 2.5f;
    private float mockHeadMotionHz = 0.2f;
    private float mockProbeNoiseAmplitudeM = 0.0007f;
    private float mockProbeStateUpdateIntervalSec = 0.2f;
    private float mockProbeStateLastUpdateSec = -999f;
    private float markPointRadiusMm = 3.0f;

    void Start()
    {
        Debug.Log("🚀 ModelReceiverServer.Start() called xxx");
        Debug.Log($"📘 {ControlApiVersion}");

        persistentRootPath = Application.persistentDataPath;
        UnityMainThreadDispatcher.Instance();
        // Disabled by request: do not auto-restore runtime state on startup.
        // LoadRuntimeStateIfExists();

        Debug.Log($"📂 Persistent data path: {persistentRootPath}");

        // Legacy server flow is disabled by default.
        // Unity now acts as MRRegister bridge client and should not listen as the primary server.
        if (enableLegacyTcpServer)
        {
            listenerThread = new Thread(ListenForConnection) { IsBackground = true };
            listenerThread.Start();
            Debug.Log($"🔌 File listener thread started on port {port}");

            controlThread = new Thread(ListenForControl) { IsBackground = true };
            controlThread.Start();
            Debug.Log($"🎮 Control listener thread started on port {controlPort}");

            heartbeatThread = new Thread(ListenForHeartbeat) { IsBackground = true };
            heartbeatThread.Start();
            Debug.Log($"💓 Heartbeat listener thread started on port {heartbeatPort}");
        }
        else
        {
            Debug.Log("⏭️ Legacy TCP server disabled. Use MRRegisterBridgeClient for active connection.");
        }

         string ip = GetLocalIPAddress();
        Debug.Log($"🌐 Local IP address: {ip}");

        GameObject IPMessage = GameObject.Find("IPMessage");
        var infoText = IPMessage?.GetComponent<TMP_Text>();
        if (infoText != null)
        {
            infoText.text = $"IP: {ip}";
        }

        EnsureBridgeAssetLoadReceiver();

        Debug.Log("✅ ModelReceiverServer initialized successfully!");
        Announce("启动成功");
    }

    void Update()
    {
        UpdateMockProbeStateRuntime();
        UpdateHeadTrackingRuntime();
    }

    void VerboseLog(string message)
    {
        if (verboseControlLogs)
        {
            Debug.Log(message);
        }
    }

    void VerboseWarn(string message)
    {
        if (verboseControlLogs)
        {
            Debug.LogWarning(message);
        }
    }

    void EnsureBridgeAssetLoadReceiver()
    {
        var receiver = FindObjectOfType<MRRegisterBridge.MRBridgeAssetLoadReceiver>();
        if (receiver == null)
        {
            receiver = gameObject.AddComponent<MRRegisterBridge.MRBridgeAssetLoadReceiver>();
            Debug.Log("🔧 Auto-added MRBridgeAssetLoadReceiver on ModelReceiverServer GameObject.");
        }

        if (receiver.modelReceiverServer == null)
        {
            receiver.modelReceiverServer = this;
        }

        if (receiver.bridgeClient == null)
        {
            receiver.bridgeClient = FindObjectOfType<MRRegisterBridge.MRRegisterBridgeClient>();
        }
    }

    void Announce(string text)
    {
#if ENABLE_WINMD_SUPPORT && !UNITY_EDITOR
        Speak(text);
        Debug.Log("🔊 Playing voice: " + text);
#else
        Debug.Log("🔈 [Voice disabled in Editor] " + text);
#endif
    }

    void ListenForConnection() 
    {
        listener = new TcpListener(IPAddress.Any, port);
        listener.Start();
        Debug.Log($"📡 File server listening on port {port}");
        while (true)
        {
            TcpClient client = listener.AcceptTcpClient();
            Debug.Log($"📨 New file connection from {client.Client.RemoteEndPoint}");
            ThreadPool.QueueUserWorkItem(HandleFileClient, client);
        }
    } 

    void HandleFileClient(object obj)
    {  
        TcpClient client = obj as TcpClient;
        Interlocked.Increment(ref activeFileClientCount);
        using (client)
        using (NetworkStream stream = client.GetStream())
        { 
            byte[] sizeBuffer = new byte[8];
            while (stream.CanRead && ReadExact(stream, sizeBuffer, 8))
            {
                if (BitConverter.IsLittleEndian) Array.Reverse(sizeBuffer);
                long fileSize = BitConverter.ToInt64(sizeBuffer, 0); 
                  
                byte[] nameLenBuffer = new byte[2];
                if (!ReadExact(stream, nameLenBuffer, 2)) break;
                ushort nameLength = (ushort)((nameLenBuffer[0] << 8) | nameLenBuffer[1]);

                byte[] nameBuffer = new byte[nameLength];
                if (!ReadExact(stream, nameBuffer, nameLength)) break;
                string fileName = SanitizeFileName(Encoding.UTF8.GetString(nameBuffer));
                string savePath = Path.Combine(persistentRootPath, fileName);

                Debug.Log($"📥 Receiving file: {fileName} ({fileSize} bytes)");

                using (FileStream fs = new(savePath, FileMode.Create))
                {
                    byte[] buffer = new byte[4096];
                    long total = 0;
                    while (total < fileSize)
                    {
                        int read = stream.Read(buffer, 0, (int)Math.Min(buffer.Length, fileSize - total));
                        if (read <= 0) break;
                        fs.Write(buffer, 0, read);
                        total += read;
                    }
                }

                Debug.Log($"✅ File saved: {savePath}");
                Announce("上传成功");

                if (fileName.EndsWith(".obj"))
                {
                    Debug.Log($"🎨 Loading OBJ model: {fileName}");
                    UnityMainThreadDispatcher.Instance().Enqueue(() => LoadAndShowModel(savePath, fileName));
                }
                else if (fileName.Equals("name.txt", StringComparison.OrdinalIgnoreCase))
                {
                    int nameCount = 0;
                    lock (skinChildNames)
                    {
                        skinChildNames.Clear();
                        skinChildNames.AddRange(File.ReadAllLines(savePath).Where(l => !string.IsNullOrWhiteSpace(l)).Select(l => l.Trim()));
                        nameCount = skinChildNames.Count;
                    }
                    Debug.Log("📃 name.txt loaded with " + nameCount + " names.");
                    // 文件到达顺序可能是 skin.obj 在前、name.txt 在后；name 到达后若 skin 已存在，立即重命名一次。
                    UnityMainThreadDispatcher.Instance().Enqueue(() =>
                    {
                        GameObject skinObj = null;
                        lock (loadedModelsLock)
                        {
                            loadedModels.TryGetValue("skin", out skinObj);
                        }
                        if (skinObj != null)
                        {
                            ApplySkinChildNamesIfAvailable(skinObj);
                            RefreshModelVisualCache("skin");
                            RebuildModelInfoCache("skin", skinObj);
                        }
                    });
                }
                else if (fileName.EndsWith(".csv", StringComparison.OrdinalIgnoreCase) ||
                         fileName.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                {
                    Debug.Log($"📍 Loading mark point data: {fileName}");
                    UnityMainThreadDispatcher.Instance().Enqueue(() => LoadMarkPointData(savePath, fileName));
                }
            }
        }
        Debug.Log("🔌 File client disconnected");
        Interlocked.Decrement(ref activeFileClientCount);
    }

    void ListenForControl()
    {
        controlListener = new TcpListener(IPAddress.Any, controlPort);
        controlListener.Start();

        while (true)
        {
            TcpClient client = controlListener.AcceptTcpClient();
            ThreadPool.QueueUserWorkItem(HandleControlClient, client);
        }
    }

    void HandleControlClient(object obj)
    {
        TcpClient client = obj as TcpClient;
        Interlocked.Increment(ref activeControlClientCount);
        try
        {
            string remote = client?.Client?.RemoteEndPoint?.ToString() ?? "unknown";
            VerboseLog($"🎮 Control client connected: {remote}, thread={Thread.CurrentThread.ManagedThreadId}");
            var utf8NoBom = new UTF8Encoding(false);
            using StreamReader reader = new(client.GetStream(), utf8NoBom);
            using StreamWriter writer = new(client.GetStream(), utf8NoBom) { AutoFlush = true };
            while (true)
            {
                string line = reader.ReadLine();
                if (string.IsNullOrEmpty(line)) break;

                string reqId = $"svr-{Interlocked.Increment(ref controlReqSeq)}";
                string actionId = reqId;
                try
                {
                    var rawObj = JObject.Parse(line);
                    var rawReqId = rawObj.Value<string>("req_id");
                    if (!string.IsNullOrWhiteSpace(rawReqId))
                    {
                        reqId = rawReqId;
                    }
                    var rawActionId = rawObj.Value<string>("action_id");
                    if (!string.IsNullOrWhiteSpace(rawActionId))
                    {
                        actionId = rawActionId;
                    }
                }
                catch
                {
                    // ignore parse here; formal parse below will produce parse_error response
                }

                VerboseLog($"📝 Control raw line [req_id={reqId}]: {line}");
                var cmdWatch = System.Diagnostics.Stopwatch.StartNew();

                {
                    HololensCommand command = null;
                    Dictionary<string, object> response = null;
                    try
                    {
                        command = JsonConvert.DeserializeObject<HololensCommand>(line);
                    }
                    catch (Exception ex)
                    {
                        response = new Dictionary<string, object>
                        {
                            ["ok"] = false,
                            ["type"] = "parse_error",
                            ["req_id"] = reqId,
                            ["action_id"] = actionId,
                            ["status"] = "failed",
                            ["error"] = "parse_error",
                            ["error_detail"] = ex.Message
                        };
                    }

                    if (response == null && (command == null || string.IsNullOrEmpty(command.type)))
                    {
                        response = new Dictionary<string, object>
                        {
                            ["ok"] = false,
                            ["type"] = "invalid_command",
                            ["req_id"] = reqId,
                            ["action_id"] = actionId,
                            ["status"] = "failed",
                            ["error"] = "command/type is null"
                        };
                    }

                    if (response != null)
                    {
                        if (!response.ContainsKey("server_ms"))
                        {
                            response["server_ms"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                        }
                        if (!response.ContainsKey("status"))
                        {
                            response["status"] = "failed";
                        }
                        if (!response.ContainsKey("error_code"))
                        {
                            response["error_code"] = ResolveErrorCode(response);
                        }
                        string invalidJson = JsonConvert.SerializeObject(response);
                        VerboseLog($"📤 Control response: {invalidJson}");
                        writer.WriteLine(invalidJson);
                        continue;
                    }

                    VerboseLog($"🎯 Control command parsed: {command.type}, req_id={reqId}");
                    response = new Dictionary<string, object>()
                    {
                        ["ok"] = true,
                        ["type"] = command.type,
                        ["req_id"] = reqId,
                        ["action_id"] = actionId
                    };
                    if (command.type == "update_opacity")
                    {
                        string modelName = command.model_name.ToLower();
                        string childName = command.child_name;
                        float opacity = command.opacity;

                        SetOpacity(modelName, childName, opacity);
                    }
                    else if (command.type == "update_color")
                    {
                        string modelName = command.model_name.ToLower();
                        string childName = command.child_name;
                        float r = command.colorR;
                        float g = command.colorG;
                        float b = command.colorB;

                        UnityMainThreadDispatcher.Instance().Enqueue(() =>
                        {
                            if (loadedModels.TryGetValue(modelName, out GameObject model))
                            {
                                Transform childTransform = model.transform.Find(childName);
                                if (childTransform != null)
                                {
                                    var renderer = childTransform.GetComponent<MeshRenderer>();
                                    if (renderer != null && renderer.material != null)
                                    {
                                        var color = renderer.material.color;
                                        color.r = r;
                                        color.g = g;
                                        color.b = b;
                                        renderer.material.color = color;

                                        Debug.Log($"🎨 Updated color of {modelName}/{childName} to RGB({r},{g},{b})");
                                    }
                                    else
                                    {
                                        Debug.LogWarning($"⚠️ Renderer or material missing on {modelName}/{childName}");
                                    }
                                }
                                else
                                {
                                    Debug.LogWarning($"⚠️ Child '{childName}' not found in model '{modelName}'");
                                }
                            }
                            else
                            {
                                Debug.LogWarning($"⚠️ Model '{modelName}' not found.");
                            }
                        });
                    }
                    else if (command.type == "add_point")
                    {
                        VerboseWarn("add point");
                        response = QueueAddPoint(actionId);
                    }
                    else if (command.type == "add_test_point")
                    {
                        VerboseWarn("🧪 add_test_point");
                        response = RunOnMainThreadSync(AddTestPointResponse);
                    }
                    else if (command.type == "remove_point")
                    {
                        VerboseWarn("remove point");
                        response = QueueRemovePoint(actionId);
                    }
                    else if (command.type == "get_points")
                    {
                        VerboseWarn("get_points");
                        response = GetPointsResponse();
                    }
                    else if (command.type == "get_required_points")
                    {
                        response = GetRequiredPointsResponse();
                    }
                    else if (command.type == "get_models")
                    {
                        response = GetModelsResponse();
                    }
                    else if (command.type == "get_model_children")
                    {
                        response = RunOnMainThreadSync(GetModelChildrenResponse);
                    }
                    else if (command.type == "get_register_quality")
                    {
                        response = GetRegisterQualityResponse();
                    }
                    else if (command.type == "get_action_status")
                    {
                        response = GetActionStatusResponse(command.action_id);
                    }
                    else if (command.type == "get_capabilities")
                    {
                        response = GetCapabilitiesResponse();
                    }
                    else if (command.type == "get_error_codes")
                    {
                        response = GetErrorCodesResponse();
                    }
                    else if (command.type == "get_health")
                    {
                        response = GetHealthResponse();
                    }
                    else if (command.type == "set_log_enabled")
                    {
                        response = SetLogEnabledResponse(command.log_enabled);
                    }
                    else if (command.type == "save_runtime_state")
                    {
                        response = RunOnMainThreadSync(SaveRuntimeStateResponse);
                    }
                    else if (command.type == "load_runtime_state")
                    {
                        response = RunOnMainThreadSync(LoadRuntimeStateResponse);
                    }
                    else if (command.type == "set_model_color")
                    {
                        response = QueueSetModelColor(command, actionId);
                    }
                    else if (command.type == "cycle_model_opacity")
                    {
                        response = QueueCycleModelOpacity(command, actionId);
                    }
                    else if (command.type == "set_child_color")
                    {
                        response = RunOnMainThreadSync(() => SetChildColorResponse(command));
                    }
                    else if (command.type == "cycle_child_opacity")
                    {
                        response = RunOnMainThreadSync(() => CycleChildOpacityResponse(command));
                    }
                    else if (command.type == "register")
                    {
                        VerboseWarn("register");
                        response = QueueRegister(actionId);
                    }
                    else if (command.type == "icp_refine")
                    {
                        response = QueueIcpRefine(actionId, command);
                    }
                    else if (command.type == "get_icp_quality")
                    {
                        response = GetIcpQualityResponse();
                    }
                    else if (command.type == "bind_head_reference" || command.type == "bind_headband_reference")
                    {
                        response = RunOnMainThreadSync(() => BindHeadReferenceResponse(command));
                    }
                    else if (command.type == "start_head_tracking")
                    {
                        response = RunOnMainThreadSync(() => StartHeadTrackingResponse(command));
                    }
                    else if (command.type == "stop_head_tracking")
                    {
                        response = RunOnMainThreadSync(StopHeadTrackingResponse);
                    }
                    else if (command.type == "get_head_tracking_state")
                    {
                        response = RunOnMainThreadSync(GetHeadTrackingStateResponse);
                    }
                    else if (command.type == "move_probe_up")
                    {
                        float stepM = ResolveStepMeters(command);
                        response = QueueProbeMove(new Vector3(0f, stepM, 0f), command.type, actionId, stepM, command.move_frame);
                    }
                    else if (command.type == "move_probe_down")
                    {
                        float stepM = ResolveStepMeters(command);
                        response = QueueProbeMove(new Vector3(0f, -stepM, 0f), command.type, actionId, stepM, command.move_frame);
                    }
                    else if (command.type == "move_probe_left")
                    {
                        float stepM = ResolveStepMeters(command);
                        response = QueueProbeMove(new Vector3(-stepM, 0f, 0f), command.type, actionId, stepM, command.move_frame);
                    }
                    else if (command.type == "move_probe_right")
                    {
                        float stepM = ResolveStepMeters(command);
                        response = QueueProbeMove(new Vector3(stepM, 0f, 0f), command.type, actionId, stepM, command.move_frame);
                    }
                    else if (command.type == "get_probe_state")
                    {
                        response = GetProbeStateResponse();
                    }
                    else if (command.type == "reset_probe_offset")
                    {
                        response = RunOnMainThreadSync(ResetProbeOffsetResponse);
                    }
                    else if (command.type == "tms_treat")
                    {
                        response = RunOnMainThreadSync(() => TmsTreatResponse(command));
                    }
                    else if (command.type == "get_tms_state")
                    {
                        response = GetTmsStateResponse();
                    }
                    else if (command.type == "set_mock_mode")
                    {
                        response = RunOnMainThreadSync(() => SetMockModeResponse(command));
                    }
                    else if (command.type == "run_mock_flow")
                    {
                        response = RunOnMainThreadSync(() => RunMockFlowResponse(command));
                    }
                    else if (command.type == "close" || command.type == "quit")
                    {
                        VerboseWarn("close app");
                        UnityMainThreadDispatcher.Instance().Enqueue(() =>
                        {
                            Debug.Log("🛑 Received remote close command, quitting app.");
                            Application.Quit();
                        });
                    }
                    else
                    {
                        VerboseWarn($"⚠️ Unknown command type: {command.type}");
                        response["ok"] = false;
                        response["error"] = "unknown_command";
                    }

                    response["req_id"] = reqId;
                    response["action_id"] = actionId;
                    response["server_ms"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                    if (!response.ContainsKey("status"))
                    {
                        bool okResp = response.TryGetValue("ok", out var okObj) && Convert.ToBoolean(okObj);
                        response["status"] = okResp ? "done" : "failed";
                    }
                    if (!response.ContainsKey("error_code"))
                    {
                        response["error_code"] = ResolveErrorCode(response);
                    }
                    string responseJson = JsonConvert.SerializeObject(response);
                    VerboseLog($"📤 Control response [req_id={reqId}]: {responseJson}");
                    writer.WriteLine(responseJson);
                    cmdWatch.Stop();
                    VerboseLog($"⏱️ Control command done: {command.type}, req_id={reqId}, elapsed={cmdWatch.ElapsedMilliseconds}ms");
                    continue;
                }
            }
            VerboseLog($"🎮 Control client disconnected: {remote}");
        }
        catch (ThreadAbortException)
        {
            Debug.LogWarning("ℹ️ Control listener thread aborted");
        }
        catch (IOException ioEx) when (ioEx.InnerException is ThreadAbortException)
        {
            Debug.LogWarning("ℹ️ Control client IO aborted by thread shutdown");
        }
        catch (IOException ioEx)
        {
            Debug.LogWarning("ℹ️ Control client disconnected with IO exception: " + ioEx.Message);
        }
        catch (ObjectDisposedException)
        {
            Debug.LogWarning("ℹ️ Control listener disposed");
        }
        catch (Exception ex)
        {
            Debug.LogError("❌ Error in control listener: " + ex);
        }
        finally
        {
            client.Close();
            Interlocked.Decrement(ref activeControlClientCount);
        }
    }

    void HandleRegister()
    {
        try
        {
            if (!loadedModels.TryGetValue("skin", out GameObject skinModel))
            {
                Debug.LogError("❌ register 失败: skin 模型未加载");
                SetRegisterQualityFailed("skin_not_loaded");
                return;
            }

            if (skinModel == null)
            {
                Debug.LogError("❌ register 失败: skin GameObject 为 null");
                SetRegisterQualityFailed("skin_null");
                return;
            }

            int requiredCount = GetRequiredPointCount();
            if (requiredCount == 0)
            {
                Debug.LogError("❌ register 失败: 未找到可用的 mark 控制点（required=0）");
                SetRegisterQualityFailed("required_points_zero");
                return;
            }

            if (requiredCount < 3)
            {
                Debug.LogError($"❌ register 失败: 所需点数不足 3（required={requiredCount}），无法解刚体变换");
                SetRegisterQualityFailed("required_points_lt_3");
                return;
            }

            if (pointStack.Count < requiredCount)
            {
                Debug.LogWarning($"⚠️ register 跳过: 当前添加的小球数量为 {pointStack.Count}，不足所需 {requiredCount} 个");
                SetRegisterQualityFailed("insufficient_target_points");
                return;
            }

            if (!TryCollectSourcePointsForRegister(requiredCount, out Vector3[] sourcePoints, out string sourceModelName, out string sourceErr))
            {
                Debug.LogError($"❌ register 失败: source point invalid, err={sourceErr}");
                SetRegisterQualityFailed(sourceErr ?? "source_points_invalid");
                return;
            }
            for (int i = 0; i < requiredCount; i++)
            {
                Debug.Log($"📌 source[{sourceModelName}] 点{i + 1}: {sourcePoints[i]}");
            }

            var latestN = pointStack.Reverse().Take(requiredCount).Reverse().ToArray();
            if (latestN.Any(go => go == null))
            {
                Debug.LogError("❌ register 失败: 目标点中存在已销毁对象，请先同步/重建点");
                SetRegisterQualityFailed("target_point_destroyed");
                return;
            }
            Vector3[] targetPoints = latestN.Select(obj => obj.transform.position).ToArray();
            for (int i = 0; i < requiredCount; i++)
            {
                if (!IsFinite(targetPoints[i]))
                {
                    Debug.LogError($"❌ register 失败: 目标点坐标非法, index={i}, pos={targetPoints[i]}");
                    SetRegisterQualityFailed("invalid_target_point");
                    return;
                }
                Debug.Log($"🎯 目标点{i + 1}: {targetPoints[i]}");
            }

            if (!TryComputeRigidTransformKabsch(sourcePoints, targetPoints, out Matrix4x4 transformMatrix, out string regErr))
            {
                Debug.LogError($"❌ register 失败: {regErr}");
                SetRegisterQualityFailed(regErr);
                return;
            }

            float sumSq = 0f;
            float maxErr = 0f;
            var residuals = new List<float>(requiredCount);
            for (int i = 0; i < requiredCount; i++)
            {
                Vector3 pred = transformMatrix.MultiplyPoint3x4(sourcePoints[i]);
                float err = Vector3.Distance(pred, targetPoints[i]);
                residuals.Add(err);
                sumSq += err * err;
                if (err > maxErr) maxErr = err;
                Debug.Log($"📏 residual[{i + 1}]={err:F6}m, pred={pred}, target={targetPoints[i]}");
            }
            float rms = Mathf.Sqrt(sumSq / Mathf.Max(requiredCount, 1));

            int appliedModels = ApplyTransformToRegistrationModels(transformMatrix);
            if (appliedModels <= 0)
            {
                SetRegisterQualityFailed("no_registration_models_applied");
                Debug.LogError("❌ register 失败: 没有可应用变换的模型");
                return;
            }

            SetRegisterQualitySuccess(requiredCount, rms, maxErr, residuals);
            Debug.Log($"✅ 配准完成：刚体变换已应用到 {appliedModels} 个模型, used_points={requiredCount}");
            Debug.Log($"📏 配准误差: rms={rms:F6}m, max={maxErr:F6}m");
            Announce("配准成功");
        }
        catch (Exception ex)
        {
            Debug.LogError($"❌ register 异常: {ex}");
            SetRegisterQualityFailed("register_exception");
        }
    }

    bool TryCollectSourcePointsForRegister(int requiredCount, out Vector3[] sourcePoints, out string sourceModelName, out string error)
    {
        sourcePoints = null;
        sourceModelName = string.Empty;
        error = null;

        string[] sourceCandidates = new[] { "mark_points", "mark", "marker" };
        List<KeyValuePair<string, GameObject>> snapshot;
        lock (loadedModelsLock)
        {
            snapshot = loadedModels.ToList();
        }

        foreach (var candidate in sourceCandidates)
        {
            var kv = snapshot.FirstOrDefault(x => string.Equals(x.Key, candidate, StringComparison.OrdinalIgnoreCase));
            if (kv.Value == null)
            {
                continue;
            }
            var rendererChildren = kv.Value.transform
                .Cast<Transform>()
                .Where(t => t != null && t.GetComponent<Renderer>() != null)
                .ToList();
            if (rendererChildren.Count < requiredCount)
            {
                continue;
            }

            var pts = new Vector3[requiredCount];
            for (int i = 0; i < requiredCount; i++)
            {
                var renderer = rendererChildren[i].GetComponent<Renderer>();
                Vector3 center = renderer != null ? renderer.bounds.center : rendererChildren[i].position;
                if (!IsFinite(center))
                {
                    error = "invalid_source_point";
                    return false;
                }
                pts[i] = center;
            }
            sourcePoints = pts;
            sourceModelName = candidate;
            return true;
        }

        error = "source_mark_points_not_found";
        return false;
    }

    int ApplyTransformToRegistrationModels(Matrix4x4 transformMatrix)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "mark","marker","mark_points","skin","brain","brainmodel","mask","brainmask","brain_mask"
        };

        List<KeyValuePair<string, GameObject>> snapshot;
        lock (loadedModelsLock)
        {
            snapshot = loadedModels.ToList();
        }

        int applied = 0;
        var touched = new HashSet<GameObject>();
        foreach (var kv in snapshot)
        {
            if (!names.Contains(kv.Key) || kv.Value == null)
            {
                continue;
            }
            if (!touched.Add(kv.Value))
            {
                continue;
            }
            int moved = ApplyTransformToModelRenderers(kv.Value, transformMatrix);
            if (moved > 0)
            {
                applied++;
                Debug.Log($"🔁 Applied registration transform to model={kv.Key}, moved_nodes={moved}");
            }
        }
        return applied;
    }

    int ApplyTransformToModelRenderers(GameObject model, Matrix4x4 transformMatrix)
    {
        if (model == null)
        {
            return 0;
        }

        int moved = 0;
        foreach (var tr in model.GetComponentsInChildren<Transform>(true))
        {
            if (tr == null)
            {
                continue;
            }
            if (tr != model.transform && tr.GetComponent<Renderer>() == null)
            {
                continue;
            }
            Vector3 oldPos = tr.position;
            Vector3 newPos = transformMatrix.MultiplyPoint3x4(oldPos);
            if (!IsFinite(newPos))
            {
                continue;
            }
            tr.position = newPos;
            moved++;
        }

        if (moved <= 0)
        {
            Vector3 newPos = transformMatrix.MultiplyPoint3x4(model.transform.position);
            if (IsFinite(newPos))
            {
                model.transform.position = newPos;
                moved = 1;
            }
        }
        return moved;
    }

    string ResolveHeadToolPreference(HololensCommand command)
    {
        if (command == null)
        {
            return string.Empty;
        }
        string id = (command.head_tool_id ?? string.Empty).Trim();
        if (!string.IsNullOrWhiteSpace(id))
        {
            return id;
        }
        return (command.model_name ?? string.Empty).Trim();
    }

    IRToolTrack.IRToolController FindHeadToolController(string preferred)
    {
        var tools = FindObjectsOfType<IRToolTrack.IRToolController>();
        if (tools == null || tools.Length == 0)
        {
            return null;
        }

        if (!string.IsNullOrWhiteSpace(preferred))
        {
            foreach (var t in tools)
            {
                if (t == null) continue;
                if (string.Equals(t.identifier ?? string.Empty, preferred, StringComparison.OrdinalIgnoreCase))
                {
                    return t;
                }
                if (string.Equals(t.gameObject.name ?? string.Empty, preferred, StringComparison.OrdinalIgnoreCase))
                {
                    return t;
                }
            }
        }

        foreach (var t in tools)
        {
            if (t == null) continue;
            string id = (t.identifier ?? string.Empty).ToLowerInvariant();
            string goName = (t.gameObject != null ? t.gameObject.name : string.Empty).ToLowerInvariant();
            if (id.Contains("head") || id.Contains("band") || goName.Contains("head") || goName.Contains("band"))
            {
                return t;
            }
        }

        if (tools.Length == 1)
        {
            return tools[0];
        }
        return null;
    }

    HashSet<string> BuildHeadTrackedModelNameSet(HololensCommand command)
    {
        bool explicitFlags = command != null && (command.include_mark || command.include_skin || command.include_brain || command.include_mask);
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void AddMark()
        {
            names.Add("mark");
            names.Add("marker");
        }

        void AddSkin()
        {
            names.Add("skin");
        }

        void AddBrain()
        {
            names.Add("brain");
            names.Add("brainmodel");
        }

        void AddMask()
        {
            names.Add("mask");
            names.Add("brainmask");
            names.Add("brain_mask");
        }

        if (!explicitFlags)
        {
            AddMark();
            AddSkin();
            AddBrain();
            AddMask();
            return names;
        }

        if (command.include_mark) AddMark();
        if (command.include_skin) AddSkin();
        if (command.include_brain) AddBrain();
        if (command.include_mask) AddMask();
        return names;
    }

    List<HeadTrackedChildPose> CaptureHeadTrackedChildren(HashSet<string> modelNames, out List<string> capturedModelNames)
    {
        capturedModelNames = new List<string>();
        var poses = new List<HeadTrackedChildPose>();

        List<KeyValuePair<string, GameObject>> snapshot;
        lock (loadedModelsLock)
        {
            snapshot = loadedModels.ToList();
        }

        foreach (var kv in snapshot)
        {
            string modelName = (kv.Key ?? string.Empty).Trim().ToLowerInvariant();
            if (string.IsNullOrWhiteSpace(modelName) || !modelNames.Contains(modelName))
            {
                continue;
            }
            GameObject model = kv.Value;
            if (model == null)
            {
                continue;
            }

            int added = 0;
            var allTransforms = model.GetComponentsInChildren<Transform>(true);
            foreach (var tr in allTransforms)
            {
                if (tr == null || tr == model.transform)
                {
                    continue;
                }
                if (tr.GetComponent<Renderer>() == null)
                {
                    continue;
                }
                poses.Add(new HeadTrackedChildPose
                {
                    transform = tr,
                    bind_position = tr.position,
                    bind_rotation = tr.rotation,
                    model_name = modelName,
                    child_name = tr.name ?? string.Empty,
                });
                added++;
            }

            if (added == 0)
            {
                poses.Add(new HeadTrackedChildPose
                {
                    transform = model.transform,
                    bind_position = model.transform.position,
                    bind_rotation = model.transform.rotation,
                    model_name = modelName,
                    child_name = "__root__",
                });
            }

            capturedModelNames.Add(modelName);
        }

        capturedModelNames = capturedModelNames.Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x => x).ToList();
        return poses;
    }

    Dictionary<string, object> BindHeadReferenceResponse(HololensCommand command)
    {
        string preferred = ResolveHeadToolPreference(command);
        var controller = FindHeadToolController(preferred);
        if (controller == null && !mockModeEnabled)
        {
            return new Dictionary<string, object>
            {
                ["ok"] = false,
                ["type"] = "bind_head_reference_ack",
                ["status"] = "failed",
                ["error"] = "head_tool_not_found",
                ["preferred"] = preferred
            };
        }

        var modelNames = BuildHeadTrackedModelNameSet(command);
        var poses = CaptureHeadTrackedChildren(modelNames, out var capturedModelNames);
        if (poses.Count <= 0)
        {
            return new Dictionary<string, object>
            {
                ["ok"] = false,
                ["type"] = "bind_head_reference_ack",
                ["status"] = "failed",
                ["error"] = "head_tracking_models_not_found"
            };
        }

        if (controller != null)
        {
            headToolIdentifier = !string.IsNullOrWhiteSpace(controller.identifier) ? controller.identifier : controller.gameObject.name;
            headToolObjectName = controller.gameObject != null ? controller.gameObject.name : string.Empty;
            headReferencePosition = controller.transform.position;
            headReferenceRotation = controller.transform.rotation;
        }
        else
        {
            headToolIdentifier = "mock_head_tool";
            headToolObjectName = "mock_head_tool";
            Transform anchor = Camera.main != null ? Camera.main.transform : transform;
            headReferencePosition = anchor.position;
            headReferenceRotation = anchor.rotation;
        }
        headTrackedChildren = poses;
        headTrackedModelNames = capturedModelNames;
        headReferenceBound = true;
        headTrackingAppliedCount = 0;
        headReferenceServerMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        headTrackingLastAppliedServerMs = headReferenceServerMs;

        bool tracking = controller != null && controller.isTracking;
        bool stableTracking = controller != null && controller.StableTracking;
        if (mockModeEnabled && controller == null)
        {
            tracking = true;
            stableTracking = true;
        }

        return new Dictionary<string, object>
        {
            ["ok"] = true,
            ["type"] = "bind_head_reference_ack",
            ["status"] = "done",
            ["head_reference_bound"] = true,
            ["head_tracking_enabled"] = headTrackingEnabled,
            ["head_tool_identifier"] = headToolIdentifier,
            ["head_tool_object"] = headToolObjectName,
            ["head_tool_tracking"] = tracking,
            ["head_tool_stable_tracking"] = stableTracking,
            ["reference_x"] = headReferencePosition.x,
            ["reference_y"] = headReferencePosition.y,
            ["reference_z"] = headReferencePosition.z,
            ["tracked_models"] = headTrackedModelNames,
            ["tracked_child_count"] = headTrackedChildren.Count
        };
    }

    Dictionary<string, object> StartHeadTrackingResponse(HololensCommand command)
    {
        string preferred = ResolveHeadToolPreference(command);
        bool needRebind = !headReferenceBound;
        if (!string.IsNullOrWhiteSpace(preferred))
        {
            bool sameTool = string.Equals(preferred, headToolIdentifier, StringComparison.OrdinalIgnoreCase)
                         || string.Equals(preferred, headToolObjectName, StringComparison.OrdinalIgnoreCase);
            if (!sameTool)
            {
                needRebind = true;
            }
        }

        if (needRebind)
        {
            var bindResp = BindHeadReferenceResponse(command);
            bool bindOk = bindResp.TryGetValue("ok", out var bindOkObj) && Convert.ToBoolean(bindOkObj);
            if (!bindOk)
            {
                return new Dictionary<string, object>
                {
                    ["ok"] = false,
                    ["type"] = "start_head_tracking_ack",
                    ["status"] = "failed",
                    ["error"] = bindResp.TryGetValue("error", out var e) ? e : "head_reference_bind_failed"
                };
            }
        }

        if (!headReferenceBound || headTrackedChildren == null || headTrackedChildren.Count == 0)
        {
            return new Dictionary<string, object>
            {
                ["ok"] = false,
                ["type"] = "start_head_tracking_ack",
                ["status"] = "failed",
                ["error"] = "head_reference_not_bound"
            };
        }

        headTrackingEnabled = true;
        return new Dictionary<string, object>
        {
            ["ok"] = true,
            ["type"] = "start_head_tracking_ack",
            ["status"] = "done",
            ["head_reference_bound"] = headReferenceBound,
            ["head_tracking_enabled"] = headTrackingEnabled,
            ["head_tool_identifier"] = headToolIdentifier,
            ["tracked_models"] = headTrackedModelNames,
            ["tracked_child_count"] = headTrackedChildren.Count
        };
    }

    Dictionary<string, object> StopHeadTrackingResponse()
    {
        headTrackingEnabled = false;
        return new Dictionary<string, object>
        {
            ["ok"] = true,
            ["type"] = "stop_head_tracking_ack",
            ["status"] = "done",
            ["head_reference_bound"] = headReferenceBound,
            ["head_tracking_enabled"] = headTrackingEnabled,
            ["head_tool_identifier"] = headToolIdentifier,
            ["tracked_child_count"] = headTrackedChildren != null ? headTrackedChildren.Count : 0
        };
    }

    Dictionary<string, object> GetHeadTrackingStateResponse()
    {
        var controller = FindHeadToolController(headToolIdentifier);
        bool mockTracking = mockModeEnabled && headTrackingEnabled && headReferenceBound;
        bool headToolTracking = mockTracking || (controller != null && controller.isTracking);
        bool headToolStableTracking = mockTracking || (controller != null && controller.StableTracking);
        int aliveChildren = 0;
        if (headTrackedChildren != null)
        {
            foreach (var p in headTrackedChildren)
            {
                if (p != null && p.transform != null)
                {
                    aliveChildren++;
                }
            }
        }

        return new Dictionary<string, object>
        {
            ["ok"] = true,
            ["type"] = "get_head_tracking_state_ack",
            ["head_reference_bound"] = headReferenceBound,
            ["head_tracking_enabled"] = headTrackingEnabled,
            ["head_tool_identifier"] = headToolIdentifier,
            ["head_tool_object"] = headToolObjectName,
            ["head_tool_found"] = controller != null || mockTracking,
            ["head_tool_tracking"] = headToolTracking,
            ["head_tool_stable_tracking"] = headToolStableTracking,
            ["tracked_models"] = headTrackedModelNames,
            ["tracked_child_count"] = headTrackedChildren != null ? headTrackedChildren.Count : 0,
            ["tracked_child_alive_count"] = aliveChildren,
            ["applied_update_count"] = headTrackingAppliedCount,
            ["reference_server_ms"] = headReferenceServerMs,
            ["last_applied_server_ms"] = headTrackingLastAppliedServerMs
        };
    }

    void UpdateHeadTrackingRuntime()
    {
        if (!headTrackingEnabled || !headReferenceBound)
        {
            return;
        }

        if (headTrackedChildren == null || headTrackedChildren.Count == 0)
        {
            return;
        }

        var controller = FindHeadToolController(headToolIdentifier);
        bool useMockPose = false;
        Vector3 currentHeadPos;
        Quaternion currentHeadRot;
        if (controller != null && controller.StableTracking)
        {
            currentHeadPos = controller.transform.position;
            currentHeadRot = controller.transform.rotation;
        }
        else if (mockModeEnabled)
        {
            float t = Time.time * Mathf.Max(0.01f, mockHeadMotionHz) * Mathf.PI * 2f;
            Vector3 localOffset = new Vector3(
                Mathf.Sin(t) * mockHeadMotionAmplitudeM,
                Mathf.Sin(t * 0.55f + 0.3f) * (mockHeadMotionAmplitudeM * 0.45f),
                Mathf.Cos(t * 0.7f + 0.1f) * (mockHeadMotionAmplitudeM * 0.25f)
            );
            currentHeadPos = headReferencePosition + headReferenceRotation * localOffset;
            Quaternion wobble = Quaternion.Euler(0f, Mathf.Sin(t) * mockHeadYawAmplitudeDeg, 0f);
            currentHeadRot = wobble * headReferenceRotation;
            useMockPose = true;
        }
        else
        {
            return;
        }

        Quaternion deltaRot = currentHeadRot * Quaternion.Inverse(headReferenceRotation);
        if (!IsFinite(deltaRot))
        {
            return;
        }
        if (!IsFinite(currentHeadPos))
        {
            return;
        }

        int applied = 0;
        foreach (var pose in headTrackedChildren)
        {
            if (pose == null || pose.transform == null)
            {
                continue;
            }
            Vector3 rel = pose.bind_position - headReferencePosition;
            Vector3 newPos = currentHeadPos + deltaRot * rel;
            Quaternion newRot = deltaRot * pose.bind_rotation;
            if (!IsFinite(newPos) || !IsFinite(newRot))
            {
                continue;
            }
            pose.transform.position = newPos;
            pose.transform.rotation = newRot;
            applied++;
        }

        if (applied > 0)
        {
            headTrackingAppliedCount++;
            headTrackingLastAppliedServerMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            if (useMockPose)
            {
                headToolIdentifier = string.IsNullOrWhiteSpace(headToolIdentifier) ? "mock_head_tool" : headToolIdentifier;
            }
        }
    }

    void AddTestPointsFromFixedCoords()
    {
        // 如果已有 4 个测试点，先全部删除
        while (pointStack.Count > 0)
        {
            GameObject obj = pointStack.Pop();
            Destroy(obj);
        }
        addedPointCount = 0;

        // 固定的 mark 中心坐标
        List<Vector3> fixedCenters = new List<Vector3>
    {
        new Vector3(-0.04f, -0.06f, 1.39f),  // grp1
        new Vector3(-0.01f, -0.06f, 1.39f),  // grp140
        new Vector3( 0.00f, -0.09f, 1.40f),  // grp273
        new Vector3(-0.06f, -0.09f, 1.42f),  // grp413
    };

        for (int i = 0; i < fixedCenters.Count; i++)
        {
            Vector3 basePos = fixedCenters[i] + new Vector3(0.1f, 0, 0); // 先平移100mm到X正方向

            // 添加 ±50mm (0.05m) 的随机扰动
            Vector3 noise = new Vector3(
                UnityEngine.Random.Range(-0.001f, 0.001f),
                UnityEngine.Random.Range(-0.001f, 0.001f),
                UnityEngine.Random.Range(-0.001f, 0.001f)
            );

            Vector3 finalPos = basePos + noise;

            GameObject sphere = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            sphere.transform.position = finalPos;
            sphere.transform.localScale = Vector3.one * 0.01f;

            Renderer renderer = sphere.GetComponent<Renderer>();
            if (renderer != null)
            {
                renderer.material.color = Color.cyan;
            }

            sphere.name = $"TestMark{i + 1}";
            pointStack.Push(sphere);
            addedPointCount++;

            Debug.Log($"🧪 添加扰动测试球 {sphere.name} 于位置: {finalPos}");
        }

        RefreshPointCacheFromStack();
        UpdateInfoMessage();
    }

    Dictionary<string, object> AddTestPointResponse()
    {
        AddTestPointsFromFixedCoords();
        return new Dictionary<string, object>
        {
            ["ok"] = true,
            ["type"] = "add_test_point_ack",
            ["status"] = "done",
            ["point_count"] = addedPointCount
        };
    }

    public bool IsMockModeEnabled()
    {
        return mockModeEnabled;
    }

    public void ToggleMockModeFromUI()
    {
        SetMockModeInternal(!mockModeEnabled, false);
    }

    public void RunMockFlowFromUI()
    {
        SetMockModeInternal(true, true);
    }

    public void SeedMockPointsFromUI()
    {
        AddTestPointsFromFixedCoords();
    }

    Dictionary<string, object> SetMockModeResponse(HololensCommand command)
    {
        bool enabled = command != null && command.mock_enabled.HasValue
            ? command.mock_enabled.Value
            : !mockModeEnabled;
        bool seedPoints = command != null && command.mock_seed_points.HasValue && command.mock_seed_points.Value;
        SetMockModeInternal(enabled, seedPoints);
        return new Dictionary<string, object>
        {
            ["ok"] = true,
            ["type"] = "set_mock_mode_ack",
            ["status"] = "done",
            ["mock_mode_enabled"] = mockModeEnabled,
            ["point_count"] = addedPointCount
        };
    }

    Dictionary<string, object> RunMockFlowResponse(HololensCommand command)
    {
        bool seedPoints = !(command != null && command.mock_seed_points.HasValue && !command.mock_seed_points.Value);
        SetMockModeInternal(true, seedPoints);
        return new Dictionary<string, object>
        {
            ["ok"] = true,
            ["type"] = "run_mock_flow_ack",
            ["status"] = "done",
            ["mock_mode_enabled"] = mockModeEnabled,
            ["point_count"] = addedPointCount
        };
    }

    void SetMockModeInternal(bool enabled, bool seedPoints)
    {
        mockModeEnabled = enabled;
        if (enabled)
        {
            mockProbeStateLastUpdateSec = -999f;
            UpdateMockProbeStateRuntime();
            if (seedPoints)
            {
                AddTestPointsFromFixedCoords();
            }
        }
        Debug.Log($"🧪 mock mode set: enabled={mockModeEnabled}, seed_points={seedPoints}");
    }

    bool TryGetProbeReferencePosition(out Vector3 position)
    {
        GameObject cube = GameObject.Find("V2/Cube");
        if (cube != null)
        {
            position = cube.transform.position;
            return true;
        }

        Camera cam = Camera.main;
        if (cam != null)
        {
            position = cam.transform.position + cam.transform.forward * 0.45f;
            return true;
        }

        position = Vector3.zero;
        return false;
    }

    void UpdateMockProbeStateRuntime()
    {
        if (!mockModeEnabled)
        {
            return;
        }

        float now = Time.time;
        if (now - mockProbeStateLastUpdateSec < mockProbeStateUpdateIntervalSec)
        {
            return;
        }

        if (!TryGetProbeReferencePosition(out Vector3 raw))
        {
            return;
        }

        float t = now;
        Vector3 noise = new Vector3(
            Mathf.Sin(t * 1.7f),
            Mathf.Sin(t * 1.2f + 0.8f),
            Mathf.Cos(t * 1.5f + 1.3f)
        ) * mockProbeNoiseAmplitudeM;

        Vector3 display = raw + noise;
        UpdateProbeStateCache(raw, display, noise, "mock_runtime");
        mockProbeStateLastUpdateSec = now;
    }

    public void SetOpacity(string modelName,string childName,float opacity) {
        UnityMainThreadDispatcher.Instance().Enqueue(() =>
        {
            if (loadedModels.TryGetValue(modelName, out GameObject model))
            {
                Transform childTransform = model.transform.Find(childName);
                if (childTransform != null)
                {
                    var renderer = childTransform.GetComponent<MeshRenderer>();
                    if (renderer != null && renderer.material != null)
                    {
                        if (opacity < 1.0f)
                        {
                            SetMaterialTransparent(renderer.material, opacity);
                        }
                        else
                        {
                            SetMaterialOpaque(renderer.material); // 🔁 恢复为完全不透明
                                                                  // 只设置为不透明颜色，但不设置透明渲染模式
                            var color = renderer.material.color;
                            color.a = 1.0f;
                            renderer.material.color = color; 
                        }

                    }
                    else
                    {
                        Debug.LogWarning($"⚠️ Renderer or material missing on {modelName}/{childName}");
                    }
                }
                else
                {
                    Debug.LogWarning($"⚠️ Child '{childName}' not found in model '{modelName}'");
                }
            }
            else
            {
                Debug.LogWarning($"⚠️ Model '{modelName}' not found.");
            }
        });
    }

    void UpdateInfoMessage()
    {
        GameObject infoMessage = GameObject.Find("InfoMessage");
        var infoText = infoMessage?.GetComponent<TMP_Text>();
        if (infoText != null)
        {
            infoText.text = $"Point Number :{addedPointCount}";
        }
    }

    Dictionary<string, object> RunOnMainThreadSync(Func<Dictionary<string, object>> action, int timeoutMs = 15000)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        VerboseLog($"🧵 RunOnMainThreadSync enqueue, timeout={timeoutMs}ms, callerThread={Thread.CurrentThread.ManagedThreadId}");
        var done = new ManualResetEvent(false);
        Dictionary<string, object> result = null;
        bool canceled = false;

        bool enqueued = UnityMainThreadDispatcher.Instance().TryEnqueue(() =>
        {
            if (canceled)
            {
                return;
            }
            try
            {
                VerboseLog($"🧵 RunOnMainThreadSync execute on main thread, frame={Time.frameCount}");
                result = action();
            }
            catch (Exception ex)
            {
                result = new Dictionary<string, object>
                {
                    ["ok"] = false,
                    ["error"] = ex.Message
                };
            }
            finally
            {
                done.Set();
            }
        });
        if (!enqueued)
        {
            return new Dictionary<string, object>
            {
                ["ok"] = false,
                ["status"] = "failed",
                ["error"] = "main_thread_queue_overflow",
                ["error_code"] = "E_MAIN_THREAD_QUEUE_OVERFLOW"
            };
        }

        if (!done.WaitOne(timeoutMs))
        {
            canceled = true;
            Debug.LogError($"❌ RunOnMainThreadSync timeout after {timeoutMs}ms");
            return new Dictionary<string, object>
            {
                ["ok"] = false,
                ["error"] = "main_thread_timeout"
            };
        }

        watch.Stop();
        VerboseLog($"🧵 RunOnMainThreadSync finished, elapsed={watch.ElapsedMilliseconds}ms");
        return result ?? new Dictionary<string, object> { ["ok"] = false, ["error"] = "null_result" };
    }

    void UpsertActionState(string actionId, string status, bool ok, string type, string error = null, Dictionary<string, object> extra = null)
    {
        if (string.IsNullOrWhiteSpace(actionId))
        {
            return;
        }
        var map = new Dictionary<string, object>
        {
            ["ok"] = ok,
            ["status"] = status,
            ["type"] = type,
            ["action_id"] = actionId,
            ["updated_ms"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
        };
        if (!string.IsNullOrWhiteSpace(error))
        {
            map["error"] = error;
        }
        map["error_code"] = ok ? "E_OK" : ResolveErrorCode(new Dictionary<string, object> { ["ok"] = false, ["error"] = error ?? "" });
        if (extra != null)
        {
            foreach (var kv in extra)
            {
                map[kv.Key] = kv.Value;
            }
        }
        lock (actionStateLock)
        {
            actionStateCache[actionId] = map;
        }
    }

    bool TryGuardMainThreadQueue(string actionId, string ackType, out Dictionary<string, object> rejection)
    {
        rejection = null;
        int depth = UnityMainThreadDispatcher.PendingCount;
        if (depth >= MainThreadRejectDepth)
        {
            UpsertActionState(actionId, "failed", false, ackType, "main_thread_queue_overflow");
            rejection = new Dictionary<string, object>
            {
                ["ok"] = false,
                ["type"] = ackType,
                ["action_id"] = actionId,
                ["status"] = "failed",
                ["error"] = "main_thread_queue_overflow",
                ["error_code"] = "E_MAIN_THREAD_QUEUE_OVERFLOW",
                ["queue_depth"] = depth
            };
            return false;
        }

        if (depth >= MainThreadWarnDepth)
        {
            Debug.LogWarning($"⚠️ Main thread queue depth high: {depth}");
        }
        return true;
    }

    Dictionary<string, object> QueueProbeMove(Vector3 delta, string cmdType, string actionId, float stepMeters, string moveFrame)
    {
        if (!TryGuardMainThreadQueue(actionId, cmdType + "_ack", out var reject))
        {
            return reject;
        }
        string frame = NormalizeMoveFrame(moveFrame);
        UpsertActionState(actionId, "queued", true, cmdType + "_ack", extra: new Dictionary<string, object> { ["step_m"] = stepMeters });
        VerboseLog($"🧭 QueueProbeMove enqueue: cmd={cmdType}, action_id={actionId}, step_m={stepMeters:F6}, frame={frame}, delta=({delta.x:F4},{delta.y:F4},{delta.z:F4}), thread={Thread.CurrentThread.ManagedThreadId}");
        bool enqueued = UnityMainThreadDispatcher.Instance().TryEnqueue(() =>
        {
            try
            {
                UpsertActionState(actionId, "running", true, cmdType + "_ack");
                VerboseLog($"🧭 QueueProbeMove executing on main thread: cmd={cmdType}, action_id={actionId}, frame={Time.frameCount}, frame_type={frame}");
                var r = MoveProbeAndGetResponse(delta, cmdType, stepMeters, frame);
                r["action_id"] = actionId;
                UpsertActionState(actionId, "done", true, cmdType + "_ack", extra: r);
                VerboseLog($"🧭 Probe move queued exec done: {JsonConvert.SerializeObject(r)}");
            }
            catch (Exception ex)
            {
                UpsertActionState(actionId, "failed", false, cmdType + "_ack", ex.Message);
                Debug.LogError($"❌ Probe move queued exec failed: cmd={cmdType}, action_id={actionId}, ex={ex}");
            }
        });
        if (!enqueued)
        {
            UpsertActionState(actionId, "failed", false, cmdType + "_ack", "main_thread_queue_overflow");
            return new Dictionary<string, object>
            {
                ["ok"] = false,
                ["type"] = cmdType + "_ack",
                ["action_id"] = actionId,
                ["status"] = "failed",
                ["error"] = "main_thread_queue_overflow",
                ["error_code"] = "E_MAIN_THREAD_QUEUE_OVERFLOW",
            };
        }

        return new Dictionary<string, object>
        {
            ["ok"] = true,
            ["type"] = cmdType + "_ack",
            ["action_id"] = actionId,
            ["queued"] = true,
            ["status"] = "queued",
            ["step_m"] = stepMeters,
            ["move_frame"] = frame
        };
    }

    Dictionary<string, object> QueueAddPoint(string actionId)
    {
        if (!TryGuardMainThreadQueue(actionId, "add_point_ack", out var reject))
        {
            return reject;
        }
        UpsertActionState(actionId, "queued", true, "add_point_ack");
        VerboseLog($"📌 QueueAddPoint enqueue: action_id={actionId}");
        bool enqueued = UnityMainThreadDispatcher.Instance().TryEnqueue(() =>
        {
            try
            {
                UpsertActionState(actionId, "running", true, "add_point_ack");
                var r = AddPointAndGetResponse();
                r["action_id"] = actionId;
                UpsertActionState(actionId, "done", true, "add_point_ack", extra: r);
                VerboseLog($"📌 QueueAddPoint done: {JsonConvert.SerializeObject(r)}");
            }
            catch (Exception ex)
            {
                UpsertActionState(actionId, "failed", false, "add_point_ack", ex.Message);
                Debug.LogError($"❌ QueueAddPoint failed: action_id={actionId}, ex={ex}");
            }
        });
        if (!enqueued)
        {
            UpsertActionState(actionId, "failed", false, "add_point_ack", "main_thread_queue_overflow");
            return new Dictionary<string, object>
            {
                ["ok"] = false,
                ["type"] = "add_point_ack",
                ["action_id"] = actionId,
                ["status"] = "failed",
                ["error"] = "main_thread_queue_overflow",
                ["error_code"] = "E_MAIN_THREAD_QUEUE_OVERFLOW",
            };
        }

        int countSnapshot;
        lock (pointCacheLock)
        {
            countSnapshot = pointCountCache;
        }
        return new Dictionary<string, object>
        {
            ["ok"] = true,
            ["type"] = "add_point_ack",
            ["action_id"] = actionId,
            ["queued"] = true,
            ["status"] = "queued",
            ["count"] = countSnapshot
        };
    }

    Dictionary<string, object> QueueRemovePoint(string actionId)
    {
        if (!TryGuardMainThreadQueue(actionId, "remove_point_ack", out var reject))
        {
            return reject;
        }
        UpsertActionState(actionId, "queued", true, "remove_point_ack");
        VerboseLog($"📌 QueueRemovePoint enqueue: action_id={actionId}");
        bool enqueued = UnityMainThreadDispatcher.Instance().TryEnqueue(() =>
        {
            try
            {
                UpsertActionState(actionId, "running", true, "remove_point_ack");
                var r = RemovePointAndGetResponse();
                r["action_id"] = actionId;
                UpsertActionState(actionId, "done", true, "remove_point_ack", extra: r);
                VerboseLog($"📌 QueueRemovePoint done: {JsonConvert.SerializeObject(r)}");
            }
            catch (Exception ex)
            {
                UpsertActionState(actionId, "failed", false, "remove_point_ack", ex.Message);
                Debug.LogError($"❌ QueueRemovePoint failed: action_id={actionId}, ex={ex}");
            }
        });
        if (!enqueued)
        {
            UpsertActionState(actionId, "failed", false, "remove_point_ack", "main_thread_queue_overflow");
            return new Dictionary<string, object>
            {
                ["ok"] = false,
                ["type"] = "remove_point_ack",
                ["action_id"] = actionId,
                ["status"] = "failed",
                ["error"] = "main_thread_queue_overflow",
                ["error_code"] = "E_MAIN_THREAD_QUEUE_OVERFLOW",
            };
        }

        int countSnapshot;
        lock (pointCacheLock)
        {
            countSnapshot = pointCountCache;
        }
        return new Dictionary<string, object>
        {
            ["ok"] = true,
            ["type"] = "remove_point_ack",
            ["action_id"] = actionId,
            ["queued"] = true,
            ["status"] = "queued",
            ["count"] = countSnapshot
        };
    }

    Dictionary<string, object> AddPointAndGetResponse()
    {
        bool ok = TrySpawnGreenSphereAtCube(out Vector3 pos);
        return new Dictionary<string, object>
        {
            ["ok"] = ok,
            ["type"] = "add_point_ack",
            ["count"] = addedPointCount,
            ["x"] = pos.x,
            ["y"] = pos.y,
            ["z"] = pos.z
        };
    }

    Dictionary<string, object> RemovePointAndGetResponse()
    {
        bool ok = TryRemoveLastGreenSphere(out Vector3 removedPos);
        return new Dictionary<string, object>
        {
            ["ok"] = ok,
            ["type"] = "remove_point_ack",
            ["count"] = addedPointCount,
            ["x"] = removedPos.x,
            ["y"] = removedPos.y,
            ["z"] = removedPos.z
        };
    }

    Dictionary<string, object> GetPointsResponse()
    {
        List<Vector3> snapshot;
        int countSnapshot;
        lock (pointCacheLock)
        {
            snapshot = new List<Vector3>(pointPosCache);
            countSnapshot = pointCountCache;
        }
        var points = snapshot.Select((p, idx) => new Dictionary<string, object>
        {
            ["index"] = idx + 1,
            ["x"] = p.x,
            ["y"] = p.y,
            ["z"] = p.z
        }).ToList();

        return new Dictionary<string, object>
        {
            ["ok"] = true,
            ["type"] = "get_points_ack",
            ["count"] = countSnapshot,
            ["points"] = points
        };
    }

    Dictionary<string, object> GetRequiredPointsResponse()
    {
        int required;
        bool markLoaded;
        int childCount;
        lock (requiredPointsLock)
        {
            required = requiredPointsCache;
            markLoaded = markLoadedCache;
            childCount = markChildCountCache;
        }
        return new Dictionary<string, object>
        {
            ["ok"] = true,
            ["type"] = "get_required_points_ack",
            ["required_points"] = required,
            ["mark_loaded"] = markLoaded,
            ["mark_child_count"] = childCount
        };
    }

    Dictionary<string, object> GetModelsResponse()
    {
        List<string> names;
        lock (loadedModelsLock)
        {
            names = loadedModels.Keys.OrderBy(k => k).ToList();
        }
        var models = new List<Dictionary<string, object>>();
        lock (modelVisualLock)
        {
            foreach (var name in names)
            {
                if (modelVisualCache.TryGetValue(name, out var vs))
                {
                    models.Add(new Dictionary<string, object>
                    {
                        ["name"] = name,
                        ["r"] = vs.r,
                        ["g"] = vs.g,
                        ["b"] = vs.b,
                        ["a"] = vs.a,
                        ["opacity_state"] = OpacityStateLabel(vs.a),
                    });
                }
                else
                {
                    models.Add(new Dictionary<string, object>
                    {
                        ["name"] = name,
                        ["r"] = 1f,
                        ["g"] = 1f,
                        ["b"] = 1f,
                        ["a"] = 1f,
                        ["opacity_state"] = OpacityStateLabel(1f),
                    });
                }
            }
        }
        return new Dictionary<string, object>
        {
            ["ok"] = true,
            ["type"] = "get_models_ack",
            ["count"] = names.Count,
            ["models"] = models
        };
    }

    Dictionary<string, object> GetModelChildrenResponse()
    {
        var children = new List<Dictionary<string, object>>();
        List<KeyValuePair<string, GameObject>> snapshot;
        lock (loadedModelsLock)
        {
            snapshot = loadedModels.ToList();
        }

        foreach (var kv in snapshot)
        {
            string parent = kv.Key;
            GameObject model = kv.Value;
            if (model == null)
            {
                continue;
            }
            // 主要关心 skin / mark 子模型；如果后续有需要可放开
            if (!string.Equals(parent, "skin", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(parent, "mark", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(parent, "marker", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(parent, "mark_points", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(parent, "brain", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(parent, "brainmodel", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(parent, "mask", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(parent, "brainmask", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(parent, "brain_mask", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            foreach (Transform child in model.transform)
            {
                var renderer = child.GetComponent<MeshRenderer>();
                if (renderer == null || renderer.material == null)
                {
                    continue;
                }
                var c = renderer.material.color;
                var row = new Dictionary<string, object>
                {
                    ["model_name"] = parent,
                    ["child_name"] = child.name,
                    ["name"] = $"{parent}/{child.name}",
                    ["r"] = c.r,
                    ["g"] = c.g,
                    ["b"] = c.b,
                    ["a"] = c.a,
                    ["opacity_state"] = OpacityStateLabel(c.a),
                };
                if (string.Equals(parent, "mark_points", StringComparison.OrdinalIgnoreCase))
                {
                    float radiusMm = Mathf.Abs(child.localScale.x) * 0.5f;
                    row["radius_mm"] = radiusMm;
                    row["is_mark_point"] = true;
                }
                children.Add(row);
            }
        }

        return new Dictionary<string, object>
        {
            ["ok"] = true,
            ["type"] = "get_model_children_ack",
            ["count"] = children.Count,
            ["children"] = children
        };
    }

    public List<Dictionary<string, object>> GetModelChildrenSnapshot()
    {
        var snapshot = new List<Dictionary<string, object>>();
        var response = GetModelChildrenResponse();
        if (response == null)
        {
            return snapshot;
        }

        if (response.TryGetValue("children", out var childrenObj) &&
            childrenObj is List<Dictionary<string, object>> children)
        {
            foreach (var item in children)
            {
                if (item == null)
                {
                    continue;
                }
                snapshot.Add(new Dictionary<string, object>(item));
            }
        }
        return snapshot;
    }

    Dictionary<string, object> GetRegisterQualityResponse()
    {
        RegisterQualityState s;
        lock (registerQualityLock)
        {
            s = new RegisterQualityState
            {
                ok = registerQualityCache.ok,
                message = registerQualityCache.message,
                used_points = registerQualityCache.used_points,
                rms_error_m = registerQualityCache.rms_error_m,
                max_error_m = registerQualityCache.max_error_m,
                residuals_m = new List<float>(registerQualityCache.residuals_m ?? new List<float>()),
                server_ms = registerQualityCache.server_ms,
            };
        }
        var residuals = new List<Dictionary<string, object>>();
        for (int i = 0; i < s.residuals_m.Count; i++)
        {
            residuals.Add(new Dictionary<string, object>
            {
                ["index"] = i + 1,
                ["residual_m"] = s.residuals_m[i]
            });
        }
        return new Dictionary<string, object>
        {
            ["ok"] = true,
            ["type"] = "get_register_quality_ack",
            ["register_ok"] = s.ok,
            ["message"] = s.message,
            ["used_points"] = s.used_points,
            ["rms_error_m"] = s.rms_error_m,
            ["max_error_m"] = s.max_error_m,
            ["residuals"] = residuals,
            ["residual_count"] = residuals.Count,
            ["quality_server_ms"] = s.server_ms,
        };
    }

    Dictionary<string, object> GetIcpQualityResponse()
    {
        IcpQualityState s;
        lock (icpQualityLock)
        {
            s = new IcpQualityState
            {
                ok = icpQualityCache.ok,
                message = icpQualityCache.message,
                iterations = icpQualityCache.iterations,
                used_points = icpQualityCache.used_points,
                rms_error_m = icpQualityCache.rms_error_m,
                max_error_m = icpQualityCache.max_error_m,
                server_ms = icpQualityCache.server_ms,
                used_mock_target = icpQualityCache.used_mock_target,
            };
        }
        return new Dictionary<string, object>
        {
            ["ok"] = true,
            ["type"] = "get_icp_quality_ack",
            ["icp_ok"] = s.ok,
            ["message"] = s.message,
            ["iterations"] = s.iterations,
            ["used_points"] = s.used_points,
            ["rms_error_m"] = s.rms_error_m,
            ["max_error_m"] = s.max_error_m,
            ["used_mock_target"] = s.used_mock_target,
            ["quality_server_ms"] = s.server_ms,
        };
    }

    Dictionary<string, object> GetTmsStateResponse()
    {
        TmsState s;
        lock (tmsStateLock)
        {
            s = new TmsState
            {
                ready = tmsStateCache.ready,
                triggered = tmsStateCache.triggered,
                message = tmsStateCache.message,
                target_name = tmsStateCache.target_name,
                position_error_mm = tmsStateCache.position_error_mm,
                angle_error_deg = tmsStateCache.angle_error_deg,
                position_threshold_mm = tmsStateCache.position_threshold_mm,
                angle_threshold_deg = tmsStateCache.angle_threshold_deg,
                server_ms = tmsStateCache.server_ms,
            };
        }
        return new Dictionary<string, object>
        {
            ["ok"] = true,
            ["type"] = "get_tms_state_ack",
            ["tms_ready"] = s.ready,
            ["tms_triggered"] = s.triggered,
            ["message"] = s.message,
            ["target_name"] = s.target_name,
            ["position_error_mm"] = s.position_error_mm,
            ["angle_error_deg"] = s.angle_error_deg,
            ["position_threshold_mm"] = s.position_threshold_mm,
            ["angle_threshold_deg"] = s.angle_threshold_deg,
            ["quality_server_ms"] = s.server_ms,
        };
    }

    Dictionary<string, object> GetActionStatusResponse(string actionId)
    {
        if (string.IsNullOrWhiteSpace(actionId))
        {
            return new Dictionary<string, object>
            {
                ["ok"] = false,
                ["type"] = "get_action_status_ack",
                ["status"] = "failed",
                ["error"] = "action_id_required"
            };
        }
        lock (actionStateLock)
        {
            if (actionStateCache.TryGetValue(actionId, out var map))
            {
                var resp = new Dictionary<string, object>(map)
                {
                    ["ok"] = true,
                    ["type"] = "get_action_status_ack",
                    ["action_id"] = actionId
                };
                return resp;
            }
        }
        return new Dictionary<string, object>
        {
            ["ok"] = true,
            ["type"] = "get_action_status_ack",
            ["action_id"] = actionId,
            ["status"] = "unknown"
        };
    }

    Dictionary<string, object> GetCapabilitiesResponse()
    {
        var cmds = new List<string>
        {
            "ping","add_point","remove_point","get_points","get_required_points","get_models",
            "add_test_point","get_model_children","set_model_color","cycle_model_opacity","set_child_color","cycle_child_opacity","register","get_register_quality",
            "icp_refine","get_icp_quality","tms_treat","get_tms_state",
            "bind_head_reference","bind_headband_reference","start_head_tracking","stop_head_tracking","get_head_tracking_state",
            "move_probe_up","move_probe_down","move_probe_left","move_probe_right",
            "get_probe_state","reset_probe_offset","set_mock_mode","run_mock_flow","save_runtime_state","load_runtime_state",
            "get_action_status","get_capabilities","get_error_codes","get_health","set_log_enabled","close","quit"
        };
        return new Dictionary<string, object>
        {
            ["ok"] = true,
            ["type"] = "get_capabilities_ack",
            ["api_version"] = ControlApiVersion,
            ["commands"] = cmds,
            ["action_statuses"] = new List<string> { "queued", "running", "done", "failed", "unknown" },
            ["move_frames"] = new List<string> { "world", "local" },
            ["step_presets_mm"] = new List<float> { 1f, 5f, 10f }
        };
    }

    Dictionary<string, object> GetErrorCodesResponse()
    {
        return new Dictionary<string, object>
        {
            ["ok"] = true,
            ["type"] = "get_error_codes_ack",
            ["error_codes"] = BuildErrorCodeDictionary()
        };
    }

    Dictionary<string, object> GetHealthResponse()
    {
        int trackedChildren = headTrackedChildren != null ? headTrackedChildren.Count : 0;
        int trackedChildrenAlive = 0;
        if (headTrackedChildren != null)
        {
            foreach (var p in headTrackedChildren)
            {
                if (p != null && p.transform != null)
                {
                    trackedChildrenAlive++;
                }
            }
        }

        return new Dictionary<string, object>
        {
            ["ok"] = true,
            ["type"] = "get_health_ack",
            ["file_listening"] = listener != null,
            ["control_listening"] = controlListener != null,
            ["heartbeat_listening"] = heartbeatListener != null,
            ["active_file_clients"] = Interlocked.CompareExchange(ref activeFileClientCount, 0, 0),
            ["active_control_clients"] = Interlocked.CompareExchange(ref activeControlClientCount, 0, 0),
            ["main_thread_queue"] = UnityMainThreadDispatcher.PendingCount,
            ["log_enabled"] = verboseControlLogs,
            ["head_reference_bound"] = headReferenceBound,
            ["head_tracking_enabled"] = headTrackingEnabled,
            ["head_tool_identifier"] = headToolIdentifier,
            ["head_tool_object"] = headToolObjectName,
            ["tracked_child_count"] = trackedChildren,
            ["tracked_child_alive_count"] = trackedChildrenAlive,
            ["head_tracking_applied_count"] = headTrackingAppliedCount,
            ["head_reference_server_ms"] = headReferenceServerMs,
            ["head_tracking_last_applied_server_ms"] = headTrackingLastAppliedServerMs,
            ["mock_mode_enabled"] = mockModeEnabled,
        };
    }

    Dictionary<string, object> SetLogEnabledResponse(bool enabled)
    {
        verboseControlLogs = enabled;
        Debug.Log($"🧾 Server verbose logs set to: {enabled}");
        return new Dictionary<string, object>
        {
            ["ok"] = true,
            ["type"] = "set_log_enabled_ack",
            ["status"] = "done",
            ["log_enabled"] = verboseControlLogs,
        };
    }

    Dictionary<string, object> BuildErrorCodeDictionary()
    {
        return new Dictionary<string, object>
        {
            ["E_OK"] = "success",
            ["E_PARSE_ERROR"] = "json parse failed",
            ["E_INVALID_COMMAND"] = "command/type is null or unsupported",
            ["E_UNKNOWN_COMMAND"] = "unsupported command",
            ["E_ACTION_ID_REQUIRED"] = "get_action_status requires action_id",
            ["E_ACTION_TIMEOUT"] = "action status polling timeout on client side",
            ["E_MAIN_THREAD_TIMEOUT"] = "main-thread sync timeout",
            ["E_MAIN_THREAD_QUEUE_OVERFLOW"] = "main-thread queue overflow",
            ["E_PROBE_CUBE_NOT_FOUND"] = "probe cube missing",
            ["E_PROBE_CONTROLLER_NOT_FOUND"] = "probe controller missing",
            ["E_REGISTER_FAILED"] = "register failed",
            ["E_ICP_FAILED"] = "icp refine failed",
            ["E_ICP_NOT_READY"] = "icp quality not ready",
            ["E_TMS_NOT_READY"] = "tms target/probe not ready",
            ["E_TMS_NOT_TRIGGERED"] = "tms threshold not reached",
            ["E_HEAD_TOOL_NOT_FOUND"] = "head tool not found",
            ["E_HEAD_REFERENCE_NOT_BOUND"] = "head reference is not bound",
            ["E_HEAD_TRACKING_MODELS_NOT_FOUND"] = "head tracking models are not found",
            ["E_HEAD_REFERENCE_BIND_FAILED"] = "bind head reference failed",
            ["E_INTERNAL"] = "internal error"
        };
    }

    string ResolveErrorCode(Dictionary<string, object> response)
    {
        if (response == null)
        {
            return "E_INTERNAL";
        }
        bool ok = response.TryGetValue("ok", out var okObj) && Convert.ToBoolean(okObj);
        if (ok)
        {
            return "E_OK";
        }
        string err = response.TryGetValue("error", out var errObj) ? (errObj?.ToString() ?? "") : "";
        if (string.IsNullOrWhiteSpace(err))
        {
            return "E_INTERNAL";
        }
        if (err.IndexOf("parse", StringComparison.OrdinalIgnoreCase) >= 0) return "E_PARSE_ERROR";
        if (err.IndexOf("unknown_command", StringComparison.OrdinalIgnoreCase) >= 0) return "E_UNKNOWN_COMMAND";
        if (err.IndexOf("command/type", StringComparison.OrdinalIgnoreCase) >= 0) return "E_INVALID_COMMAND";
        if (err.IndexOf("action_id_required", StringComparison.OrdinalIgnoreCase) >= 0) return "E_ACTION_ID_REQUIRED";
        if (err.IndexOf("action_timeout", StringComparison.OrdinalIgnoreCase) >= 0) return "E_ACTION_TIMEOUT";
        if (err.IndexOf("main_thread_timeout", StringComparison.OrdinalIgnoreCase) >= 0) return "E_MAIN_THREAD_TIMEOUT";
        if (err.IndexOf("main_thread_queue_overflow", StringComparison.OrdinalIgnoreCase) >= 0) return "E_MAIN_THREAD_QUEUE_OVERFLOW";
        if (err.IndexOf("probe_cube_not_found", StringComparison.OrdinalIgnoreCase) >= 0) return "E_PROBE_CUBE_NOT_FOUND";
        if (err.IndexOf("probe_controller_not_found", StringComparison.OrdinalIgnoreCase) >= 0) return "E_PROBE_CONTROLLER_NOT_FOUND";
        if (err.IndexOf("tms_not_triggered", StringComparison.OrdinalIgnoreCase) >= 0) return "E_TMS_NOT_TRIGGERED";
        if (err.IndexOf("tms", StringComparison.OrdinalIgnoreCase) >= 0 || err.IndexOf("target_", StringComparison.OrdinalIgnoreCase) >= 0) return "E_TMS_NOT_READY";
        if (err.IndexOf("icp_not_ready", StringComparison.OrdinalIgnoreCase) >= 0) return "E_ICP_NOT_READY";
        if (err.IndexOf("icp", StringComparison.OrdinalIgnoreCase) >= 0) return "E_ICP_FAILED";
        if (err.IndexOf("head_tool_not_found", StringComparison.OrdinalIgnoreCase) >= 0) return "E_HEAD_TOOL_NOT_FOUND";
        if (err.IndexOf("head_reference_not_bound", StringComparison.OrdinalIgnoreCase) >= 0) return "E_HEAD_REFERENCE_NOT_BOUND";
        if (err.IndexOf("head_tracking_models_not_found", StringComparison.OrdinalIgnoreCase) >= 0) return "E_HEAD_TRACKING_MODELS_NOT_FOUND";
        if (err.IndexOf("head_reference_bind_failed", StringComparison.OrdinalIgnoreCase) >= 0) return "E_HEAD_REFERENCE_BIND_FAILED";
        if (err.IndexOf("register", StringComparison.OrdinalIgnoreCase) >= 0) return "E_REGISTER_FAILED";
        return "E_INTERNAL";
    }

    void SetRegisterQualityFailed(string reason)
    {
        lock (registerQualityLock)
        {
            registerQualityCache.ok = false;
            registerQualityCache.message = reason;
            registerQualityCache.used_points = 0;
            registerQualityCache.rms_error_m = 0f;
            registerQualityCache.max_error_m = 0f;
            registerQualityCache.residuals_m = new List<float>();
            registerQualityCache.server_ms = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        }
    }

    void SetRegisterQualitySuccess(int usedPoints, float rmsErrorM, float maxErrorM, List<float> residualsM)
    {
        lock (registerQualityLock)
        {
            registerQualityCache.ok = true;
            registerQualityCache.message = "ok";
            registerQualityCache.used_points = usedPoints;
            registerQualityCache.rms_error_m = rmsErrorM;
            registerQualityCache.max_error_m = maxErrorM;
            registerQualityCache.residuals_m = residualsM ?? new List<float>();
            registerQualityCache.server_ms = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        }
    }

    void SetIcpQualityFailed(string reason)
    {
        lock (icpQualityLock)
        {
            icpQualityCache.ok = false;
            icpQualityCache.message = string.IsNullOrWhiteSpace(reason) ? "icp_failed" : reason;
            icpQualityCache.iterations = 0;
            icpQualityCache.used_points = 0;
            icpQualityCache.rms_error_m = 0f;
            icpQualityCache.max_error_m = 0f;
            icpQualityCache.server_ms = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            icpQualityCache.used_mock_target = false;
        }
    }

    void SetIcpQualitySuccess(int iterations, int usedPoints, float rmsErrorM, float maxErrorM, bool usedMockTarget, string message = "ok")
    {
        lock (icpQualityLock)
        {
            icpQualityCache.ok = true;
            icpQualityCache.message = string.IsNullOrWhiteSpace(message) ? "ok" : message;
            icpQualityCache.iterations = Mathf.Max(1, iterations);
            icpQualityCache.used_points = Mathf.Max(0, usedPoints);
            icpQualityCache.rms_error_m = rmsErrorM;
            icpQualityCache.max_error_m = maxErrorM;
            icpQualityCache.server_ms = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            icpQualityCache.used_mock_target = usedMockTarget;
        }
    }

    void SetTmsState(
        bool ready,
        bool triggered,
        string message,
        string targetName,
        float positionErrorMm,
        float angleErrorDeg,
        float positionThresholdMm,
        float angleThresholdDeg)
    {
        lock (tmsStateLock)
        {
            tmsStateCache.ready = ready;
            tmsStateCache.triggered = triggered;
            tmsStateCache.message = string.IsNullOrWhiteSpace(message) ? "unknown" : message;
            tmsStateCache.target_name = string.IsNullOrWhiteSpace(targetName) ? "F3" : targetName;
            tmsStateCache.position_error_mm = Mathf.Max(0f, positionErrorMm);
            tmsStateCache.angle_error_deg = Mathf.Max(0f, angleErrorDeg);
            tmsStateCache.position_threshold_mm = Mathf.Max(0.1f, positionThresholdMm);
            tmsStateCache.angle_threshold_deg = Mathf.Max(0.1f, angleThresholdDeg);
            tmsStateCache.server_ms = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        }
    }

    Dictionary<string, object> QueueSetModelColor(HololensCommand command, string actionId)
    {
        string modelName = (command.model_name ?? "").ToLowerInvariant();
        float r = Mathf.Clamp01(command.colorR);
        float g = Mathf.Clamp01(command.colorG);
        float b = Mathf.Clamp01(command.colorB);

        if (!TryGuardMainThreadQueue(actionId, "set_model_color_ack", out var reject))
        {
            return reject;
        }
        UpsertActionState(actionId, "queued", true, "set_model_color_ack", extra: new Dictionary<string, object> { ["model_name"] = modelName });
        bool enqueued = UnityMainThreadDispatcher.Instance().TryEnqueue(() =>
        {
            ApplyModelColor(modelName, new Color(r, g, b, 1f));
            RefreshModelVisualCache(modelName);
            UpsertActionState(actionId, "done", true, "set_model_color_ack", extra: new Dictionary<string, object> { ["model_name"] = modelName });
            Debug.Log($"🎨 set_model_color done: model={modelName}, rgb=({r:F3},{g:F3},{b:F3}), action_id={actionId}");
        });
        if (!enqueued)
        {
            UpsertActionState(actionId, "failed", false, "set_model_color_ack", "main_thread_queue_overflow");
            return new Dictionary<string, object>
            {
                ["ok"] = false,
                ["type"] = "set_model_color_ack",
                ["action_id"] = actionId,
                ["status"] = "failed",
                ["error"] = "main_thread_queue_overflow",
                ["error_code"] = "E_MAIN_THREAD_QUEUE_OVERFLOW",
                ["model_name"] = modelName,
            };
        }

        return new Dictionary<string, object>
        {
            ["ok"] = true,
            ["type"] = "set_model_color_ack",
            ["action_id"] = actionId,
            ["queued"] = true,
            ["status"] = "queued",
            ["model_name"] = modelName,
        };
    }

    Dictionary<string, object> QueueCycleModelOpacity(HololensCommand command, string actionId)
    {
        string modelName = (command.model_name ?? "").ToLowerInvariant();
        float nextAlpha = 1f;
        lock (modelVisualLock)
        {
            if (modelVisualCache.TryGetValue(modelName, out var vs))
            {
                nextAlpha = NextOpacityAlpha(vs.a);
            }
            else
            {
                nextAlpha = 0.3f;
            }
        }

        if (!TryGuardMainThreadQueue(actionId, "cycle_model_opacity_ack", out var reject))
        {
            return reject;
        }
        UpsertActionState(actionId, "queued", true, "cycle_model_opacity_ack", extra: new Dictionary<string, object> { ["model_name"] = modelName });
        bool enqueued = UnityMainThreadDispatcher.Instance().TryEnqueue(() =>
        {
            ApplyModelOpacity(modelName, nextAlpha);
            RefreshModelVisualCache(modelName);
            UpsertActionState(actionId, "done", true, "cycle_model_opacity_ack", extra: new Dictionary<string, object> { ["model_name"] = modelName, ["next_alpha"] = nextAlpha, ["opacity_state"] = OpacityStateLabel(nextAlpha) });
            Debug.Log($"🫧 cycle_model_opacity done: model={modelName}, alpha={nextAlpha:F3}, action_id={actionId}");
        });
        if (!enqueued)
        {
            UpsertActionState(actionId, "failed", false, "cycle_model_opacity_ack", "main_thread_queue_overflow");
            return new Dictionary<string, object>
            {
                ["ok"] = false,
                ["type"] = "cycle_model_opacity_ack",
                ["action_id"] = actionId,
                ["status"] = "failed",
                ["error"] = "main_thread_queue_overflow",
                ["error_code"] = "E_MAIN_THREAD_QUEUE_OVERFLOW",
                ["model_name"] = modelName,
            };
        }

        return new Dictionary<string, object>
        {
            ["ok"] = true,
            ["type"] = "cycle_model_opacity_ack",
            ["action_id"] = actionId,
            ["queued"] = true,
            ["status"] = "queued",
            ["model_name"] = modelName,
            ["next_alpha"] = nextAlpha,
            ["opacity_state"] = OpacityStateLabel(nextAlpha),
        };
    }

    Dictionary<string, object> QueueRegister(string actionId)
    {
        if (!TryGuardMainThreadQueue(actionId, "register_ack", out var reject))
        {
            return reject;
        }
        UpsertActionState(actionId, "queued", true, "register_ack");
        Debug.Log($"📌 QueueRegister enqueue: action_id={actionId}");
        bool enqueued = UnityMainThreadDispatcher.Instance().TryEnqueue(() =>
        {
            try
            {
                UpsertActionState(actionId, "running", true, "register_ack");
                HandleRegister();
                var quality = GetRegisterQualityResponse();
                var done = new Dictionary<string, object>
                {
                    ["ok"] = true,
                    ["type"] = "register_ack",
                    ["action_id"] = actionId,
                    ["register_ok"] = quality.TryGetValue("register_ok", out var ro) ? ro : false,
                    ["message"] = quality.TryGetValue("message", out var msg) ? msg : "",
                    ["used_points"] = quality.TryGetValue("used_points", out var up) ? up : 0,
                    ["rms_error_m"] = quality.TryGetValue("rms_error_m", out var rms) ? rms : 0f,
                    ["max_error_m"] = quality.TryGetValue("max_error_m", out var maxe) ? maxe : 0f,
                };
                UpsertActionState(actionId, "done", true, "register_ack", extra: done);
                Debug.Log($"📌 QueueRegister done: {JsonConvert.SerializeObject(done)}");
            }
            catch (Exception ex)
            {
                UpsertActionState(actionId, "failed", false, "register_ack", ex.Message);
                Debug.LogError($"❌ QueueRegister failed: action_id={actionId}, ex={ex}");
            }
        });
        if (!enqueued)
        {
            UpsertActionState(actionId, "failed", false, "register_ack", "main_thread_queue_overflow");
            return new Dictionary<string, object>
            {
                ["ok"] = false,
                ["type"] = "register_ack",
                ["action_id"] = actionId,
                ["status"] = "failed",
                ["error"] = "main_thread_queue_overflow",
                ["error_code"] = "E_MAIN_THREAD_QUEUE_OVERFLOW",
            };
        }

        return new Dictionary<string, object>
        {
            ["ok"] = true,
            ["type"] = "register_ack",
            ["action_id"] = actionId,
            ["queued"] = true,
            ["status"] = "queued",
        };
    }

    Dictionary<string, object> QueueIcpRefine(string actionId, HololensCommand command)
    {
        if (!TryGuardMainThreadQueue(actionId, "icp_refine_ack", out var reject))
        {
            return reject;
        }
        UpsertActionState(actionId, "queued", true, "icp_refine_ack");
        Debug.Log($"📌 QueueIcpRefine enqueue: action_id={actionId}");
        bool enqueued = UnityMainThreadDispatcher.Instance().TryEnqueue(() =>
        {
            try
            {
                UpsertActionState(actionId, "running", true, "icp_refine_ack");
                var done = RunIcpRefineOnMainThread(command);
                done["action_id"] = actionId;
                UpsertActionState(actionId, "done", true, "icp_refine_ack", extra: done);
                Debug.Log($"📌 QueueIcpRefine done: {JsonConvert.SerializeObject(done)}");
            }
            catch (Exception ex)
            {
                SetIcpQualityFailed("icp_exception");
                var done = new Dictionary<string, object>
                {
                    ["ok"] = true,
                    ["type"] = "icp_refine_ack",
                    ["status"] = "done",
                    ["icp_ok"] = false,
                    ["message"] = "icp_exception",
                    ["error"] = ex.Message ?? "icp_exception",
                    ["action_id"] = actionId,
                };
                UpsertActionState(actionId, "done", true, "icp_refine_ack", extra: done);
                Debug.LogError($"❌ QueueIcpRefine failed: action_id={actionId}, ex={ex}");
            }
        });
        if (!enqueued)
        {
            SetIcpQualityFailed("main_thread_queue_overflow");
            UpsertActionState(actionId, "failed", false, "icp_refine_ack", "main_thread_queue_overflow");
            return new Dictionary<string, object>
            {
                ["ok"] = false,
                ["type"] = "icp_refine_ack",
                ["action_id"] = actionId,
                ["status"] = "failed",
                ["error"] = "main_thread_queue_overflow",
                ["error_code"] = "E_MAIN_THREAD_QUEUE_OVERFLOW",
            };
        }

        return new Dictionary<string, object>
        {
            ["ok"] = true,
            ["type"] = "icp_refine_ack",
            ["action_id"] = actionId,
            ["queued"] = true,
            ["status"] = "queued",
        };
    }

    Dictionary<string, object> RunIcpRefineOnMainThread(HololensCommand command)
    {
        int iterations = ResolveIcpIterations(command);
        float maxCorrM = ResolveIcpMaxCorrMeters(command);

        if (!TryCollectIcpSourcePoints(256, out var sourcePoints, out string sourceModelName, out string sourceErr))
        {
            SetIcpQualityFailed(sourceErr ?? "icp_source_not_ready");
            return new Dictionary<string, object>
            {
                ["ok"] = true,
                ["type"] = "icp_refine_ack",
                ["status"] = "done",
                ["icp_ok"] = false,
                ["message"] = sourceErr ?? "icp_source_not_ready",
            };
        }

        if (!TryBuildIcpTargetPoints(sourcePoints, out var targetPoints, out bool usedMockTarget, out string targetErr))
        {
            SetIcpQualityFailed(targetErr ?? "icp_target_not_ready");
            return new Dictionary<string, object>
            {
                ["ok"] = true,
                ["type"] = "icp_refine_ack",
                ["status"] = "done",
                ["icp_ok"] = false,
                ["message"] = targetErr ?? "icp_target_not_ready",
                ["source_model"] = sourceModelName,
                ["source_points"] = sourcePoints.Count,
                ["target_points"] = 0,
            };
        }

        if (!TryRunIcp(
            sourcePoints,
            targetPoints,
            iterations,
            maxCorrM,
            out Matrix4x4 refinedMatrix,
            out int usedPoints,
            out int executedIterations,
            out float rmsErrorM,
            out float maxErrorM,
            out string icpErr))
        {
            bool retriedWithMock = false;
            if (mockModeEnabled && !usedMockTarget)
            {
                var mockTargets = BuildMockTargetPointsFromSource(sourcePoints, Mathf.Clamp(sourcePoints.Count / 2, 16, 128));
                if (mockTargets.Count >= 3)
                {
                    retriedWithMock = TryRunIcp(
                        sourcePoints,
                        mockTargets,
                        iterations,
                        maxCorrM,
                        out refinedMatrix,
                        out usedPoints,
                        out executedIterations,
                        out rmsErrorM,
                        out maxErrorM,
                        out icpErr);
                    if (retriedWithMock)
                    {
                        targetPoints = mockTargets;
                        usedMockTarget = true;
                    }
                }
            }

            if (!retriedWithMock)
            {
                SetIcpQualityFailed(icpErr ?? "icp_failed");
                return new Dictionary<string, object>
                {
                    ["ok"] = true,
                    ["type"] = "icp_refine_ack",
                    ["status"] = "done",
                    ["icp_ok"] = false,
                    ["message"] = icpErr ?? "icp_failed",
                    ["source_model"] = sourceModelName,
                    ["source_points"] = sourcePoints.Count,
                    ["target_points"] = targetPoints.Count,
                    ["iterations"] = executedIterations,
                };
            }
        }

        int appliedModels = ApplyTransformToRegistrationModels(refinedMatrix);
        if (appliedModels <= 0)
        {
            SetIcpQualityFailed("icp_no_registration_models_applied");
            return new Dictionary<string, object>
            {
                ["ok"] = true,
                ["type"] = "icp_refine_ack",
                ["status"] = "done",
                ["icp_ok"] = false,
                ["message"] = "icp_no_registration_models_applied",
                ["source_model"] = sourceModelName,
                ["source_points"] = sourcePoints.Count,
                ["target_points"] = targetPoints.Count,
                ["iterations"] = executedIterations,
                ["used_points"] = usedPoints,
            };
        }

        string msg = usedMockTarget ? "ok_mock_target" : "ok";
        SetIcpQualitySuccess(executedIterations, usedPoints, rmsErrorM, maxErrorM, usedMockTarget, msg);
        Debug.Log(
            $"✅ ICP refine done: src={sourceModelName}, src_pts={sourcePoints.Count}, target_pts={targetPoints.Count}, " +
            $"used={usedPoints}, iter={executedIterations}, rms={rmsErrorM * 1000f:F2}mm, max={maxErrorM * 1000f:F2}mm, mock={usedMockTarget}, applied={appliedModels}"
        );

        return new Dictionary<string, object>
        {
            ["ok"] = true,
            ["type"] = "icp_refine_ack",
            ["status"] = "done",
            ["icp_ok"] = true,
            ["message"] = msg,
            ["source_model"] = sourceModelName,
            ["source_points"] = sourcePoints.Count,
            ["target_points"] = targetPoints.Count,
            ["used_points"] = usedPoints,
            ["iterations"] = executedIterations,
            ["rms_error_m"] = rmsErrorM,
            ["max_error_m"] = maxErrorM,
            ["used_mock_target"] = usedMockTarget,
            ["applied_models"] = appliedModels,
            ["max_corr_mm"] = maxCorrM * 1000f,
        };
    }

    int ResolveIcpIterations(HololensCommand command)
    {
        int val = command != null && command.icp_iterations > 0 ? command.icp_iterations : 20;
        return Mathf.Clamp(val, 1, 80);
    }

    float ResolveIcpMaxCorrMeters(HololensCommand command)
    {
        float mm = command != null && command.icp_max_corr_mm > 0f ? command.icp_max_corr_mm : 20f;
        return Mathf.Clamp(mm * 0.001f, 0.001f, 0.05f);
    }

    bool TryCollectIcpSourcePoints(int maxPoints, out List<Vector3> sourcePoints, out string sourceModel, out string error)
    {
        sourcePoints = new List<Vector3>();
        sourceModel = string.Empty;
        error = null;
        maxPoints = Mathf.Max(16, maxPoints);

        string[] candidates = new[]
        {
            "skin",
            "brain",
            "brainmodel",
            "mask",
            "brainmask",
            "brain_mask",
            "mark_points",
            "mark",
            "marker"
        };

        List<KeyValuePair<string, GameObject>> snapshot;
        lock (loadedModelsLock)
        {
            snapshot = loadedModels.ToList();
        }

        foreach (var name in candidates)
        {
            var kv = snapshot.FirstOrDefault(x => string.Equals(x.Key, name, StringComparison.OrdinalIgnoreCase));
            if (kv.Value == null)
            {
                continue;
            }
            if (!TryCollectSurfacePointsFromModel(kv.Value, maxPoints, out var pts))
            {
                continue;
            }
            if (pts.Count < 3)
            {
                continue;
            }
            sourcePoints = pts;
            sourceModel = name;
            return true;
        }

        error = "icp_source_model_not_found";
        return false;
    }

    bool TryCollectSurfacePointsFromModel(GameObject model, int maxPoints, out List<Vector3> points)
    {
        points = new List<Vector3>();
        if (model == null)
        {
            return false;
        }
        maxPoints = Mathf.Max(16, maxPoints);

        var meshFilters = model.GetComponentsInChildren<MeshFilter>(true);
        int meshCount = meshFilters != null ? meshFilters.Length : 0;
        int perMeshBudget = meshCount > 0 ? Mathf.Max(8, maxPoints / meshCount) : 24;
        if (meshFilters != null)
        {
            foreach (var mf in meshFilters)
            {
                if (mf == null || mf.sharedMesh == null)
                {
                    continue;
                }
                var verts = mf.sharedMesh.vertices;
                if (verts == null || verts.Length == 0)
                {
                    continue;
                }
                int stride = Mathf.Max(1, verts.Length / perMeshBudget);
                for (int i = 0; i < verts.Length && points.Count < maxPoints; i += stride)
                {
                    Vector3 world = mf.transform.TransformPoint(verts[i]);
                    if (IsFinite(world))
                    {
                        points.Add(world);
                    }
                }
                if (points.Count >= maxPoints)
                {
                    break;
                }
            }
        }

        if (points.Count < 3)
        {
            foreach (var renderer in model.GetComponentsInChildren<Renderer>(true))
            {
                if (renderer == null)
                {
                    continue;
                }
                Vector3 c = renderer.bounds.center;
                if (IsFinite(c))
                {
                    points.Add(c);
                }
                if (points.Count >= maxPoints)
                {
                    break;
                }
            }
        }

        if (points.Count < 3 && IsFinite(model.transform.position))
        {
            points.Add(model.transform.position);
        }

        if (points.Count > maxPoints)
        {
            points = UniformSamplePoints(points, maxPoints);
        }

        return points.Count >= 3;
    }

    List<Vector3> UniformSamplePoints(IReadOnlyList<Vector3> points, int maxCount)
    {
        var sampled = new List<Vector3>();
        if (points == null || points.Count == 0)
        {
            return sampled;
        }

        maxCount = Mathf.Max(1, maxCount);
        if (points.Count <= maxCount)
        {
            sampled.AddRange(points);
            return sampled;
        }

        if (maxCount == 1)
        {
            sampled.Add(points[0]);
            return sampled;
        }

        float step = (points.Count - 1f) / (maxCount - 1f);
        for (int i = 0; i < maxCount; i++)
        {
            int idx = Mathf.Clamp(Mathf.RoundToInt(i * step), 0, points.Count - 1);
            sampled.Add(points[idx]);
        }
        return sampled;
    }

    List<Vector3> CollectControlPointTargets()
    {
        var targets = new List<Vector3>();
        lock (pointCacheLock)
        {
            if (pointPosCache != null && pointPosCache.Count > 0)
            {
                targets.AddRange(pointPosCache);
            }
        }

        if (targets.Count <= 0)
        {
            foreach (var go in pointStack.Reverse())
            {
                if (go == null)
                {
                    continue;
                }
                targets.Add(go.transform.position);
            }
        }
        targets = targets.Where(IsFinite).ToList();
        return targets;
    }

    bool TryBuildIcpTargetPoints(List<Vector3> sourcePoints, out List<Vector3> targetPoints, out bool usedMockTarget, out string error)
    {
        targetPoints = CollectControlPointTargets();
        usedMockTarget = false;
        error = null;

        if (targetPoints.Count >= 3)
        {
            int desired = Mathf.Clamp(targetPoints.Count, 8, 192);
            if (targetPoints.Count > desired)
            {
                targetPoints = UniformSamplePoints(targetPoints, desired);
            }
            return true;
        }

        if (mockModeEnabled && sourcePoints != null && sourcePoints.Count >= 3)
        {
            targetPoints = BuildMockTargetPointsFromSource(sourcePoints, Mathf.Clamp(sourcePoints.Count / 2, 16, 128));
            if (targetPoints.Count >= 3)
            {
                usedMockTarget = true;
                return true;
            }
        }

        error = "insufficient_target_points";
        return false;
    }

    List<Vector3> BuildMockTargetPointsFromSource(List<Vector3> sourcePoints, int desiredCount)
    {
        var targets = new List<Vector3>();
        if (sourcePoints == null || sourcePoints.Count < 3)
        {
            return targets;
        }

        desiredCount = Mathf.Clamp(desiredCount, 3, Mathf.Min(200, sourcePoints.Count));
        var sampled = UniformSamplePoints(sourcePoints, desiredCount);

        Quaternion mockRot = Quaternion.Euler(0.7f, -1.2f, 0.5f);
        Vector3 mockTrans = new Vector3(0.0025f, -0.0015f, 0.0010f);
        for (int i = 0; i < sampled.Count; i++)
        {
            float t = i + 1;
            Vector3 noise = new Vector3(
                Mathf.Sin(t * 0.73f),
                Mathf.Cos(t * 0.91f + 0.4f),
                Mathf.Sin(t * 1.11f + 0.8f)
            ) * 0.00035f;
            Vector3 p = mockRot * sampled[i] + mockTrans + noise;
            if (IsFinite(p))
            {
                targets.Add(p);
            }
        }
        return targets;
    }

    bool TryRunIcp(
        List<Vector3> sourcePoints,
        List<Vector3> targetPoints,
        int iterations,
        float maxCorrM,
        out Matrix4x4 transformMatrix,
        out int usedPoints,
        out int executedIterations,
        out float rmsErrorM,
        out float maxErrorM,
        out string error)
    {
        transformMatrix = Matrix4x4.identity;
        usedPoints = 0;
        executedIterations = 0;
        rmsErrorM = 0f;
        maxErrorM = 0f;
        error = null;

        if (sourcePoints == null || targetPoints == null || sourcePoints.Count < 3 || targetPoints.Count < 3)
        {
            error = "icp_not_ready";
            return false;
        }

        int srcCap = Mathf.Clamp(targetPoints.Count * 4, 16, 256);
        var srcSeed = UniformSamplePoints(sourcePoints.Where(IsFinite).ToList(), srcCap);
        var dstCloud = UniformSamplePoints(targetPoints.Where(IsFinite).ToList(), 256);
        if (srcSeed.Count < 3 || dstCloud.Count < 3)
        {
            error = "icp_points_invalid";
            return false;
        }

        var working = new List<Vector3>(srcSeed);
        Matrix4x4 cumulative = Matrix4x4.identity;
        float maxCorrSq = maxCorrM * maxCorrM;
        float lastRms = float.MaxValue;
        iterations = Mathf.Clamp(iterations, 1, 80);

        for (int it = 0; it < iterations; it++)
        {
            var matchedSrc = new List<Vector3>(working.Count);
            var matchedDst = new List<Vector3>(working.Count);
            for (int i = 0; i < working.Count; i++)
            {
                Vector3 p = working[i];
                if (!TryFindNearestPoint(dstCloud, p, out Vector3 nearest, out float distSq))
                {
                    continue;
                }
                if (distSq <= maxCorrSq)
                {
                    matchedSrc.Add(p);
                    matchedDst.Add(nearest);
                }
            }

            if (matchedSrc.Count < 3)
            {
                if (it == 0)
                {
                    error = "icp_correspondence_not_enough";
                    return false;
                }
                break;
            }

            if (!TryComputeRigidTransformKabsch(matchedSrc, matchedDst, out Matrix4x4 delta, out string regErr))
            {
                error = "icp_" + (regErr ?? "transform_failed");
                return false;
            }

            for (int i = 0; i < working.Count; i++)
            {
                Vector3 p = delta.MultiplyPoint3x4(working[i]);
                if (IsFinite(p))
                {
                    working[i] = p;
                }
            }
            cumulative = delta * cumulative;
            executedIterations = it + 1;

            float sumSq = 0f;
            float maxErr = 0f;
            for (int i = 0; i < matchedSrc.Count; i++)
            {
                Vector3 pred = delta.MultiplyPoint3x4(matchedSrc[i]);
                float errVal = Vector3.Distance(pred, matchedDst[i]);
                sumSq += errVal * errVal;
                if (errVal > maxErr)
                {
                    maxErr = errVal;
                }
            }

            usedPoints = matchedSrc.Count;
            rmsErrorM = Mathf.Sqrt(sumSq / Mathf.Max(1, matchedSrc.Count));
            maxErrorM = maxErr;

            if (Mathf.Abs(lastRms - rmsErrorM) < 1e-6f || rmsErrorM < 0.0005f)
            {
                break;
            }
            lastRms = rmsErrorM;
        }

        if (executedIterations <= 0 || usedPoints < 3)
        {
            error = "icp_not_ready";
            return false;
        }

        if (!IsFinite(cumulative))
        {
            error = "icp_invalid_transform";
            return false;
        }

        transformMatrix = cumulative;
        return true;
    }

    bool TryFindNearestPoint(IReadOnlyList<Vector3> cloud, Vector3 query, out Vector3 nearest, out float distSq)
    {
        nearest = Vector3.zero;
        distSq = float.MaxValue;
        if (cloud == null || cloud.Count == 0)
        {
            return false;
        }

        bool found = false;
        for (int i = 0; i < cloud.Count; i++)
        {
            Vector3 p = cloud[i];
            float d2 = (p - query).sqrMagnitude;
            if (d2 < distSq)
            {
                distSq = d2;
                nearest = p;
                found = true;
            }
        }
        return found;
    }

    Dictionary<string, object> TmsTreatResponse(HololensCommand command)
    {
        string targetName = (command?.target_name ?? "F3").Trim();
        if (string.IsNullOrWhiteSpace(targetName))
        {
            targetName = "F3";
        }
        float posThresholdMm = command != null && command.position_threshold_mm > 0f ? command.position_threshold_mm : 5f;
        float angleThresholdDeg = command != null && command.angle_threshold_deg > 0f ? command.angle_threshold_deg : 10f;

        if (!TryResolveTmsTargetPoint(targetName, out Vector3 targetPos, out string targetSource, out string targetErr))
        {
            SetTmsState(false, false, targetErr ?? "tms_target_not_ready", targetName, 0f, 0f, posThresholdMm, angleThresholdDeg);
            return new Dictionary<string, object>
            {
                ["ok"] = false,
                ["type"] = "tms_treat_ack",
                ["status"] = "failed",
                ["error"] = targetErr ?? "tms_target_not_ready",
                ["target_name"] = targetName,
            };
        }

        if (!TryGetProbePoseForTms(targetPos, out Vector3 probePos, out Vector3 probeForward, out bool usedMockProbe, out string probeErr))
        {
            SetTmsState(false, false, probeErr ?? "tms_probe_not_ready", targetName, 0f, 0f, posThresholdMm, angleThresholdDeg);
            return new Dictionary<string, object>
            {
                ["ok"] = false,
                ["type"] = "tms_treat_ack",
                ["status"] = "failed",
                ["error"] = probeErr ?? "tms_probe_not_ready",
                ["target_name"] = targetName,
                ["target_source"] = targetSource,
            };
        }

        float posErrMm = Vector3.Distance(probePos, targetPos) * 1000f;
        float angleErrDeg = ComputeProbeAngleErrorDeg(probePos, probeForward, targetPos);
        bool ready = posErrMm <= posThresholdMm && angleErrDeg <= angleThresholdDeg;
        bool triggered = ready;
        string message = triggered ? (usedMockProbe ? "triggered_mock" : "triggered") : "tms_not_triggered";

        SetTmsState(ready, triggered, message, targetName, posErrMm, angleErrDeg, posThresholdMm, angleThresholdDeg);
        Debug.Log(
            $"⚡ TMS evaluate: target={targetName}, ready={ready}, triggered={triggered}, pos_err={posErrMm:F2}mm, " +
            $"ang_err={angleErrDeg:F2}deg, threshold=({posThresholdMm:F2}mm,{angleThresholdDeg:F2}deg), mock_probe={usedMockProbe}"
        );

        return new Dictionary<string, object>
        {
            ["ok"] = true,
            ["type"] = "tms_treat_ack",
            ["status"] = "done",
            ["tms_ready"] = ready,
            ["tms_triggered"] = triggered,
            ["message"] = message,
            ["target_name"] = targetName,
            ["target_source"] = targetSource,
            ["position_error_mm"] = posErrMm,
            ["angle_error_deg"] = angleErrDeg,
            ["position_threshold_mm"] = posThresholdMm,
            ["angle_threshold_deg"] = angleThresholdDeg,
            ["used_mock_probe"] = usedMockProbe,
            ["quality_server_ms"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
        };
    }

    bool TryResolveTmsTargetPoint(string targetName, out Vector3 targetPosition, out string source, out string error)
    {
        targetPosition = Vector3.zero;
        source = string.Empty;
        error = null;
        string needle = (targetName ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(needle))
        {
            needle = "F3";
        }

        string[] modelCandidates = new[] { "mark_points", "mark", "marker" };
        List<KeyValuePair<string, GameObject>> snapshot;
        lock (loadedModelsLock)
        {
            snapshot = loadedModels.ToList();
        }

        foreach (var modelName in modelCandidates)
        {
            var kv = snapshot.FirstOrDefault(x => string.Equals(x.Key, modelName, StringComparison.OrdinalIgnoreCase));
            if (kv.Value == null)
            {
                continue;
            }
            if (TryFindNamedPointInModel(kv.Value, needle, out Vector3 pointPos, out string childName))
            {
                targetPosition = pointPos;
                source = $"{modelName}/{childName}";
                return true;
            }
        }

        if (mockModeEnabled)
        {
            Camera cam = Camera.main;
            if (cam != null)
            {
                targetPosition = cam.transform.position + cam.transform.forward * 0.55f;
                source = "mock/camera_forward";
                return true;
            }
            targetPosition = new Vector3(0f, 0f, 0.55f);
            source = "mock/fallback";
            return true;
        }

        error = $"target_{needle.ToLowerInvariant()}_not_found";
        return false;
    }

    bool TryFindNamedPointInModel(GameObject model, string targetName, out Vector3 pointPosition, out string childName)
    {
        pointPosition = Vector3.zero;
        childName = string.Empty;
        if (model == null || string.IsNullOrWhiteSpace(targetName))
        {
            return false;
        }
        string needle = targetName.Trim();
        var children = model.transform.Cast<Transform>().Where(t => t != null).ToList();

        foreach (var tr in children)
        {
            if (!string.Equals(tr.name ?? string.Empty, needle, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            var renderer = tr.GetComponent<Renderer>();
            Vector3 c = renderer != null ? renderer.bounds.center : tr.position;
            if (!IsFinite(c))
            {
                continue;
            }
            pointPosition = c;
            childName = tr.name ?? needle;
            return true;
        }

        foreach (var tr in children)
        {
            string nm = tr.name ?? string.Empty;
            if (nm.IndexOf(needle, StringComparison.OrdinalIgnoreCase) < 0)
            {
                continue;
            }
            var renderer = tr.GetComponent<Renderer>();
            Vector3 c = renderer != null ? renderer.bounds.center : tr.position;
            if (!IsFinite(c))
            {
                continue;
            }
            pointPosition = c;
            childName = tr.name ?? needle;
            return true;
        }
        return false;
    }

    bool TryGetProbePoseForTms(Vector3 targetPosition, out Vector3 probePosition, out Vector3 probeForward, out bool usedMockProbe, out string error)
    {
        probePosition = Vector3.zero;
        probeForward = Vector3.forward;
        usedMockProbe = false;
        error = null;

        GameObject cube = GameObject.Find("V2/Cube");
        if (cube != null)
        {
            probePosition = cube.transform.position;
            probeForward = cube.transform.forward.sqrMagnitude > 1e-9f ? cube.transform.forward.normalized : Vector3.forward;
            return true;
        }

        if (mockModeEnabled)
        {
            usedMockProbe = true;
            probePosition = targetPosition + new Vector3(0.0010f, -0.0012f, 0.0014f);
            Vector3 toTarget = targetPosition - probePosition;
            probeForward = toTarget.sqrMagnitude > 1e-9f ? toTarget.normalized : Vector3.forward;
            return true;
        }

        if (hasProbeStateCache)
        {
            lock (probeStateLock)
            {
                probePosition = probeDisplayPosCache;
            }
            Camera cam = Camera.main;
            probeForward = cam != null ? cam.transform.forward.normalized : Vector3.forward;
            if (IsFinite(probePosition) && IsFinite(probeForward))
            {
                return true;
            }
        }

        error = "probe_cube_not_found";
        return false;
    }

    float ComputeProbeAngleErrorDeg(Vector3 probePosition, Vector3 probeForward, Vector3 targetPosition)
    {
        Vector3 desired = targetPosition - probePosition;
        if (desired.sqrMagnitude < 1e-9f)
        {
            return 0f;
        }
        if (probeForward.sqrMagnitude < 1e-9f)
        {
            return 180f;
        }
        return Vector3.Angle(probeForward.normalized, desired.normalized);
    }

    string GetRuntimeStatePath()
    {
        return Path.Combine(persistentRootPath, RuntimeStateFileName);
    }

    string GetRuntimeStateModelsDirPath()
    {
        return Path.Combine(persistentRootPath, RuntimeStateModelsDirName);
    }

    int SnapshotRuntimeModelFiles(RuntimeState state)
    {
        if (state == null)
        {
            return 0;
        }
        int copied = 0;
        string snapshotDir = GetRuntimeStateModelsDirPath();
        Directory.CreateDirectory(snapshotDir);
        foreach (var oldFile in Directory.GetFiles(snapshotDir))
        {
            File.Delete(oldFile);
        }

        var filesToCopy = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string nameTxt = Path.Combine(persistentRootPath, "name.txt");
        if (File.Exists(nameTxt))
        {
            filesToCopy.Add(nameTxt);
            state.model_file_entries.Add(new RuntimeModelFile
            {
                model_name = "name_mapping",
                file_name = "name.txt",
                source_path = nameTxt,
                snapshot_name = "name.txt"
            });
        }

        var modelSourceSnapshot = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        lock (loadedModelPathLock)
        {
            foreach (var kv in loadedModelPathCache)
            {
                modelSourceSnapshot[kv.Key] = kv.Value;
            }
        }

        lock (loadedModelsLock)
        {
            foreach (var modelName in loadedModels.Keys)
            {
                if (string.IsNullOrWhiteSpace(modelName))
                {
                    continue;
                }
                string resolved = null;
                if (modelSourceSnapshot.TryGetValue(modelName, out var sourcePath) && File.Exists(sourcePath))
                {
                    resolved = sourcePath;
                }
                else
                {
                    string exact = Path.Combine(persistentRootPath, modelName + ".obj");
                    if (File.Exists(exact))
                    {
                        resolved = exact;
                    }
                    else
                    {
                        foreach (var candidate in Directory.GetFiles(persistentRootPath, "*.obj"))
                        {
                            if (string.Equals(Path.GetFileNameWithoutExtension(candidate), modelName, StringComparison.OrdinalIgnoreCase))
                            {
                                resolved = candidate;
                                break;
                            }
                        }
                    }
                }

                if (string.IsNullOrWhiteSpace(resolved) || !File.Exists(resolved))
                {
                    continue;
                }

                filesToCopy.Add(resolved);
                string fileName = Path.GetFileName(resolved);
                state.model_file_entries.Add(new RuntimeModelFile
                {
                    model_name = modelName,
                    file_name = fileName,
                    source_path = resolved,
                    snapshot_name = fileName
                });
            }
        }

        foreach (var src in filesToCopy)
        {
            if (!File.Exists(src))
            {
                continue;
            }
            string dst = Path.Combine(snapshotDir, Path.GetFileName(src));
            File.Copy(src, dst, true);
            state.model_files.Add(Path.GetFileName(src));
            copied++;
        }
        return copied;
    }

    int RestoreRuntimeModelFiles(RuntimeState state)
    {
        if (state == null)
        {
            return 0;
        }

        string snapshotDir = GetRuntimeStateModelsDirPath();
        int loaded = 0;

        List<RuntimeModelFile> entries;
        if (state.model_file_entries != null && state.model_file_entries.Count > 0)
        {
            entries = state.model_file_entries
                .Where(e => e != null && !string.IsNullOrWhiteSpace(e.file_name))
                .OrderBy(e => string.Equals(e.file_name, "name.txt", StringComparison.OrdinalIgnoreCase) ? 0 : 1)
                .ToList();
        }
        else
        {
            entries = (state.model_files ?? new List<string>())
                .Where(f => !string.IsNullOrWhiteSpace(f))
                .Select(f => new RuntimeModelFile
                {
                    model_name = Path.GetFileNameWithoutExtension(f).ToLowerInvariant(),
                    file_name = Path.GetFileName(f),
                    source_path = string.Empty,
                    snapshot_name = Path.GetFileName(f),
                })
                .OrderBy(e => string.Equals(e.file_name, "name.txt", StringComparison.OrdinalIgnoreCase) ? 0 : 1)
                .ToList();
        }

        foreach (var entry in entries)
        {
            string full = ResolveRuntimeModelFilePath(entry, snapshotDir);
            if (!File.Exists(full))
            {
                Debug.LogWarning($"⚠️ Runtime state model file missing: file={entry.file_name}, source={entry.source_path}, snapshot={entry.snapshot_name}");
                continue;
            }

            if (entry.file_name.EndsWith(".txt", StringComparison.OrdinalIgnoreCase))
            {
                if (string.Equals(Path.GetFileName(entry.file_name), "name.txt", StringComparison.OrdinalIgnoreCase))
                {
                    int nameCount = 0;
                    lock (skinChildNames)
                    {
                        skinChildNames.Clear();
                        skinChildNames.AddRange(File.ReadAllLines(full)
                            .Where(l => !string.IsNullOrWhiteSpace(l))
                            .Select(l => l.Trim()));
                        nameCount = skinChildNames.Count;
                    }
                    Debug.Log("📃 name.txt restored with " + nameCount + " names.");
                    GameObject skinObj = null;
                    lock (loadedModelsLock)
                    {
                        loadedModels.TryGetValue("skin", out skinObj);
                    }
                    if (skinObj != null)
                    {
                        ApplySkinChildNamesIfAvailable(skinObj);
                        RefreshModelVisualCache("skin");
                        RebuildModelInfoCache("skin", skinObj);
                    }
                    loaded++;
                }
                continue;
            }

            if (entry.file_name.EndsWith(".obj", StringComparison.OrdinalIgnoreCase))
            {
                LoadAndShowModel(full, Path.GetFileName(entry.file_name));
                loaded++;
            }
        }
        return loaded;
    }

    string ResolveRuntimeModelFilePath(RuntimeModelFile entry, string snapshotDir)
    {
        if (entry == null)
        {
            return string.Empty;
        }
        if (!string.IsNullOrWhiteSpace(entry.source_path) && File.Exists(entry.source_path))
        {
            return entry.source_path;
        }

        string snap = !string.IsNullOrWhiteSpace(entry.snapshot_name)
            ? Path.Combine(snapshotDir, entry.snapshot_name)
            : string.Empty;
        if (!string.IsNullOrWhiteSpace(snap) && File.Exists(snap))
        {
            return snap;
        }

        string byName = Path.Combine(snapshotDir, entry.file_name ?? string.Empty);
        if (File.Exists(byName))
        {
            return byName;
        }
        return string.Empty;
    }

    void CollectRuntimeChildVisuals(RuntimeState state)
    {
        if (state == null)
        {
            return;
        }
        List<KeyValuePair<string, GameObject>> snapshot;
        lock (loadedModelsLock)
        {
            snapshot = loadedModels.ToList();
        }

        foreach (var kv in snapshot)
        {
            string modelName = kv.Key;
            GameObject model = kv.Value;
            if (model == null)
            {
                continue;
            }
            foreach (Transform child in model.transform)
            {
                var renderer = child.GetComponent<MeshRenderer>();
                if (renderer == null || renderer.material == null)
                {
                    continue;
                }
                Color c = renderer.material.color;
                state.child_visuals.Add(new RuntimeChildVisual
                {
                    model_name = modelName,
                    child_name = child.name,
                    r = c.r,
                    g = c.g,
                    b = c.b,
                    a = c.a,
                });
            }
        }
    }

    void SetPendingVisualRestore(RuntimeState state)
    {
        pendingModelVisualRestore.Clear();
        pendingChildVisualRestore.Clear();

        if (state == null)
        {
            return;
        }

        if (state.model_visuals != null)
        {
            foreach (var mv in state.model_visuals)
            {
                if (mv == null || string.IsNullOrWhiteSpace(mv.name))
                {
                    continue;
                }
                pendingModelVisualRestore[mv.name.ToLowerInvariant()] = new ModelVisualState
                {
                    r = mv.r,
                    g = mv.g,
                    b = mv.b,
                    a = mv.a,
                };
            }
        }

        if (state.child_visuals != null)
        {
            foreach (var cv in state.child_visuals)
            {
                if (cv == null || string.IsNullOrWhiteSpace(cv.model_name) || string.IsNullOrWhiteSpace(cv.child_name))
                {
                    continue;
                }
                string modelName = cv.model_name.ToLowerInvariant();
                if (!pendingChildVisualRestore.TryGetValue(modelName, out var childMap))
                {
                    childMap = new Dictionary<string, ModelVisualState>(StringComparer.OrdinalIgnoreCase);
                    pendingChildVisualRestore[modelName] = childMap;
                }
                childMap[cv.child_name] = new ModelVisualState
                {
                    r = cv.r,
                    g = cv.g,
                    b = cv.b,
                    a = cv.a,
                };
            }
        }
    }

    void ApplyPendingVisualsToModel(string modelName, GameObject model)
    {
        if (string.IsNullOrWhiteSpace(modelName) || model == null)
        {
            return;
        }
        modelName = modelName.ToLowerInvariant();

        if (pendingChildVisualRestore.TryGetValue(modelName, out var childStates))
        {
            foreach (var childKv in childStates)
            {
                Transform child = model.transform.Find(childKv.Key);
                if (child == null)
                {
                    continue;
                }
                var renderer = child.GetComponent<MeshRenderer>();
                if (renderer == null || renderer.material == null)
                {
                    continue;
                }
                var st = childKv.Value;
                var c = renderer.material.color;
                c.r = st.r;
                c.g = st.g;
                c.b = st.b;
                renderer.material.color = c;
                if (st.a < 0.999f)
                {
                    SetMaterialTransparent(renderer.material, st.a);
                }
                else
                {
                    SetMaterialOpaque(renderer.material);
                    c = renderer.material.color;
                    c.a = 1f;
                    renderer.material.color = c;
                }
            }
            pendingChildVisualRestore.Remove(modelName);
        }

        if (pendingModelVisualRestore.TryGetValue(modelName, out var modelState))
        {
            ApplyModelColor(modelName, new Color(modelState.r, modelState.g, modelState.b, 1f));
            ApplyModelOpacity(modelName, modelState.a);
            pendingModelVisualRestore.Remove(modelName);
        }
        RefreshModelVisualCache(modelName);
    }

    Dictionary<string, object> SaveRuntimeStateResponse()
    {
        try
        {
            var state = new RuntimeState();
            foreach (var go in pointStack.Reverse())
            {
                if (go == null) continue;
                var p = go.transform.position;
                state.points.Add(new float[] { p.x, p.y, p.z });
            }

            GameObject cube = GameObject.Find("V2/Cube");
            var controller = cube != null ? cube.GetComponentInParent<IRToolTrack.IRToolController>() : null;
            Vector3 offset = controller != null ? controller.ManualOffset : Vector3.zero;
            state.probe_offset = new float[] { offset.x, offset.y, offset.z };

            lock (modelVisualLock)
            {
                foreach (var kv in modelVisualCache)
                {
                    state.model_visuals.Add(new RuntimeModelVisual
                    {
                        name = kv.Key,
                        r = kv.Value.r,
                        g = kv.Value.g,
                        b = kv.Value.b,
                        a = kv.Value.a
                    });
                }
            }
            CollectRuntimeChildVisuals(state);
            int modelFiles = SnapshotRuntimeModelFiles(state);
            state.saved_ms = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

            string path = GetRuntimeStatePath();
            File.WriteAllText(path, JsonConvert.SerializeObject(state, Formatting.Indented), Encoding.UTF8);
            Debug.Log($"💾 Runtime state saved: {path}");
            Announce("保存状态成功");
            return new Dictionary<string, object>
            {
                ["ok"] = true,
                ["type"] = "save_runtime_state_ack",
                ["status"] = "done",
                ["file"] = path,
                ["points"] = state.points.Count,
                ["model_files"] = modelFiles,
                ["model_visuals"] = state.model_visuals.Count,
                ["child_visuals"] = state.child_visuals.Count,
                ["model_file_entries"] = state.model_file_entries.Count
            };
        }
        catch (Exception ex)
        {
            Debug.LogError($"❌ Save runtime state failed: {ex}");
            return new Dictionary<string, object>
            {
                ["ok"] = false,
                ["type"] = "save_runtime_state_ack",
                ["status"] = "failed",
                ["error"] = "save_runtime_state_failed"
            };
        }
    }

    Dictionary<string, object> LoadRuntimeStateResponse()
    {
        return LoadRuntimeStateCore(true);
    }

    void LoadRuntimeStateIfExists()
    {
        var resp = LoadRuntimeStateCore(false);
        if (resp.TryGetValue("ok", out var okObj) && Convert.ToBoolean(okObj))
        {
            Debug.Log("✅ Runtime state auto-loaded");
        }
    }

    Dictionary<string, object> LoadRuntimeStateCore(bool explicitCall)
    {
        string path = GetRuntimeStatePath();
        if (!File.Exists(path))
        {
            if (explicitCall)
            {
                return new Dictionary<string, object>
                {
                    ["ok"] = false,
                    ["type"] = "load_runtime_state_ack",
                    ["status"] = "failed",
                    ["error"] = "runtime_state_not_found"
                };
            }
            return new Dictionary<string, object> { ["ok"] = false, ["error"] = "runtime_state_not_found" };
        }

        try
        {
            var state = JsonConvert.DeserializeObject<RuntimeState>(File.ReadAllText(path, Encoding.UTF8));
            if (state == null)
            {
                return new Dictionary<string, object>
                {
                    ["ok"] = false,
                    ["type"] = "load_runtime_state_ack",
                    ["status"] = "failed",
                    ["error"] = "runtime_state_parse_failed"
                };
            }

            SetPendingVisualRestore(state);

            while (pointStack.Count > 0)
            {
                var obj = pointStack.Pop();
                if (obj != null) Destroy(obj);
            }
            addedPointCount = 0;
            if (state.points != null)
            {
                foreach (var arr in state.points)
                {
                    if (arr == null || arr.Length < 3) continue;
                    TrySpawnGreenSphereAtPosition(new Vector3(arr[0], arr[1], arr[2]), out _);
                }
            }
            RefreshPointCacheFromStack();
            UpdateInfoMessage();

            GameObject cube = GameObject.Find("V2/Cube");
            var controller = cube != null ? cube.GetComponentInParent<IRToolTrack.IRToolController>() : null;
            if (controller != null && state.probe_offset != null && state.probe_offset.Length >= 3)
            {
                controller.ResetManualOffset();
                controller.AddManualOffset(new Vector3(state.probe_offset[0], state.probe_offset[1], state.probe_offset[2]));
            }

            int restoredModelFiles = RestoreRuntimeModelFiles(state);
            // Apply immediately for already loaded models; newly restored models will apply in DelayedLoadModel.
            List<KeyValuePair<string, GameObject>> loadedSnapshot;
            lock (loadedModelsLock)
            {
                loadedSnapshot = loadedModels.ToList();
            }
            foreach (var kv in loadedSnapshot)
            {
                ApplyPendingVisualsToModel(kv.Key, kv.Value);
            }

            Debug.Log($"📂 Runtime state loaded: {path}, points={addedPointCount}");
            Announce("读取状态成功");
            return new Dictionary<string, object>
            {
                ["ok"] = true,
                ["type"] = "load_runtime_state_ack",
                ["status"] = "done",
                ["file"] = path,
                ["points"] = addedPointCount,
                ["model_files"] = restoredModelFiles,
                ["pending_model_visuals"] = pendingModelVisualRestore.Count,
                ["pending_child_visual_models"] = pendingChildVisualRestore.Count
            };
        }
        catch (Exception ex)
        {
            Debug.LogError($"❌ Load runtime state failed: {ex}");
            return new Dictionary<string, object>
            {
                ["ok"] = false,
                ["type"] = "load_runtime_state_ack",
                ["status"] = "failed",
                ["error"] = "load_runtime_state_failed"
            };
        }
    }

    int GetRequiredPointCount()
    {
        lock (requiredPointsLock)
        {
            return requiredPointsCache;
        }
    }

    void ResetRequiredPointsCache()
    {
        lock (requiredPointsLock)
        {
            requiredPointsCache = 0;
            markLoadedCache = false;
            markChildCountCache = 0;
            uploadedMarkPointsLoadedCache = false;
            uploadedMarkPointCountCache = 0;
        }
        Debug.Log("📐 Required points cache reset (mark not loaded)");
    }

    void UpdateRequiredPointsCacheFromMarkModel(GameObject markModel)
    {
        if (markModel == null)
        {
            ResetRequiredPointsCache();
            return;
        }

        lock (requiredPointsLock)
        {
            if (uploadedMarkPointsLoadedCache && uploadedMarkPointCountCache > 0)
            {
                requiredPointsCache = uploadedMarkPointCountCache;
                markLoadedCache = true;
                markChildCountCache = uploadedMarkPointCountCache;
                Debug.Log($"📐 Required points keep uploaded mark points: required={requiredPointsCache}");
                return;
            }
        }

        int childCount = markModel.transform.childCount;
        int count = 0;
        foreach (Transform child in markModel.transform)
        {
            if (child.GetComponent<Renderer>() != null)
            {
                count++;
            }
        }

        lock (requiredPointsLock)
        {
            requiredPointsCache = count;
            markLoadedCache = true;
            markChildCountCache = childCount;
        }
        Debug.Log($"📐 Required points cache updated: required={count}, mark_child_count={childCount}");
    }

    Dictionary<string, object> GetProbeStateResponse()
    {
        lock (probeStateLock)
        {
            if (!hasProbeStateCache)
            {
                return new Dictionary<string, object>
                {
                    ["ok"] = false,
                    ["type"] = "get_probe_state_ack",
                    ["error"] = "probe_state_not_ready"
                };
            }

            return new Dictionary<string, object>
            {
                ["ok"] = true,
                ["type"] = "get_probe_state_ack",
                ["x"] = probeDisplayPosCache.x,
                ["y"] = probeDisplayPosCache.y,
                ["z"] = probeDisplayPosCache.z,
                ["display_x"] = probeDisplayPosCache.x,
                ["display_y"] = probeDisplayPosCache.y,
                ["display_z"] = probeDisplayPosCache.z,
                ["raw_x"] = probeRawPosCache.x,
                ["raw_y"] = probeRawPosCache.y,
                ["raw_z"] = probeRawPosCache.z,
                ["offset_x"] = probeOffsetCache.x,
                ["offset_y"] = probeOffsetCache.y,
                ["offset_z"] = probeOffsetCache.z
            };
        }
    }

    Dictionary<string, object> ResetProbeOffsetResponse()
    {
        GameObject cube = GameObject.Find("V2/Cube");
        if (cube == null)
        {
            return new Dictionary<string, object>
            {
                ["ok"] = false,
                ["type"] = "reset_probe_offset_ack",
                ["status"] = "failed",
                ["error"] = "probe_cube_not_found",
            };
        }
        var controller = cube.GetComponentInParent<IRToolTrack.IRToolController>();
        if (controller == null)
        {
            return new Dictionary<string, object>
            {
                ["ok"] = false,
                ["type"] = "reset_probe_offset_ack",
                ["status"] = "failed",
                ["error"] = "probe_controller_not_found",
            };
        }

        controller.ResetManualOffset();
        Vector3 display = cube.transform.position;
        Vector3 raw = display;
        UpdateProbeStateCache(raw, display, Vector3.zero, "reset_probe_offset");
        return new Dictionary<string, object>
        {
            ["ok"] = true,
            ["type"] = "reset_probe_offset_ack",
            ["status"] = "done",
            ["raw_x"] = raw.x,
            ["raw_y"] = raw.y,
            ["raw_z"] = raw.z,
            ["display_x"] = display.x,
            ["display_y"] = display.y,
            ["display_z"] = display.z,
            ["offset_x"] = 0f,
            ["offset_y"] = 0f,
            ["offset_z"] = 0f,
        };
    }

    string NormalizeMoveFrame(string moveFrame)
    {
        string frame = (moveFrame ?? "").Trim().ToLowerInvariant();
        if (frame == "local")
        {
            return "local";
        }
        return "world";
    }

    Dictionary<string, object> MoveProbeAndGetResponse(Vector3 delta, string cmdType, float stepMeters, string moveFrame)
    {
        GameObject cube = GameObject.Find("V2/Cube");
        if (cube == null)
        {
            return new Dictionary<string, object>
            {
                ["ok"] = false,
                ["type"] = cmdType + "_ack",
                ["error"] = "probe_cube_not_found"
            };
        }

        Vector3 frameDelta = delta;
        if (NormalizeMoveFrame(moveFrame) == "local")
        {
            frameDelta = cube.transform.TransformVector(delta);
        }

        Vector3 before = cube.transform.position;
        Vector3 reportedAfter = before;
        Vector3 finalOffset = Vector3.zero;
        var controller = cube.GetComponentInParent<IRToolTrack.IRToolController>();
        if (controller != null)
        {
            Vector3 offsetBefore = controller.ManualOffset;
            controller.AddManualOffset(frameDelta);
            Vector3 offsetAfter = controller.ManualOffset;
            finalOffset = offsetAfter;
            // 立即可视化位移，避免等待追踪帧更新时用户看不到移动
            controller.transform.position += frameDelta;
            reportedAfter = cube.transform.position;
            Debug.Log($"🧭 Probe offset updated via IRToolController: before=({offsetBefore.x:F4},{offsetBefore.y:F4},{offsetBefore.z:F4}), after=({offsetAfter.x:F4},{offsetAfter.y:F4},{offsetAfter.z:F4})");
        }
        else
        {
            cube.transform.position += frameDelta;
            reportedAfter = cube.transform.position;
            finalOffset = Vector3.zero;
            Debug.Log("🧭 Probe moved directly because IRToolController not found in parent");
        }

        Vector3 rawPos = reportedAfter - finalOffset;
        Debug.Log($"🧭 Probe moved {cmdType}[{NormalizeMoveFrame(moveFrame)}]: ({before.x:F4},{before.y:F4},{before.z:F4}) -> ({reportedAfter.x:F4},{reportedAfter.y:F4},{reportedAfter.z:F4}), actualCube=({cube.transform.position.x:F4},{cube.transform.position.y:F4},{cube.transform.position.z:F4})");
        UpdateProbeStateCache(rawPos, reportedAfter, finalOffset, cmdType);

        return new Dictionary<string, object>
        {
            ["ok"] = true,
            ["type"] = cmdType + "_ack",
            ["x"] = reportedAfter.x,
            ["y"] = reportedAfter.y,
            ["z"] = reportedAfter.z,
            ["display_x"] = reportedAfter.x,
            ["display_y"] = reportedAfter.y,
            ["display_z"] = reportedAfter.z,
            ["raw_x"] = rawPos.x,
            ["raw_y"] = rawPos.y,
            ["raw_z"] = rawPos.z,
            ["offset_x"] = finalOffset.x,
            ["offset_y"] = finalOffset.y,
            ["offset_z"] = finalOffset.z,
            ["step_m"] = stepMeters,
            ["move_frame"] = NormalizeMoveFrame(moveFrame)
        };
    }

    float ResolveStepMeters(HololensCommand command)
    {
        float mm = command != null ? command.step_mm : 0f;
        if (float.IsNaN(mm) || float.IsInfinity(mm) || mm <= 0f)
        {
            mm = ProbeStepMeters * 1000f;
        }

        // 防止异常输入导致大跳变，限制在 0.1mm~20mm
        mm = Mathf.Clamp(mm, 0.1f, 20f);
        return mm / 1000f;
    }

    void UpdateProbeStateCache(Vector3 rawPos, Vector3 displayPos, Vector3 offset, string source)
    {
        lock (probeStateLock)
        {
            probeRawPosCache = rawPos;
            probeDisplayPosCache = displayPos;
            probeOffsetCache = offset;
            hasProbeStateCache = true;
        }
        Debug.Log($"🧭 Probe cache updated ({source}): raw=({rawPos.x:F4},{rawPos.y:F4},{rawPos.z:F4}), display=({displayPos.x:F4},{displayPos.y:F4},{displayPos.z:F4}), offset=({offset.x:F4},{offset.y:F4},{offset.z:F4})");
    }

    bool TryRemoveLastGreenSphere(out Vector3 removedPos)
    {
        removedPos = Vector3.zero;
        if (pointStack.Count > 0)
        {
            GameObject lastSphere = pointStack.Pop();
            removedPos = lastSphere.transform.position;
            Destroy(lastSphere);
            addedPointCount--;
            Debug.Log($"❎ 删除了第 {addedPointCount + 1} 个绿色小球");
            Announce("删除控制点成功");
            RefreshPointCacheFromStack();
            UpdateInfoMessage();
            return true;
        }

        Debug.Log("⚠️ 没有可删除的小球");
        UpdateInfoMessage();
        return false;
    }

    public  void RemoveLastGreenSphere()
    {
        TryRemoveLastGreenSphere(out _);
    }

    public void RemovePoint() {
        Debug.LogWarning("remove point");
        UnityMainThreadDispatcher.Instance().Enqueue(() =>
        {
            RemoveLastGreenSphere();
        });
    }

    public void AddPoint() {
        Debug.LogWarning("add point");
        UnityMainThreadDispatcher.Instance().Enqueue(() =>
        {
            SpawnGreenSphereAtCube();
        });
    }

    bool TrySpawnGreenSphereAtCube(out Vector3 spawnedPos)
    {
        spawnedPos = Vector3.zero;
        GameObject cube = GameObject.Find("V2/Cube");
        if (cube == null)
        {
            Debug.LogWarning("❌ 未找到 V2/Cube");
            return false;
        }

        return TrySpawnGreenSphereAtPosition(cube.transform.position, out spawnedPos);
    }

    bool TrySpawnGreenSphereAtPosition(Vector3 position, out Vector3 spawnedPos)
    {
        spawnedPos = position;
        if (!IsFinite(position))
        {
            return false;
        }
        GameObject sphere = GameObject.CreatePrimitive(PrimitiveType.Sphere);
        sphere.transform.position = position;
        sphere.transform.localScale = Vector3.one * 0.01f;

        Renderer renderer = sphere.GetComponent<Renderer>();
        if (renderer != null)
        {
            renderer.material.color = Color.green;
        }
        sphere.name = "GreenSphere_" + (++addedPointCount);

        pointStack.Push(sphere);
        RefreshPointCacheFromStack();

        Debug.Log($"✅ 添加了第 {addedPointCount} 个绿色小球");
        Announce("添加控制点成功");
        UpdateInfoMessage();
        return true;
    }

    void RefreshPointCacheFromStack()
    {
        var list = pointStack.Reverse().Select(go => go.transform.position).ToList();
        lock (pointCacheLock)
        {
            pointPosCache = list;
            pointCountCache = addedPointCount;
        }
        Debug.Log($"📍 Point cache updated: count={pointCountCache}");
    }

    void SpawnGreenSphereAtCube()
    {
        TrySpawnGreenSphereAtCube(out _);
    }

    MeshRenderer FindChildRenderer(string modelName, string childName)
    {
        if (string.IsNullOrWhiteSpace(modelName) || string.IsNullOrWhiteSpace(childName))
        {
            return null;
        }
        GameObject model = null;
        lock (loadedModelsLock)
        {
            loadedModels.TryGetValue(modelName.ToLowerInvariant(), out model);
        }
        if (model == null)
        {
            return null;
        }

        Transform child = model.transform.Find(childName);
        if (child == null)
        {
            return null;
        }
        return child.GetComponent<MeshRenderer>();
    }

    Dictionary<string, object> SetChildColorResponse(HololensCommand command)
    {
        string modelName = (command.model_name ?? "").ToLowerInvariant();
        string childName = command.child_name ?? "";
        var renderer = FindChildRenderer(modelName, childName);
        if (renderer == null || renderer.material == null)
        {
            return new Dictionary<string, object>
            {
                ["ok"] = false,
                ["type"] = "set_child_color_ack",
                ["error"] = "child_renderer_not_found",
                ["model_name"] = modelName,
                ["child_name"] = childName
            };
        }
        Color c = renderer.material.color;
        c.r = Mathf.Clamp01(command.colorR);
        c.g = Mathf.Clamp01(command.colorG);
        c.b = Mathf.Clamp01(command.colorB);
        renderer.material.color = c;
        RefreshModelVisualCache(modelName);
        return new Dictionary<string, object>
        {
            ["ok"] = true,
            ["type"] = "set_child_color_ack",
            ["model_name"] = modelName,
            ["child_name"] = childName,
            ["r"] = c.r,
            ["g"] = c.g,
            ["b"] = c.b,
            ["a"] = c.a
        };
    }

    Dictionary<string, object> CycleChildOpacityResponse(HololensCommand command)
    {
        string modelName = (command.model_name ?? "").ToLowerInvariant();
        string childName = command.child_name ?? "";
        var renderer = FindChildRenderer(modelName, childName);
        if (renderer == null || renderer.material == null)
        {
            return new Dictionary<string, object>
            {
                ["ok"] = false,
                ["type"] = "cycle_child_opacity_ack",
                ["error"] = "child_renderer_not_found",
                ["model_name"] = modelName,
                ["child_name"] = childName
            };
        }
        float nextAlpha = NextOpacityAlpha(renderer.material.color.a);
        if (nextAlpha < 0.999f)
        {
            SetMaterialTransparent(renderer.material, nextAlpha);
        }
        else
        {
            SetMaterialOpaque(renderer.material);
            var c = renderer.material.color;
            c.a = 1f;
            renderer.material.color = c;
        }
        RefreshModelVisualCache(modelName);
        return new Dictionary<string, object>
        {
            ["ok"] = true,
            ["type"] = "cycle_child_opacity_ack",
            ["model_name"] = modelName,
            ["child_name"] = childName,
            ["a"] = nextAlpha,
            ["opacity_state"] = OpacityStateLabel(nextAlpha)
        };
    }

    void ApplyModelColor(string modelName, Color targetColor)
    {
        GameObject model = null;
        lock (loadedModelsLock)
        {
            loadedModels.TryGetValue(modelName, out model);
        }
        if (model == null)
        {
            Debug.LogWarning($"⚠️ set_model_color: model not found: {modelName}");
            return;
        }

        foreach (var renderer in model.GetComponentsInChildren<MeshRenderer>(true))
        {
            if (renderer.material == null) continue;
            var c = renderer.material.color;
            c.r = targetColor.r;
            c.g = targetColor.g;
            c.b = targetColor.b;
            renderer.material.color = c;
        }
    }

    void ApplyModelOpacity(string modelName, float alpha)
    {
        GameObject model = null;
        lock (loadedModelsLock)
        {
            loadedModels.TryGetValue(modelName, out model);
        }
        if (model == null)
        {
            Debug.LogWarning($"⚠️ cycle_model_opacity: model not found: {modelName}");
            return;
        }

        foreach (var renderer in model.GetComponentsInChildren<MeshRenderer>(true))
        {
            if (renderer.material == null) continue;
            if (alpha < 0.999f)
            {
                SetMaterialTransparent(renderer.material, alpha);
            }
            else
            {
                SetMaterialOpaque(renderer.material);
                var c = renderer.material.color;
                c.a = 1f;
                renderer.material.color = c;
            }
        }
    }

    void RefreshModelVisualCache(string modelName)
    {
        GameObject model = null;
        lock (loadedModelsLock)
        {
            loadedModels.TryGetValue(modelName, out model);
        }
        if (model == null)
        {
            return;
        }
        var renderer = model.GetComponentsInChildren<MeshRenderer>(true).FirstOrDefault(r => r.material != null);
        if (renderer == null || renderer.material == null)
        {
            return;
        }
        var c = renderer.material.color;
        lock (modelVisualLock)
        {
            modelVisualCache[modelName] = new ModelVisualState
            {
                r = c.r,
                g = c.g,
                b = c.b,
                a = c.a,
            };
        }
    }

    float NextOpacityAlpha(float currentAlpha)
    {
        if (currentAlpha >= 0.65f) return 0.3f;   // 不透明 -> 半透明
        if (currentAlpha > 0.05f) return 0.0f;    // 半透明 -> 透明
        return 1.0f;                               // 透明 -> 不透明
    }

    string OpacityStateLabel(float alpha)
    {
        if (alpha >= 0.65f) return "不透明";
        if (alpha > 0.05f) return "半透明";
        return "透明";
    }

    void SetMaterialOpaque(Material mat)
    {
        mat.SetFloat("_Mode", 0);  // Opaque
        mat.SetInt("_SrcBlend", (int)UnityEngine.Rendering.BlendMode.One);
        mat.SetInt("_DstBlend", (int)UnityEngine.Rendering.BlendMode.Zero);
        mat.SetInt("_ZWrite", 1);
        mat.DisableKeyword("_ALPHATEST_ON");
        mat.DisableKeyword("_ALPHABLEND_ON");
        mat.DisableKeyword("_ALPHAPREMULTIPLY_ON");
        mat.renderQueue = -1;
    }


    void SetMaterialTransparent(Material mat, float alpha)
    {
        Color color = mat.color;
        color.a = alpha;
        mat.color = color;

        mat.SetFloat("_Mode", 3);
        mat.SetInt("_SrcBlend", (int)UnityEngine.Rendering.BlendMode.SrcAlpha);
        mat.SetInt("_DstBlend", (int)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
        mat.SetInt("_ZWrite", 0);
        mat.DisableKeyword("_ALPHATEST_ON");
        mat.EnableKeyword("_ALPHABLEND_ON");
        mat.DisableKeyword("_ALPHAPREMULTIPLY_ON");
        mat.renderQueue = 3000;
    }

    void RebuildModelInfoCache(string modelName, GameObject model)
    {
        if (string.IsNullOrWhiteSpace(modelName) || model == null)
        {
            return;
        }
        var childrenInfo = new List<Dictionary<string, object>>();
        foreach (Transform child in model.transform)
        {
            var renderer = child.GetComponent<MeshRenderer>();
            if (renderer == null)
            {
                continue;
            }

            var entry = new Dictionary<string, object> { ["name"] = child.name };
            if (renderer.material != null)
            {
                var c = renderer.material.color;
                entry["color"] = new float[] { c.r, c.g, c.b };
                entry["alpha"] = c.a;
            }
            childrenInfo.Add(entry);
        }
        lock (modelInfoLock)
        {
            modelInfoCache[modelName] = childrenInfo;
        }
    }

    void ApplySkinChildNamesIfAvailable(GameObject skinObj)
    {
        if (skinObj == null)
        {
            return;
        }

        List<string> nameSnapshotRaw;
        lock (skinChildNames)
        {
            nameSnapshotRaw = skinChildNames
                .Where(n => !string.IsNullOrWhiteSpace(n))
                .Select(n => n.Trim())
                .ToList();
        }

        var renderChildren = new List<Transform>();
        foreach (Transform child in skinObj.transform)
        {
            if (child.GetComponent<MeshRenderer>() != null)
            {
                renderChildren.Add(child);
            }
        }
        if (renderChildren.Count <= 0)
        {
            return;
        }

        // MRRegister当前导出契约：skin.obj = 皮肤+大脑，优先强制前两个可见子模型名。
        var nameSnapshot = new List<string>();
        if (renderChildren.Count >= 2)
        {
            nameSnapshot.Add("皮肤");
            nameSnapshot.Add("大脑");
        }
        else
        {
            nameSnapshot.Add("皮肤");
        }
        // 若还有更多可见子模型，附加name.txt剩余名称。
        if (nameSnapshotRaw.Count > 2)
        {
            nameSnapshot.AddRange(nameSnapshotRaw.Skip(2));
        }

        Debug.Log($"🎨 Processing skin model with {nameSnapshot.Count} mapped names, renderChildren={renderChildren.Count}");
        int count = 0;
        foreach (var child in renderChildren)
        {
            var renderer = child.GetComponent<MeshRenderer>();
            if (renderer != null && renderer.material != null && renderer.material.shader == null)
            {
                renderer.material.shader = Shader.Find("Standard");
            }

            if (count >= nameSnapshot.Count)
            {
                continue;
            }

            string newName = nameSnapshot[count];
            Debug.Log($"🔤 Renaming child {child.name} -> {newName}");
            child.name = newName;

            if (renderer != null && renderer.material != null)
            {
                Color colorToSet = Color.gray; // 默认色
                switch (newName)
                {
                    case "皮肤":
                        colorToSet = new Color(1.0f, 0.8f, 0.6f); // 浅肤色
                        break;
                    case "大脑":
                        colorToSet = new Color(0.92f, 0.92f, 0.92f); // 浅灰白
                        break;
                    case "血肿":
                        colorToSet = new Color(0.6f, 0.0f, 0.0f); // 暗红
                        break;
                    case "通道":
                        colorToSet = new Color(0.0f, 0.6f, 1.0f); // 蓝青色
                        break;
                }
                renderer.material.color = colorToSet;
                Debug.Log($"🎨 Set color of {newName} to {colorToSet}");
            }

            count++;
        }
        Debug.Log($"✅ Skin model processing completed: {count} children renamed");
    }


    void ListenForHeartbeat()
    {
        heartbeatListener = new TcpListener(IPAddress.Any, heartbeatPort);
        heartbeatListener.Start();
        while (true)
        {
            TcpClient client = heartbeatListener.AcceptTcpClient();
            lock (connectionLock) heartbeatClients.Add(client);
            ThreadPool.QueueUserWorkItem(SendHeartbeat, client);
        }
    }

    void SendHeartbeat(object obj)
    {
        TcpClient client = obj as TcpClient;
        using NetworkStream stream = client.GetStream();
        using StreamWriter writer = new(stream, Encoding.UTF8) { AutoFlush = true };

        try
        {
            while (true)
            {
                string json;
                lock (modelInfoLock)
                {
                    // 🔧 只发送 skin 模型的数据
                    if (modelInfoCache.TryGetValue("skin", out var skinInfo))
                    {
                        var filtered = new Dictionary<string, List<Dictionary<string, object>>>
                    {
                        { "skin", skinInfo }
                    };
                        json = JsonConvert.SerializeObject(filtered);
                    }
                    else
                    {
                        json = "{}";
                    }
                }

                writer.WriteLine(json);
                Thread.Sleep(1000);
            }
        }
        catch (Exception ex)
        {
            Debug.LogError("Heartbeat lost: " + ex.Message);
        }
        finally
        {
            client.Close();
            lock (connectionLock) heartbeatClients.Remove(client);
        }
    }
    public bool LoadExportAssetsFromDirectory(string folderPath, out string message)
    {
        message = string.Empty;
        if (string.IsNullOrWhiteSpace(folderPath))
        {
            message = "folder_empty";
            return false;
        }

        string normalizedFolder;
        try
        {
            normalizedFolder = Path.GetFullPath(folderPath.Trim());
        }
        catch (Exception ex)
        {
            message = $"folder_invalid: {ex.Message}";
            return false;
        }

        if (!Directory.Exists(normalizedFolder))
        {
            message = $"folder_not_found: {normalizedFolder}";
            return false;
        }

        string namePath = Path.Combine(normalizedFolder, "name.txt");
        string skinPath = Path.Combine(normalizedFolder, "skin.obj");
        string markJsonPath = Path.Combine(normalizedFolder, "mark_points.json");
        string markCsvPath = Path.Combine(normalizedFolder, "mark_points.csv");

        if (!File.Exists(namePath))
        {
            message = $"name_missing: {namePath}";
            return false;
        }
        if (!File.Exists(skinPath))
        {
            message = $"skin_missing: {skinPath}";
            return false;
        }
        bool hasMarkJson = File.Exists(markJsonPath);
        bool hasMarkCsv = File.Exists(markCsvPath);
        if (!hasMarkJson && !hasMarkCsv)
        {
            message = $"mark_data_missing: {markJsonPath} | {markCsvPath}";
            return false;
        }

        try
        {
            var names = File.ReadAllLines(namePath)
                .Where(l => !string.IsNullOrWhiteSpace(l))
                .Select(l => l.Trim())
                .ToList();
            lock (skinChildNames)
            {
                skinChildNames.Clear();
                skinChildNames.AddRange(names);
            }
            Debug.Log($"📃 LoadExportAssetsFromDirectory loaded name.txt with {names.Count} entries: {namePath}");

            // 先加载 skin，再加载 mark 数据；skin 加载后会按 name.txt 重命名子模型。
            LoadAndShowModel(skinPath, "skin.obj");
            string pointPath = hasMarkJson ? markJsonPath : markCsvPath;
            string pointName = Path.GetFileName(pointPath);
            RemoveLoadedModelByName("mark");
            LoadMarkPointData(pointPath, pointName);
            message = $"ok: {normalizedFolder}, points={pointName}";

            return true;
        }
        catch (Exception ex)
        {
            message = $"load_failed: {ex.Message}";
            Debug.LogError($"❌ LoadExportAssetsFromDirectory failed: {message}");
            return false;
        }
    }

    void LoadAndShowModel(string path, string fileName)
    {
        string modelName = Path.GetFileNameWithoutExtension(fileName).ToLower();
        Debug.Log($"🎯 LoadAndShowModel: {fileName} -> {modelName}");

        GameObject oldObj = null;
        lock (loadedModelsLock)
        {
            loadedModels.TryGetValue(modelName, out oldObj);
        }
        if (oldObj != null)
        {
            Debug.Log($"🗑️ Destroying old model: {modelName}");
            Destroy(oldObj);
            lock (loadedModelsLock)
            {
                loadedModels.Remove(modelName);
            }
            lock (modelVisualLock)
            {
                modelVisualCache.Remove(modelName);
            }
            lock (loadedModelPathLock)
            {
                loadedModelPathCache.Remove(modelName);
            }
            if (modelName == "mark")
            {
                ResetRequiredPointsCache();
            }
        }

        Debug.Log($"🚀 Starting DelayedLoadModel coroutine for {modelName}");
        StartCoroutine(DelayedLoadModel(path, modelName));
    }

    IEnumerator DelayedLoadModel(string path, string modelName)
    {
        Debug.Log($"⏳ DelayedLoadModel started for: {modelName}");
        yield return new WaitForEndOfFrame();

        Debug.Log($"📦 Loading OBJ from: {path}");
        GameObject model = new Dummiesman.OBJLoader().Load(path);

        if (model == null)
        {
            Debug.LogError($"❌ Failed to load model: {modelName}");
            yield break;
        }

        Debug.Log($"✅ OBJ loaded successfully: {modelName}");
        model.name = modelName;

        Camera cam = Camera.main;
        if (cam != null)
        {
            Vector3 cameraPos = cam.transform.position;
            Vector3 cameraForward = cam.transform.forward;
            model.transform.position = cameraPos + cameraForward * 1.5f;
        }
        else
        {
            model.transform.position = new Vector3(0f, 0f, 1.5f);
            Debug.LogWarning("⚠️ Camera.main is null, fallback position applied");
        }
        model.transform.rotation = Quaternion.Euler(-90, 180, 0);
        model.transform.localScale = Vector3.one * 0.001f;
        DisableModelColliders(model);

        Debug.Log($"📍 Model position: {model.transform.position}");
        Debug.Log($"🔄 Model rotation: {model.transform.rotation.eulerAngles}");
        Debug.Log($"📏 Model scale: {model.transform.localScale}");

        lock (loadedModelsLock)
        {
            loadedModels[modelName] = model;
        }
        lock (loadedModelPathLock)
        {
            loadedModelPathCache[modelName] = path;
        }
        Debug.Log($"💾 Model added to loadedModels: {modelName}");
        if (modelName == "mark")
        {
            UpdateRequiredPointsCacheFromMarkModel(model);
        }

        if (modelName == "skin")
        {
            skinModel = model;
            Debug.Log($"💾 skinModel reference updated: {(skinModel != null)}");
        }

        if (modelName == "skin")
        {
            ApplySkinChildNamesIfAvailable(model);
        }
        if (modelName == "mark")
        {
            AlignMarkToSkinIfReady(model);
            int total = model.transform.childCount;
            int index = 0;

            foreach (Transform child in model.transform)
            {
                var renderer = child.GetComponent<MeshRenderer>();
                if (renderer != null && renderer.material != null)
                {
                    float t = total <= 1 ? 1.0f : (float)index / (total - 1);  // 范围 [0, 1]

                    // 黄色 (1.0, 0.92, 0.016) -> 白色 (1.0, 1.0, 1.0)
                    float r = 1.0f;
                    float g = Mathf.Lerp(0.92f, 1.0f, t);
                    float b = Mathf.Lerp(0.016f, 1.0f, t);

                    Color gradientColor = new Color(r, g, b);
                    renderer.material.color = gradientColor;
                    Vector3 center = renderer.bounds.center;
                    Debug.Log($" Mark子模型 {child.name} 的中心坐标: {center}");
                    index++;
                }
            }
        }
        else if (modelName == "skin")
        {
            GameObject markObj = null;
            GameObject markPointsObj = null;
            lock (loadedModelsLock)
            {
                loadedModels.TryGetValue("mark", out markObj);
                loadedModels.TryGetValue("mark_points", out markPointsObj);
            }
            if (markObj != null)
            {
                AlignMarkToSkinIfReady(markObj);
            }
            if (markPointsObj != null)
            {
                AlignMarkPointsToSkinIfReady(markPointsObj);
            }
        }

        ApplyPendingVisualsToModel(modelName, model);
        RefreshModelVisualCache(modelName);
        RebuildModelInfoCache(modelName, model);
    }

    void AlignMarkToSkinIfReady(GameObject markObj)
    {
        if (markObj == null)
        {
            return;
        }

        if (skinModel == null)
        {
            Debug.LogWarning("⚠️ mark 已加载，但 skin 尚未加载，延后对齐");
            return;
        }

        markObj.transform.position = skinModel.transform.position;
        markObj.transform.rotation = skinModel.transform.rotation;
        markObj.transform.localScale = skinModel.transform.localScale;
        Debug.Log("✅ mark 已对齐到 skin");
    }

    void DisableModelColliders(GameObject root)
    {
        if (root == null)
        {
            return;
        }

        int disabled = 0;
        try
        {
            foreach (var collider in root.GetComponentsInChildren<Collider>(true))
            {
                if (collider == null)
                {
                    continue;
                }
                collider.enabled = false;
                disabled++;
            }
        }
        catch (Exception ex)
        {
            Debug.LogWarning($"⚠️ DisableModelColliders failed: {ex.Message}");
            return;
        }

        if (disabled > 0)
        {
            Debug.Log($"🧩 Disabled {disabled} colliders for model: {root.name}");
        }
    }

    void LoadMarkPointData(string path, string fileName)
    {
        if (!TryParseMarkPointFile(path, out var points, out string parseErr))
        {
            Debug.LogError($"❌ Failed to parse mark point file: {fileName}, err={parseErr}");
            return;
        }

        if (points == null || points.Count <= 0)
        {
            Debug.LogWarning($"⚠️ Mark point file has no valid points: {fileName}");
            return;
        }

        GameObject oldObj = null;
        lock (loadedModelsLock)
        {
            loadedModels.TryGetValue("mark_points", out oldObj);
        }
        if (oldObj != null)
        {
            Destroy(oldObj);
            lock (loadedModelsLock)
            {
                loadedModels.Remove("mark_points");
            }
            lock (modelVisualLock)
            {
                modelVisualCache.Remove("mark_points");
            }
            lock (loadedModelPathLock)
            {
                loadedModelPathCache.Remove("mark_points");
            }
        }

        var model = new GameObject("mark_points");
        Transform anchor = null;
        lock (loadedModelsLock)
        {
            if (loadedModels.TryGetValue("skin", out var skinObj) && skinObj != null)
            {
                anchor = skinObj.transform;
            }
            else if (loadedModels.TryGetValue("mark", out var markObj) && markObj != null)
            {
                anchor = markObj.transform;
            }
        }

        if (anchor != null)
        {
            model.transform.position = anchor.position;
            model.transform.rotation = anchor.rotation;
            model.transform.localScale = anchor.localScale;
        }
        else
        {
            Camera cam = Camera.main;
            if (cam != null)
            {
                model.transform.position = cam.transform.position + cam.transform.forward * 1.5f;
            }
            else
            {
                model.transform.position = new Vector3(0f, 0f, 1.5f);
            }
            model.transform.rotation = Quaternion.Euler(-90f, 180f, 0f);
            model.transform.localScale = Vector3.one * 0.001f;
        }

        int idx = 0;
        foreach (var p in points)
        {
            GameObject sphere = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            sphere.name = string.IsNullOrWhiteSpace(p.name) ? $"P{idx + 1}" : p.name;
            sphere.transform.SetParent(model.transform, false);
            sphere.transform.localPosition = p.position_mm;
            sphere.transform.localScale = Vector3.one * Mathf.Max(1.0f, markPointRadiusMm * 2.0f);
            var renderer = sphere.GetComponent<Renderer>();
            if (renderer != null)
            {
                renderer.material.color = Color.yellow;
            }
            var collider = sphere.GetComponent<Collider>();
            if (collider != null)
            {
                collider.enabled = false;
            }
            idx++;
        }

        lock (loadedModelsLock)
        {
            loadedModels["mark_points"] = model;
        }
        lock (loadedModelPathLock)
        {
            loadedModelPathCache["mark_points"] = path;
        }
        RefreshModelVisualCache("mark_points");

        lock (requiredPointsLock)
        {
            uploadedMarkPointsLoadedCache = true;
            uploadedMarkPointCountCache = points.Count;
            requiredPointsCache = points.Count;
            markLoadedCache = true;
            markChildCountCache = points.Count;
        }

        AlignMarkPointsToSkinIfReady(model);

        var childrenInfo = new List<Dictionary<string, object>>();
        foreach (Transform child in model.transform)
        {
            var entry = new Dictionary<string, object> { ["name"] = child.name };
            var renderer = child.GetComponent<MeshRenderer>();
            if (renderer != null && renderer.material != null)
            {
                var c = renderer.material.color;
                entry["color"] = new float[] { c.r, c.g, c.b };
                entry["alpha"] = c.a;
            }
            childrenInfo.Add(entry);
        }
        lock (modelInfoLock)
        {
            modelInfoCache["mark_points"] = childrenInfo;
        }

        Debug.Log($"✅ Mark point data loaded: file={fileName}, count={points.Count}");
    }

    void AlignMarkPointsToSkinIfReady(GameObject markPointsObj)
    {
        if (markPointsObj == null)
        {
            return;
        }

        if (skinModel == null)
        {
            Debug.LogWarning("⚠️ mark_points 已加载，但 skin 尚未加载，延后对齐");
            return;
        }

        markPointsObj.transform.position = skinModel.transform.position;
        markPointsObj.transform.rotation = skinModel.transform.rotation;
        markPointsObj.transform.localScale = skinModel.transform.localScale;
        Debug.Log("✅ mark_points 已对齐到 skin");
    }

    void RemoveLoadedModelByName(string modelName)
    {
        if (string.IsNullOrWhiteSpace(modelName))
        {
            return;
        }
        string key = modelName.Trim().ToLowerInvariant();
        GameObject oldObj = null;
        lock (loadedModelsLock)
        {
            loadedModels.TryGetValue(key, out oldObj);
            if (oldObj != null)
            {
                loadedModels.Remove(key);
            }
        }
        if (oldObj != null)
        {
            Destroy(oldObj);
        }
        lock (modelVisualLock)
        {
            modelVisualCache.Remove(key);
        }
        lock (loadedModelPathLock)
        {
            loadedModelPathCache.Remove(key);
        }
        if (key == "mark" || key == "marker" || key == "mark_points")
        {
            ResetRequiredPointsCache();
        }
    }

    bool TryParseMarkPointFile(string path, out List<ParsedNamedPoint> points, out string error)
    {
        points = new List<ParsedNamedPoint>();
        error = null;
        try
        {
            string ext = Path.GetExtension(path).ToLowerInvariant();
            if (ext == ".json")
            {
                string json = File.ReadAllText(path, Encoding.UTF8);
                if (!TryParseMarkPointJson(json, out points, out error))
                {
                    return false;
                }
            }
            else if (ext == ".csv")
            {
                var lines = File.ReadAllLines(path, Encoding.UTF8);
                if (!TryParseMarkPointCsv(lines, out points, out error))
                {
                    return false;
                }
            }
            else
            {
                error = "unsupported_point_file_extension";
                return false;
            }

            if (points == null || points.Count <= 0)
            {
                error = "empty_points";
                return false;
            }
            NormalizePointUnitsToMillimeter(points);
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    bool TryParseMarkPointJson(string json, out List<ParsedNamedPoint> points, out string error)
    {
        points = new List<ParsedNamedPoint>();
        error = null;
        JToken token;
        try
        {
            token = JToken.Parse(json);
        }
        catch (Exception ex)
        {
            error = "json_parse_error: " + ex.Message;
            return false;
        }

        int idx = 0;
        if (token is JObject obj && obj["points"] != null)
        {
            token = obj["points"];
        }

        if (token is JArray arr)
        {
            foreach (var item in arr)
            {
                if (TryParseJsonPointItem(item, idx + 1, out var parsed))
                {
                    points.Add(parsed);
                    idx++;
                }
            }
        }
        else if (token is JObject objMap)
        {
            foreach (var prop in objMap.Properties())
            {
                if (TryParseJsonPointItem(prop.Value, idx + 1, out var parsed))
                {
                    parsed.name = string.IsNullOrWhiteSpace(parsed.name) ? prop.Name : parsed.name;
                    points.Add(parsed);
                    idx++;
                }
            }
        }

        if (points.Count <= 0)
        {
            error = "json_points_not_found";
            return false;
        }
        return true;
    }

    bool TryParseJsonPointItem(JToken item, int index, out ParsedNamedPoint point)
    {
        point = null;
        float x = 0f, y = 0f, z = 0f;
        string name = $"P{index}";

        if (item is JObject obj)
        {
            name = obj.Value<string>("name") ??
                   obj.Value<string>("label") ??
                   obj.Value<string>("id") ??
                   name;
            if (obj["x"] != null && obj["y"] != null && obj["z"] != null)
            {
                if (!TryParseFloatFlexible(obj["x"]?.ToString(), out x) ||
                    !TryParseFloatFlexible(obj["y"]?.ToString(), out y) ||
                    !TryParseFloatFlexible(obj["z"]?.ToString(), out z))
                {
                    return false;
                }
            }
            else if (obj["x_ras"] != null && obj["y_ras"] != null && obj["z_ras"] != null)
            {
                if (!TryParseFloatFlexible(obj["x_ras"]?.ToString(), out x) ||
                    !TryParseFloatFlexible(obj["y_ras"]?.ToString(), out y) ||
                    !TryParseFloatFlexible(obj["z_ras"]?.ToString(), out z))
                {
                    return false;
                }
            }
            else if (obj["position"] is JArray pos && pos.Count >= 3)
            {
                if (!TryParseFloatFlexible(pos[0]?.ToString(), out x) ||
                    !TryParseFloatFlexible(pos[1]?.ToString(), out y) ||
                    !TryParseFloatFlexible(pos[2]?.ToString(), out z))
                {
                    return false;
                }
            }
            else
            {
                return false;
            }
        }
        else if (item is JArray arr && arr.Count >= 3)
        {
            if (!TryParseFloatFlexible(arr[0]?.ToString(), out x) ||
                !TryParseFloatFlexible(arr[1]?.ToString(), out y) ||
                !TryParseFloatFlexible(arr[2]?.ToString(), out z))
            {
                return false;
            }
        }
        else
        {
            return false;
        }

        point = new ParsedNamedPoint
        {
            name = name,
            position_mm = new Vector3(x, y, z),
        };
        return true;
    }

    bool TryParseMarkPointCsv(string[] lines, out List<ParsedNamedPoint> points, out string error)
    {
        points = new List<ParsedNamedPoint>();
        error = null;
        int idx = 0;
        foreach (var raw in lines ?? Array.Empty<string>())
        {
            var line = (raw ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(line) || line.StartsWith("#"))
            {
                continue;
            }
            var parts = line.Split(new[] { ',', ';', '\t' }, StringSplitOptions.RemoveEmptyEntries)
                            .Select(p => p.Trim())
                            .ToArray();
            if (parts.Length < 3)
            {
                continue;
            }

            // 跳过表头
            string joined = string.Join(",", parts).ToLowerInvariant();
            if (joined.Contains("x") && joined.Contains("y") && joined.Contains("z"))
            {
                continue;
            }

            float x = 0f, y = 0f, z = 0f;
            string name = $"P{idx + 1}";
            bool ok = false;
            if (parts.Length >= 4)
            {
                ok = TryParseFloatFlexible(parts[1], out x) &&
                     TryParseFloatFlexible(parts[2], out y) &&
                     TryParseFloatFlexible(parts[3], out z);
                if (ok)
                {
                    name = parts[0];
                }
            }
            if (!ok && parts.Length >= 5)
            {
                // Backward compatible with schema: index,label,x_ras,y_ras,z_ras
                ok = TryParseFloatFlexible(parts[2], out x) &&
                     TryParseFloatFlexible(parts[3], out y) &&
                     TryParseFloatFlexible(parts[4], out z);
                if (ok)
                {
                    name = parts[1];
                }
            }
            if (!ok)
            {
                ok = TryParseFloatFlexible(parts[0], out x) &&
                     TryParseFloatFlexible(parts[1], out y) &&
                     TryParseFloatFlexible(parts[2], out z);
            }
            if (!ok)
            {
                continue;
            }

            points.Add(new ParsedNamedPoint
            {
                name = string.IsNullOrWhiteSpace(name) ? $"P{idx + 1}" : name,
                position_mm = new Vector3(x, y, z),
            });
            idx++;
        }

        if (points.Count <= 0)
        {
            error = "csv_points_not_found";
            return false;
        }
        return true;
    }

    void NormalizePointUnitsToMillimeter(List<ParsedNamedPoint> points)
    {
        if (points == null || points.Count <= 0)
        {
            return;
        }
        float maxAbs = 0f;
        foreach (var p in points)
        {
            maxAbs = Mathf.Max(maxAbs, Mathf.Abs(p.position_mm.x), Mathf.Abs(p.position_mm.y), Mathf.Abs(p.position_mm.z));
        }

        // 经验规则：坐标量级 <= 2 认为是米，转换为毫米
        bool meterInput = maxAbs <= 2f;
        if (!meterInput)
        {
            return;
        }
        foreach (var p in points)
        {
            p.position_mm = p.position_mm * 1000f;
        }
    }

    bool TryParseFloatFlexible(string raw, out float value)
    {
        value = 0f;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }
        return float.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out value) ||
               float.TryParse(raw, NumberStyles.Float, CultureInfo.CurrentCulture, out value);
    }

    public void OnRegister() {
        Debug.LogWarning("register");
        UnityMainThreadDispatcher.Instance().Enqueue(() =>
        {
            HandleRegister();
        });
    }

    void HandleRegiste2r()
    {
        GameObject markModel, skinModel;
        if (!loadedModels.TryGetValue("mark", out markModel) || !loadedModels.TryGetValue("skin", out skinModel))
        {
            Debug.LogError("❌ mark 或 skin 模型未加载");
            return;
        }

        if (pointStack.Count < 4)
        {
            Debug.LogWarning($"⚠️ 当前添加的小球数量为 {pointStack.Count}，不足 4 个，无法完成配准");
            return;
        }

        // 获取 mark 模型中前 4 个子模型的中心坐标
        List<Vector3> sourcePoints = new();
        for (int i = 0; i < 4; i++)
        {
            Transform child = markModel.transform.GetChild(i);
            Vector3 center = child.GetComponent<Renderer>().bounds.center;
            sourcePoints.Add(center);
            Debug.Log($"📌 mark{i + 1} 中心点: {center}");
        }

        // 获取栈中最近添加的 4 个小球的位置（注意逆序取出栈顶）
        List<GameObject> last4Spheres = pointStack.Reverse().Take(4).Reverse().ToList();
        List<Vector3> targetPoints = last4Spheres.Select(obj => obj.transform.position).ToList();

        for (int i = 0; i < 4; i++)
        {
            Debug.Log($"🎯 目标点{i + 1}: {targetPoints[i]}");
        }

        // 计算刚体变换
        Matrix4x4 transformMatrix = ComputeRigidTransform(sourcePoints, targetPoints);

        // 应用到 mark 模型和 skin 模型的所有子节点
        foreach (Transform child in markModel.transform)
        {
            child.position = transformMatrix.MultiplyPoint3x4(child.position);
        }

        foreach (Transform child in skinModel.transform)
        {
            child.position = transformMatrix.MultiplyPoint3x4(child.position);
        }

        Debug.Log("✅ 配准完成：mark → add_point 小球");
    }


    bool TryComputeRigidTransformKabsch(IReadOnlyList<Vector3> srcPoints, IReadOnlyList<Vector3> dstPoints, out Matrix4x4 result, out string error)
    {
        result = Matrix4x4.identity;
        error = null;

        if (srcPoints == null || dstPoints == null)
        {
            error = "null_points";
            return false;
        }
        if (srcPoints.Count != dstPoints.Count || srcPoints.Count < 3)
        {
            error = "point_count_invalid";
            return false;
        }

        int n = srcPoints.Count;
        Vector3 srcCentroid = Vector3.zero;
        Vector3 dstCentroid = Vector3.zero;
        for (int i = 0; i < n; i++)
        {
            srcCentroid += srcPoints[i];
            dstCentroid += dstPoints[i];
        }
        srcCentroid /= n;
        dstCentroid /= n;

        float sxx = 0f, sxy = 0f, sxz = 0f;
        float syx = 0f, syy = 0f, syz = 0f;
        float szx = 0f, szy = 0f, szz = 0f;

        for (int i = 0; i < n; i++)
        {
            Vector3 a = srcPoints[i] - srcCentroid;
            Vector3 b = dstPoints[i] - dstCentroid;

            sxx += a.x * b.x; sxy += a.x * b.y; sxz += a.x * b.z;
            syx += a.y * b.x; syy += a.y * b.y; syz += a.y * b.z;
            szx += a.z * b.x; szy += a.z * b.y; szz += a.z * b.z;
        }

        float trace = sxx + syy + szz;
        if (Mathf.Abs(trace) < 1e-9f)
        {
            error = "covariance_degenerate";
            return false;
        }

        float[,] nMat = new float[4, 4];
        nMat[0, 0] = trace;
        nMat[0, 1] = syz - szy;
        nMat[0, 2] = szx - sxz;
        nMat[0, 3] = sxy - syx;

        nMat[1, 0] = syz - szy;
        nMat[1, 1] = sxx - syy - szz;
        nMat[1, 2] = sxy + syx;
        nMat[1, 3] = szx + sxz;

        nMat[2, 0] = szx - sxz;
        nMat[2, 1] = sxy + syx;
        nMat[2, 2] = -sxx + syy - szz;
        nMat[2, 3] = syz + szy;

        nMat[3, 0] = sxy - syx;
        nMat[3, 1] = szx + sxz;
        nMat[3, 2] = syz + szy;
        nMat[3, 3] = -sxx - syy + szz;

        Vector4 q = new Vector4(1f, 0f, 0f, 0f);
        for (int iter = 0; iter < 32; iter++)
        {
            Vector4 nq = new Vector4(
                nMat[0, 0] * q.x + nMat[0, 1] * q.y + nMat[0, 2] * q.z + nMat[0, 3] * q.w,
                nMat[1, 0] * q.x + nMat[1, 1] * q.y + nMat[1, 2] * q.z + nMat[1, 3] * q.w,
                nMat[2, 0] * q.x + nMat[2, 1] * q.y + nMat[2, 2] * q.z + nMat[2, 3] * q.w,
                nMat[3, 0] * q.x + nMat[3, 1] * q.y + nMat[3, 2] * q.z + nMat[3, 3] * q.w
            );
            float mag = nq.magnitude;
            if (mag < 1e-9f)
            {
                error = "svd_power_iteration_failed";
                return false;
            }
            q = nq / mag;
        }

        Quaternion rotation = new Quaternion(q.y, q.z, q.w, q.x);
        float rotNormSq = rotation.x * rotation.x + rotation.y * rotation.y + rotation.z * rotation.z + rotation.w * rotation.w;
        if (rotNormSq < 1e-12f)
        {
            error = "rotation_invalid";
            return false;
        }
        rotation = Quaternion.Normalize(rotation);

        Vector3 translation = dstCentroid - rotation * srcCentroid;
        result = Matrix4x4.TRS(translation, rotation, Vector3.one);

        if (!IsFinite(result))
        {
            error = "invalid_transform_matrix";
            return false;
        }
        return true;
    }

    Matrix4x4 ComputeRigidTransform(List<Vector3> srcPoints, List<Vector3> dstPoints)
    {
        if (TryComputeRigidTransformKabsch(srcPoints, dstPoints, out Matrix4x4 m, out _))
        {
            return m;
        }
        return Matrix4x4.identity;
    }

    bool IsFinite(Vector3 v)
    {
        return !(float.IsNaN(v.x) || float.IsNaN(v.y) || float.IsNaN(v.z) ||
                 float.IsInfinity(v.x) || float.IsInfinity(v.y) || float.IsInfinity(v.z));
    }

    bool IsFinite(Quaternion q)
    {
        return !(float.IsNaN(q.x) || float.IsNaN(q.y) || float.IsNaN(q.z) || float.IsNaN(q.w) ||
                 float.IsInfinity(q.x) || float.IsInfinity(q.y) || float.IsInfinity(q.z) || float.IsInfinity(q.w));
    }

    bool IsFinite(Matrix4x4 m)
    {
        for (int r = 0; r < 4; r++)
        {
            for (int c = 0; c < 4; c++)
            {
                float v = m[r, c];
                if (float.IsNaN(v) || float.IsInfinity(v))
                {
                    return false;
                }
            }
        }
        return true;
    }
   

    void ApplyTransformToChildren(string modelName, Matrix4x4 transform)
    {
        GameObject parent = GameObject.Find(modelName);
        if (parent == null) return;

        foreach (Transform child in parent.transform)
        {
            Vector3 newPos = transform.MultiplyPoint3x4(child.position);
            child.position = newPos;
        }
    }

    string SanitizeFileName(string fileName)
    {
        return string.Concat(fileName.Where(c => !Path.GetInvalidFileNameChars().Contains(c))).Trim();
    } 

    bool ReadExact(NetworkStream stream, byte[] buffer, int count)
    {
        int offset = 0;
        while (offset < count)
        {
            int read = stream.Read(buffer, offset, count - offset);
            if (read == 0) return false;
            offset += read;
        }
        return true;
    }

    string GetLocalIPAddress()
    {
        var host = Dns.GetHostEntry(Dns.GetHostName());
        foreach (var ip in host.AddressList)
        {
            if (ip.AddressFamily == AddressFamily.InterNetwork)
            {
                return ip.ToString();
            }
        }
        return "IP 不可用";
    }

    public GameObject GetModel(string name)
    {
        name = name.ToLower();
        if (loadedModels.TryGetValue(name, out GameObject model))
        {
            return model;
        }
        return null;
    }

    public bool ToggleNamedChildOpacity(string childName, out float nextAlpha, out string modelNameFound)
    {
        nextAlpha = 1.0f;
        modelNameFound = string.Empty;
        if (string.IsNullOrWhiteSpace(childName))
        {
            return false;
        }

        string[] parentCandidates = new[] { "skin", "mark", "marker" };
        foreach (var parentName in parentCandidates)
        {
            GameObject parent = GetModel(parentName);
            if (parent == null)
            {
                continue;
            }

            Transform child = parent.transform.Find(childName);
            if (child == null)
            {
                continue;
            }

            var renderer = child.GetComponent<MeshRenderer>();
            if (renderer == null || renderer.material == null)
            {
                continue;
            }

            float currentAlpha = renderer.material.color.a;
            nextAlpha = NextOpacityAlpha(currentAlpha);
            if (nextAlpha < 0.999f)
            {
                SetMaterialTransparent(renderer.material, nextAlpha);
            }
            else
            {
                SetMaterialOpaque(renderer.material);
                var c = renderer.material.color;
                c.a = 1.0f;
                renderer.material.color = c;
            }

            modelNameFound = parentName;
            RefreshModelVisualCache(parentName);
            Announce(childName + "模型变化");
            return true;
        }

        return false;
    }

    bool TryFindChildRenderer(string modelName, string childName, out string resolvedModelName, out GameObject parentModel, out MeshRenderer renderer)
    {
        resolvedModelName = string.Empty;
        parentModel = null;
        renderer = null;

        if (string.IsNullOrWhiteSpace(childName))
        {
            return false;
        }

        var candidateModels = new List<string>();
        if (!string.IsNullOrWhiteSpace(modelName))
        {
            candidateModels.Add(modelName.Trim().ToLowerInvariant());
        }

        lock (loadedModelsLock)
        {
            foreach (var key in loadedModels.Keys)
            {
                if (string.IsNullOrWhiteSpace(key))
                {
                    continue;
                }
                string normalized = key.Trim().ToLowerInvariant();
                if (!candidateModels.Contains(normalized))
                {
                    candidateModels.Add(normalized);
                }
            }
        }

        foreach (var candidate in candidateModels)
        {
            GameObject parent = GetModel(candidate);
            if (parent == null)
            {
                continue;
            }

            Transform found = null;
            foreach (Transform child in parent.transform)
            {
                if (child == null)
                {
                    continue;
                }
                if (string.Equals(child.name, childName, StringComparison.OrdinalIgnoreCase))
                {
                    found = child;
                    break;
                }
            }
            if (found == null)
            {
                continue;
            }

            var childRenderer = found.GetComponent<MeshRenderer>();
            if (childRenderer == null || childRenderer.material == null)
            {
                continue;
            }

            resolvedModelName = candidate;
            parentModel = parent;
            renderer = childRenderer;
            return true;
        }

        return false;
    }

    public bool SetNamedChildColor(string modelName, string childName, float r, float g, float b, out string message)
    {
        message = string.Empty;
        if (!TryFindChildRenderer(modelName, childName, out var resolvedModelName, out var parentModel, out var renderer))
        {
            message = $"child_not_found: model={modelName}, child={childName}";
            return false;
        }

        float rf = Mathf.Clamp01(r);
        float gf = Mathf.Clamp01(g);
        float bf = Mathf.Clamp01(b);
        Color old = renderer.material.color;
        renderer.material.color = new Color(rf, gf, bf, old.a);
        RefreshModelVisualCache(resolvedModelName);
        RebuildModelInfoCache(resolvedModelName, parentModel);
        message = $"ok: model={resolvedModelName}, child={childName}, rgb=({rf:F3},{gf:F3},{bf:F3})";
        return true;
    }

    public bool CycleChildOpacityByName(string modelName, string childName, out float nextAlpha, out string message)
    {
        nextAlpha = 1.0f;
        message = string.Empty;
        if (!TryFindChildRenderer(modelName, childName, out var resolvedModelName, out var parentModel, out var renderer))
        {
            message = $"child_not_found: model={modelName}, child={childName}";
            return false;
        }

        float currentAlpha = renderer.material.color.a;
        nextAlpha = NextOpacityAlpha(currentAlpha);
        if (nextAlpha < 0.999f)
        {
            SetMaterialTransparent(renderer.material, nextAlpha);
        }
        else
        {
            SetMaterialOpaque(renderer.material);
            var c = renderer.material.color;
            c.a = 1.0f;
            renderer.material.color = c;
        }

        RefreshModelVisualCache(resolvedModelName);
        RebuildModelInfoCache(resolvedModelName, parentModel);
        message = $"ok: model={resolvedModelName}, child={childName}, alpha={nextAlpha:F3}";
        return true;
    }

    public bool SetMarkPointRadiusMm(float radiusMm, string modelName, string childName, out string message)
    {
        message = string.Empty;
        float targetRadius = Mathf.Clamp(radiusMm, 0.5f, 20.0f);
        markPointRadiusMm = targetRadius;

        GameObject model = GetModel("mark_points");
        if (model == null)
        {
            message = "mark_points_not_loaded";
            return false;
        }

        int updated = 0;
        float diameter = targetRadius * 2.0f;
        foreach (Transform child in model.transform)
        {
            if (child == null)
            {
                continue;
            }
            if (!string.IsNullOrWhiteSpace(childName) &&
                !string.Equals(child.name, childName, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            child.localScale = Vector3.one * diameter;
            updated++;
        }

        if (updated <= 0)
        {
            message = $"mark_point_not_found: {childName}";
            return false;
        }

        RefreshModelVisualCache("mark_points");
        RebuildModelInfoCache("mark_points", model);
        message = $"ok: updated={updated}, radius_mm={targetRadius:F2}";
        return true;
    }

    // 获取已加载模型的信息
    public System.Collections.Generic.Dictionary<string, string> GetLoadedModelsInfo()
    {
        var info = new System.Collections.Generic.Dictionary<string, string>();
        foreach (var kvp in loadedModels)
        {
            if (kvp.Value != null)
            {
                // 获取子对象数量
                int childCount = kvp.Value.transform.childCount;
                info[kvp.Key] = $"{childCount} 个子对象";
            }
        }
        return info;
    }

    void OnApplicationQuit()
    {
        try
        {
            SaveRuntimeStateResponse();
        }
        catch (Exception ex)
        {
            Debug.LogWarning("⚠️ Save runtime state on quit failed: " + ex.Message);
        }
        listener?.Stop();
        controlListener?.Stop();
        heartbeatListener?.Stop();
        listenerThread?.Abort();
        controlThread?.Abort();
        heartbeatThread?.Abort();
    }

#if ENABLE_WINMD_SUPPORT && !UNITY_EDITOR
private async void Speak(string text)
{
    try
    {
        var synth = new SpeechSynthesizer();

        // 设置为中文语音（优先选择 zh 开头）
        var voices = SpeechSynthesizer.AllVoices;
        var chinese = voices.FirstOrDefault(v => v.Language.Contains("zh"));
        if (chinese != null)
        {
            synth.Voice = chinese;
        }

        var stream = await synth.SynthesizeTextToStreamAsync(text);
        var player = new MediaPlayer();
        player.Source = MediaSource.CreateFromStream(stream, stream.ContentType);
        player.Play();
    }
    catch (Exception ex)
    {
        Debug.LogError("语音播放失败: " + ex.Message);
    }
}
#endif
}
