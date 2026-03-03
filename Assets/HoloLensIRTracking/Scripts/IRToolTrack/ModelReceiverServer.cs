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

public class ModelReceiverServer : MonoBehaviour
{
    private const string ControlApiVersion = "Control API v2";
    private const float ProbeStepMeters = 0.001f;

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
    private readonly object modelVisualLock = new();
    private readonly object probeStateLock = new();
    private readonly object requiredPointsLock = new();
    private readonly object pointCacheLock = new();
    private int controlReqSeq = 0;
    private bool hasProbeStateCache = false;
    private Vector3 probePosCache = Vector3.zero;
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
    private Dictionary<string, ModelVisualState> modelVisualCache = new();
    private Dictionary<string, List<Dictionary<string, object>>> modelInfoCache = new();
    private List<TcpClient> heartbeatClients = new();

    void Start()
    {
        Debug.Log("🚀 ModelReceiverServer.Start() called xxx");
        Debug.Log($"📘 {ControlApiVersion}");

        persistentRootPath = Application.persistentDataPath;
        UnityMainThreadDispatcher.Instance();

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
        try
        {
            string remote = client?.Client?.RemoteEndPoint?.ToString() ?? "unknown";
            Debug.Log($"🎮 Control client connected: {remote}, thread={Thread.CurrentThread.ManagedThreadId}");
            var utf8NoBom = new UTF8Encoding(false);
            using StreamReader reader = new(client.GetStream(), utf8NoBom);
            using StreamWriter writer = new(client.GetStream(), utf8NoBom) { AutoFlush = true };
            while (true)
            {
                string line = reader.ReadLine();
                if (string.IsNullOrEmpty(line)) break;

                string reqId = $"svr-{Interlocked.Increment(ref controlReqSeq)}";
                try
                {
                    var rawObj = JObject.Parse(line);
                    var rawReqId = rawObj.Value<string>("req_id");
                    if (!string.IsNullOrWhiteSpace(rawReqId))
                    {
                        reqId = rawReqId;
                    }
                }
                catch
                {
                    // ignore parse here; formal parse below will produce parse_error response
                }

                Debug.Log($"📝 Control raw line [req_id={reqId}]: {line}");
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
                            ["error"] = ex.Message
                        };
                    }

                    if (response == null && (command == null || string.IsNullOrEmpty(command.type)))
                    {
                        response = new Dictionary<string, object>
                        {
                            ["ok"] = false,
                            ["type"] = "invalid_command",
                            ["req_id"] = reqId,
                            ["error"] = "command/type is null"
                        };
                    }

                    if (response != null)
                    {
                        string invalidJson = JsonConvert.SerializeObject(response);
                        Debug.Log($"📤 Control response: {invalidJson}");
                        writer.WriteLine(invalidJson);
                        continue;
                    }

                    Debug.Log($"🎯 Control command parsed: {command.type}, req_id={reqId}");
                    response = new Dictionary<string, object>()
                    {
                        ["ok"] = true,
                        ["type"] = command.type,
                        ["req_id"] = reqId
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
                        Debug.LogWarning("add point");
                        response = QueueAddPoint(reqId);
                    }
                    else if (command.type == "add_test_point")
                    {
                        Debug.LogWarning("🧪 add_test_point");
                        UnityMainThreadDispatcher.Instance().Enqueue(() =>
                        {
                            AddTestPointsFromFixedCoords();
                        });
                    }
                    else if (command.type == "remove_point")
                    {
                        Debug.LogWarning("remove point");
                        response = QueueRemovePoint(reqId);
                    }
                    else if (command.type == "get_points")
                    {
                        Debug.LogWarning("get_points");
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
                    else if (command.type == "set_model_color")
                    {
                        response = QueueSetModelColor(command, reqId);
                    }
                    else if (command.type == "cycle_model_opacity")
                    {
                        response = QueueCycleModelOpacity(command, reqId);
                    }
                    else if (command.type == "register")
                    {
                        Debug.LogWarning("register");
                        UnityMainThreadDispatcher.Instance().Enqueue(() =>
                        {
                            HandleRegister();
                        });
                    }
                    else if (command.type == "move_probe_up")
                    {
                        float stepM = ResolveStepMeters(command);
                        response = QueueProbeMove(new Vector3(0f, stepM, 0f), command.type, reqId, stepM);
                    }
                    else if (command.type == "move_probe_down")
                    {
                        float stepM = ResolveStepMeters(command);
                        response = QueueProbeMove(new Vector3(0f, -stepM, 0f), command.type, reqId, stepM);
                    }
                    else if (command.type == "move_probe_left")
                    {
                        float stepM = ResolveStepMeters(command);
                        response = QueueProbeMove(new Vector3(-stepM, 0f, 0f), command.type, reqId, stepM);
                    }
                    else if (command.type == "move_probe_right")
                    {
                        float stepM = ResolveStepMeters(command);
                        response = QueueProbeMove(new Vector3(stepM, 0f, 0f), command.type, reqId, stepM);
                    }
                    else if (command.type == "get_probe_state")
                    {
                        response = GetProbeStateResponse();
                    }
                    else if (command.type == "close" || command.type == "quit")
                    {
                        Debug.LogWarning("close app");
                        UnityMainThreadDispatcher.Instance().Enqueue(() =>
                        {
                            Debug.Log("🛑 Received remote close command, quitting app.");
                            Application.Quit();
                        });
                    }
                    else
                    {
                        Debug.LogWarning($"⚠️ Unknown command type: {command.type}");
                        response["ok"] = false;
                        response["error"] = "unknown_command";
                    }

                    response["req_id"] = reqId;
                    response["server_ms"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                    string responseJson = JsonConvert.SerializeObject(response);
                    Debug.Log($"📤 Control response [req_id={reqId}]: {responseJson}");
                    writer.WriteLine(responseJson);
                    cmdWatch.Stop();
                    Debug.Log($"⏱️ Control command done: {command.type}, req_id={reqId}, elapsed={cmdWatch.ElapsedMilliseconds}ms");
                    continue;
                }
            }
            Debug.Log($"🎮 Control client disconnected: {remote}");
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
        }
    }

    void HandleRegister()
    {
        try
        {
            if (!loadedModels.TryGetValue("mark", out GameObject markModel) || !loadedModels.TryGetValue("skin", out GameObject skinModel))
            {
                Debug.LogError("❌ register 失败: mark 或 skin 模型未加载");
                return;
            }

            if (markModel == null || skinModel == null)
            {
                Debug.LogError("❌ register 失败: mark/skin GameObject 为 null");
                return;
            }

            int requiredCount = GetRequiredPointCount();
            if (requiredCount == 0)
            {
                Debug.LogError("❌ register 失败: 未找到可用的 mark 控制点（required=0）");
                return;
            }

            if (requiredCount < 3)
            {
                Debug.LogError($"❌ register 失败: 所需点数不足 3（required={requiredCount}），无法解刚体变换");
                return;
            }

            if (pointStack.Count < requiredCount)
            {
                Debug.LogWarning($"⚠️ register 跳过: 当前添加的小球数量为 {pointStack.Count}，不足所需 {requiredCount} 个");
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
                    return;
                }
                sourcePoints[i] = center;
                Debug.Log($"📌 mark{i + 1} 中心点: {center}");
            }

            var latestN = pointStack.Reverse().Take(requiredCount).Reverse().ToArray();
            if (latestN.Any(go => go == null))
            {
                Debug.LogError("❌ register 失败: 目标点中存在已销毁对象，请先同步/重建点");
                return;
            }
            Vector3[] targetPoints = latestN.Select(obj => obj.transform.position).ToArray();
            for (int i = 0; i < requiredCount; i++)
            {
                if (!IsFinite(targetPoints[i]))
                {
                    Debug.LogError($"❌ register 失败: 目标点坐标非法, index={i}, pos={targetPoints[i]}");
                    return;
                }
                Debug.Log($"🎯 目标点{i + 1}: {targetPoints[i]}");
            }

            Matrix4x4 transformMatrix = ComputeRigidTransform(sourcePoints.ToList(), targetPoints.ToList());
            if (!IsFinite(transformMatrix))
            {
                Debug.LogError("❌ register 失败: 配准矩阵包含 NaN/Inf");
                return;
            }

            foreach (Transform child in markModel.transform)
            {
                child.position = transformMatrix.MultiplyPoint3x4(child.position);
            }

            foreach (Transform child in skinModel.transform)
            {
                child.position = transformMatrix.MultiplyPoint3x4(child.position);
            }

            Debug.Log($"✅ 配准完成：mark/skin 已应用刚体变换, used_points={requiredCount}");
        }
        catch (Exception ex)
        {
            Debug.LogError($"❌ register 异常: {ex}");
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
        Debug.Log($"🧵 RunOnMainThreadSync enqueue, timeout={timeoutMs}ms, callerThread={Thread.CurrentThread.ManagedThreadId}");
        var done = new ManualResetEvent(false);
        Dictionary<string, object> result = null;
        bool canceled = false;

        UnityMainThreadDispatcher.Instance().Enqueue(() =>
        {
            if (canceled)
            {
                return;
            }
            try
            {
                Debug.Log($"🧵 RunOnMainThreadSync execute on main thread, frame={Time.frameCount}");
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
        Debug.Log($"🧵 RunOnMainThreadSync finished, elapsed={watch.ElapsedMilliseconds}ms");
        return result ?? new Dictionary<string, object> { ["ok"] = false, ["error"] = "null_result" };
    }

    Dictionary<string, object> QueueProbeMove(Vector3 delta, string cmdType, string reqId, float stepMeters)
    {
        Debug.Log($"🧭 QueueProbeMove enqueue: cmd={cmdType}, req_id={reqId}, step_m={stepMeters:F6}, delta=({delta.x:F4},{delta.y:F4},{delta.z:F4}), thread={Thread.CurrentThread.ManagedThreadId}");
        UnityMainThreadDispatcher.Instance().Enqueue(() =>
        {
            try
            {
                Debug.Log($"🧭 QueueProbeMove executing on main thread: cmd={cmdType}, req_id={reqId}, frame={Time.frameCount}");
                var r = MoveProbeAndGetResponse(delta, cmdType, stepMeters);
                r["req_id"] = reqId;
                Debug.Log($"🧭 Probe move queued exec done: {JsonConvert.SerializeObject(r)}");
            }
            catch (Exception ex)
            {
                Debug.LogError($"❌ Probe move queued exec failed: cmd={cmdType}, req_id={reqId}, ex={ex}");
            }
        });

        return new Dictionary<string, object>
        {
            ["ok"] = true,
            ["type"] = cmdType + "_ack",
            ["queued"] = true,
            ["step_m"] = stepMeters
        };
    }

    Dictionary<string, object> QueueAddPoint(string reqId)
    {
        Debug.Log($"📌 QueueAddPoint enqueue: req_id={reqId}");
        UnityMainThreadDispatcher.Instance().Enqueue(() =>
        {
            try
            {
                var r = AddPointAndGetResponse();
                r["req_id"] = reqId;
                Debug.Log($"📌 QueueAddPoint done: {JsonConvert.SerializeObject(r)}");
            }
            catch (Exception ex)
            {
                Debug.LogError($"❌ QueueAddPoint failed: req_id={reqId}, ex={ex}");
            }
        });

        int countSnapshot;
        lock (pointCacheLock)
        {
            countSnapshot = pointCountCache;
        }
        return new Dictionary<string, object>
        {
            ["ok"] = true,
            ["type"] = "add_point_ack",
            ["queued"] = true,
            ["count"] = countSnapshot
        };
    }

    Dictionary<string, object> QueueRemovePoint(string reqId)
    {
        Debug.Log($"📌 QueueRemovePoint enqueue: req_id={reqId}");
        UnityMainThreadDispatcher.Instance().Enqueue(() =>
        {
            try
            {
                var r = RemovePointAndGetResponse();
                r["req_id"] = reqId;
                Debug.Log($"📌 QueueRemovePoint done: {JsonConvert.SerializeObject(r)}");
            }
            catch (Exception ex)
            {
                Debug.LogError($"❌ QueueRemovePoint failed: req_id={reqId}, ex={ex}");
            }
        });

        int countSnapshot;
        lock (pointCacheLock)
        {
            countSnapshot = pointCountCache;
        }
        return new Dictionary<string, object>
        {
            ["ok"] = true,
            ["type"] = "remove_point_ack",
            ["queued"] = true,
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

    Dictionary<string, object> QueueSetModelColor(HololensCommand command, string reqId)
    {
        string modelName = (command.model_name ?? "").ToLowerInvariant();
        float r = Mathf.Clamp01(command.colorR);
        float g = Mathf.Clamp01(command.colorG);
        float b = Mathf.Clamp01(command.colorB);

        UnityMainThreadDispatcher.Instance().Enqueue(() =>
        {
            ApplyModelColor(modelName, new Color(r, g, b, 1f));
            RefreshModelVisualCache(modelName);
            Debug.Log($"🎨 set_model_color done: model={modelName}, rgb=({r:F3},{g:F3},{b:F3}), req_id={reqId}");
        });

        return new Dictionary<string, object>
        {
            ["ok"] = true,
            ["type"] = "set_model_color_ack",
            ["queued"] = true,
            ["model_name"] = modelName,
        };
    }

    Dictionary<string, object> QueueCycleModelOpacity(HololensCommand command, string reqId)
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

        UnityMainThreadDispatcher.Instance().Enqueue(() =>
        {
            ApplyModelOpacity(modelName, nextAlpha);
            RefreshModelVisualCache(modelName);
            Debug.Log($"🫧 cycle_model_opacity done: model={modelName}, alpha={nextAlpha:F3}, req_id={reqId}");
        });

        return new Dictionary<string, object>
        {
            ["ok"] = true,
            ["type"] = "cycle_model_opacity_ack",
            ["queued"] = true,
            ["model_name"] = modelName,
            ["next_alpha"] = nextAlpha,
            ["opacity_state"] = OpacityStateLabel(nextAlpha),
        };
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
                ["x"] = probePosCache.x,
                ["y"] = probePosCache.y,
                ["z"] = probePosCache.z,
                ["offset_x"] = probeOffsetCache.x,
                ["offset_y"] = probeOffsetCache.y,
                ["offset_z"] = probeOffsetCache.z
            };
        }
    }

    Dictionary<string, object> MoveProbeAndGetResponse(Vector3 delta, string cmdType, float stepMeters)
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

        Vector3 before = cube.transform.position;
        Vector3 reportedAfter = before;
        Vector3 finalOffset = Vector3.zero;
        var controller = cube.GetComponentInParent<IRToolTrack.IRToolController>();
        if (controller != null)
        {
            Vector3 offsetBefore = controller.ManualOffset;
            controller.AddManualOffset(delta);
            Vector3 offsetAfter = controller.ManualOffset;
            finalOffset = offsetAfter;
            // 立即可视化位移，避免等待追踪帧更新时用户看不到移动
            controller.transform.position += delta;
            reportedAfter = cube.transform.position;
            Debug.Log($"🧭 Probe offset updated via IRToolController: before=({offsetBefore.x:F4},{offsetBefore.y:F4},{offsetBefore.z:F4}), after=({offsetAfter.x:F4},{offsetAfter.y:F4},{offsetAfter.z:F4})");
        }
        else
        {
            cube.transform.position += delta;
            reportedAfter = cube.transform.position;
            finalOffset = Vector3.zero;
            Debug.Log("🧭 Probe moved directly because IRToolController not found in parent");
        }

        Debug.Log($"🧭 Probe moved {cmdType}: ({before.x:F4},{before.y:F4},{before.z:F4}) -> ({reportedAfter.x:F4},{reportedAfter.y:F4},{reportedAfter.z:F4}), actualCube=({cube.transform.position.x:F4},{cube.transform.position.y:F4},{cube.transform.position.z:F4})");
        UpdateProbeStateCache(reportedAfter, finalOffset, cmdType);

        return new Dictionary<string, object>
        {
            ["ok"] = true,
            ["type"] = cmdType + "_ack",
            ["x"] = reportedAfter.x,
            ["y"] = reportedAfter.y,
            ["z"] = reportedAfter.z,
            ["step_m"] = stepMeters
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

    void UpdateProbeStateCache(Vector3 pos, Vector3 offset, string source)
    {
        lock (probeStateLock)
        {
            probePosCache = pos;
            probeOffsetCache = offset;
            hasProbeStateCache = true;
        }
        Debug.Log($"🧭 Probe cache updated ({source}): pos=({pos.x:F4},{pos.y:F4},{pos.z:F4}), offset=({offset.x:F4},{offset.y:F4},{offset.z:F4})");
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

        GameObject sphere = GameObject.CreatePrimitive(PrimitiveType.Sphere);
        sphere.transform.position = cube.transform.position;
        sphere.transform.localScale = Vector3.one * 0.01f;
        spawnedPos = sphere.transform.position;

        Renderer renderer = sphere.GetComponent<Renderer>();
        if (renderer != null)
        {
            renderer.material.color = Color.green;
        }
        sphere.name = "GreenSphere_" + (++addedPointCount);

        pointStack.Push(sphere);
        RefreshPointCacheFromStack();

        Debug.Log($"✅ 添加了第 {addedPointCount} 个绿色小球");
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
            if (modelName == "mark")
            {
                ResetRequiredPointsCache();
            }
        }

        Debug.Log($"🚀 Starting DelayedLoadModel coroutine for {modelName}");
        StartCoroutine(DelayedLoadModel(path, modelName));

#if ENABLE_WINMD_SUPPORT && !UNITY_EDITOR
        Speak("模型接收完成");
        Debug.Log("🔊 Playing voice: 模型接收完成");
#else
        Debug.Log("⚠️ Voice synthesis disabled (Editor mode)");
#endif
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


    Matrix4x4 ComputeRigidTransform(List<Vector3> srcPoints, List<Vector3> dstPoints)
    {
        if (srcPoints.Count != dstPoints.Count || srcPoints.Count < 3)
        {
            Debug.LogError("❌ 点数不一致或不足 3 个点，无法计算配准");
            return Matrix4x4.identity;
        }

        int N = srcPoints.Count;

        // 1. 计算质心
        Vector3 srcCentroid = Vector3.zero;
        Vector3 dstCentroid = Vector3.zero;
        for (int i = 0; i < N; i++)
        {
            srcCentroid += srcPoints[i];
            dstCentroid += dstPoints[i];
        }
        srcCentroid /= N;
        dstCentroid /= N;

        // 2. 去中心化
        List<Vector3> srcCentered = srcPoints.Select(p => p - srcCentroid).ToList();
        List<Vector3> dstCentered = dstPoints.Select(p => p - dstCentroid).ToList();

        // 3. 构建协方差矩阵 H（3x3）
        float[,] H = new float[3, 3];
        for (int i = 0; i < N; i++)
        {
            Vector3 a = srcCentered[i];
            Vector3 b = dstCentered[i];

            H[0, 0] += a.x * b.x; H[0, 1] += a.x * b.y; H[0, 2] += a.x * b.z;
            H[1, 0] += a.y * b.x; H[1, 1] += a.y * b.y; H[1, 2] += a.y * b.z;
            H[2, 0] += a.z * b.x; H[2, 1] += a.z * b.y; H[2, 2] += a.z * b.z;
        }

        // 4. 构造 Matrix4x4 类型矩阵（只用前三行列）
        Matrix4x4 Hmat = Matrix4x4.identity;
        for (int r = 0; r < 3; r++)
            for (int c = 0; c < 3; c++)
                Hmat[r, c] = H[r, c];

        // 5. 从协方差矩阵估计旋转
        // 使用 a0->a1 与 b0->b1 的方向对齐估算旋转
        Vector3 aDir = srcCentered[1] - srcCentered[0];
        Vector3 bDir = dstCentered[1] - dstCentered[0];
        Quaternion rotation = Quaternion.identity;
        if (aDir.sqrMagnitude > 1e-10f && bDir.sqrMagnitude > 1e-10f)
        {
            rotation = Quaternion.FromToRotation(aDir, bDir);
        }
        else
        {
            Debug.LogWarning("⚠️ register: 点集方向向量过小，旋转退化为单位四元数");
        }

        // 6. 平移向量 t = dstCentroid - R * srcCentroid
        Vector3 translation = dstCentroid - rotation * srcCentroid;

        // 7. 构造刚体变换矩阵
        Matrix4x4 result = Matrix4x4.TRS(translation, rotation, Vector3.one);

        return result;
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
