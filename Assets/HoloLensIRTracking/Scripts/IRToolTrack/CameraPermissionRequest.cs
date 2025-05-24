#if ENABLE_WINMD_SUPPORT && !UNITY_EDITOR
using Windows.Media.Capture;
using Windows.Media.Capture.Frames;
using Windows.Media.MediaProperties;
using System.Threading.Tasks;

#endif
using UnityEngine; 
public class CameraPermissionRequest : MonoBehaviour
{
#if ENABLE_WINMD_SUPPORT && !UNITY_EDITOR
    private MediaCapture mediaCapture;
#endif

    async void Start()
    {
#if ENABLE_WINMD_SUPPORT && !UNITY_EDITOR
        await RequestCameraPermissionAsync();
#endif
    }

#if ENABLE_WINMD_SUPPORT && !UNITY_EDITOR
    private async Task RequestCameraPermissionAsync()
    {
        mediaCapture = new MediaCapture();
        var settings = new MediaCaptureInitializationSettings
        {
            StreamingCaptureMode = StreamingCaptureMode.Video
        };

        try
        {
            await mediaCapture.InitializeAsync(settings);
            Debug.Log("✅ MediaCapture 初始化成功，摄像头权限已请求");
        }
        catch (System.Exception ex)
        {
            Debug.LogError("❌ 初始化摄像头失败: " + ex.Message);
        }
    }
#endif
}
