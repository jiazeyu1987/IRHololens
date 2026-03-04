using UnityEngine;
using Microsoft.MixedReality.Toolkit.Input;
using Microsoft.MixedReality.Toolkit;
using System;

public class VoiceCommandRelay : MonoBehaviour, IMixedRealitySpeechHandler
{
    public ModelReceiverServer server;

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
        string keyword = (eventData.Command.Keyword ?? string.Empty).Trim();
        Debug.Log($"🎙️ 语音识别：{keyword}");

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
                ToggleNamedChildOpacity("皮肤");
                break;
            case "通道":
                ToggleNamedChildOpacity("通道");
                break;
            case "血肿":
                ToggleNamedChildOpacity("血肿");
                break;
            default:
                Debug.Log("⚠️ 未识别命令：" + keyword);
                break;
        }
    }

    void ToggleNamedChildOpacity(string childName)
    {
        if (server == null)
        {
            return;
        }

        if (server.ToggleNamedChildOpacity(childName, out float alpha, out string modelFound))
        {
            int percent = (int)Mathf.Round(alpha * 100f);
            Debug.Log($"✅ {childName} 透明度切换成功: model={modelFound}, alpha={alpha:F2} ({percent}%)");
        }
        else
        {
            Debug.LogWarning($"⚠️ 语音目标未找到: {childName}（请确认子模型命名一致）");
        }
    }
}
