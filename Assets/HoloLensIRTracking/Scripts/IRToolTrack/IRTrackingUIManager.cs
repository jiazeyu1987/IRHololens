using UnityEngine;
using UnityEngine.UI;
using TMPro;
using System.Net;
using System.Net.Sockets;
using System;
using IRToolTrack;
using System.Collections;

public class IRTrackingUIManager : MonoBehaviour
{
    public IRToolTracking trackingManager;
    public ModelReceiverServer modelServer;
    public bool showMockTestPanel = true;
    public float mockPanelWidth = 250f;
    public float mockPanelHeight = 170f;
    [Header("Optional Scene References")]
    public TMP_Text ipMessageTextRef;
    public TMP_Text infoMessageTextRef;
    public GameObject fixedMessageRef;
    public GameObject videoCanvasRef;
    public Camera sceneCamera;

    private TMP_Text ipText;
    private TMP_Text infoText;

    private IRToolController[] tools;
    private string localIPAddress;
    private float updateInterval = 1.0f;
    private float lastUpdateTime;
    private static readonly Color LightTextColor = new Color(0.8f, 1.0f, 0.8f, 1.0f);
    private static readonly Color ChildDarkGreen = new Color(0.05f, 0.15f, 0.1f, 1.0f);
    private static readonly Color PanelDarkGreen = new Color(0.05f, 0.15f, 0.1f, 1.0f);
    private static readonly Color NamedPanelDarkGreen = new Color(0.08f, 0.2f, 0.12f, 1.0f);

    void Start()
    {
        Debug.Log("IRTrackingUIManager.Start() called");
        // 允许应用在失去焦点时继续运行（对后台上传/控制命令生效）
        Application.runInBackground = true;
        Debug.Log("✅ Application.runInBackground = true");

        // 查找现有的 UI 元素
        ipText = ipMessageTextRef != null ? ipMessageTextRef : FindTextComponent("IPMessage");
        infoText = infoMessageTextRef != null ? infoMessageTextRef : FindTextComponent("InfoMessage");

        // 获取本机IP
        localIPAddress = GetLocalIPAddress();

        // 获取所有工具
        tools = FindObjectsOfType<IRToolController>();

        // 获取 tracking manager（可选）
        if (trackingManager == null)
            trackingManager = FindObjectOfType<IRToolTracking>();

        // 获取 model server（可选）
        if (modelServer == null)
            modelServer = FindObjectOfType<ModelReceiverServer>();

        if (fixedMessageRef == null)
            fixedMessageRef = GameObject.Find("FixedMessage");
        if (videoCanvasRef == null)
            videoCanvasRef = GameObject.Find("VideoCanvas");

        CleanupLegacyUiWarnings();
        HideVideoCanvas();

        // 设置控制面板背景颜色
        SetupPanelBackground();

        // 立即更新一次
        UpdateAllInfo();
    }

    void CleanupLegacyUiWarnings()
    {
        StartCoroutine(CleanupLegacyUiWarningsDelayed());
    }

    IEnumerator CleanupLegacyUiWarningsDelayed()
    {
        yield return null;
        try
        {
            GameObject fixedMessage = ResolveNamedObject(fixedMessageRef, "FixedMessage");
            if (fixedMessage == null)
            {
                yield break;
            }
            fixedMessageRef = fixedMessage;

            var canvasRenderer = fixedMessage.GetComponent<CanvasRenderer>();
            if (canvasRenderer != null)
            {
                Destroy(canvasRenderer);
                Debug.Log("✅ Removed obsolete CanvasRenderer from FixedMessage");
            }

            var tmp = fixedMessage.GetComponent<TMP_Text>();
            if (tmp != null && !string.IsNullOrEmpty(tmp.text))
            {
                string cleaned = tmp.text.Replace("<u>", "").Replace("</u>", "");
                if (cleaned != tmp.text)
                {
                    tmp.text = cleaned;
                    Debug.Log("✅ Removed underline tags from FixedMessage text to avoid missing glyph warning");
                }
            }
        }
        catch (Exception ex)
        {
            Debug.LogWarning("⚠️ CleanupLegacyUiWarnings failed: " + ex.Message);
        }
    }

