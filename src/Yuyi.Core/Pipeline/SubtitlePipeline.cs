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
    private readonly bool _playbackDeviceMode;
    private readonly object _gate = new();
    private readonly object _livePartialGate = new();
    private readonly object _translationGate = new();
    private readonly Queue<TranslationContextPair> _recentContext = new();
    private readonly Queue<TranslationJob> _translationQueue = new();
    private readonly TranscriptRepeatGuard _repeatGuard = new();
    private const int TranslationQueueCapacity = 8;
    private Channel<AudioSegment>? _channel;
    private CancellationTokenSource? _cts;
    private Task? _worker;
    private Task? _translationWorker;
    private Task? _backlogWorker;
    private SemaphoreSlim? _translationSignal;
    private DateTimeOffset? _activeTranslationTimestamp;
    private ProcessLoopbackCapture? _capture;
    private PlaybackDeviceLoopbackCapture? _deviceCapture;
    private WindowsLiveCaptionsReader? _liveCaptions;
    private SpeechSegmenter? _segmenter;
    private SileroVadGate? _vadGate;
    private DownmixResampler? _resampler;
    private bool _isRunning;
    private int _livePendingTranslations;
    private string? _pendingLivePartial;

    public SubtitlePipeline(SubtitleSettings settings, ITranscriptionProvider? stt = null, ITranslationProvider? translation = null)
    {
        _settings = settings;
        _useWindowsLiveCaptions = settings.SelectedSttEngine.Equals("windows-livecaptions", StringComparison.OrdinalIgnoreCase);
        _playbackDeviceMode = !_useWindowsLiveCaptions &&
            string.Equals(settings.AudioSourceKind, SubtitleCaptureModes.PlaybackDevice, StringComparison.OrdinalIgnoreCase);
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

    public event Action<PipelineBacklog>? BacklogChanged;

    public async Task StartAsync(WindowTarget? target = null)
    {
        if (!_useWindowsLiveCaptions && !_playbackDeviceMode && target is null)
            throw new ArgumentNullException(nameof(target), "请选择要监听的游戏窗口。");
        if (_playbackDeviceMode && string.IsNullOrWhiteSpace(_settings.CaptureOutputDeviceId))
            throw new InvalidOperationException("请选择要采集的播放设备。");
        lock (_gate)
        {
            if (_isRunning) throw new InvalidOperationException("已经在监听中。");
            _repeatGuard.Reset();
            _isRunning = true;
            _cts = new CancellationTokenSource();
            lock (_translationGate)
            {
                _translationQueue.Clear();
                _activeTranslationTimestamp = null;
            }
            _translationSignal = new SemaphoreSlim(0);
            if (!_useWindowsLiveCaptions)
            {
                _channel = Channel.CreateUnbounded<AudioSegment>(new UnboundedChannelOptions
                {
                    SingleReader = true,
                    SingleWriter = false,
                    AllowSynchronousContinuations = false,
                });
                _segmenter = new SpeechSegmenter(AudioMath.SampleRate, _settings.Sensitivity, _settings.EndSilenceMs, _settings.MaxSegmentSeconds);
                _segmenter.SegmentCompleted += OnSegmentCompleted;
                _vadGate = SileroVadGate.TryCreate(_settings.VadPreset, out var vadError);
                if (vadError is not null) AppLog.Warn(vadError);
                if (_playbackDeviceMode)
                {
                    _deviceCapture = new PlaybackDeviceLoopbackCapture(_settings.CaptureOutputDeviceId);
                    _deviceCapture.DataAvailable += OnDeviceAudioData;
                    _deviceCapture.Faulted += OnCaptureFaulted;
                }
                else
                {
                    _resampler = new DownmixResampler();
                    _capture = new ProcessLoopbackCapture(target!.ProcessId);
                    _capture.DataAvailable += OnAudioData;
                    _capture.Faulted += OnCaptureFaulted;
                }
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
                StartTranslationWorkers(_cts!.Token);
                _worker = Task.Run(() => ProcessLiveCaptionsAsync(reader, _cts!.Token));
                EmitStatus(new PipelineStatus(true, "已连接 Windows 实时字幕；正在等待系统识别文字…", Activity: "listening"));
                AppLog.Info("subtitle source started: windows-livecaptions (system audio)");
            }
            else if (_playbackDeviceMode)
            {
                _deviceCapture!.Start();
                StartTranslationWorkers(_cts!.Token);
                _worker = Task.Run(() => ProcessSegmentsAsync(_cts!.Token));
                var deviceName = string.IsNullOrWhiteSpace(_settings.CaptureOutputDeviceName) ? "所选播放设备" : _settings.CaptureOutputDeviceName;
                EmitStatus(new PipelineStatus(true, $"正在监听播放设备：{deviceName}"));
                AppLog.Info($"subtitle playback-device capture started device={_settings.CaptureOutputDeviceId}");
            }
            else
            {
                await _capture!.StartAsync().ConfigureAwait(false);
                StartTranslationWorkers(_cts!.Token);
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
        PlaybackDeviceLoopbackCapture? deviceCapture;
        SpeechSegmenter? segmenter;
        SileroVadGate? vadGate;
        Task? worker;
        Task? translationWorker;
        Task? backlogWorker;
        CancellationTokenSource? cts;
        Channel<AudioSegment>? channel;
        WindowsLiveCaptionsReader? liveCaptions;
        SemaphoreSlim? translationSignal;
        lock (_gate)
        {
            if (!_isRunning && _cts is null) return;
            _isRunning = false;
            capture = _capture;
            _capture = null;
            deviceCapture = _deviceCapture;
            _deviceCapture = null;
            segmenter = _segmenter;
            _segmenter = null;
            vadGate = _vadGate;
            _vadGate = null;
            worker = _worker;
            _worker = null;
            translationWorker = _translationWorker;
            _translationWorker = null;
            backlogWorker = _backlogWorker;
            _backlogWorker = null;
            cts = _cts;
            _cts = null;
            channel = _channel;
            _channel = null;
            liveCaptions = _liveCaptions;
            _liveCaptions = null;
            translationSignal = _translationSignal;
            _translationSignal = null;
        }

        lock (_translationGate)
        {
            _translationQueue.Clear();
            _activeTranslationTimestamp = null;
        }

        cts?.Cancel();
        if (capture is not null)
        {
            capture.DataAvailable -= OnAudioData;
            capture.Faulted -= OnCaptureFaulted;
            try { await capture.StopAsync().ConfigureAwait(false); } catch { }
            capture.Dispose();
        }
        if (deviceCapture is not null)
        {
            deviceCapture.DataAvailable -= OnDeviceAudioData;
            deviceCapture.Faulted -= OnCaptureFaulted;
            try { deviceCapture.Stop(); } catch { }
            deviceCapture.Dispose();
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
        vadGate?.Dispose();
        if (translationWorker is not null)
        {
            try { await translationWorker.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false); } catch { }
        }
        if (backlogWorker is not null)
        {
            try { await backlogWorker.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false); } catch { }
        }

        if (segmenter is not null) segmenter.SegmentCompleted -= OnSegmentCompleted;
        if (liveCaptions is not null)
        {
            liveCaptions.PartialChanged -= OnLiveCaptionsPartial;
            try { await liveCaptions.DisposeAsync().ConfigureAwait(false); } catch { }
        }

        lock (_livePartialGate)
        {
            _livePendingTranslations = 0;
            _pendingLivePartial = null;
        }

        if (translationSignal is not null && (translationWorker is null || translationWorker.IsCompleted))
        {
            try { translationSignal.Dispose(); } catch { }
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

    private void OnDeviceAudioData(float[] samples)
    {
        try
        {
            var segmenter = _segmenter;
            if (segmenter is null || samples.Length == 0) return;
            segmenter.Feed(samples);
        }
        catch (Exception ex)
        {
            AppLog.Error("playback-device audio processing failed", ex);
        }
    }

    private void OnSegmentCompleted(short[] pcm16)
    {
        var channel = _channel;
        if (channel is null) return;
        var duration = pcm16.Length / (double)AudioMath.SampleRate;
        channel.Writer.TryWrite(new AudioSegment(pcm16, DateTimeOffset.Now, duration));
    }

    private void OnCaptureFaulted(Exception exception)
    {
        EmitStatus(new PipelineStatus(true, "音频采集中断：" + exception.Message, IsError: true, Activity: "capture-error"));
        try { _channel?.Writer.TryComplete(); } catch { }
    }

    private void StartTranslationWorkers(CancellationToken cancellationToken)
    {
        _translationWorker = Task.Run(() => ProcessTranslationsAsync(cancellationToken));
        _backlogWorker = Task.Run(() => MonitorBacklogAsync(cancellationToken));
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
                if (_vadGate is not null)
                {
                    try
                    {
                        if (!_vadGate.ContainsSpeech(segment.Pcm16))
                        {
                            AppLog.Info($"silero vad filtered non-speech segment durationMs={segment.DurationSeconds * 1000:0}");
                            continue;
                        }
                    }
                    catch (Exception ex)
                    {
                        AppLog.Warn("silero vad failed; continue without filtering: " + ex.Message);
                    }
                }
                EmitStatus(new PipelineStatus(true, _playbackDeviceMode ? "检测到播放设备语音，正在识别…" : "检测到游戏语音，正在识别…", Activity: "transcribing"));
                var recognition = Stopwatch.StartNew();
                string recognized;
                try
                {
                    var wav = AudioMath.BuildWav(segment.Pcm16);
                    recognized = await _stt!.TranscribeAsync(wav, _settings.SourceLanguage, _settings.SttConfigs[_settings.SelectedSttEngine], cancellationToken).ConfigureAwait(false);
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
                var original = TranscriptionCleaner.Clean(recognized);
                if (original.Length == 0 ||
                    (_stt is LocalWhisperSttProvider && TranscriptionCleaner.IsLikelyWhisperShortArtifact(original, segment.DurationSeconds)))
                {
                    if (original.Length > 0)
                        AppLog.Info($"whisper short artifact filtered durationMs={segment.DurationSeconds * 1000:0}");
                    EmitStatus(new PipelineStatus(true, "没有识别到清晰语音，继续监听…"));
                    continue;
                }

                if ((_stt is LocalQwenAsrSttProvider or LocalWhisperSttProvider) &&
                    _repeatGuard.ShouldSuppress(original, segment.CapturedAt))
                {
                    AppLog.Info($"repeat transcript suppressed engine={_settings.SelectedSttEngine} durationMs={segment.DurationSeconds * 1000:0}");
                    EmitStatus(new PipelineStatus(true, "检测到重复识别结果，已忽略。"));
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
                    (DateTimeOffset.Now - segment.CapturedAt).TotalMilliseconds);
                CaptionChanged?.Invoke(entry);
                EnqueueTranslation(new TranslationJob(entry, original, IsLiveCaptions: false));
                EmitStatus(new PipelineStatus(true, "已显示原文，等待翻译…", Activity: "translating"));
            }
        }
        catch (OperationCanceledException)
        {
            // Normal stop.
        }
        catch (Exception ex)
        {
            AppLog.Error("subtitle recognition worker stopped unexpectedly", ex);
            EmitStatus(new PipelineStatus(true, "字幕管线出错：" + ex.Message, IsError: true));
        }
    }

    private async Task ProcessTranslationsAsync(CancellationToken cancellationToken)
    {
        var signal = _translationSignal;
        if (signal is null) return;
        try
        {
            while (true)
            {
                await signal.WaitAsync(cancellationToken).ConfigureAwait(false);
                if (!TryDequeueTranslation(out var job) || job is null) continue;
                var fatal = await TranslateJobAsync(job, cancellationToken).ConfigureAwait(false);
                if (fatal) break;
            }
        }
        catch (OperationCanceledException)
        {
            // Normal stop.
        }
        catch (Exception ex)
        {
            AppLog.Error("subtitle translation worker stopped unexpectedly", ex);
            EmitStatus(new PipelineStatus(true, "字幕翻译管线出错：" + ex.Message, IsError: true));
        }
        finally
        {
            lock (_translationGate) _activeTranslationTimestamp = null;
            NotifyBacklog();
        }
    }

    private async Task<bool> TranslateJobAsync(TranslationJob job, CancellationToken cancellationToken)
    {
        var entry = job.Entry;
        var original = job.Original;
        var translation = Stopwatch.StartNew();
        try
        {
            EmitStatus(new PipelineStatus(true, job.IsLiveCaptions ? "正在翻译 Windows 实时字幕…" : "正在翻译字幕…", Activity: "translating"));
            var memoryTranslation = "";
            var rememberedType = "";
            var remembered = _settings.TranslationMemoryEnabled &&
                             TranslationMemoryStore.TryLookup(original, _settings.SourceLanguage, _settings.TargetLanguage, out memoryTranslation, out rememberedType);
            var translated = remembered
                ? memoryTranslation
                : (await TranslateWithOptionsAsync(original, cancellationToken).ConfigureAwait(false)).Trim();
            translation.Stop();
            RememberContext(original, translated);
            var totalMs = (DateTimeOffset.Now - entry.Timestamp).TotalMilliseconds;
            if (job.IsLiveCaptions)
            {
                entry = entry with
                {
                    Translation = translated,
                    Stage = CaptionStage.Completed,
                    TranslationMs = translation.Elapsed.TotalMilliseconds,
                    TotalMs = totalMs,
                    MetaOverride = remembered
                        ? $"Windows 实时字幕 · {(rememberedType == RememberedTypes.Correction ? "手动纠错" : "本地记忆")} · 免翻译"
                        : $"Windows 实时字幕 · 翻译 {translation.Elapsed.TotalMilliseconds:0} ms",
                };
            }
            else
            {
                entry = entry with
                {
                    Translation = translated,
                    Stage = CaptionStage.Completed,
                    TranslationMs = translation.Elapsed.TotalMilliseconds,
                    TotalMs = totalMs,
                    MetaOverride = remembered
                        ? (rememberedType == RememberedTypes.Correction ? "手动纠错 · 免翻译" : "本地记忆 · 免翻译")
                        : null,
                };
            }
            CaptionChanged?.Invoke(entry);
            if (job.IsLiveCaptions) EndLiveCaptionTranslation();
            var translationName = EngineCatalog.GetTranslation(_settings.SelectedTranslationEngine).DisplayName;
            EmitStatus(new PipelineStatus(true, job.IsLiveCaptions
                ? $"正在读取 Windows 实时字幕 → {translationName}"
                : $"正在监听 {_settings.SelectedSttEngine} → {_settings.SelectedTranslationEngine}", Activity: "listening"));
            return false;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            translation.Stop();
            AppLog.Error("subtitle translation failed", ex);
            var totalMs = (DateTimeOffset.Now - entry.Timestamp).TotalMilliseconds;
            entry = entry with
            {
                Stage = CaptionStage.Failed,
                Error = "翻译失败：" + ex.Message,
                TranslationMs = translation.Elapsed.TotalMilliseconds,
                TotalMs = totalMs,
                MetaOverride = job.IsLiveCaptions ? $"Windows 实时字幕 · 翻译失败 {translation.Elapsed.TotalMilliseconds:0} ms" : entry.MetaOverride,
            };
            CaptionChanged?.Invoke(entry);
            if (job.IsLiveCaptions) EndLiveCaptionTranslation();
            var fatalLocal = _translation is LocalLlamaTranslationProvider;
            EmitStatus(new PipelineStatus(true, entry.Error!, IsError: true, Activity: fatalLocal ? "fatal-error" : "translation-error"));
            return fatalLocal;
        }
        finally
        {
            lock (_translationGate) _activeTranslationTimestamp = null;
            NotifyBacklog();
        }
    }

    private void EnqueueTranslation(TranslationJob job)
    {
        TranslationJob? dropped = null;
        lock (_translationGate)
        {
            if (_translationQueue.Count >= TranslationQueueCapacity) dropped = _translationQueue.Dequeue();
            _translationQueue.Enqueue(job);
        }
        try { _translationSignal?.Release(); } catch (ObjectDisposedException) { }
        if (dropped is not null) MarkTranslationSkipped(dropped);
        NotifyBacklog();
    }

    private void MarkTranslationSkipped(TranslationJob job)
    {
        var entry = job.Entry with
        {
            Stage = CaptionStage.Skipped,
            Error = "翻译队列积压，旧句翻译已跳过。",
            TranslationMs = 0,
            TotalMs = (DateTimeOffset.Now - job.Entry.Timestamp).TotalMilliseconds,
            MetaOverride = job.IsLiveCaptions ? "Windows 实时字幕 · 翻译已跳过" : job.Entry.MetaOverride,
        };
        CaptionChanged?.Invoke(entry);
        if (job.IsLiveCaptions) EndLiveCaptionTranslation();
    }

    private bool TryDequeueTranslation(out TranslationJob? job)
    {
        lock (_translationGate)
        {
            if (_translationQueue.Count == 0)
            {
                job = null;
                return false;
            }
            job = _translationQueue.Dequeue();
            _activeTranslationTimestamp = job.Entry.Timestamp;
            return true;
        }
    }

    private async Task MonitorBacklogAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
            while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false))
            {
                NotifyBacklog();
            }
        }
        catch (OperationCanceledException)
        {
            // Normal stop.
        }
    }

    private void NotifyBacklog()
    {
        try { BacklogChanged?.Invoke(GetBacklog()); } catch (Exception ex) { AppLog.Error("subtitle backlog handler failed", ex); }
    }

    private PipelineBacklog GetBacklog()
    {
        lock (_translationGate)
        {
            DateTimeOffset? oldest = _translationQueue.Count > 0 ? _translationQueue.Peek().Entry.Timestamp : null;
            if (_activeTranslationTimestamp is { } active && (oldest is null || active < oldest)) oldest = active;
            var pending = _translationQueue.Count + (_activeTranslationTimestamp is null ? 0 : 1);
            var lag = oldest is null ? 0 : Math.Max(0, (DateTimeOffset.Now - oldest.Value).TotalSeconds);
            return new PipelineBacklog(pending, lag);
        }
    }

    private sealed record TranslationJob(CaptionEntry Entry, string Original, bool IsLiveCaptions);

    private async Task ProcessLiveCaptionsAsync(WindowsLiveCaptionsReader reader, CancellationToken cancellationToken)
    {
        try
        {
            await foreach (var text in reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var original = TranscriptionCleaner.Clean(text);
                if (original.Length == 0) continue;

                BeginLiveCaptionTranslation();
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
                EnqueueTranslation(new TranslationJob(entry, original, IsLiveCaptions: true));
                var translationName = EngineCatalog.GetTranslation(_settings.SelectedTranslationEngine).DisplayName;
                EmitStatus(new PipelineStatus(true, $"正在读取 Windows 实时字幕 → {translationName}", Activity: "listening"));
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
            if (_livePendingTranslations > 0)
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
            _livePendingTranslations++;
            _pendingLivePartial = null;
        }
    }

    private void EndLiveCaptionTranslation()
    {
        string? pending = null;
        lock (_livePartialGate)
        {
            if (_livePendingTranslations > 0) _livePendingTranslations--;
            if (_livePendingTranslations == 0)
            {
                pending = _pendingLivePartial;
                _pendingLivePartial = null;
            }
        }

        if (!string.IsNullOrWhiteSpace(pending)) PartialCaptionChanged?.Invoke(pending);
    }

    private Task<string> TranslateWithOptionsAsync(string original, CancellationToken cancellationToken)
    {
        var glossary = TranslationMemoryStore.GetGlossary(_settings.SourceLanguage, _settings.TargetLanguage) is { Count: > 0 } terms
            ? terms.ToArray()
            : null;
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
