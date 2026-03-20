using System;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using UnityEngine;
using UnityEngine.UI;

public class VideoReceiver : MonoBehaviour
{
    private const long MaxFrameBytes = 8 * 1024 * 1024;

    [Header("Receiver Settings")]
    public int videoPort = 9300;

    [Header("Optional Scene References")]
    [SerializeField] private RawImage videoDisplayRef;
    [SerializeField] private string videoPanelName = "VideoPanel";

    private Thread videoThread;
    private volatile bool running;
    private TcpListener videoListener;
    private RawImage videoDisplay;
    private Texture2D reusableTexture;

    void Start()
    {
        videoDisplay = ResolveVideoDisplay();
        if (videoDisplay == null)
        {
            Debug.LogWarning("[VideoReceiver] RawImage target was not found. Receiver will stay idle.");
            return;
        }

        videoDisplay.color = Color.white;
        videoDisplay.texture = Texture2D.blackTexture;
        StartReceiver();
    }

    void OnApplicationQuit()
    {
        StopReceiver();
    }

    void OnDestroy()
    {
        StopReceiver();

        if (videoDisplay != null && videoDisplay.texture == reusableTexture)
        {
            videoDisplay.texture = Texture2D.blackTexture;
        }

        if (reusableTexture != null)
        {
            Destroy(reusableTexture);
            reusableTexture = null;
        }
    }

    RawImage ResolveVideoDisplay()
    {
        if (videoDisplayRef != null)
        {
            return videoDisplayRef;
        }
        if (string.IsNullOrWhiteSpace(videoPanelName))
        {
            return null;
        }

        GameObject panel = GameObject.Find(videoPanelName);
        return panel != null ? panel.GetComponent<RawImage>() : null;
    }

    void StartReceiver()
    {
        if (running)
        {
            return;
        }

        running = true;
        videoThread = new Thread(ListenForVideo) { IsBackground = true };
        videoThread.Start();
    }

    void StopReceiver()
    {
        running = false;

        try
        {
            videoListener?.Stop();
        }
        catch (Exception ex)
        {
            Debug.LogWarning("[VideoReceiver] Stop listener failed: " + ex.Message);
        }
        finally
        {
            videoListener = null;
        }

        try
        {
            if (videoThread != null && videoThread.IsAlive && Thread.CurrentThread != videoThread)
            {
                videoThread.Join(500);
            }
        }
        catch (Exception ex)
        {
            Debug.LogWarning("[VideoReceiver] Join video thread failed: " + ex.Message);
        }
        finally
        {
            videoThread = null;
        }
    }

    void ListenForVideo()
    {
        try
        {
            videoListener = new TcpListener(IPAddress.Any, videoPort);
            videoListener.Start();
        }
        catch (Exception ex)
        {
            running = false;
            Debug.LogWarning("[VideoReceiver] Failed to start listener: " + ex.Message);
            return;
        }

        while (running)
        {
            try
            {
                TcpClient client = videoListener.AcceptTcpClient();
                ThreadPool.QueueUserWorkItem(HandleVideoClient, client);
            }
            catch (SocketException) when (!running)
            {
                break;
            }
            catch (ObjectDisposedException) when (!running)
            {
                break;
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[VideoReceiver] AcceptTcpClient failed: " + ex.Message);
            }
        }
    }

    void HandleVideoClient(object obj)
    {
        TcpClient client = obj as TcpClient;
        if (client == null)
        {
            return;
        }

        using (client)
        using (NetworkStream stream = client.GetStream())
        {
            try
            {
                byte[] sizeBuffer = new byte[8];
                if (!ReadExact(stream, sizeBuffer, sizeBuffer.Length))
                {
                    return;
                }

                if (BitConverter.IsLittleEndian)
                {
                    Array.Reverse(sizeBuffer);
                }

                long imageSize = BitConverter.ToInt64(sizeBuffer, 0);
                if (imageSize <= 0 || imageSize > MaxFrameBytes)
                {
                    Debug.LogWarning($"[VideoReceiver] Invalid image size: {imageSize}");
                    return;
                }

                byte[] imageData = new byte[imageSize];
                if (!ReadExact(stream, imageData, (int)imageSize))
                {
                    return;
                }

                UnityMainThreadDispatcher.Instance().Enqueue(() =>
                {
                    if (!running || videoDisplay == null)
                    {
                        return;
                    }

                    if (reusableTexture == null)
                    {
                        reusableTexture = new Texture2D(2, 2, TextureFormat.RGB24, false);
                    }

                    if (!reusableTexture.LoadImage(imageData, false))
                    {
                        Debug.LogWarning("[VideoReceiver] Failed to decode image data into texture.");
                        return;
                    }

                    videoDisplay.texture = reusableTexture;
                });
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[VideoReceiver] Exception while handling client: " + ex.Message);
            }
        }
    }

    bool ReadExact(NetworkStream stream, byte[] buffer, int count)
    {
        int offset = 0;
        while (offset < count)
        {
            int read = stream.Read(buffer, offset, count - offset);
            if (read <= 0)
            {
                return false;
            }

            offset += read;
        }
        return true;
    }
}