    GameObject ResolveNamedObject(GameObject preferred, string fallbackName)
    {
        if (preferred != null)
        {
            return preferred;
        }
        if (string.IsNullOrWhiteSpace(fallbackName))
        {
            return null;
        }
        return GameObject.Find(fallbackName);
    }

    void Update()
    {
        // 定期更新 UI（降低频率避免乱码）
        if (Time.time - lastUpdateTime >= updateInterval)
        {
            UpdateAllInfo();
            lastUpdateTime = Time.time;
        }
    }

    TMP_Text FindTextComponent(string objectName)
    {
        GameObject obj = GameObject.Find(objectName);
        if (obj != null)
        {
            var text = obj.GetComponent<TMP_Text>();
            if (text == null)
            {
                // 尝试获取 Text 组件
                var legacyText = obj.GetComponent<Text>();
                if (legacyText != null)
                {
                    Debug.LogWarning($"{objectName} uses legacy Text component");
                }
            }
            return text;
        }
        Debug.LogWarning($"{objectName} GameObject not found.");
        return null;
    }

    void HideVideoCanvas()
    {
        GameObject videoCanvas = ResolveNamedObject(videoCanvasRef, "VideoCanvas");
        if (videoCanvas != null)
        {
            videoCanvasRef = videoCanvas;
            videoCanvas.SetActive(false);
            Debug.Log("✅ VideoCanvas hidden");
        }
        else
        {
            Debug.LogWarning("⚠️ VideoCanvas not found");
        }
    }

    void SetupPanelBackground()
    {
        ConfigureCameraBackground();

        Canvas[] canvases = FindObjectsOfType<Canvas>();
        foreach (Canvas canvas in canvases)
        {
            NormalizeDarkCanvasChildren(canvas);
            EnsureCanvasBackgroundPanel(canvas);
        }

        int panelCount = RecolorNamedPanelsInScene();
        if (panelCount > 0)
        {
            Debug.Log($"✅ Set {panelCount} additional panel(s) from black to dark green");
        }
    }

    void ConfigureCameraBackground()
    {
        Camera targetCamera = sceneCamera != null ? sceneCamera : Camera.main;
        if (targetCamera == null)
        {
            return;
        }

        targetCamera.clearFlags = CameraClearFlags.SolidColor;
        targetCamera.backgroundColor = Color.black;
    }

    void NormalizeDarkCanvasChildren(Canvas canvas)
    {
        if (canvas == null)
        {
            return;
        }

        int childCount = canvas.transform.childCount;
        for (int i = 0; i < childCount; i++)
        {
            Transform child = canvas.transform.GetChild(i);
            Image childImage = child.GetComponent<Image>();
            if (childImage == null || !IsNearBlack(childImage.color))
            {
                continue;
            }

            Color next = ChildDarkGreen;
            next.a = childImage.color.a;
            childImage.color = next;
        }
    }

    void EnsureCanvasBackgroundPanel(Canvas canvas)
    {
        if (canvas == null)
        {
            return;
        }

        Transform backgroundTransform = canvas.transform.Find("BackgroundPanel");
        GameObject backgroundPanel = backgroundTransform != null
            ? backgroundTransform.gameObject
            : CreateBackgroundPanel(canvas);

        Image backgroundImage = backgroundPanel.GetComponent<Image>();
        if (backgroundImage == null)
        {
            backgroundImage = backgroundPanel.AddComponent<Image>();
        }
        backgroundImage.color = PanelDarkGreen;
        backgroundImage.raycastTarget = false;
    }

    GameObject CreateBackgroundPanel(Canvas canvas)
    {
        GameObject backgroundPanel = new GameObject("BackgroundPanel");
        backgroundPanel.transform.SetParent(canvas.transform, false);
        backgroundPanel.transform.SetAsFirstSibling();

        RectTransform rectTransform = backgroundPanel.AddComponent<RectTransform>();
        rectTransform.anchorMin = new Vector2(0, 0);
        rectTransform.anchorMax = new Vector2(1, 1);
        rectTransform.pivot = new Vector2(0.5f, 0.5f);
        rectTransform.sizeDelta = Vector2.zero;
        return backgroundPanel;
    }

