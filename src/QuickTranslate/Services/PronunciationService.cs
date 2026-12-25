using System.Text;
using Windows.Foundation;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.Media.SpeechSynthesis;
using SapiSpeechSynthesizer = System.Speech.Synthesis.SpeechSynthesizer;
using WinRtMediaPlayer = Windows.Media.Playback.MediaPlayer;
using WinRtSpeechSynthesizer = Windows.Media.SpeechSynthesis.SpeechSynthesizer;

namespace QuickTranslate.Services;

internal static class PronunciationService
{
    private static readonly SemaphoreSlim PlaybackGate = new(1, 1);
    private static CancellationTokenSource? _activeRequest;

    public static bool UsesEnglishAlphabet(string text)
    {
        bool hasEnglishLetter = false;
        foreach (Rune character in text.EnumerateRunes())
        {
            if (!Rune.IsLetter(character)) continue;
            if (!character.IsAscii) return false;
            hasEnglishLetter = true;
        }
        return hasEnglishLetter;
    }

    // 两个窗口从同一 Dispatcher 调用。新请求取消旧请求，等待旧的播放资源释放后再发声。
    public static async Task<string?> SpeakEnglishAsync(string text, CancellationToken cancellationToken)
    {
        using var request = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        try { _activeRequest?.Cancel(); }
        catch (ObjectDisposedException) { }
        _activeRequest = request;
        try
        {
            await PlaybackGate.WaitAsync(request.Token);
            try
            {
                return await Task.Run(() => PlayAsync(text, request.Token), request.Token);
            }
            finally
            {
                PlaybackGate.Release();
            }
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested)
        {
            return null;
        }
        catch (Exception ex)
        {
            LogService.Warn($"英语发音失败：{ex.GetType().Name} ({ex.HResult:X8})");
            return "无法播放发音，请检查 Windows 的语音和音频输出设置。";
        }
        finally
        {
            if (ReferenceEquals(_activeRequest, request)) _activeRequest = null;
        }
    }

    private static async Task<string?> PlayAsync(string text, CancellationToken token)
    {
        if (FindOneCoreEnglishVoice() is { } voice)
        {
            try
            {
                await PlayOneCoreAsync(text, voice, token);
                return null;
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                LogService.Warn($"OneCore 英语发音失败，回退 SAPI 5：{ex.GetType().Name} ({ex.HResult:X8})");
            }
        }

        return await PlaySapiAsync(text, token);
    }

    private static VoiceInformation? FindOneCoreEnglishVoice()
    {
        try
        {
            var englishVoices = WinRtSpeechSynthesizer.AllVoices
                .Where(voice => IsEnglishLanguage(voice.Language))
                .ToArray();
            if (englishVoices.Length == 0) return null;

            string defaultId = WinRtSpeechSynthesizer.DefaultVoice.Id;
            return englishVoices.FirstOrDefault(voice => voice.Id == defaultId)
                ?? englishVoices.FirstOrDefault(voice => voice.Language.Equals("en-US", StringComparison.OrdinalIgnoreCase))
                ?? englishVoices[0];
        }
        catch (Exception ex)
        {
            LogService.Warn($"读取 OneCore 语音列表失败，回退 SAPI 5：{ex.GetType().Name} ({ex.HResult:X8})");
            return null;
        }
    }

    private static bool IsEnglishLanguage(string language) =>
        language.Equals("en", StringComparison.OrdinalIgnoreCase) ||
        language.StartsWith("en-", StringComparison.OrdinalIgnoreCase);

    private static async Task PlayOneCoreAsync(string text, VoiceInformation voice, CancellationToken token)
    {
        using var synthesizer = new WinRtSpeechSynthesizer { Voice = voice };
        using SpeechSynthesisStream stream = await synthesizer.SynthesizeTextToStreamAsync(text).AsTask(token);
        token.ThrowIfCancellationRequested();

        // 声明顺序保证释放顺序为 player → source → stream → synthesizer。
        using var source = MediaSource.CreateFromStream(stream, stream.ContentType);
        using var player = new WinRtMediaPlayer();
        player.CommandManager.IsEnabled = false;

        var ended = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        TypedEventHandler<WinRtMediaPlayer, object> onEnded = (_, _) => ended.TrySetResult();
        TypedEventHandler<WinRtMediaPlayer, MediaPlayerFailedEventArgs> onFailed = (_, args) =>
            ended.TrySetException(args.ExtendedErrorCode ?? new InvalidOperationException(args.ErrorMessage));

        player.MediaEnded += onEnded;
        player.MediaFailed += onFailed;
        try
        {
            using var registration = token.Register(() =>
            {
                try { player.Pause(); }
                catch (Exception) { }
                ended.TrySetCanceled(token);
            });

            token.ThrowIfCancellationRequested();
            player.Source = source;
            player.Play();
            await ended.Task;
        }
        finally
        {
            player.MediaEnded -= onEnded;
            player.MediaFailed -= onFailed;
            try
            {
                player.Pause();
                player.Source = null;
            }
            catch (Exception) { }
        }
    }

    private static async Task<string?> PlaySapiAsync(string text, CancellationToken token)
    {
        using var synthesizer = new SapiSpeechSynthesizer();
        var englishVoices = synthesizer.GetInstalledVoices()
            .Where(voice => voice.Enabled && voice.VoiceInfo.Culture.TwoLetterISOLanguageName == "en")
            .Select(voice => voice.VoiceInfo)
            .ToArray();
        if (englishVoices.Length == 0)
            return "系统缺少英语语音，请在 Windows「设置 → 时间和语言 → 语音」中添加英语语音。";

        var defaultVoice = synthesizer.Voice;
        var voice = englishVoices.FirstOrDefault(voice => voice.Id == defaultVoice.Id)
            ?? englishVoices.FirstOrDefault(voice => voice.Culture.Name == "en-US")
            ?? englishVoices[0];
        synthesizer.SelectVoice(voice.Name);
        synthesizer.SetOutputToDefaultAudioDevice();

        var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        synthesizer.SpeakCompleted += (_, e) =>
        {
            if (e.Error is { } error) completed.TrySetException(error);
            else if (e.Cancelled) completed.TrySetCanceled();
            else completed.TrySetResult();
        };

        token.ThrowIfCancellationRequested();
        synthesizer.SpeakAsync(text);
        try
        {
            await completed.Task.WaitAsync(token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            synthesizer.SpeakAsyncCancelAll();
            // 等 SAPI 异步取消回调收尾后再释放 SpeechSynthesizer，避免销毁竞态。
            try { await completed.Task.WaitAsync(TimeSpan.FromSeconds(1)); }
            catch (Exception) { }
            throw;
        }
        return null;
    }
}
