using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Yuyi.Core.Providers;
using Yuyi.Core.Settings;
using Yuyi.VoiceCore;

namespace Yuyi.App.Modules.Voice.Views;

public partial class VoiceSettingsPage : UserControl
{
    private readonly VoiceWorkspace _workspace;
    private readonly List<AudioOutputChoice> _outputs = new();
    private readonly List<MicrophoneChoice> _microphones = new();
    private TtsEngineDescriptor? _currentTts;
    private bool _uiReady;
    private bool _loadingFields;
    private bool _loadingDevices;
    private bool _dirty;
    private bool _shutDown;
    private CancellationTokenSource? _previewCts;
    private int _voiceboxRefreshId;

    public VoiceSettingsPage(VoiceWorkspace workspace)
    {
        _workspace = workspace;
        InitializeComponent();
        _uiReady = true;
        _workspace.LastClipChanged += OnLastClipChanged;
        LoadTtsFromSettings();
        ShowDevicesNotLoadedState();
        UpdateClipUi();
    }

    public void OnActivated()
    {
        if (_shutDown) return;
        if (!_dirty) LoadTtsFromSettings();
        LoadDevicesFromSettings();
        UpdateClipUi();
    }

    public void Shutdown()
    {
        _shutDown = true;
        _workspace.LastClipChanged -= OnLastClipChanged;
        CancelPreview();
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

    private void UpdateClipUi()
    {
        var hasClip = _workspace.LastClip is not null;
        if (_previewCts is null) ReplayButton.IsEnabled = hasClip;
        LastClipInfo.Text = hasClip
            ? $"刚才的音频来自：{_workspace.LastClipSource}。点“重听刚才”只会把这段音频在监听设备上再播一次。"
            : "还没有可回听的音频。先点“试听当前音色”，或到“喊话台”实际说一句。";
    }

    private void LoadTtsFromSettings()
    {
        var s = VoiceModuleServices.Settings;
        _loadingFields = true;
        TtsEngineCombo.ItemsSource = TtsEngineCatalog.Engines;
        var descriptor = TtsEngineCatalog.Get(s.SelectedTtsEngine);
        TtsEngineCombo.SelectedItem = descriptor;
        _currentTts = descriptor;
        ApplyTtsDescriptor(descriptor);
        LoadTtsFields(descriptor);
        AuditionTextBox.Text = s.AuditionText;
        VoiceLampColorBlindFriendlyCheck.IsChecked = s.VoiceLampColorBlindFriendly;
        _loadingFields = false;
        _dirty = false;
        UpdateAuditionStatus("", false);
        if (descriptor.Id == "voicebox-tts") _ = RefreshVoiceboxAsync(descriptor);
    }

    private void TtsEngineCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_uiReady || _loadingFields) return;
        if (TtsEngineCombo.SelectedItem is not TtsEngineDescriptor next || _currentTts is null) return;
        if (_currentTts.Id == next.Id) return;
        CommitTtsFields(_currentTts);
        CancelPreview();
        VoiceModuleServices.Settings.SelectedTtsEngine = next.Id;
        _currentTts = next;
        _loadingFields = true;
        ApplyTtsDescriptor(next);
        LoadTtsFields(next);
        _loadingFields = false;
        _dirty = false;
        VoiceModuleServices.Save();
        UpdateAuditionStatus($"已切换到“{next.DisplayName}”。点击“试听当前音色”听当前配置。", false);
        if (next.Id == "voicebox-tts") _ = RefreshVoiceboxAsync(next);
    }

    private void ApplyTtsDescriptor(TtsEngineDescriptor descriptor)
    {
        TtsSummaryText.Text = descriptor.Summary;
        TtsBadgeText.Text = descriptor.Badge;
        var needsEndpoint = descriptor.Id != "windows-sapi";
        var needsKey = descriptor.Id is "deepseek-tts" or "openai-tts";
        var isVoicebox = descriptor.Id == "voicebox-tts";
        TtsEndpointPanel.Visibility = needsEndpoint ? Visibility.Visible : Visibility.Collapsed;
        TtsProxyPanel.Visibility = needsKey ? Visibility.Visible : Visibility.Collapsed;
        TtsApiKeyPanel.Visibility = needsKey ? Visibility.Visible : Visibility.Collapsed;
        TtsModelPanel.Visibility = descriptor.Id == "openai-tts" ? Visibility.Visible : Visibility.Collapsed;
        LocalTtsPanel.Visibility = isVoicebox ? Visibility.Visible : Visibility.Collapsed;
        TtsSpeedPanel.Visibility = isVoicebox ? Visibility.Visible : Visibility.Collapsed;
        TtsApiKeyLabel.Text = descriptor.Id == "deepseek-tts" ? "DeepSeek API Key" : "API Key";
        GetTtsApiKeyButton.Visibility = ApiKeyLinks.UrlFor(descriptor.Id) is null ? Visibility.Collapsed : Visibility.Visible;
        GetTtsApiKeyButton.ToolTip = ApiKeyLinks.TooltipFor(descriptor.Id);
        if (descriptor.Id == "windows-sapi")
        {
            VoiceHintText.Text = "使用 Windows 已安装的离线语音（含 OneCore 额外中文音色，如 Kangkang、Yaoyao）。默认优先选择英语音色；如果列表里没有英语音色，请到 Windows 设置添加英语语言/语音包。";
        }
        else if (descriptor.Id == "deepseek-tts")
        {
            VoiceHintText.Text = "DeepSeek 提供两个音色：stella（女声）或 tide（男声）。也可以直接输入其他可用音色名。";
        }
        else if (descriptor.Id == "voicebox-tts")
        {
            VoiceHintText.Text = "这里读取 Voicebox 中已配置的声音名称。先在 Voicebox 里调好音色和音调，再回来点“刷新音色”。本地服务未启动时可手动填写声音配置名。";
        }
        else
        {
            VoiceHintText.Text = "OpenAI 兼容服务使用 voice 字段；例如 alloy、ash、coral、echo、fable、nova、onyx、sage、shimmer、verse。请填写该服务实际支持的模型和音色。";
        }
    }

    private void LoadTtsFields(TtsEngineDescriptor descriptor)
    {
        var s = VoiceModuleServices.Settings;
        var cfg = s.TtsConfigs[descriptor.Id];
        TtsEndpointBox.Text = cfg.Endpoint;
        TtsApiKeyBox.Password = cfg.ApiKey;
        TtsModelBox.Text = cfg.Model;
        TtsProxyBox.Text = cfg.ProxyUrl;
        TtsSpeedSlider.Value = Math.Clamp(cfg.Speed <= 0 ? 1.0 : cfg.Speed, 0.5, 2.0);
        TtsSpeedValueText.Text = $"{TtsSpeedSlider.Value:0.00}x";
        if (descriptor.Id == "windows-sapi")
        {
            var voices = TtsEngineRegistry.GetSapiVoices();
            var names = voices.Select(v => v.Name).ToList();
            if (string.IsNullOrWhiteSpace(cfg.Voice))
            {
                var english = voices.FirstOrDefault(v => v.Culture.StartsWith("en", StringComparison.OrdinalIgnoreCase)) ?? voices.FirstOrDefault();
                cfg.Voice = english?.Name ?? "";
            }

            VoiceCombo.Visibility = Visibility.Visible;
            VoiceTextBox.Visibility = Visibility.Collapsed;
            VoiceCombo.IsEditable = false;
            VoiceCombo.ItemsSource = names;
            if (!names.Contains(cfg.Voice) && names.Count > 0) cfg.Voice = names[0];
            VoiceCombo.SelectedItem = cfg.Voice;
        }
        else if (descriptor.Id == "voicebox-tts")
        {
            VoiceCombo.Visibility = Visibility.Visible;
            VoiceTextBox.Visibility = Visibility.Collapsed;
            VoiceCombo.IsEditable = true;
            VoiceCombo.ItemsSource = null;
            VoiceCombo.Text = cfg.Voice;
            LocalTtsStatusText.Text = "正在检测 Voicebox 服务…";
        }
        else
        {
            VoiceCombo.Visibility = Visibility.Collapsed;
            VoiceCombo.IsEditable = false;
            VoiceTextBox.Visibility = Visibility.Visible;
            VoiceTextBox.Text = cfg.Voice;
        }
    }

    private void CommitTtsFields(TtsEngineDescriptor descriptor)
    {
        var s = VoiceModuleServices.Settings;
        var cfg = s.TtsConfigs[descriptor.Id];
        if (descriptor.Id != "windows-sapi")
        {
            cfg.Endpoint = TtsEndpointBox.Text.Trim();
            if (descriptor.Id == "voicebox-tts")
            {
                cfg.ApiKey = "";
                cfg.ProxyUrl = "";
                cfg.Speed = Math.Clamp(TtsSpeedSlider.Value, 0.25, 4.0);
                cfg.Voice = string.IsNullOrWhiteSpace(VoiceCombo.Text)
                    ? ((VoiceCombo.SelectedItem as string) ?? "").Trim()
                    : VoiceCombo.Text.Trim();
            }
            else
            {
                cfg.ApiKey = TtsApiKeyBox.Password.Trim();
                cfg.ProxyUrl = TtsProxyBox.Text.Trim();
            }
        }

        if (descriptor.Id == "openai-tts") cfg.Model = TtsModelBox.Text.Trim();
        if (descriptor.Id == "windows-sapi")
            cfg.Voice = VoiceCombo.SelectedItem as string ?? cfg.Voice;
        else if (descriptor.Id != "voicebox-tts")
            cfg.Voice = VoiceTextBox.Text.Trim();
    }

    private async Task RefreshVoiceboxAsync(TtsEngineDescriptor descriptor)
    {
        var requestId = ++_voiceboxRefreshId;
        if (descriptor.Id != "voicebox-tts") return;
        var cfg = VoiceModuleServices.Settings.TtsConfigs[descriptor.Id];
        var status = await VoiceboxService.CheckAsync(cfg);
        if (_shutDown || requestId != _voiceboxRefreshId || _currentTts?.Id != descriptor.Id) return;
        if (!status.Connected)
        {
            LocalTtsStatusText.Text = status.Message;
            VoiceCombo.ItemsSource = null;
            VoiceCombo.Text = cfg.Voice;
            return;
        }

        LocalTtsStatusText.Text = string.IsNullOrWhiteSpace(status.Version)
            ? status.Message
            : $"{status.Message} 版本 {status.Version}";
        try
        {
            var voices = await VoiceboxService.GetVoicesAsync(cfg);
            if (_shutDown || requestId != _voiceboxRefreshId || _currentTts?.Id != descriptor.Id) return;
            VoiceCombo.ItemsSource = voices;
            if (string.IsNullOrWhiteSpace(cfg.Voice) && voices.Count > 0)
            {
                cfg.Voice = voices[0];
                VoiceModuleServices.Save();
            }
            VoiceCombo.Text = cfg.Voice;
            LocalTtsStatusText.Text += $" 读取到 {voices.Count} 个声音。";
        }
        catch (Exception ex)
        {
            if (requestId == _voiceboxRefreshId) LocalTtsStatusText.Text = ex.Message;
        }
    }

    private void RefreshLocalTtsButton_Click(object sender, RoutedEventArgs e)
    {
        if (_currentTts?.Id != "voicebox-tts") return;
        CommitTtsFields(_currentTts);
        VoiceModuleServices.Save();
        _ = RefreshVoiceboxAsync(_currentTts);
    }

    private void OpenLocalTtsSettingsButton_Click(object sender, RoutedEventArgs e)
    {
        if (_currentTts?.Id != "voicebox-tts") return;
        CommitTtsFields(_currentTts);
        VoiceModuleServices.Save();
        var ok = VoiceboxService.TryOpenSettings(VoiceModuleServices.Settings, out var message);
        UpdateAuditionStatus(message, !ok);
        if (ok) _ = RefreshVoiceboxAsync(_currentTts);
    }

    private void TtsSpeedSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        TtsSpeedValueText.Text = $"{Math.Round(TtsSpeedSlider.Value, 2):0.00}x";
        if (!_uiReady || _loadingFields || _currentTts?.Id != "voicebox-tts") return;
        var cfg = VoiceModuleServices.Settings.TtsConfigs["voicebox-tts"];
        cfg.Speed = Math.Clamp(TtsSpeedSlider.Value, 0.25, 4.0);
        MarkDirty();
    }

    private void TtsField_Changed(object sender, TextChangedEventArgs e)
    {
        if (!_uiReady || _loadingFields) return;
        MarkDirty();
    }

    private void TtsApiKeyBox_PasswordChanged(object sender, RoutedEventArgs e)
    {
        if (!_uiReady || _loadingFields) return;
        MarkDirty();
    }

    private void VoiceTextBox_LostFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (!_uiReady || _loadingFields) return;
        MarkDirty();
    }

    private void AuditionTextBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!_uiReady || _loadingFields) return;
        MarkDirty();
    }

    private void MarkDirty()
    {
        _dirty = true;
        UpdateAuditionStatus("有未保存的修改。点击“保存音色设置”或“试听当前音色”会一起保存。", false);
    }

    private void SaveTtsButton_Click(object sender, RoutedEventArgs e)
    {
        if (_currentTts is null) return;
        var oldKey = VoiceModuleServices.Settings.TtsConfigs[_currentTts.Id].ApiKey ?? "";
        CommitTtsFields(_currentTts);
        VoiceModuleServices.Settings.AuditionText = AuditionTextBox.Text.Trim();
        VoiceModuleServices.Save();
        _dirty = false;
        UpdateAuditionStatus("已保存音色设置。下一句实际喊话或下一次试听会使用新配置。", false);
        UpdateClipUi();
        var newKey = VoiceModuleServices.Settings.TtsConfigs[_currentTts.Id].ApiKey ?? "";
        if (!string.Equals(oldKey, newKey, StringComparison.Ordinal))
            ApiKeySyncService.PromptIfNeeded(Window.GetWindow(this), "voice.tts." + _currentTts.Id.ToLowerInvariant(), oldKey, "");
    }

    private void GetTtsApiKeyButton_Click(object sender, RoutedEventArgs e)
        => ApiKeyLinks.Open(Window.GetWindow(this), _currentTts?.Id);

    private void AuditionButton_Click(object sender, RoutedEventArgs e)
    {
        if (_currentTts is null) return;
        var text = AuditionTextBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(text))
        {
            UpdateAuditionStatus("请先输入一段英文试听文本。", true);
            return;
        }

        var oldKey = VoiceModuleServices.Settings.TtsConfigs[_currentTts.Id].ApiKey ?? "";
        CommitTtsFields(_currentTts);
        VoiceModuleServices.Settings.AuditionText = text;
        VoiceModuleServices.Save();
        _dirty = false;
        var newKey = VoiceModuleServices.Settings.TtsConfigs[_currentTts.Id].ApiKey ?? "";
        if (!string.Equals(oldKey, newKey, StringComparison.Ordinal))
            ApiKeySyncService.PromptIfNeeded(Window.GetWindow(this), "voice.tts." + _currentTts.Id.ToLowerInvariant(), oldKey, "");
        RunPreview(async (settings, token) =>
        {
            var cfg = settings.TtsConfigs[settings.SelectedTtsEngine];
            UpdateAuditionStatus("正在用当前音色合成试听语音…", false);
            var audio = await TtsEngineRegistry.Create(settings.SelectedTtsEngine).SynthesizeAsync(text, cfg, token);
            if (_previewCts is null || !_previewCts.Token.Equals(token)) return;
            _workspace.RememberClip(audio, "试听");
            UpdateClipUi();
            UpdateAuditionStatus("试听已生成，正在通过监听设备播放…", false);
            await _workspace.PlayMonitorAsync(audio, token);
            UpdateAuditionStatus("试听播放完毕。只给你自己听了，没有发送给游戏或队友。", false);
        }, "试听失败：");
    }

    private void ReplayButton_Click(object sender, RoutedEventArgs e)
    {
        var clip = _workspace.LastClip;
        if (clip is null) return;
        RunPreview(async (settings, token) =>
        {
            UpdateAuditionStatus("正在监听设备上回听刚才的音频（不会重新合成或调用接口）…", false);
            await _workspace.PlayMonitorAsync(clip, token);
            UpdateAuditionStatus("回听完毕。", false);
        }, "回听失败：");
    }

    /// <summary>Runs a monitor-only playback operation, replacing any previous preview operation.</summary>
    private void RunPreview(Func<VoiceSettings, CancellationToken, Task> operation, string errorPrefix)
    {
        CancelPreview();
        var cts = new CancellationTokenSource();
        _previewCts = cts;
        AuditionButton.IsEnabled = false;
        ReplayButton.IsEnabled = false;
        _ = RunPreviewAsync(operation, cts, errorPrefix);
    }

    private async Task RunPreviewAsync(Func<VoiceSettings, CancellationToken, Task> operation, CancellationTokenSource cts, string errorPrefix)
    {
        try
        {
            await operation(VoiceModuleServices.Settings, cts.Token);
        }
        catch (OperationCanceledException)
        {
            if (ReferenceEquals(_previewCts, cts)) UpdateAuditionStatus("试听已取消或被新的操作打断。", false);
        }
        catch (Exception ex)
        {
            if (ReferenceEquals(_previewCts, cts)) UpdateAuditionStatus(errorPrefix + ex.Message, true);
        }
        finally
        {
            if (ReferenceEquals(_previewCts, cts))
            {
                _previewCts = null;
                AuditionButton.IsEnabled = true;
                UpdateClipUi();
            }

            cts.Dispose();
        }
    }

    private void CancelPreview()
    {
        var cts = _previewCts;
        _previewCts = null;
        try { cts?.Cancel(); } catch { }
        if (!_shutDown)
        {
            AuditionButton.IsEnabled = true;
            UpdateClipUi();
        }
    }

    private void UpdateAuditionStatus(string message, bool error)
    {
        if (_shutDown && message.Length > 0) return;
        AuditionStatus.Text = message;
        AuditionStatus.Foreground = (Brush)FindResource(error ? "DangerBrush" : "TextSecondaryBrush");
    }

    private void ShowDevicesNotLoadedState()
    {
        if (_shutDown) return;
        _loadingDevices = true;
        try
        {
            _outputs.Clear();
            _microphones.Clear();
            MonitorCombo.ItemsSource = null;
            ActualCombo.ItemsSource = null;
            MicCombo.ItemsSource = null;
            MonitorCombo.SelectedIndex = -1;
            ActualCombo.SelectedIndex = -1;
            MicCombo.SelectedIndex = -1;
            var s = VoiceModuleServices.Settings;
            PttHotkeyText.Text = PttKeys.DisplayName(s.PttKey);
            VolumeSlider.Value = s.PlaybackVolumePercent;
            VolumeValueText.Text = $"{s.PlaybackVolumePercent}%";
        }
        finally
        {
            _loadingDevices = false;
        }

        UpdateRoutingHint();
        VirtualCableNoticeBorder.Visibility = Visibility.Collapsed;
        RoutingHintText.Text = "设备列表尚未加载。点击“刷新设备”读取当前播放设备、麦克风和路由状态。";
        DeviceMessage.Text = "设备列表尚未加载；请点击右上角“刷新设备”。音量与热键可直接调整。";
        DeviceMessage.Foreground = (Brush)FindResource("WarningBrush");
    }

    private void LoadDevicesFromSettings()
    {
        if (_shutDown) return;
        _loadingDevices = true;
        _outputs.Clear();
        _outputs.AddRange(AudioDeviceCatalog.GetOutputs());
        _microphones.Clear();
        _microphones.AddRange(AudioDeviceCatalog.GetMicrophones());
        MonitorCombo.ItemsSource = _outputs;
        ActualCombo.ItemsSource = _outputs;
        MicCombo.ItemsSource = _microphones;

        var s = VoiceModuleServices.Settings;
        var changed = false;
        var defaultId = AudioDeviceCatalog.GetDefaultOutputId();
        var monitor = _outputs.FirstOrDefault(x => x.Id == s.MonitorOutputDeviceId);
        if (monitor is null)
        {
            monitor = _outputs.FirstOrDefault(x => x.Id == defaultId) ?? _outputs.FirstOrDefault();
            if (monitor is not null)
            {
                s.MonitorOutputDeviceId = monitor.Id;
                changed = true;
            }
        }

        MonitorCombo.SelectedItem = monitor;
        var actual = _outputs.FirstOrDefault(x => x.Id == s.ActualOutputDeviceId);
        if (actual is null && string.IsNullOrWhiteSpace(s.ActualOutputDeviceId))
        {
            actual = _outputs.FirstOrDefault(x => x.Id == defaultId) ?? _outputs.FirstOrDefault();
            if (actual is not null)
            {
                s.ActualOutputDeviceId = actual.Id;
                changed = true;
            }
        }

        ActualCombo.SelectedItem = actual;
        if (actual is null) ActualCombo.SelectedIndex = -1;
        var mic = string.IsNullOrWhiteSpace(s.MicrophoneName)
            ? null
            : _microphones.FirstOrDefault(x => x.DeviceNumber == s.MicrophoneDeviceNumber);
        if (mic is null)
        {
            // Fresh settings should not silently pick a VoiceMeeter/CABLE playback tap.
            mic = _microphones.FirstOrDefault(x => !AudioDeviceCatalog.IsLikelyVirtualName(x.Name) &&
                                                   (x.Name.Contains("麦克风", StringComparison.OrdinalIgnoreCase) || x.Name.Contains("microphone", StringComparison.OrdinalIgnoreCase) || x.Name.Contains("mic", StringComparison.OrdinalIgnoreCase)))
                  ?? _microphones.FirstOrDefault(x => !AudioDeviceCatalog.IsLikelyVirtualName(x.Name))
                  ?? _microphones.FirstOrDefault();
            if (mic is not null)
            {
                s.MicrophoneDeviceNumber = mic.DeviceNumber;
                s.MicrophoneName = mic.Name;
                changed = true;
            }
        }
        else if (!string.Equals(s.MicrophoneName, mic.Name, StringComparison.Ordinal))
        {
            s.MicrophoneName = mic.Name;
            changed = true;
        }

        MicCombo.SelectedItem = mic;
        PttHotkeyText.Text = PttKeys.DisplayName(s.PttKey);
        VolumeSlider.Value = s.PlaybackVolumePercent;
        VolumeValueText.Text = $"{s.PlaybackVolumePercent}%";
        _loadingDevices = false;
        UpdateRoutingHint();
        if (_outputs.Count == 0)
        {
            DeviceMessage.Text = "没有检测到可用的播放设备。请检查音频输出设备后点击“刷新设备”。";
            DeviceMessage.Foreground = (Brush)FindResource("DangerBrush");
        }
        else if (ActualCombo.SelectedItem is null && !string.IsNullOrWhiteSpace(s.ActualOutputDeviceId))
        {
            DeviceMessage.Text = "之前选择的喊话输出设备已经断开。请重新选择；在这之前实际喊话会提示输出设备不可用。";
            DeviceMessage.Foreground = (Brush)FindResource("WarningBrush");
        }
        else if (_microphones.Count == 0)
        {
            DeviceMessage.Text = "没有检测到麦克风。字幕功能不受影响；要使用喊话，请连接或启用麦克风后点击“刷新设备”。";
            DeviceMessage.Foreground = (Brush)FindResource("WarningBrush");
        }
        else
        {
            DeviceMessage.Text = "设备选择立即生效并已保存。";
            DeviceMessage.Foreground = (Brush)FindResource("TextSecondaryBrush");
        }

        VirtualCableNoticeBorder.Visibility = _outputs.Count > 0 && !_outputs.Any(x => x.IsLikelyVirtual)
            ? Visibility.Visible
            : Visibility.Collapsed;
        if (changed) VoiceModuleServices.Save();
    }

    private void UpdateRoutingHint()
    {
        var actual = ActualCombo.SelectedItem as AudioOutputChoice;
        if (actual is null)
        {
            RoutingHintBorder.Background = (Brush)FindResource("WarningSoftBrush");
            RoutingHintBorder.BorderBrush = (Brush)FindResource("WarningBrush");
            RoutingHintText.Foreground = (Brush)FindResource("WarningBrush");
            RoutingHintText.Text = "没有选择可用的喊话输出设备。实际喊话时无法播放英文，请点“刷新设备”后重新选择。";
        }
        else if (actual.IsLikelyVirtual)
        {
            RoutingHintBorder.Background = (Brush)FindResource("SuccessSoftBrush");
            RoutingHintBorder.BorderBrush = (Brush)FindResource("SuccessBrush");
            RoutingHintText.Foreground = (Brush)FindResource("SuccessBrush");
            RoutingHintText.Text = "已选择虚拟音频路由。英文会播放到“" + actual.Name + "”。请确认游戏或开黑软件的麦克风设为对应的虚拟输出（例如 CABLE Output）。";
        }
        else
        {
            RoutingHintBorder.Background = (Brush)FindResource("WarningSoftBrush");
            RoutingHintBorder.BorderBrush = (Brush)FindResource("WarningBrush");
            RoutingHintText.Foreground = (Brush)FindResource("WarningBrush");
            RoutingHintText.Text = "当前喊话输出是“" + actual.Name + "”，看起来是普通播放设备，队友不会听到。要发送给游戏或开黑软件，请选择 CABLE Input、VoiceMeeter Input 等虚拟输入。";
        }
    }

    private void MonitorCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loadingDevices || !_uiReady) return;
        if (MonitorCombo.SelectedItem is not AudioOutputChoice choice) return;
        VoiceModuleServices.Settings.MonitorOutputDeviceId = choice.Id;
        VoiceModuleServices.Save();
        DeviceMessage.Text = $"监听设备已改为：{choice.Name}。";
        DeviceMessage.Foreground = (Brush)FindResource("TextSecondaryBrush");
    }

    private void ActualCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loadingDevices || !_uiReady) return;
        if (ActualCombo.SelectedItem is not AudioOutputChoice choice) return;
        VoiceModuleServices.Settings.ActualOutputDeviceId = choice.Id;
        VoiceModuleServices.Save();
        UpdateRoutingHint();
        DeviceMessage.Text = $"喊话输出设备已改为：{choice.Name}。";
        DeviceMessage.Foreground = (Brush)FindResource("TextSecondaryBrush");
    }

    private void MicCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loadingDevices || !_uiReady) return;
        if (MicCombo.SelectedItem is not MicrophoneChoice choice) return;
        VoiceModuleServices.Settings.MicrophoneDeviceNumber = choice.DeviceNumber;
        VoiceModuleServices.Settings.MicrophoneName = choice.Name;
        VoiceModuleServices.Save();
        DeviceMessage.Text = $"录音麦克风已改为：{choice.Name}。";
        DeviceMessage.Foreground = (Brush)FindResource("TextSecondaryBrush");
    }

    private void VolumeSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loadingDevices || !_uiReady) return;
        var volume = (int)Math.Round(VolumeSlider.Value);
        VolumeValueText.Text = $"{volume}%";
        VoiceModuleServices.Settings.PlaybackVolumePercent = volume;
        VoiceModuleServices.Save();
    }

    private void ChangePttHotkeyButton_Click(object sender, RoutedEventArgs e)
    {
        if (_loadingDevices || !_uiReady) return;
        var result = HotkeyCaptureDialog.Capture(Window.GetWindow(this), PttKeys.NormalizeOrDefault(VoiceModuleServices.Settings.PttKey));
        if (result is null) return;
        VoiceModuleServices.Settings.PttKey = result;
        PttHotkeyText.Text = PttKeys.DisplayName(result);
        VoiceModuleServices.Save();
        DeviceMessage.Text = $"按住说话热键已改为：{PttKeys.DisplayName(result)}。";
        DeviceMessage.Foreground = (Brush)FindResource("TextSecondaryBrush");
    }

    private void VoiceLampColorBlindFriendlyCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (!_uiReady || _loadingFields) return;
        VoiceModuleServices.Settings.VoiceLampColorBlindFriendly = VoiceLampColorBlindFriendlyCheck.IsChecked == true;
        VoiceModuleServices.Save();
    }

    private void RefreshDevicesButton_Click(object sender, RoutedEventArgs e)
    {
        LoadDevicesFromSettings();
        _workspace.InvalidateOutputCache();
        DeviceMessage.Text = "设备列表已刷新。" + DeviceMessage.Text;
    }

    private void OpenVbCableWebsite_Click(object sender, RoutedEventArgs e) => OpenWebsite("https://vb-audio.com/Cable/");

    private void OpenVoicemeeterWebsite_Click(object sender, RoutedEventArgs e) => OpenWebsite("https://vb-audio.com/Voicemeeter/");

    private void OpenWebsite(string url)
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
        catch (Exception ex)
        {
            MessageBox.Show("无法打开浏览器，请手动访问：" + url + "\n\n" + ex.Message, "打开官网", MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }
}
