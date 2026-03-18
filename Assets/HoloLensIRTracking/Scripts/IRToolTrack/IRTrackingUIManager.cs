using UnityEngine;
using UnityEngine.UI;
using TMPro;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System;
using System.Linq;
using IRToolTrack;
using System.Collections;

public class IRTrackingUIManager : MonoBehaviour
{
    public IRToolTracking trackingManager;
    public ModelReceiverServer modelServer;
    public bool showMockTestPanel = true;
    public float mockPanelWidth = 250f;
    public float mockPanelHeight = 170f;

    private TMP_Text ipText;
    private TMP_Text infoText;

    private IRToolController[] tools;
    private string localIPAddress;
    private float updateInterval = 1.0f;
    private float lastUpdateTime;

    void Start()
    {
        Debug.Log("IRTrackingUIManager.Start() called");
        // 允许应用在失去焦点时继续运行（对后台上传/控制命令生效）
        Application.runInBackground = true;
        Debug.Log("✅ Application.runInBackground = true");

        // 查找现有的 UI 元素
        ipText = FindTextComponent("IPMessage");
        infoText = FindTextComponent("InfoMessage");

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
            GameObject fixedMessage = GameObject.Find("FixedMessage");
            if (fixedMessage == null)
            {
                yield break;
            }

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
        GameObject videoCanvas = GameObject.Find("VideoCanvas");
        if (videoCanvas != null)
        {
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
        // 设置 Camera 背景为黑色
        Camera mainCamera = Camera.main;
        if (mainCamera != null)
        {
            // 设置为纯色背景，而不是 Skybox
            mainCamera.clearFlags = CameraClearFlags.SolidColor;

            // 设置黑色背景
            mainCamera.backgroundColor = Color.black;

            Debug.Log($"✅ Set Camera background to black");
        }

        // 查找所有 Canvas 下的 UI 元素
        Canvas[] canvases = FindObjectsOfType<Canvas>();
        Debug.Log($"Found {canvases.Length} canvas(es)");

        foreach (Canvas canvas in canvases)
        {
            Debug.Log($"Canvas: {canvas.name}, RenderMode: {canvas.renderMode}");

            // 获取 Canvas 下所有的子对象
            int childCount = canvas.transform.childCount;
            Debug.Log($"Canvas has {childCount} children:");

            for (int i = 0; i < childCount; i++)
            {
                Transform child = canvas.transform.GetChild(i);
                Debug.Log($"  [{i}] {child.name}");

                // 检查是否有 Image 组件
                Image childImage = child.GetComponent<Image>();
                if (childImage != null)
                {
                    Debug.Log($"      Has Image component, color: {childImage.color}");

                    // 如果是黑色或接近黑色，改为深绿色
                    if (childImage.color.r < 0.1f && childImage.color.g < 0.1f && childImage.color.b < 0.1f)
                    {
                        Color childGreen = new Color(0.05f, 0.15f, 0.1f, childImage.color.a);
                        childImage.color = childGreen;
                        Debug.Log($"      ✅ Changed from black to dark green");
                    }
                }

                // 检查 TMP_Text 组件
                TMP_Text text = child.GetComponent<TMP_Text>();
                if (text != null)
                {
                    Debug.Log($"      Has TMP_Text: \"{text.text.Substring(0, Math.Min(20, text.text.Length))}\"");
                }

                // 检查是否有 Text 组件（legacy）
                UnityEngine.UI.Text legacyText = child.GetComponent<UnityEngine.UI.Text>();
                if (legacyText != null)
                {
                    Debug.Log($"      Has Text component, color: {legacyText.color}");
                }
            }

            // 查找或创建背景 Panel
            Transform backgroundTransform = canvas.transform.Find("BackgroundPanel");

            GameObject backgroundPanel;
            if (backgroundTransform == null)
            {
                // 创建背景 Panel 作为 Canvas 的第一个子对象
                backgroundPanel = new GameObject("BackgroundPanel");
                backgroundPanel.transform.SetParent(canvas.transform, false);
                backgroundPanel.transform.SetAsFirstSibling(); // 确保在最底层

                // 添加 RectTransform
                RectTransform rectTransform = backgroundPanel.AddComponent<RectTransform>();
                rectTransform.anchorMin = new Vector2(0, 0);
                rectTransform.anchorMax = new Vector2(1, 1);
                rectTransform.pivot = new Vector2(0.5f, 0.5f);
                rectTransform.sizeDelta = Vector2.zero; // 填满整个 Canvas

                // 设置为最底层
                backgroundPanel.transform.SetAsFirstSibling();

                Debug.Log($"✅ Created background panel for {canvas.name}");
            }
            else
            {
                backgroundPanel = backgroundTransform.gameObject;
                Debug.Log($"✅ Found existing background panel in {canvas.name}");
            }

            // 添加或获取 Image 组件
            Image backgroundImage = backgroundPanel.GetComponent<Image>();
            if (backgroundImage == null)
            {
                backgroundImage = backgroundPanel.AddComponent<Image>();
            }

            // 设置深绿色背景
            Color panelGreen = new Color(0.05f, 0.15f, 0.1f, 1.0f);
            backgroundImage.color = panelGreen;

            // 设置为背景（不阻挡射线）
            backgroundImage.raycastTarget = false;

            Debug.Log($"✅ BackgroundPanel Image color set to: {backgroundImage.color}");
        }

        // 同时也尝试设置所有现有 Panel 的背景
        GameObject[] allObjects = FindObjectsOfType<GameObject>(true);
        int panelCount = 0;
        foreach (GameObject obj in allObjects)
        {
            if (obj.name.Contains("Panel") || obj.name.Contains("panel"))
            {
                // 跳过我们刚创建的背景
                if (obj.name == "BackgroundPanel")
                    continue;

                Image img = obj.GetComponent<Image>();
                if (img != null && obj.transform.parent != null)
                {
                    Canvas parentCanvas = obj.transform.parent.GetComponentInParent<Canvas>();
                    if (parentCanvas != null)
                    {
                        // 如果是黑色，改为深绿色
                        if (img.color.r < 0.1f && img.color.g < 0.1f && img.color.b < 0.1f)
                        {
                            Color otherPanelGreen = new Color(0.08f, 0.2f, 0.12f, img.color.a);
                            img.color = otherPanelGreen;
                            panelCount++;
                            Debug.Log($"✅ Set {obj.name} from black to dark green");
                        }
                    }
                }
            }
        }

        if (panelCount > 0)
        {
            Debug.Log($"✅ Set {panelCount} additional panel(s) from black to dark green");
        }
    }

    void UpdateAllInfo()
    {
        // 更新 IP 地址和端口
        if (ipText != null)
        {
            ipText.text = $"IP: {localIPAddress}\nPort: 9000/9100/9200";

            // 设置文本颜色为浅绿色，确保可读性
            ipText.color = new Color(0.8f, 1.0f, 0.8f, 1.0f);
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
            infoText.color = new Color(0.8f, 1.0f, 0.8f, 1.0f); // 浅绿色文本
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
        catch { }
        return localIP;
    }
}
