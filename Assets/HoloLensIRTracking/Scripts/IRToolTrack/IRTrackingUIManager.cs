using UnityEngine;
using TMPro;
using System.Net;
using System.Net.Sockets;
using System.Text;
using IRToolTrack;

public class IRTrackingUIManager : MonoBehaviour
{
    public IRToolTracking trackingManager; // 可选绑定
    private TMP_Text infoText;
    private IRToolController[] tools;
    private string localIPAddress;

    void Start()
    {
        Debug.Log("IRTrackingUIManager.Start() called");

        // 获取文本组件
        GameObject infoMessage = GameObject.Find("InfoMessage");
        if (infoMessage != null)
        {
            infoText = infoMessage.GetComponent<TMP_Text>();
            if (infoText == null)
                Debug.LogWarning("TMP_Text not found on InfoMessage.");
        }
        else
        {
            Debug.LogWarning("InfoMessage GameObject not found.");
        }

        // 获取本机IP
        localIPAddress = GetLocalIPAddress();

        // 获取所有工具
        tools = FindObjectsOfType<IRToolController>();

        // 获取 tracking manager（可选）
        if (trackingManager == null)
            trackingManager = FindObjectOfType<IRToolTracking>();
    }

    void Update()
    {
        return;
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