    int RecolorNamedPanelsInScene()
    {
        GameObject[] allObjects = FindObjectsOfType<GameObject>(true);
        int panelCount = 0;
        foreach (GameObject obj in allObjects)
        {
            if (obj == null)
            {
                continue;
            }
            if (!obj.name.Contains("Panel") && !obj.name.Contains("panel"))
            {
                continue;
            }
            if (obj.name == "BackgroundPanel")
            {
                continue;
            }

            Image img = obj.GetComponent<Image>();
            if (img == null || obj.transform.parent == null)
            {
                continue;
            }

            Canvas parentCanvas = obj.transform.parent.GetComponentInParent<Canvas>();
            if (parentCanvas == null || !IsNearBlack(img.color))
            {
                continue;
            }

            Color next = NamedPanelDarkGreen;
            next.a = img.color.a;
            img.color = next;
            panelCount++;
        }
        return panelCount;
    }

    bool IsNearBlack(Color color)
    {
        return color.r < 0.1f && color.g < 0.1f && color.b < 0.1f;
    }

    void UpdateAllInfo()
    {
        // 更新 IP 地址和端口
        if (ipText != null)
        {
            ipText.text = $"IP: {localIPAddress}\nPort: 9000/9100/9200";
            ipText.color = LightTextColor;
        }

        // 更新详细信息（如果存在 InfoMessage）
        if (infoText != null)
        {
            string systemStatus = "Running";
            string uptime = FormatUptime(Time.time);

            string info = $"Status: {systemStatus} | Uptime: {uptime}\n";

            // 添加工具追踪信息
            if (tools != null && tools.Length > 0)
            {
                int trackingCount = 0;
                foreach (var tool in tools)
                {
                    if (tool.StableTracking || tool.isTracking)
                        trackingCount++;
                }
                info += $"Tools: {tools.Length} | Tracking: {trackingCount}\n";
            }

            // 添加已加载模型信息
            if (modelServer != null)
            {
                var models = modelServer.GetLoadedModelsInfo();
                if (models != null && models.Count > 0)
                {
                    info += "Models: " + string.Join(", ", models.Keys);
                }
                else
                {
                    info += "Models: None";
                }

                info += $"\nMock: {(modelServer.IsMockModeEnabled() ? "ON" : "OFF")}";
            }

            infoText.text = info;
            infoText.color = LightTextColor;
        }
    }

    void OnGUI()
    {
        if (!showMockTestPanel || modelServer == null)
        {
            return;
        }

        float width = Mathf.Clamp(mockPanelWidth, 180f, 420f);
        float height = Mathf.Clamp(mockPanelHeight, 120f, 260f);
        Rect panelRect = new Rect(12f, Mathf.Max(12f, Screen.height - height - 12f), width, height);

        GUILayout.BeginArea(panelRect, "Mock Test Panel", GUI.skin.window);
        bool mockEnabled = modelServer.IsMockModeEnabled();
        GUILayout.Label($"Mock mode: {(mockEnabled ? "ON" : "OFF")}");
        GUILayout.Space(4f);

        if (GUILayout.Button(mockEnabled ? "关闭模拟模式" : "开启模拟模式"))
        {
            modelServer.ToggleMockModeFromUI();
        }
        if (GUILayout.Button("一键模拟并生成点"))
        {
            modelServer.RunMockFlowFromUI();
        }
        if (GUILayout.Button("仅生成4个Mock点"))
        {
            modelServer.SeedMockPointsFromUI();
        }

        GUILayout.EndArea();
    }

    string FormatUptime(float seconds)
    {
        TimeSpan time = TimeSpan.FromSeconds(seconds);
        if (time.TotalHours >= 1)
            return $"{time.Hours}h {time.Minutes}m";
        else if (time.TotalMinutes >= 1)
            return $"{time.Minutes}m {time.Seconds}s";
        else
            return $"{time.Seconds}s";
    }

    string GetLocalIPAddress()
    {
        string localIP = "Unavailable";
        try
        {
            var host = Dns.GetHostEntry(Dns.GetHostName());
            foreach (var ip in host.AddressList)
            {
                if (ip.AddressFamily == AddressFamily.InterNetwork)
                {
                    return ip.ToString();
                }
            }
        }
        catch (Exception ex)
        {
            Debug.LogWarning("⚠️ Failed to resolve local IP: " + ex.Message);
        }
        return localIP;
    }
}
