using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using UnityEngine;
using UnityEngine.UI;

public class VideoReceiver : MonoBehaviour
{
    public int videoPort = 9300;
    private Thread videoThread;
    private RawImage videoDisplay;

    void Start()
    {
        //Debug.Log("[VideoReceiver] Start() called.");

        // 查找 RawImage 组件
        GameObject panel = GameObject.Find("VideoPanel");
        if (panel == null)
        {
            //Debug.LogError("[VideoReceiver] GameObject 'VideoPanel' not found in the scene.");
            return;
        }

        videoDisplay = panel.GetComponent<RawImage>();
        if (videoDisplay == null)
        {
            //Debug.LogError("[VideoReceiver] RawImage component not found on 'VideoPanel'.");
            return;
        }

        // 初始化 RawImage 状态
        videoDisplay.color = Color.white;
        videoDisplay.texture = Texture2D.blackTexture;

        // 启动监听线程
        videoThread = new Thread(ListenForVideo);
        videoThread.IsBackground = true;
        videoThread.Start();

        //Debug.Log("[VideoReceiver] Initialized and listening on port " + videoPort);
    }

    void OnApplicationQuit()
    {
        //Debug.Log("[VideoReceiver] Application quitting. Aborting thread...");
        try
        {
            videoThread?.Abort();
        }
        catch (Exception e)
        {
            //Debug.LogWarning("[VideoReceiver] Failed to abort thread: " + e.Message);
        }
    }

    void ListenForVideo()
    {
        //Debug.Log("[VideoReceiver] ListenForVideo() started.");

        TcpListener videoListener = new TcpListener(IPAddress.Any, videoPort);
        videoListener.Start();
        //Debug.Log("[VideoReceiver] Waiting for incoming connections...");

        while (true)
        {
            try
            {
                TcpClient client = videoListener.AcceptTcpClient();
                //Debug.Log("[VideoReceiver] Client connected from " + client.Client.RemoteEndPoint.ToString());
                ThreadPool.QueueUserWorkItem(HandleVideoClient, client);
            }
            catch (Exception ex)
            {
                //Debug.LogError("[VideoReceiver] AcceptTcpClient failed: " + ex.Message);
            }
        }
    }

    void HandleVideoClient(object obj)
    {
        TcpClient client = obj as TcpClient;
        using (client)
        using (NetworkStream stream = client.GetStream())
        {
            try
            {
                byte[] sizeBuffer = new byte[8];
                if (!ReadExact(stream, sizeBuffer, 8))
                {
                    //Debug.LogWarning("[VideoReceiver] Failed to read image size.");
                    return;
                }

                if (BitConverter.IsLittleEndian)
                    Array.Reverse(sizeBuffer);

                long imageSize = BitConverter.ToInt64(sizeBuffer, 0);
                //Debug.Log("[VideoReceiver] Expecting image data of size: " + imageSize + " bytes");

                byte[] imageData = new byte[imageSize];
                if (!ReadExact(stream, imageData, (int)imageSize))
                {
                    //Debug.LogWarning("[VideoReceiver] Failed to read image payload.");
                    return;
                }

                UnityMainThreadDispatcher.Instance().Enqueue(() =>
                {
                    Texture2D newTexture = new Texture2D(2, 2, TextureFormat.RGB24, false);
                    bool loaded = newTexture.LoadImage(imageData, false);
                    if (!loaded)
                    {
                        //Debug.LogError("[VideoReceiver] Failed to decode image data into texture.");
                        return;
                    }

                    videoDisplay.texture = newTexture;
                    //Debug.Log("[VideoReceiver] Image successfully displayed. Size: " + newTexture.width + "x" + newTexture.height);
                });
            }
            catch (Exception ex)
            {
                //Debug.LogError("[VideoReceiver] Exception while handling client: " + ex.Message);
            }
        }
    }

    bool ReadExact(NetworkStream stream, byte[] buffer, int count)
    {
        int offset = 0;
        while (offset < count)
        {
            int read = stream.Read(buffer, offset, count - offset);
            if (read == 0)
            {
                //Debug.LogWarning("[VideoReceiver] Stream closed unexpectedly while reading.");
                return false;
            }
            offset += read;
        }
        return true;
    }

    void SaveReceivedImage(byte[] bytes)
    {
        try
        {
            string path = Path.Combine(Application.persistentDataPath, "lastFrame.png");
            File.WriteAllBytes(path, bytes);
            //Debug.Log("[VideoReceiver] Image saved to: " + path);
        }
        catch (Exception ex)
        {
            //Debug.LogError("[VideoReceiver] Failed to save image: " + ex.Message);
        }
    }
}
