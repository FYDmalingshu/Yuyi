using System.Diagnostics;
using System.Threading.Channels;
using Yuyi.Core.Audio;
using Yuyi.Core.Logging;
using Yuyi.Core.Memory;
using Yuyi.Core.Models;
using Yuyi.Core.Providers;
using Yuyi.Core.Settings;

namespace Yuyi.Core.Pipeline;

/// <summary>
/// The subtitle-only pipeline: selected process audio → VAD → STT → translation → caption events.
/// It never touches the microphone, TTS, or a virtual audio device.
/// </summary>
public sealed class SubtitlePipeline : IAsyncDisposable
{
    private readonly SubtitleSettings _settings;
    private readonly ITranscriptionProvider? _stt;
    private readonly ITranslationProvider _translation;
    private readonly bool _useWindowsLiveCaptions;
    private readonly object _gate = new();
    private readonly object _livePartialGate = new();
    private readonly Queue<TranslationContextPair> _recentContext = new();
    private Channel<AudioSegment>? _channel;
    private CancellationTokenSource? _cts;
    private Task? _worker;
    private ProcessLoopbackCapture? _capture;
    private WindowsLiveCaptionsReader? _liveCaptions;
    private SpeechSegmenter? _segmenter;
    private DownmixResampler? _resampler;
    private bool _isRunning;
    private bool _liveTranslationBusy;
    private string? _pendingLivePartial;

    public SubtitlePipeline(SubtitleSettings settings, ITranscriptionProvider? stt = null, ITranslationProvider? translation = null)
    {
        _settings = settings;
        _useWindowsLiveCaptions = settings.SelectedSttEngine.Equals("windows-livecaptions", StringComparison.OrdinalIgnoreCase);
        _stt = _useWindowsLiveCaptions
            ? null
            : stt ?? EngineRegistry.CreateStt(settings.SelectedSttEngine, settings.SttConfigs[settings.SelectedSttEngine]);
        _translation = translation ?? EngineRegistry.CreateTranslation(settings.SelectedTranslationEngine, settings.TranslationConfigs[settings.SelectedTranslationEngine]);
    }

    public bool IsRunning
    {
        get { lock (_gate) return _isRunning; }
    }

    public event Action<PipelineStatus>? StatusChanged;

    public event Action<CaptionEntry>? CaptionChanged;

    /// <summary>Current unfinished Windows Live Captions text, updated while the user is speaking.</summary>
    public event Action<string>? PartialCaptionChanged;

    public async Task StartAsync(WindowTarget? target = null)
    {
        if (!_useWindowsLiveCaptions && target is null) throw new ArgumentNullException(nameof(target), "请选择要监听的游戏窗口。");
        lock (_gate)
        {
            if (_isRunning) throw new InvalidOperationException("已经在监听中。");
            _isRunning = true;
            _cts = new CancellationTokenSource();
            if (!_useWindowsLiveCaptions)
            {
                _channel = Channel.CreateUnbounded<AudioSegment>(new UnboundedChannelOptions
                {
                    SingleReader = true,
                    SingleWriter = false,
                    AllowSynchronousContinuations = false,
                });
                _resampler = new DownmixResampler();
                _segmenter = new SpeechSegmenter(AudioMath.SampleRate, _settings.Sensitivity, _settings.EndSilenceMs, _settings.MaxSegmentSeconds);
                _segmenter.SegmentCompleted += OnSegmentCompleted;
                _capture = new ProcessLoopbackCapture(target!.ProcessId);
                _capture.DataAvailable += OnAudioData;
                _capture.Faulted += OnCaptureFaulted;
            }
        }

        try
        {
            EngineRegistry.ResetLocalFailures();
            if (_stt is LocalWhisperSttProvider whisperProvider)
                await whisperProvider.ValidateModelAsync(_cts!.Token).ConfigureAwait(false);
            if (_translation is LocalLlamaTranslationProvider llamaProvider)
                await llamaProvider.ValidateModelAsync(_cts!.Token).ConfigureAwait(false);
            if (_useWindowsLiveCaptions)
            {
                var reader = new WindowsLiveCaptionsReader();
                _liveCaptions = reader;
                reader.PartialChanged += OnLiveCaptionsPartial;
                await reader.StartAsync(_cts!.Token).ConfigureAwait(false);
                _worker = Task.Run(() => ProcessLiveCaptionsAsync(reader, _cts!.Token));
                EmitStatus(new PipelineStatus(true, "已连接 Windows 实时字幕；正在等待系统识别文字…", Activity: "listening"));
                AppLog.Info("subtitle source started: windows-livecaptions (system audio)");
            }
            else
            {
                await _capture!.StartAsync().ConfigureAwait(false);
                _worker = Task.Run(() => ProcessSegmentsAsync(_cts!.Token));
                EmitStatus(new PipelineStatus(true, $"正在监听 {target!.ProcessName}（PID {target.ProcessId}）"));
                AppLog.Info($"subtitle capture started pid={target.ProcessId}");
            }
        }
        catch
        {
            await StopAsync().ConfigureAwait(false);
            throw;
        }
    }

