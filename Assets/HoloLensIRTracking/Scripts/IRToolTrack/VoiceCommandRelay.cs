using UnityEngine;
using Microsoft.MixedReality.Toolkit.Input;
using Microsoft.MixedReality.Toolkit;

public class VoiceCommandRelay : MonoBehaviour, IMixedRealitySpeechHandler
{
    public ModelReceiverServer server;  // 拖入你的服务端脚本

    void OnEnable()
    {
        CoreServices.InputSystem?.RegisterHandler<IMixedRealitySpeechHandler>(this);
    }

    void OnDisable()
    {
        CoreServices.InputSystem?.UnregisterHandler<IMixedRealitySpeechHandler>(this);
    }

    public void OnSpeechKeywordRecognized(SpeechEventData eventData)
    {
        string keyword = eventData.Command.Keyword;
        Debug.Log($" 语音识别：{keyword}");

        if (server == null)
        {
            Debug.LogWarning("⚠️ 未绑定 ModelReceiverServer");
            return;
        }

        switch (keyword)
        {
            case "添加":
                server.AddPoint();
                break;

            case "删除":
                server.RemovePoint();
                break;
            case "配准":
                server.OnRegister();
                break;
            case "皮肤":
                ToggleOpacity("skin", "皮肤");
                break;
            case "血肿":
                ToggleOpacity("skin", "血肿");
                break;
            case "通道":
                ToggleOpacity("skin", "通道");
                break;
            case "开启":
                break;
            case "关闭":
                Application.Quit();  // ⬅️ 关闭程序
                break;
            default:
                Debug.Log(" 未识别命令：" + keyword);
                break;
        }
    }

    void ToggleOpacity(string modelName, string childName)
    {
        if (server == null) return;

        GameObject model = server.GetModel(modelName);
        if (model == null)
        {
            Debug.LogWarning($"⚠️ 模型 {modelName} 未加载");
            return;
        }

        Transform child = model.transform.Find(childName);
        if (child == null)
        {
            Debug.LogWarning($"⚠️ 子对象 {childName} 未找到");
            return;
        }

        var renderer = child.GetComponent<MeshRenderer>();
        if (renderer == null || renderer.material == null)
        {
            Debug.LogWarning($"⚠️ {childName} 上缺失 Renderer 或 Material");
            return;
        }

        float currentOpacity = renderer.material.color.a;
        float newOpacity;

        // 三态切换逻辑：1 → 0.3 → 0 → 1
        if (currentOpacity > 0.9f)
            newOpacity = 0.3f;
        else if (currentOpacity > 0.2f)
            newOpacity = 0.0f;
        else
            newOpacity = 1.0f;

        server.SetOpacity(modelName, childName, newOpacity);
    }
}


