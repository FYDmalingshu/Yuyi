using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Yuyi.Core.Audio;
using Yuyi.Core.Logging;
using Yuyi.Core.Memory;
using Yuyi.Core.Pipeline;
using Yuyi.Core.Providers;
using Yuyi.VoiceCore;

namespace Yuyi.App.Modules.Voice.Views;

public partial class PttPage : UserControl
{
    private readonly VoiceWorkspace _workspace;
    private readonly VoiceTurnGuard _turnGuard = new();
    private readonly DispatcherTimer _keyTimer = new() { Interval = TimeSpan.FromMilliseconds(25) };
    private readonly DispatcherTimer _recordTimer = new() { Interval = TimeSpan.FromMilliseconds(50) };
    private readonly Stopwatch _recordClock = new();
    private bool _shutDown;
    private bool _moduleActive;
    private bool _hotkeyDown;
    private bool _isRecording;
    private bool _isProcessing;
    private bool _isOutputting;
    private int _turnId;
    private CancellationTokenSource? _turnCts;
    private CancellationTokenSource? _monitorCts;
    private bool _updatingToggle;

    public PttPage(VoiceWorkspace workspace)
    {
        _workspace = workspace;
        InitializeComponent();
        Loaded += OnLoaded;
        _keyTimer.Tick += KeyTimer_Tick;
        _recordTimer.Tick += RecordTimer_Tick;
        VoiceModuleServices.SettingsSaved += OnSettingsSaved;
        _workspace.LastClipChanged += OnLastClipChanged;
        RefreshFromSettings();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_moduleActive) _keyTimer.Start();
        RefreshFromSettings();
        UpdateClipUi();
    }

    /// <summary>Hotkey monitoring is active while the voice module page is selected in the main window.</summary>
    public void SetActive(bool active)
    {
        if (_shutDown) return;
        _moduleActive = active;
        if (active)
        {
            RefreshFromSettings();
            UpdateClipUi();
            _keyTimer.Start();
        }
        else
        {
            _keyTimer.Stop();
            _hotkeyDown = false;
            if (_isRecording || _isProcessing || _monitorCts is not null || _turnCts is not null)
            {
                CancelActive();
            }
        }
        UpdateVoiceLamp();
    }

    public void OnActivated()
    {
        if (_shutDown) return;
        RefreshFromSettings();
        UpdateClipUi();
    }

    public void Shutdown()
    {
        if (_shutDown) return;
        _shutDown = true;
        _keyTimer.Stop();
        _recordTimer.Stop();
        VoiceModuleServices.SettingsSaved -= OnSettingsSaved;
        _workspace.LastClipChanged -= OnLastClipChanged;
        CancelActive();
        UpdateVoiceLamp();
    }

    private void OnSettingsSaved()
    {
        if (_shutDown) return;
        _workspace.InvalidateOutputCache();
        RefreshFromSettings();
    }

    private void ChangeHotkeyButton_Click(object sender, RoutedEventArgs e)
    {
        var result = HotkeyCaptureDialog.Capture(Window.GetWindow(this), PttKeys.NormalizeOrDefault(VoiceModuleServices.Settings.PttKey));
        if (result is null) return;
        VoiceModuleServices.Settings.PttKey = result;
        VoiceModuleServices.Save();
    }

    private void OnLastClipChanged()
    {
        if (!Dispatcher.CheckAccess())
        {
            _ = Dispatcher.BeginInvoke(new Action(UpdateClipUi));
            return;
        }

        UpdateClipUi();
    }

    private void RefreshFromSettings()
    {
        if (_shutDown) return;
        var s = VoiceModuleServices.Settings;
        var key = PttKeys.DisplayName(s.PttKey);
        HeaderSubtitle.Text = $"按住 {key} 说中文，松开后立即开始识别、翻译并生成英文语音。";
        HotkeyText.Text = key;
        _updatingToggle = true;
        EnabledToggle.IsChecked = s.Enabled;
        BackgroundHotkeyToggle.IsChecked = s.BackgroundHotkey;
        BackgroundHotkeyToggle.IsEnabled = s.Enabled;
        _updatingToggle = false;
        EnabledLabel.Text = s.Enabled ? "启用按住说话" : "按住说话已停用";
        UpdateVoiceLamp();

        EngineSummaryText.Text = $"识别：{EngineCatalog.GetVoiceStt(s.SelectedSttEngine).DisplayName}  →  翻译：{EngineCatalog.GetTranslation(s.SelectedTranslationEngine).DisplayName}  →  音色：{TtsEngineCatalog.Get(s.SelectedTtsEngine).DisplayName}";
        UpdateRouteUi();
        UpdateClipUi();
        if (_isRecording || _isProcessing) return;

        if (!s.Enabled)
        {
            StateTitle.Text = "已停用";
            StateTitle.Foreground = (Brush)FindResource("TextMutedBrush");
            StateDetail.Text = "打开上方开关后，按住热键即可开始翻译喊话。";
            HeaderStatus.Text = "已停用";
            HeaderDot.Fill = (Brush)FindResource("TextMutedBrush");
            ElapsedText.Text = "尚未开始录音";
            MicLevelBar.Value = 0;
        }
        else if (ErrorText.Visibility != Visibility.Visible)
        {
            StateTitle.Text = "准备就绪";
            StateTitle.Foreground = (Brush)FindResource("TextPrimaryBrush");
            StateDetail.Text = $"按住 {key} 开始说话；松开按键后立即开始生成，不需要再点按钮。";
            HeaderStatus.Text = "待命";
            HeaderDot.Fill = (Brush)FindResource("SuccessBrush");
            if (!_isRecording) ElapsedText.Text = "尚未开始录音";
        }
    }

    private void UpdateRouteUi()
    {
        var choice = _workspace.GetActualOutputChoice();
        ActualDeviceText.Text = _workspace.GetActualDeviceName(choice);
        if (choice?.IsLikelyVirtual == true)
        {
            OutputBadge.Background = (Brush)FindResource("SuccessSoftBrush");
            OutputBadgeText.Foreground = (Brush)FindResource("SuccessBrush");
            OutputBadgeText.Text = "虚拟音频路由";
            OutputHintText.Text = "英文会播放到虚拟输入。请确保游戏或开黑软件的麦克风设为对应的虚拟输出（例如 CABLE Output）。";
        }
        else
        {
            OutputBadge.Background = (Brush)FindResource("WarningSoftBrush");
            OutputBadgeText.Foreground = (Brush)FindResource("WarningBrush");
            OutputBadgeText.Text = "普通播放设备";
            OutputHintText.Text = "当前英文只会从普通设备播放，队友听不到。要让游戏或开黑软件收到英文，请到“音色与设备”选择虚拟输入。";
        }
    }

    private void UpdateClipUi()
    {
        var hasClip = _workspace.LastClip is not null;
        ReplayButton.IsEnabled = hasClip && !_shutDown;
        LastClipInfo.Text = hasClip
            ? $"刚才的音频来自：{_workspace.LastClipSource}。点一下只在监听设备回听，不会发给游戏，也不会重新调用接口。"
            : "实际喊话或试听生成后，可在这里在监听设备上回听。";
    }

    private void KeyTimer_Tick(object? sender, EventArgs e)
    {
        if (_shutDown) return;
        var s = VoiceModuleServices.Settings;
        var down = PttKeys.IsDown(s.PttKey);
        if (!s.Enabled)
        {
            _hotkeyDown = down;
            return;
        }

        if (down && !_hotkeyDown)
        {
            _hotkeyDown = true;
            BeginRecording();
        }
        else if (!down && _hotkeyDown)
        {
            _hotkeyDown = false;
            if (_isRecording) _ = FinishRecordingAsync();
        }
    }

    private void RecordTimer_Tick(object? sender, EventArgs e)
    {
        if (!_isRecording)
        {
            _recordTimer.Stop();
            return;
        }

        var max = VoiceModuleServices.Settings.MaxRecordingSeconds;
        var elapsed = _recordClock.Elapsed.TotalSeconds;
        ElapsedText.Text = $"{FormatSeconds(elapsed)} / {FormatSeconds(max)}";
        var db = _workspace.Recorder.GetLevelDb();
        MicLevelBar.Value = Math.Clamp((db + 60.0) / 60.0 * 100.0, 0, 100);
        if (elapsed >= max)
        {
            StateDetail.Text = $"已达到最长录音时间 {max} 秒，自动结束并开始生成。";
            _ = FinishRecordingAsync();
        }
    }

    private void BeginRecording()
    {
        if (_shutDown || _isRecording) return;
        CancelActive();
        var s = VoiceModuleServices.Settings;
        if (s.SelectedSttEngine.Equals("local-whisper", StringComparison.OrdinalIgnoreCase))
        {
            var configured = s.SttConfigs.TryGetValue("local-whisper", out var whisperConfig) ? whisperConfig.Model : "";
            var modelFile = Path.GetFileName(LocalEngineLocator.ResolveWhisperModel(configured) ?? configured ?? "");
            if (LocalEngineLocator.IsEnglishOnlyWhisperModel(modelFile) && !s.SourceLanguage.StartsWith("en", StringComparison.OrdinalIgnoreCase))
            {
                ShowError("当前本地 Whisper 模型是英语专用模型，不能识别你现在选择的非英语输入。请到“识别与翻译”改选多语言 Whisper 模型，或把“你说的语言”改成英语。");
                return;
            }
        }
        var microphones = AudioDeviceCatalog.GetMicrophones();
        if (microphones.Count == 0)
        {
            ShowError("没有检测到可用的麦克风，请检查系统录音设备和隐私权限。");
            return;
        }

        var device = microphones.FirstOrDefault(x => x.DeviceNumber == s.MicrophoneDeviceNumber);
        if (device is null)
        {
            device = microphones[0];
            s.MicrophoneDeviceNumber = device.DeviceNumber;
            s.MicrophoneName = device.Name;
            VoiceModuleServices.Save();
        }

        _turnId++;
        _turnCts = new CancellationTokenSource();
        try
        {
            _workspace.Recorder.Start(device.DeviceNumber);
        }
        catch (Exception ex)
        {
            _turnCts.Dispose();
            _turnCts = null;
            ShowError(ex.Message);
            return;
        }

        _isRecording = true;
        UpdateVoiceLamp();
        _recordClock.Restart();
        _recordTimer.Start();
        MicLevelBar.Value = 0;
        ElapsedText.Text = $"00:00 / {FormatSeconds(s.MaxRecordingSeconds)}";
        ErrorText.Visibility = Visibility.Collapsed;
        StateTitle.Text = "正在听你说中文…";
        StateTitle.Foreground = (Brush)FindResource("TextPrimaryBrush");
        StateDetail.Text = $"对着麦克风说中文，说完松开 {PttKeys.DisplayName(s.PttKey)}；也可以一直按着，到 {s.MaxRecordingSeconds} 秒会自动结束。";
        HeaderStatus.Text = "正在听";
        HeaderDot.Fill = (Brush)FindResource("VoiceBrush");
    }

    private async Task FinishRecordingAsync()
    {
        if (!_isRecording || _turnCts is null) return;
        _isRecording = false;
        UpdateVoiceLamp();
        _recordTimer.Stop();
        MicLevelBar.Value = 0;
        var token = _turnCts.Token;
        var turnId = _turnId;
        byte[] rawPcm;
        try { rawPcm = _workspace.Recorder.Stop(); }
        catch (Exception ex)
        {
            ShowError("录音失败：" + ex.Message);
            return;
        }

        var duration = rawPcm.Length / 32000.0;
        if (duration < 0.15)
        {
            ShowInfo("说话时间太短，按住热键多说一点再松开。");
            return;
        }

        var trimmed = AudioMath.TrimForPushToTalk(AudioMath.BytesToPcm16(rawPcm), thresholdDb: -46, preMs: 120, postMs: 220, minMs: 220);
        if (trimmed.Length == 0)
        {
            ShowInfo("没有听到清晰的语音，请靠近麦克风再说一次。");
            return;
        }

        ElapsedText.Text = $"录音 {FormatSeconds(trimmed.Length / 16000.0)} · 已松开，立即生成";
        await ProcessTurnAsync(AudioMath.BuildWav(trimmed), token, turnId);
    }

    private async Task ProcessTurnAsync(byte[] wavBytes, CancellationToken token, int turnId)
    {
        _isProcessing = true;
        UpdateVoiceLamp();
        var settings = VoiceModuleServices.Settings;
        var progress = new Progress<VoiceStage>(stage =>
        {
            if (token.IsCancellationRequested || turnId != _turnId) return;
            switch (stage)
            {
                case VoiceStage.Recognizing:
                    SetStage("正在识别中文…", "语音已截取，正在转换成文字。", "识别中");
                    break;
                case VoiceStage.Translating:
                    SetStage("正在翻译成英文…", "已经听清中文，正在生成适合说出口的英文。", "翻译中");
                    break;
                case VoiceStage.Synthesizing:
                    SetStage("正在生成英文语音…", "译文已准备好，正在用当前音色合成语音。", "合成中");
                    break;
            }
        });

        try
        {
            var result = await VoiceProcessor.ProcessAsync(
                wavBytes,
                settings,
                progress,
                token,
                useLocalMemory: AppServices.Settings.Subtitle.TranslationMemoryEnabled,
                turnGuard: _turnGuard);
            if (token.IsCancellationRequested || turnId != _turnId) return;
            _turnGuard.Record(result.Translation);
            LanguageHistoryStore.Upsert(new CaptionEntry(
                Guid.NewGuid(),
                DateTimeOffset.Now,
                result.Transcript,
                result.Translation,
                CaptionStage.Completed,
                null,
                Math.Max(0, (wavBytes.Length - 44) / 32000.0),
                result.RecognitionMs,
                result.TranslationMs,
                result.RecognitionMs + result.TranslationMs + result.SynthesisMs,
                "语音转译",
                CaptionSources.Microphone));
            TranscriptText.Text = result.Transcript;
            VoiceStatusLamp.SetTranscript(result.Transcript);
            TranslationText.Text = result.Translation;
            TimingText.Text = $"识别 {result.RecognitionMs / 1000.0:0.0} 秒  ·  翻译 {result.TranslationMs / 1000.0:0.0} 秒  ·  合成 {result.SynthesisMs / 1000.0:0.0} 秒  ·  总耗时 {(result.RecognitionMs + result.TranslationMs + result.SynthesisMs) / 1000.0:0.0} 秒";
            ErrorText.Visibility = Visibility.Collapsed;
            _workspace.RememberClip(result.Audio, "实际喊话", result);
            UpdateClipUi();
            SetStage("正在播放英文语音…", "正在输出到：" + _workspace.GetActualDeviceName(), "正在播放");
            _isOutputting = true;
            UpdateVoiceLamp();

            try
            {
                await _workspace.PlayLiveAsync(result.Audio, token);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                ShowError(ex.Message + "\n音频已生成并保存，可点“重听刚才”在监听设备上回听。");
                return;
            }

            if (token.IsCancellationRequested || turnId != _turnId) return;
            _turnGuard.MarkPlaybackFinished(DateTimeOffset.Now);
            StateTitle.Text = "已生成英文语音";
            StateTitle.Foreground = (Brush)FindResource("SuccessBrush");
        StateDetail.Text = $"已输出到 {_workspace.GetActualDeviceName()}。再按住 {PttKeys.DisplayName(settings.PttKey)} 可以说下一句；需要私听可以点“重听刚才”。";
            HeaderStatus.Text = "已生成";
            HeaderDot.Fill = (Brush)FindResource("SuccessBrush");
        }
        catch (OperationCanceledException)
        {
            // A new press, disabling, or closing interrupted this turn.
        }
        catch (VoiceTurnSuppressedException ex)
        {
            if (token.IsCancellationRequested || turnId != _turnId) return;
            TranscriptText.Text = ex.Transcript;
            VoiceStatusLamp.SetTranscript(ex.Transcript);
            TranslationText.Text = "（已忽略重复或回声语音）";
            TimingText.Text = "";
            ErrorText.Visibility = Visibility.Collapsed;
            StateTitle.Text = "已忽略重复语音";
            StateDetail.Text = "没有生成新的音译，避免重复或回声。如果确实要重复，请稍后再按一次。";
            HeaderStatus.Text = "已忽略";
            HeaderDot.Fill = (Brush)FindResource("WarningBrush");
            ShowInfo(ex.Message);
        }
        catch (Exception ex)
        {
            if (token.IsCancellationRequested || turnId != _turnId) return;
            AppLog.Error("voice module turn failed", ex);
            ShowError(ex.Message);
        }
        finally
        {
            if (turnId == _turnId)
            {
                _isProcessing = false;
                _isOutputting = false;
                UpdateVoiceLamp();
                if (!_isRecording && !_shutDown) _recordTimer.Stop();
            }
        }
    }

    private void SetStage(string title, string detail, string header)
    {
        StateTitle.Text = title;
        StateTitle.Foreground = (Brush)FindResource("TextPrimaryBrush");
        StateDetail.Text = detail;
        HeaderStatus.Text = header;
        HeaderDot.Fill = (Brush)FindResource("VoiceBrush");
    }

    private void ShowError(string message)
    {
        if (_shutDown) return;
        ErrorText.Text = message;
        ErrorText.Foreground = (Brush)FindResource("DangerBrush");
        ErrorText.Visibility = Visibility.Visible;
        StateTitle.Text = "出错了";
        StateTitle.Foreground = (Brush)FindResource("DangerBrush");
        StateDetail.Text = "可以重试一次；若仍然失败，请到左侧检查密钥、引擎配置和输出设备。";
        HeaderStatus.Text = "需要注意";
        HeaderDot.Fill = (Brush)FindResource("DangerBrush");
        _isProcessing = false;
    }

    private void ShowInfo(string message)
    {
        if (_shutDown) return;
        ErrorText.Text = message;
        ErrorText.Foreground = (Brush)FindResource("WarningBrush");
        ErrorText.Visibility = Visibility.Visible;
        StateTitle.Text = "准备就绪";
        StateTitle.Foreground = (Brush)FindResource("TextPrimaryBrush");
        StateDetail.Text = "再按住热键说一次即可。";
        ElapsedText.Text = "尚未开始录音";
        HeaderStatus.Text = "待命";
        HeaderDot.Fill = (Brush)FindResource("SuccessBrush");
    }

    private void EnabledToggle_Click(object sender, RoutedEventArgs e)
    {
        if (_updatingToggle) return;
        VoiceModuleServices.Settings.Enabled = EnabledToggle.IsChecked == true;
        VoiceModuleServices.Save();
        if (!VoiceModuleServices.Settings.Enabled) CancelActive();
        RefreshFromSettings();
    }

    private void BackgroundHotkeyToggle_Click(object sender, RoutedEventArgs e)
    {
        if (_updatingToggle) return;
        VoiceModuleServices.Settings.BackgroundHotkey = BackgroundHotkeyToggle.IsChecked == true;
        VoiceModuleServices.Save();
    }

    private async void ReplayButton_Click(object sender, RoutedEventArgs e)
    {
        if (_workspace.LastClip is null || _isRecording) return;
        _monitorCts?.Cancel();
        _monitorCts?.Dispose();
        var cts = new CancellationTokenSource();
        _monitorCts = cts;
        try
        {
            await _workspace.PlayMonitorAsync(_workspace.LastClip, cts.Token);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            ErrorText.Text = "回听失败：" + ex.Message;
            ErrorText.Foreground = (Brush)FindResource("DangerBrush");
            ErrorText.Visibility = Visibility.Visible;
        }
    }

    private void CancelActive()
    {
        _turnId++;
        _isProcessing = false;
        var cts = _turnCts;
        _turnCts = null;
        try { cts?.Cancel(); } catch { }
        try { cts?.Dispose(); } catch { }
        _monitorCts?.Cancel();
        _monitorCts?.Dispose();
        _monitorCts = null;
        _workspace.Playback.Stop();
        if (_isRecording)
        {
            _isRecording = false;
            try { _workspace.Recorder.Stop(); } catch { }
        }
        _recordTimer.Stop();
        MicLevelBar.Value = 0;
        _isOutputting = false;
        UpdateVoiceLamp();
    }

    private void UpdateVoiceLamp()
    {
        if (_shutDown || !_moduleActive || !VoiceModuleServices.Settings.Enabled)
        {
            VoiceStatusLamp.Set(VoiceLampState.Off);
            return;
        }
        if (_isRecording) VoiceStatusLamp.Set(VoiceLampState.Capturing);
        else if (_isOutputting) VoiceStatusLamp.Set(VoiceLampState.Outputting);
        else if (_isProcessing) VoiceStatusLamp.Set(VoiceLampState.Processing);
        else VoiceStatusLamp.Set(VoiceLampState.Ready);
    }

    private static string FormatSeconds(double seconds)
    {
        var total = (int)Math.Max(0, seconds);
        return $"{total / 60:00}:{total % 60:00}";
    }

}