    public async Task StopAsync()
    {
        ProcessLoopbackCapture? capture;
        SpeechSegmenter? segmenter;
        Task? worker;
        CancellationTokenSource? cts;
        Channel<AudioSegment>? channel;
        WindowsLiveCaptionsReader? liveCaptions;
        lock (_gate)
        {
            if (!_isRunning && _cts is null) return;
            _isRunning = false;
            capture = _capture;
            _capture = null;
            segmenter = _segmenter;
            _segmenter = null;
            worker = _worker;
            _worker = null;
            cts = _cts;
            _cts = null;
            channel = _channel;
            _channel = null;
            liveCaptions = _liveCaptions;
            _liveCaptions = null;
        }

        cts?.Cancel();
        if (capture is not null)
        {
            capture.DataAvailable -= OnAudioData;
            capture.Faulted -= OnCaptureFaulted;
            try { await capture.StopAsync().ConfigureAwait(false); } catch { }
            capture.Dispose();
        }

        if (segmenter is not null)
        {
            segmenter.SegmentCompleted -= OnSegmentCompleted;
            segmenter.Flush();
        }

        channel?.Writer.TryComplete();
        if (worker is not null)
        {
            try { await worker.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false); } catch { }
        }

        if (segmenter is not null) segmenter.SegmentCompleted -= OnSegmentCompleted;
        if (liveCaptions is not null)
        {
            liveCaptions.PartialChanged -= OnLiveCaptionsPartial;
            try { await liveCaptions.DisposeAsync().ConfigureAwait(false); } catch { }
        }

        lock (_livePartialGate)
        {
            _liveTranslationBusy = false;
            _pendingLivePartial = null;
        }

