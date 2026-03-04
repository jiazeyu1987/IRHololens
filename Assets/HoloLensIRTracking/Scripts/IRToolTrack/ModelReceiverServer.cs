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
    private Dictionary<string, List<Dictionary<string, object>>> modelInfoCache = new();
    private List<TcpClient> heartbeatClients = new();

    void Start()
    {
        Debug.Log("🚀 ModelReceiverServer.Start() called xxx");
        Debug.Log($"📘 {ControlApiVersion}");

        persistentRootPath = Application.persistentDataPath;
        UnityMainThreadDispatcher.Instance();
        LoadRuntimeStateIfExists();

        Debug.Log($"📂 Persistent data path: {persistentRootPath}");

        listenerThread = new Thread(ListenForConnection) { IsBackground = true };
        listenerThread.Start();
        Debug.Log($"🔌 File listener thread started on port {port}");

        controlThread = new Thread(ListenForControl) { IsBackground = true };
        controlThread.Start();
        Debug.Log($"🎮 Control listener thread started on port {controlPort}");

        heartbeatThread = new Thread(ListenForHeartbeat) { IsBackground = true };
        heartbeatThread.Start();
        Debug.Log($"💓 Heartbeat listener thread started on port {heartbeatPort}");

         string ip = GetLocalIPAddress();
        Debug.Log($"🌐 Local IP address: {ip}");

        GameObject IPMessage = GameObject.Find("IPMessage");
        var infoText = IPMessage?.GetComponent<TMP_Text>();
        if (infoText != null)
        {
            infoText.text = $"IP: {ip}";
        }

        Debug.Log("✅ ModelReceiverServer initialized successfully!");
        Announce("启动成功");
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
                    skinChildNames.Clear();
                    skinChildNames.AddRange(File.ReadAllLines(savePath).Where(l => !string.IsNullOrWhiteSpace(l)).Select(l => l.Trim()));
                    Debug.Log("📃 name.txt loaded with " + skinChildNames.Count + " names.");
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
                        UnityMainThreadDispatcher.Instance().Enqueue(() =>
                        {
                            AddTestPointsFromFixedCoords();
                        });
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
            if (!loadedModels.TryGetValue("mark", out GameObject markModel) || !loadedModels.TryGetValue("skin", out GameObject skinModel))
            {
                Debug.LogError("❌ register 失败: mark 或 skin 模型未加载");
                SetRegisterQualityFailed("mark_or_skin_not_loaded");
                return;
            }

            if (markModel == null || skinModel == null)
            {
                Debug.LogError("❌ register 失败: mark/skin GameObject 为 null");
                SetRegisterQualityFailed("mark_or_skin_null");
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

            var markPointChildren = markModel.transform
                .Cast<Transform>()
                .Where(t => t.GetComponent<Renderer>() != null)
                .Take(requiredCount)
                .ToList();

            Vector3[] sourcePoints = new Vector3[requiredCount];
            for (int i = 0; i < requiredCount; i++)
            {
                Transform child = markPointChildren[i];
                Renderer renderer = child.GetComponent<Renderer>();
                Vector3 center = renderer.bounds.center;
                if (!IsFinite(center))
                {
                    Debug.LogError($"❌ register 失败: mark 点坐标非法, index={i}, center={center}");
                    SetRegisterQualityFailed("invalid_source_point");
                    return;
                }
                sourcePoints[i] = center;
                Debug.Log($"📌 mark{i + 1} 中心点: {center}");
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

            foreach (Transform child in markModel.transform)
            {
                child.position = transformMatrix.MultiplyPoint3x4(child.position);
            }

            foreach (Transform child in skinModel.transform)
            {
                child.position = transformMatrix.MultiplyPoint3x4(child.position);
            }

            SetRegisterQualitySuccess(requiredCount, rms, maxErr, residuals);
            Debug.Log($"✅ 配准完成：mark/skin 已应用刚体变换, used_points={requiredCount}");
            Debug.Log($"📏 配准误差: rms={rms:F6}m, max={maxErr:F6}m");
            Announce("配准成功");
        }
        catch (Exception ex)
        {
            Debug.LogError($"❌ register 异常: {ex}");
            SetRegisterQualityFailed("register_exception");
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
                !string.Equals(parent, "marker", StringComparison.OrdinalIgnoreCase))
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
                children.Add(new Dictionary<string, object>
                {
                    ["model_name"] = parent,
                    ["child_name"] = child.name,
                    ["name"] = $"{parent}/{child.name}",
                    ["r"] = c.r,
                    ["g"] = c.g,
                    ["b"] = c.b,
                    ["a"] = c.a,
                    ["opacity_state"] = OpacityStateLabel(c.a),
                });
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
            "get_model_children","set_model_color","cycle_model_opacity","set_child_color","cycle_child_opacity","register","get_register_quality",
            "move_probe_up","move_probe_down","move_probe_left","move_probe_right",
            "get_probe_state","reset_probe_offset","save_runtime_state","load_runtime_state",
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
            ["E_MAIN_THREAD_TIMEOUT"] = "main-thread sync timeout",
            ["E_MAIN_THREAD_QUEUE_OVERFLOW"] = "main-thread queue overflow",
            ["E_PROBE_CUBE_NOT_FOUND"] = "probe cube missing",
            ["E_PROBE_CONTROLLER_NOT_FOUND"] = "probe controller missing",
            ["E_REGISTER_FAILED"] = "register failed",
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
        if (err.IndexOf("main_thread_timeout", StringComparison.OrdinalIgnoreCase) >= 0) return "E_MAIN_THREAD_TIMEOUT";
        if (err.IndexOf("main_thread_queue_overflow", StringComparison.OrdinalIgnoreCase) >= 0) return "E_MAIN_THREAD_QUEUE_OVERFLOW";
        if (err.IndexOf("probe_cube_not_found", StringComparison.OrdinalIgnoreCase) >= 0) return "E_PROBE_CUBE_NOT_FOUND";
        if (err.IndexOf("probe_controller_not_found", StringComparison.OrdinalIgnoreCase) >= 0) return "E_PROBE_CONTROLLER_NOT_FOUND";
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
                    skinChildNames.Clear();
                    skinChildNames.AddRange(File.ReadAllLines(full)
                        .Where(l => !string.IsNullOrWhiteSpace(l))
                        .Select(l => l.Trim()));
                    Debug.Log("📃 name.txt restored with " + skinChildNames.Count + " names.");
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

        // 如果是 skin 模型，按 name.txt 重命名其子对象
        if (modelName == "skin" && skinChildNames.Count > 0)
        {
            Debug.Log($"🎨 Processing skin model with {skinChildNames.Count} names");
            int count = 0;
            foreach (Transform child in model.transform)
            {
                var renderer1 = child.GetComponent<MeshRenderer>();
                if (renderer1 && renderer1.material && renderer1.material.shader == null)
                {
                    renderer1.material.shader = Shader.Find("Standard");
                }
                if (count < skinChildNames.Count)
                {
                    string newName = skinChildNames[count];
                    Debug.Log($"🔤 Renaming child {child.name} -> {newName}");
                    child.name = newName;

                    // 设置颜色
                    var renderer = child.GetComponent<MeshRenderer>();
                    if (renderer != null && renderer.material != null)
                    {
                        Color colorToSet = Color.gray; // 默认色

                        switch (newName)
                        {
                            case "皮肤":
                                colorToSet = new Color(1.0f, 0.8f, 0.6f); // 浅肤色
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
            }
            Debug.Log($"✅ Skin model processing completed: {count} children renamed");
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
            lock (loadedModelsLock)
            {
                loadedModels.TryGetValue("mark", out markObj);
            }
            if (markObj != null)
            {
                AlignMarkToSkinIfReady(markObj);
            }
        }

        ApplyPendingVisualsToModel(modelName, model);
        RefreshModelVisualCache(modelName);
        // 构建心跳信息缓存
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
            modelInfoCache[modelName] = childrenInfo;
        }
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
