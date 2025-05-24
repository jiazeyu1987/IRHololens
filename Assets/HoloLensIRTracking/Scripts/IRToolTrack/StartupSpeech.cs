using UnityEngine;
using System;
using System.Threading.Tasks;

#if ENABLE_WINMD_SUPPORT
using Windows.Media.SpeechSynthesis;
using Windows.Storage.Streams;
using UnityEngine.Windows.Speech;
using Windows.Media.Playback;
using Windows.Media.Core;
using System.Linq;
#endif

public class StartupSpeech : MonoBehaviour
{
    async void Start()
    {
#if ENABLE_WINMD_SUPPORT && !UNITY_EDITOR
        await SpeakAsync("程序已启动");
#endif
    }

#if ENABLE_WINMD_SUPPORT && !UNITY_EDITOR
    private async Task SpeakAsync(string text)
    {
        var synthesizer = new SpeechSynthesizer();

        // 🔧 设置语音合成器语言为中文
        var voices = SpeechSynthesizer.AllVoices;
        var chineseVoice = voices.FirstOrDefault(v => v.Language.Contains("zh"));
        if (chineseVoice != null)
        {
            synthesizer.Voice = chineseVoice;
            Debug.Log($"✅ 使用语音：{chineseVoice.DisplayName}");
        }
        else
        {
            Debug.LogWarning("⚠️ 没有找到中文语音，使用默认语音");
        }

        try
        {
            var stream = await synthesizer.SynthesizeTextToStreamAsync(text);
            var mediaPlayer = new MediaPlayer();
            mediaPlayer.Source = MediaSource.CreateFromStream(stream, stream.ContentType);
            mediaPlayer.Play();
        }
        catch (Exception ex)
        {
            Debug.LogError("❌ 语音播放失败：" + ex.Message);
        }
    }
#endif
}