        cts?.Dispose();
        // Optional local engines are not daemons: stopping subtitles releases their memory.
        try { EngineRegistry.ShutdownLocalEngines(); } catch { }
        EmitStatus(new PipelineStatus(false, "已停止监听"));
        AppLog.Info("subtitle capture stopped");
    }

    private void OnAudioData(byte[] pcm44100Stereo16)
    {
        try
        {
            var resampler = _resampler;
            var segmenter = _segmenter;
            if (resampler is null || segmenter is null) return;
            var samples = resampler.Process(pcm44100Stereo16);
            if (samples.Length > 0) segmenter.Feed(samples);
        }
        catch (Exception ex)
        {
            AppLog.Error("audio conversion failed", ex);
        }
    }

    private void OnSegmentCompleted(short[] pcm16)
    {
        var channel = _channel;
        if (channel is null) return;
        var wav = AudioMath.BuildWav(pcm16);
        var duration = pcm16.Length / (double)AudioMath.SampleRate;
        channel.Writer.TryWrite(new AudioSegment(wav, DateTimeOffset.Now, duration));
    }

    private void OnCaptureFaulted(Exception exception)
    {
        EmitStatus(new PipelineStatus(true, "音频采集中断：" + exception.Message, IsError: true, Activity: "capture-error"));
        try { _channel?.Writer.TryComplete(); } catch { }
    }

    private async Task ProcessSegmentsAsync(CancellationToken cancellationToken)
    {
        var channel = _channel;
        if (channel is null) return;
        try
        {
            await foreach (var segment in channel.Reader.ReadAllAsync(cancellationToken).ConfigureAwait(false))
            {
                cancellationToken.ThrowIfCancellationRequested();
                EmitStatus(new PipelineStatus(true, "检测到游戏语音，正在识别…", Activity: "transcribing"));
                var total = Stopwatch.StartNew();
                string original;
                var recognition = Stopwatch.StartNew();
                try
                {
                    original = (await _stt!.TranscribeAsync(segment.WavBytes, _settings.SourceLanguage, _settings.SttConfigs[_settings.SelectedSttEngine], cancellationToken).ConfigureAwait(false)).Trim();
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    AppLog.Error("subtitle recognition failed", ex);
                    var fatalLocal = _stt is LocalWhisperSttProvider;
                    EmitStatus(new PipelineStatus(true, "识别失败：" + ex.Message, IsError: true, Activity: fatalLocal ? "fatal-error" : "recognition-error"));
                    if (fatalLocal) break;
                    continue;
                }

                recognition.Stop();
                if (string.IsNullOrWhiteSpace(original))
                {
                    EmitStatus(new PipelineStatus(true, "没有识别到清晰语音，继续监听…"));
                    continue;
                }

                var entry = new CaptionEntry(
                    Guid.NewGuid(),
                    segment.CapturedAt,
                    original,
                    "",
                    CaptionStage.Translating,
                    null,
                    segment.DurationSeconds,
                    recognition.Elapsed.TotalMilliseconds,
                    0,
                    total.Elapsed.TotalMilliseconds);
                CaptionChanged?.Invoke(entry);
                EmitStatus(new PipelineStatus(true, "正在翻译字幕…", Activity: "translating"));

                var translation = Stopwatch.StartNew();
                try
                {
                    var memoryTranslation = "";
                    var remembered = _settings.TranslationMemoryEnabled &&
                                     TranslationMemoryStore.TryLookup(original, _settings.SourceLanguage, _settings.TargetLanguage, out memoryTranslation);
                    var translated = remembered
                        ? memoryTranslation
                        : (await TranslateWithOptionsAsync(original, cancellationToken).ConfigureAwait(false)).Trim();
                    translation.Stop();
                    RememberContext(original, translated);
                    entry = entry with
                    {
                        Translation = translated,
                        Stage = CaptionStage.Completed,
                        TranslationMs = translation.Elapsed.TotalMilliseconds,
                        TotalMs = total.Elapsed.TotalMilliseconds,
                        MetaOverride = remembered ? "本地记忆 · 免翻译" : null,
                    };
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    translation.Stop();
                    AppLog.Error("subtitle translation failed", ex);
                    entry = entry with
                    {
                        Stage = CaptionStage.Failed,
                        Error = "翻译失败：" + ex.Message,
                        TranslationMs = translation.Elapsed.TotalMilliseconds,
                        TotalMs = total.Elapsed.TotalMilliseconds,
                    };
                    CaptionChanged?.Invoke(entry);
                    var fatalLocal = _translation is LocalLlamaTranslationProvider;
                    EmitStatus(new PipelineStatus(true, entry.Error!, IsError: true, Activity: fatalLocal ? "fatal-error" : "translation-error"));
                    if (fatalLocal) break;
                    continue;
                }

                CaptionChanged?.Invoke(entry);
                EmitStatus(new PipelineStatus(true, $"正在监听 {_settings.SelectedSttEngine} → {_settings.SelectedTranslationEngine}", Activity: "listening"));
            }
        }
        catch (OperationCanceledException)
        {
            // Normal stop.
        }
        catch (Exception ex)
        {
            AppLog.Error("subtitle worker stopped unexpectedly", ex);
            EmitStatus(new PipelineStatus(true, "字幕管线出错：" + ex.Message, IsError: true));
        }
    }

    private async Task ProcessLiveCaptionsAsync(WindowsLiveCaptionsReader reader, CancellationToken cancellationToken)
    {
        try
        {
            await foreach (var text in reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var original = text.Trim();
                if (original.Length == 0) continue;

                BeginLiveCaptionTranslation();
                var total = Stopwatch.StartNew();
                var entry = new CaptionEntry(
                    Guid.NewGuid(),
                    DateTimeOffset.Now,
                    original,
                    "",
                    CaptionStage.Translating,
                    null,
                    0,
                    0,
                    0,
                    0,
                    "Windows 实时字幕");
                CaptionChanged?.Invoke(entry);
                EmitStatus(new PipelineStatus(true, "正在翻译 Windows 实时字幕…", Activity: "translating"));

                var translation = Stopwatch.StartNew();
                try
                {
                    var memoryTranslation = "";
                    var remembered = _settings.TranslationMemoryEnabled &&
                                     TranslationMemoryStore.TryLookup(original, _settings.SourceLanguage, _settings.TargetLanguage, out memoryTranslation);
                    var translated = remembered
                        ? memoryTranslation
                        : (await TranslateWithOptionsAsync(original, cancellationToken).ConfigureAwait(false)).Trim();
                    translation.Stop();
                    RememberContext(original, translated);
                    entry = entry with
                    {
                        Translation = translated,
                        Stage = CaptionStage.Completed,
                        TranslationMs = translation.Elapsed.TotalMilliseconds,
                        TotalMs = total.Elapsed.TotalMilliseconds,
                        MetaOverride = remembered
                            ? "Windows 实时字幕 · 本地记忆 · 免翻译"
                            : $"Windows 实时字幕 · 翻译 {translation.Elapsed.TotalMilliseconds:0} ms",
                    };
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    translation.Stop();
                    AppLog.Error("subtitle translation failed", ex);
                    entry = entry with
                    {
                        Stage = CaptionStage.Failed,
                        Error = "翻译失败：" + ex.Message,
                        TranslationMs = translation.Elapsed.TotalMilliseconds,
                        TotalMs = total.Elapsed.TotalMilliseconds,
                        MetaOverride = $"Windows 实时字幕 · 翻译失败 {translation.Elapsed.TotalMilliseconds:0} ms",
                    };
                    CaptionChanged?.Invoke(entry);
                    var fatalLocal = _translation is LocalLlamaTranslationProvider;
                    EmitStatus(new PipelineStatus(true, entry.Error!, IsError: true, Activity: fatalLocal ? "fatal-error" : "translation-error"));
                    EndLiveCaptionTranslation();
                    if (fatalLocal) break;
                    continue;
                }

                CaptionChanged?.Invoke(entry);
                var translationName = EngineCatalog.GetTranslation(_settings.SelectedTranslationEngine).DisplayName;
                EmitStatus(new PipelineStatus(true, $"正在读取 Windows 实时字幕 → {translationName}", Activity: "listening"));
                EndLiveCaptionTranslation();
            }
        }
        catch (OperationCanceledException)
        {
            // Normal stop.
        }
        catch (Exception ex)
        {
            AppLog.Error("live captions worker stopped unexpectedly", ex);
            EmitStatus(new PipelineStatus(true, "Windows 实时字幕中断：" + ex.Message, IsError: true, Activity: "capture-error"));
        }
    }

    private void OnLiveCaptionsPartial(string partial)
    {
        if (string.IsNullOrWhiteSpace(partial)) return;
        lock (_livePartialGate)
        {
            if (_liveTranslationBusy)
            {
                _pendingLivePartial = partial;
                return;
            }
        }

        PartialCaptionChanged?.Invoke(partial);
    }

    private void BeginLiveCaptionTranslation()
    {
        lock (_livePartialGate)
        {
            _liveTranslationBusy = true;
            _pendingLivePartial = null;
        }
    }

    private void EndLiveCaptionTranslation()
    {
        string? pending;
        lock (_livePartialGate)
        {
            _liveTranslationBusy = false;
            pending = _pendingLivePartial;
            _pendingLivePartial = null;
        }

        if (!string.IsNullOrWhiteSpace(pending)) PartialCaptionChanged?.Invoke(pending);
    }

    private Task<string> TranslateWithOptionsAsync(string original, CancellationToken cancellationToken)
    {
        var glossary = _settings.Glossary is { Count: > 0 } ? _settings.Glossary.ToArray() : null;
        if (_translation is IContextualTranslationProvider contextual)
        {
            var context = _settings.ContextAwareEnabled && _settings.ContextSentenceCount > 0
                ? _recentContext.TakeLast(Math.Clamp(_settings.ContextSentenceCount, 1, 5)).ToArray()
                : null;
            return contextual.TranslateWithContextAsync(
                original,
                _settings.SourceLanguage,
                _settings.TargetLanguage,
                TranslationPurpose.Subtitle,
                _settings.TranslationConfigs[_settings.SelectedTranslationEngine],
                context,
                glossary,
                cancellationToken);
        }

        return _translation.TranslateAsync(
            original,
            _settings.SourceLanguage,
            _settings.TargetLanguage,
            TranslationPurpose.Subtitle,
            _settings.TranslationConfigs[_settings.SelectedTranslationEngine],
            cancellationToken);
    }

    private void RememberContext(string source, string translation)
    {
        if (!_settings.ContextAwareEnabled) return;
        var max = Math.Clamp(_settings.ContextSentenceCount, 1, 5);
        _recentContext.Enqueue(new TranslationContextPair(source, translation));
        while (_recentContext.Count > max) _recentContext.Dequeue();
    }

    private void EmitStatus(PipelineStatus status)
    {
        try { StatusChanged?.Invoke(status); } catch (Exception ex) { AppLog.Error("subtitle status handler failed", ex); }
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync().ConfigureAwait(false);
    }
}
