using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Yuyi.Core.Logging;
using Yuyi.Core.Memory;
using Yuyi.Core.Models;
using Yuyi.Core.Pipeline;
using Yuyi.Core.Providers;
using Drawing = System.Drawing;
using Forms = System.Windows.Forms;

namespace Yuyi.App.Views;

public partial class SubtitlePage : UserControl
{
    private readonly ObservableCollection<CaptionEntry> _history = new();
    private readonly ObservableCollection<WindowTarget> _sourceWindows = new();
    private readonly DispatcherTimer _processWatchTimer = new() { Interval = TimeSpan.FromMilliseconds(800) };
    private SubtitlePipeline? _pipeline;
    private OverlayWindow? _overlay;
    private CaptionEntry? _latest;
    private CaptionEntry? _lastCompleted;
    private bool _captureBusy;
    private bool _uiReady;
    private bool _updatingOverlayControls;
    private bool _updatingSubtitleToggle;
    private bool _updatingSegmentControls;
    private bool _subtitleToggleBusy;
    private int _capturingPid;
    private string _livePartial = "";
    private bool _sourceRefreshRunning;
    private bool _sourceRefreshRequested;
    private bool _sourceLoaded;
    private bool _updatingSourceList;

    private static bool IsLiveCaptionsSelected() =>
        AppServices.Settings.Subtitle.SelectedSttEngine.Equals("windows-livecaptions", StringComparison.OrdinalIgnoreCase);

    public SubtitlePage()
    {
        InitializeComponent();
        HistoryList.ItemsSource = _history;
        SourceCombo.ItemsSource = _sourceWindows;
        _processWatchTimer.Tick += ProcessWatchTimer_Tick;
        Loaded += (_, _) =>
        {
            if (_uiReady) return;
            _uiReady = true;
            LoadOverlayControlsFromSettings();
            LoadSubtitleEnabledToggle();
            LoadSegmentControlsFromSettings();
            RefreshSources();
            UpdateEngineSummary();
            UpdateOverlayVisibility();
        };
        AppServices.SettingsSaved += OnSettingsSaved;
    }

    public void OnActivated()
    {
        if (!_uiReady) return;
        UpdateEngineSummary();
        if (_pipeline is null && !_captureBusy && !SourceCombo.IsDropDownOpen) RefreshSources();
        UpdateSourceHelp();
        UpdateControlStates();
        UpdateOverlayVisibility();
    }

    private void OnSettingsSaved()
    {
        if (!_uiReady) return;
        UpdateEngineSummary();
        if (_sourceWindows.Count == 0 && _pipeline is null && !_captureBusy) RefreshSources();
        UpdateSourceHelp();
        UpdateControlStates();
        UpdateOverlayVisibility();
    }

    private void UpdateEngineSummary()
    {
        if (!_uiReady) return;
        var s = AppServices.Settings.Subtitle;
        var stt = EngineCatalog.GetStt(s.SelectedSttEngine);
        var translation = EngineCatalog.GetTranslation(s.SelectedTranslationEngine);
        HeaderDetail.Text = $"{Languages.DisplayName(s.SourceLanguage)} → {Languages.DisplayName(s.TargetLanguage)}  ·  {stt.DisplayName} → {translation.DisplayName}";
        if (!AppServices.Settings.SubtitleEnabled)
        {
            ConfigWarning.Visibility = Visibility.Collapsed;
            return;
        }

        var warnings = new List<string>();
        if (!AppServices.SttReady(out var sttMessage)) warnings.Add(sttMessage);
        if (!AppServices.TranslationReady(out var translationMessage)) warnings.Add(translationMessage);
        if (warnings.Count > 0)
        {
            ConfigWarning.Visibility = Visibility.Visible;
            ConfigWarningText.Text = string.Join(" ", warnings) + (IsLiveCaptionsSelected() ? "" : " 到左侧对应引擎页填好并保存后即可开始监听。");
        }
        else
        {
            ConfigWarning.Visibility = Visibility.Collapsed;
        }
    }

    private void RefreshButton_Click(object sender, RoutedEventArgs e) => RefreshSources();

    private void SourceCombo_DropDownOpened(object sender, EventArgs e) => RefreshSources();

    private void SourceCombo_DropDownClosed(object? sender, EventArgs e)
    {
        // When the drop-down is open, the first click on "刷新窗口" is normally consumed
        // just to dismiss the popup. If the pointer ended on the refresh button, perform
        // that refresh now so a single click works as expected.
        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (_uiReady && RefreshButton.IsMouseOver && _pipeline is null && !_captureBusy) RefreshSources();
        }), DispatcherPriority.Input);
    }

    private void ShowAllProcessesCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (!_uiReady || _updatingSourceList) return;
        RefreshSources();
    }

    private async void RefreshSources()
    {
        if (_pipeline is not null || _captureBusy) return;
        if (IsLiveCaptionsSelected())
        {
            UpdateSourceHelp();
            return;
        }
        if (_sourceRefreshRunning)
        {
            _sourceRefreshRequested = true;
            return;
        }

        _sourceRefreshRunning = true;
        try
        {
            do
            {
                _sourceRefreshRequested = false;
                var includeAll = ShowAllProcessesCheck.IsChecked == true;
                IReadOnlyList<WindowTarget> windows;
                try
                {
                    windows = await Task.Run(() => WindowEnumerator.Enumerate(includeAll));
                }
                catch (Exception ex)
                {
                    AppLog.Error("enumerating windows failed", ex);
                    windows = Array.Empty<WindowTarget>();
                }
                if (_pipeline is not null || _captureBusy) return;
                _sourceLoaded = true;
                ApplyWindowTargets(windows);
            }
            while (_sourceRefreshRequested && _pipeline is null && !_captureBusy);
        }
        finally
        {
            _sourceRefreshRunning = false;
        }
    }

    private void ApplyWindowTargets(IReadOnlyList<WindowTarget> windows)
    {
        var previous = SourceCombo.SelectedItem as WindowTarget;
        if (_sourceWindows.SequenceEqual(windows))
        {
            UpdateSourceHelp();
            return;
        }

        WindowTarget? match = null;
        if (previous is not null)
        {
            match = windows.FirstOrDefault(x => previous.Handle != 0 ? x.Handle == previous.Handle : x.ProcessId == previous.ProcessId)
                    ?? windows.FirstOrDefault(x => x.ProcessId == previous.ProcessId);
        }
        if (match is null && windows.Count > 0) match = windows[0];

        _updatingSourceList = true;
        try
        {
            _sourceWindows.Clear();
            foreach (var window in windows) _sourceWindows.Add(window);
            SourceCombo.SelectedItem = match;
            if (match is null) SourceCombo.SelectedIndex = -1;
        }
        finally
        {
            _updatingSourceList = false;
        }
        UpdateSourceHelp();
    }

    private void SourceCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_uiReady && !_updatingSourceList) UpdateSourceHelp();
    }

    private void UpdateSourceHelp()
    {
        if (!_uiReady) return;
        if (IsLiveCaptionsSelected())
        {
            SourceHelp.Text = "Windows 实时字幕采集的是系统整体播放声音，不能按进程隔离。请先在 Windows 实时字幕里设好源语言并安装语言包；这里无需选择窗口。开始监听后系统实时字幕会自动最小化，只显示语译浮窗；停止监听时恢复。";
            SourceHelp.Foreground = (Brush)FindResource("WarningBrush");
            return;
        }

        if (!_sourceLoaded && _sourceWindows.Count == 0)
        {
            SourceHelp.Text = "正在读取窗口列表…";
            SourceHelp.Foreground = (Brush)FindResource("TextMutedBrush");
        }
        else if (SourceCombo.SelectedItem is WindowTarget target)
        {
            SourceHelp.Text = $"目标进程：{target.ProcessName}.exe  ·  PID {target.ProcessId}  ·  将包含它的子进程";
            SourceHelp.Foreground = (Brush)FindResource("TextMutedBrush");
        }
        else if (_sourceWindows.Count == 0)
        {
            SourceHelp.Text = "没有找到可见窗口。先打开程序并让窗口显示出来，再点“刷新窗口”；如果仍找不到，勾选“显示后台/无窗口进程（高级）”。";
            SourceHelp.Foreground = (Brush)FindResource("WarningBrush");
        }
        else
        {
            SourceHelp.Text = "请选择一个正在运行的窗口或进程。";
        }
    }

    private void LoadSegmentControlsFromSettings()
    {
        _updatingSegmentControls = true;
        try
        {
            var s = AppServices.Settings.Subtitle;
            EndSilenceSlider.Value = Math.Clamp(s.EndSilenceMs, EndSilenceSlider.Minimum, EndSilenceSlider.Maximum);
            MaxSegmentSlider.Value = Math.Clamp(s.MaxSegmentSeconds, MaxSegmentSlider.Minimum, MaxSegmentSlider.Maximum);
            EndSilenceValue.Text = $"{(int)Math.Round(EndSilenceSlider.Value)} ms";
            MaxSegmentValue.Text = $"{(int)Math.Round(MaxSegmentSlider.Value)} 秒";
        }
        finally { _updatingSegmentControls = false; }
    }

    private void SegmentSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_uiReady || _updatingSegmentControls) return;
        var s = AppServices.Settings.Subtitle;
        var silence = (int)Math.Round(EndSilenceSlider.Value);
        var maxSegment = (int)Math.Round(MaxSegmentSlider.Value);
        if (s.EndSilenceMs == silence && s.MaxSegmentSeconds == maxSegment) return;
        s.EndSilenceMs = silence;
        s.MaxSegmentSeconds = maxSegment;
        EndSilenceValue.Text = $"{silence} ms";
        MaxSegmentValue.Text = $"{maxSegment} 秒";
        SegmentMessage.Text = "已保存。正在监听时修改，请停止并重新开始监听后生效。";
        SegmentMessage.Foreground = (Brush)FindResource("AccentBrush");
        AppServices.Save();
    }

    private void ResetSegmentDefaults_Click(object sender, RoutedEventArgs e)
    {
        if (!_uiReady) return;
        var s = AppServices.Settings.Subtitle;
        s.EndSilenceMs = 550;
        s.MaxSegmentSeconds = 12;
        AppServices.Save();
        LoadSegmentControlsFromSettings();
        SegmentMessage.Text = "已恢复默认：静音等待 550 毫秒，最长片段 12 秒。";
        SegmentMessage.Foreground = (Brush)FindResource("AccentBrush");
    }

    private async void CaptureButton_Click(object sender, RoutedEventArgs e)
    {
        if (!AppServices.Settings.SubtitleEnabled) return;
        if (_captureBusy) return;
        if (_pipeline is not null)
        {
            await StopCaptureAsync();
            CollectMemoryCandidates();
            return;
        }

        await StartCaptureAsync();
    }

    private void CollectMemoryCandidates()
    {
        if (!AppServices.Settings.Subtitle.TranslationMemoryEnabled) return;
        var completed = _history
            .Where(x => x.Stage == CaptionStage.Completed &&
                        !string.IsNullOrWhiteSpace(x.Original) &&
                        !string.IsNullOrWhiteSpace(x.Translation) &&
                        x.MetaOverride?.Contains("本地记忆") != true)
            .ToList();
        if (completed.Count == 0) return;

        var candidates = new List<MemoryCandidateVm>();
        foreach (var group in completed.GroupBy(x => TranslationMemoryStore.NormalizeSource(x.Original)))
        {
            if (string.IsNullOrEmpty(group.Key)) continue;
            var mostFrequentTranslation = group.GroupBy(x => x.Translation.Trim())
                .OrderByDescending(x => x.Count())
                .ThenBy(x => x.Key, StringComparer.Ordinal)
                .First();
            var latest = group.OrderByDescending(x => x.Timestamp).First();
            candidates.Add(new MemoryCandidateVm
            {
                Source = latest.Original.Trim(),
                Translation = mostFrequentTranslation.Key,
                Count = group.Count(),
            });
        }

        // 优先显示本次出现最多的句子，最多列出 12 条；其余历史仍保留在“当前字幕”里。
        candidates = candidates.OrderByDescending(x => x.Count).ThenBy(x => x.Source).Take(12).ToList();
        if (candidates.Count == 0) return;
        LocalMemoryPage.ReplacePending(candidates);
        AppServices.RequestMemoryReview();
    }

    private async Task StartCaptureAsync()
    {
        if (!AppServices.Settings.SubtitleEnabled) return;
        var usingLiveCaptions = IsLiveCaptionsSelected();
        var target = SourceCombo.SelectedItem as WindowTarget;
        if (!usingLiveCaptions && target is null)
        {
            PipelineStatusText.Text = "请先选择一个正在运行的窗口。";
            PipelineStatusText.Foreground = (Brush)FindResource("WarningBrush");
            PipelineDot.Fill = (Brush)FindResource("WarningBrush");
            return;
        }

        UpdateEngineSummary();
        var sttOk = AppServices.SttReady(out var sttMessage);
        var translationOk = AppServices.TranslationReady(out var translationMessage);
        if (!sttOk || !translationOk)
        {
            var message = !sttOk ? sttMessage : translationMessage;
            PipelineStatusText.Text = message + (usingLiveCaptions ? "" : " 请先在左侧引擎页填好并保存。");
            PipelineStatusText.Foreground = (Brush)FindResource("WarningBrush");
            PipelineDot.Fill = (Brush)FindResource("WarningBrush");
            return;
        }

        _captureBusy = true;
        UpdateControlStates();
        PipelineStatusText.Text = usingLiveCaptions ? "正在连接 Windows 实时字幕…" : "正在准备音频采集…";
        PipelineStatusText.Foreground = (Brush)FindResource("TextSecondaryBrush");
        PipelineDot.Fill = (Brush)FindResource("WarningBrush");
        SubtitlePipeline? pipeline = null;
        try
        {
            pipeline = new SubtitlePipeline(AppServices.Settings.Subtitle);
            _pipeline = pipeline;
            pipeline.StatusChanged += OnPipelineStatus;
            pipeline.CaptionChanged += OnCaptionChanged;
            pipeline.PartialCaptionChanged += OnLiveCaptionPartial;
            await pipeline.StartAsync(usingLiveCaptions ? null : target);
            _capturingPid = usingLiveCaptions ? 0 : target!.ProcessId;
            _history.Clear();
            _livePartial = "";
            ResetLatest();
            UpdateHistoryEmptyState();
            ShowOverlayWaiting();
            _captureBusy = false;
            if (!usingLiveCaptions) _processWatchTimer.Start();
            UpdateControlStates();
            HeaderStatus.Text = "监听中";
            HeaderDot.Fill = (Brush)FindResource("AccentBrush");
        }
        catch (Exception ex)
        {
            AppLog.Error("starting subtitle capture failed", ex);
            if (pipeline is not null)
            {
                pipeline.StatusChanged -= OnPipelineStatus;
                pipeline.CaptionChanged -= OnCaptionChanged;
                pipeline.PartialCaptionChanged -= OnLiveCaptionPartial;
                try { await pipeline.StopAsync(); } catch { }
                await pipeline.DisposeAsync();
            }

            _pipeline = null;
            _captureBusy = false;
            _capturingPid = 0;
            UpdateControlStates();
            ShowIdleStatus("无法开始监听：" + ex.Message, isError: true);
        }
    }

    private async Task StopCaptureAsync(string? finalMessage = null, bool isError = false)
    {
        if (_captureBusy) return;
        _captureBusy = true;
        _processWatchTimer.Stop();
        UpdateControlStates();
        var pipeline = _pipeline;
        _pipeline = null;
        if (pipeline is not null)
        {
            pipeline.StatusChanged -= OnPipelineStatus;
            pipeline.CaptionChanged -= OnCaptionChanged;
            pipeline.PartialCaptionChanged -= OnLiveCaptionPartial;
            try { await pipeline.StopAsync(); } catch (Exception ex) { AppLog.Error("stopping subtitle capture failed", ex); }
            await pipeline.DisposeAsync();
        }

        _captureBusy = false;
        _capturingPid = 0;
        _pipeline = null;
        _livePartial = "";
        UpdateControlStates();
        ShowIdleStatus(finalMessage ?? "已停止监听", isError: isError);
        UpdateOverlayVisibility();
    }

    private void UpdateControlStates()
    {
        var enabled = AppServices.Settings.SubtitleEnabled;
        var usingLiveCaptions = IsLiveCaptionsSelected();
        var running = _pipeline is not null;
        CaptureButton.Content = enabled ? (running ? "停止监听" : "开始监听") : "已关闭";
        CaptureButton.Style = (Style)FindResource(running ? "DangerButtonStyle" : "PrimaryButtonStyle");
        CaptureButton.IsEnabled = enabled && !_captureBusy;
        SourceCombo.IsEnabled = enabled && !usingLiveCaptions && !running && !_captureBusy;
        RefreshButton.IsEnabled = enabled && !usingLiveCaptions && !running && !_captureBusy;
        ShowAllProcessesCheck.IsEnabled = enabled && !usingLiveCaptions && !running && !_captureBusy;
        ShowAllProcessesCheck.Visibility = usingLiveCaptions ? Visibility.Collapsed : Visibility.Visible;
        if (_uiReady) UpdateSourceHelp();
    }

    private void LoadSubtitleEnabledToggle()
    {
        _updatingSubtitleToggle = true;
        SubtitleEnabledToggle.IsChecked = AppServices.Settings.SubtitleEnabled;
        _updatingSubtitleToggle = false;
        ApplySubtitleEnabledState(updateStatus: true);
    }

    private void ApplySubtitleEnabledState(bool updateStatus)
    {
        var enabled = AppServices.Settings.SubtitleEnabled;
        SubtitleEnabledHint.Text = enabled
            ? "开关打开且“显示字幕浮窗”也打开时，浮窗会立即出现。关闭后停止字幕监听并隐藏字幕浮窗；左侧三个字幕页面仍保留，可随时回来重新打开。语音转译模块不受影响。"
            : "字幕已关闭：不采集窗口音频，也不显示字幕浮窗。打开开关即可恢复；左侧三个字幕页面仍可查看和配置。";
        UpdateControlStates();
        if (!enabled)
        {
            HeaderStatus.Text = "已关闭";
            HeaderDot.Fill = (Brush)FindResource("TextMutedBrush");
            PipelineStatusText.Text = "字幕功能已关闭。打开上方开关后可重新开始监听。";
            PipelineStatusText.Foreground = (Brush)FindResource("TextSecondaryBrush");
            PipelineDot.Fill = (Brush)FindResource("TextMutedBrush");
        }
        else if (updateStatus && _pipeline is null && !_captureBusy)
        {
        ShowIdleStatus("字幕功能已启用。选择窗口后点击“开始监听”。", isError: false);
        }
    }

    private async void SubtitleEnabledToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (!_uiReady || _updatingSubtitleToggle) return;
        var enabled = SubtitleEnabledToggle.IsChecked == true;
        if (_subtitleToggleBusy)
        {
            _updatingSubtitleToggle = true;
            SubtitleEnabledToggle.IsChecked = AppServices.Settings.SubtitleEnabled;
            _updatingSubtitleToggle = false;
            return;
        }

        if (AppServices.Settings.SubtitleEnabled == enabled) return;
        _subtitleToggleBusy = true;
        SubtitleEnabledToggle.IsEnabled = false;
        try
        {
            AppServices.Settings.SubtitleEnabled = enabled;
            AppServices.Save();
            if (!enabled) await SuspendAsync();
            ApplySubtitleEnabledState(updateStatus: true);
            if (enabled) UpdateEngineSummary();
            UpdateOverlayVisibility();
        }
        catch (Exception ex)
        {
            AppLog.Error("switching subtitle module failed", ex);
        }
        finally
        {
            _subtitleToggleBusy = false;
            SubtitleEnabledToggle.IsEnabled = true;
            UpdateControlStates();
        }
    }

    private void ShowIdleStatus(string message, bool isError)
    {
        PipelineStatusText.Text = message;
        PipelineStatusText.Foreground = (Brush)FindResource(isError ? "DangerBrush" : "TextSecondaryBrush");
        PipelineDot.Fill = (Brush)FindResource(isError ? "DangerBrush" : "TextMutedBrush");
        HeaderStatus.Text = isError ? "需要注意" : "待命";
        HeaderDot.Fill = (Brush)FindResource(isError ? "WarningBrush" : "TextMutedBrush");
    }

    private void OnPipelineStatus(PipelineStatus status)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(new Action(() => OnPipelineStatus(status)));
            return;
        }

        if (_pipeline is null) return;
        if (status.Activity is "capture-error" or "fatal-error")
        {
            _ = StopCaptureAsync(status.Message, isError: status.Activity == "fatal-error");
            return;
        }

        PipelineStatusText.Text = status.Message;
        PipelineStatusText.Foreground = (Brush)FindResource(status.IsError ? "DangerBrush" : "TextSecondaryBrush");
        PipelineDot.Fill = (Brush)FindResource(status.IsError ? "DangerBrush" : status.Running ? "AccentBrush" : "TextMutedBrush");
        HeaderStatus.Text = status.IsError ? "需要注意" : status.Activity switch
        {
            "transcribing" => "识别中",
            "translating" => "翻译中",
            "listening" => "监听中",
            _ => status.Running ? "监听中" : "待命",
        };
        HeaderDot.Fill = (Brush)FindResource(status.IsError ? "WarningBrush" : status.Running ? "AccentBrush" : "TextMutedBrush");
    }

    private void OnCaptionChanged(CaptionEntry entry)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(new Action(() => OnCaptionChanged(entry)));
            return;
        }

        if (_pipeline is null) return;
        _livePartial = "";
        var existing = -1;
        for (var i = 0; i < _history.Count; i++)
        {
            if (_history[i].Id == entry.Id)
            {
                existing = i;
                break;
            }
        }

        if (existing >= 0)
        {
            _history[existing] = entry;
        }
        else
        {
            _history.Insert(0, entry);
            while (_history.Count > 40) _history.RemoveAt(_history.Count - 1);
        }

        UpdateHistoryEmptyState();
        _latest = entry;
        if (entry.Stage == CaptionStage.Completed) _lastCompleted = entry;

        LatestOriginalText.Text = entry.Original;
        LatestOriginalText.Visibility = Visibility.Visible;
        LatestTranslationText.Text = entry.TranslationDisplay;
        LatestTranslationText.FontWeight = entry.Stage == CaptionStage.Translating ? FontWeights.Normal : FontWeights.SemiBold;
        LatestTranslationText.Foreground = entry.Stage == CaptionStage.Translating
            ? new SolidColorBrush(Color.FromRgb(168, 192, 226))
            : (Brush)FindResource("TextPrimaryBrush");
        LatestMeta.Text = entry.MetaLabel;
        LatestErrorText.Text = entry.Error ?? "";
        LatestErrorText.Visibility = entry.Stage == CaptionStage.Failed ? Visibility.Visible : Visibility.Collapsed;

        if (AppServices.Settings.Subtitle.Overlay.Enabled) ShowOverlay();
        else _overlay?.ClearAndHide();
    }

    private void OnLiveCaptionPartial(string partial)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(new Action(() => OnLiveCaptionPartial(partial)));
            return;
        }

        if (_pipeline is null || string.IsNullOrWhiteSpace(partial)) return;
        _livePartial = partial.Trim();
        LatestOriginalText.Text = _livePartial;
        LatestOriginalText.Visibility = Visibility.Visible;
        LatestTranslationText.Text = "等待译文…";
        LatestTranslationText.FontWeight = FontWeights.Normal;
        LatestTranslationText.Foreground = new SolidColorBrush(Color.FromRgb(168, 192, 226));
        LatestMeta.Text = "Windows 实时字幕";
        LatestErrorText.Visibility = Visibility.Collapsed;
        if (AppServices.Settings.Subtitle.Overlay.Enabled) ShowOverlay();
    }

    private void ShowOverlay()
    {
        var overlaySettings = AppServices.Settings.Subtitle.Overlay;
        if (!AppServices.Settings.SubtitleEnabled || !overlaySettings.Enabled) return;
        var limit = Math.Clamp(overlaySettings.RecentLines, 1, 8);
        List<CaptionEntry> lines;
        if (!string.IsNullOrWhiteSpace(_livePartial))
        {
            lines = _history.Take(limit).Reverse().ToList();
            lines.Add(new CaptionEntry(
                Guid.NewGuid(),
                DateTimeOffset.Now,
                _livePartial,
                "",
                CaptionStage.Translating,
                null,
                0,
                0,
                0,
                0,
                "Windows 实时字幕"));
        }
        else
        {
            lines = _history.Take(limit + 1).Reverse().ToList();
        }

        if (lines.Count == 0)
        {
            ShowOverlayWaiting();
            return;
        }

        _overlay ??= new OverlayWindow();
        _overlay.ApplySettings(overlaySettings);
        _overlay.ShowCaptions(lines);
    }

    private void ShowOverlayWaiting()
    {
        var overlaySettings = AppServices.Settings.Subtitle.Overlay;
        if (!AppServices.Settings.SubtitleEnabled || !overlaySettings.Enabled) return;
        _overlay ??= new OverlayWindow();
        _overlay.ApplySettings(overlaySettings);
        _overlay.ShowWaiting("等待字幕…");
    }

    private void UpdateOverlayVisibility()
    {
        if (!_uiReady) return;
        var s = AppServices.Settings;
        if (!s.SubtitleEnabled || !s.Subtitle.Overlay.Enabled)
        {
            _overlay?.ClearAndHide();
            return;
        }
        if (_pipeline is not null && _latest is not null) ShowOverlay();
        else ShowOverlayWaiting();
    }

    private void ResetLatest()
    {
        _latest = null;
        _lastCompleted = null;
        LatestOriginalText.Text = "";
        LatestOriginalText.Visibility = Visibility.Collapsed;
        LatestTranslationText.Text = "等待窗口里的英语语音…";
        LatestTranslationText.FontWeight = FontWeights.SemiBold;
        LatestTranslationText.Foreground = (Brush)FindResource("TextPrimaryBrush");
        LatestMeta.Text = "";
        LatestErrorText.Visibility = Visibility.Collapsed;
    }

    private void UpdateHistoryEmptyState()
    {
        HistoryCount.Text = _history.Count.ToString();
        EmptyHistory.Visibility = _history.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ClearHistoryButton_Click(object sender, RoutedEventArgs e)
    {
        _history.Clear();
        ResetLatest();
        UpdateHistoryEmptyState();
        UpdateOverlayVisibility();
    }

    private void ProcessWatchTimer_Tick(object? sender, EventArgs e)
    {
        var pipeline = _pipeline;
        if (pipeline is null)
        {
            _processWatchTimer.Stop();
            return;
        }

        try
        {
            using var process = Process.GetProcessById(_capturingPid);
            if (!process.HasExited) return;
        }
        catch (ArgumentException)
        {
            // Fall through: process is gone.
        }
        catch (InvalidOperationException)
        {
            // Fall through.
        }

        _processWatchTimer.Stop();
        _ = StopCaptureAsync("目标程序已退出，监听已停止。");
    }

    private void LoadOverlayControlsFromSettings()
    {
        _updatingOverlayControls = true;
        var o = AppServices.Settings.Subtitle.Overlay;
        OverlayEnabledToggle.IsChecked = o.Enabled;
        ShowOriginalToggle.IsChecked = o.ShowOriginal;
        OverlayLockedToggle.IsChecked = o.Locked;
        OriginalFontSizeSlider.Value = Math.Clamp(o.OriginalFontSize, OriginalFontSizeSlider.Minimum, OriginalFontSizeSlider.Maximum);
        FontSizeSlider.Value = Math.Clamp(o.FontSize, FontSizeSlider.Minimum, FontSizeSlider.Maximum);
        OpacitySlider.Value = Math.Clamp(o.BackgroundOpacity * 100, OpacitySlider.Minimum, OpacitySlider.Maximum);
        OriginalFontSizeValue.Text = $"{(int)Math.Round(OriginalFontSizeSlider.Value)} px";
        FontSizeValue.Text = $"{(int)Math.Round(FontSizeSlider.Value)} px";
        VoiceTranscriptFontSizeSlider.Value = Math.Clamp(o.VoiceTranscriptFontSize, VoiceTranscriptFontSizeSlider.Minimum, VoiceTranscriptFontSizeSlider.Maximum);
        VoiceTranscriptFontSizeValue.Text = $"{(int)Math.Round(VoiceTranscriptFontSizeSlider.Value)} px";
        RecentLinesSlider.Value = Math.Clamp(o.RecentLines, RecentLinesSlider.Minimum, RecentLinesSlider.Maximum);
        RecentLinesValue.Text = $"{(int)RecentLinesSlider.Value} 句";
        OpacityValue.Text = $"{(int)Math.Round(OpacitySlider.Value)}%";
        OriginalColorBox.Text = o.OriginalColor;
        TranslatedColorBox.Text = o.TranslatedColor;
        var currentAuto = string.IsNullOrEmpty(o.CurrentTranslatedColor);
        CurrentColorAutoCheck.IsChecked = currentAuto;
        CurrentTranslatedColorBox.IsEnabled = !currentAuto;
        CurrentTranslatedColorBox.Text = currentAuto
            ? OverlayVisualRules.DeriveCurrentTranslationColorHex(o.TranslatedColor)
            : o.CurrentTranslatedColor;
        BackgroundColorBox.Text = o.BackgroundColor;
        VoiceTranscriptColorBox.Text = o.VoiceTranscriptColor;
        UpdateOverlayColorSwatches();
        OverlayColorMessage.Text = "";
        _updatingOverlayControls = false;
    }

    private void OverlayToggle_Click(object sender, RoutedEventArgs e)
    {
        if (!_uiReady) return;
        var o = AppServices.Settings.Subtitle.Overlay;
        o.Enabled = OverlayEnabledToggle.IsChecked == true;
        o.ShowOriginal = ShowOriginalToggle.IsChecked == true;
        o.Locked = OverlayLockedToggle.IsChecked == true;
        AppServices.Save();
        if (_overlay is not null) _overlay.ApplySettings(o);
        UpdateOverlayVisibility();
    }

    private void OverlaySlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_updatingOverlayControls || !_uiReady) return;
        var o = AppServices.Settings.Subtitle.Overlay;
        o.OriginalFontSize = Math.Round(OriginalFontSizeSlider.Value);
        o.FontSize = Math.Round(FontSizeSlider.Value);
        o.VoiceTranscriptFontSize = Math.Round(VoiceTranscriptFontSizeSlider.Value);
        o.RecentLines = (int)Math.Round(RecentLinesSlider.Value);
        o.BackgroundOpacity = Math.Round(OpacitySlider.Value) / 100.0;
        OriginalFontSizeValue.Text = $"{(int)o.OriginalFontSize} px";
        FontSizeValue.Text = $"{(int)o.FontSize} px";
        VoiceTranscriptFontSizeValue.Text = $"{(int)o.VoiceTranscriptFontSize} px";
        RecentLinesValue.Text = $"{(int)o.RecentLines} 句";
        OpacityValue.Text = $"{(int)Math.Round(OpacitySlider.Value)}%";
        AppServices.Save();
        _overlay?.ApplySettings(o);
    }

    private void ApplyOverlayColors_Click(object sender, RoutedEventArgs e)
    {
        if (!_uiReady) return;
        var currentAuto = CurrentColorAutoCheck.IsChecked == true;
        if (!TryNormalizeOverlayColor(OriginalColorBox.Text, out var original) ||
            !TryNormalizeOverlayColor(TranslatedColorBox.Text, out var translated) ||
            !TryNormalizeOverlayColor(BackgroundColorBox.Text, out var background) ||
            !TryNormalizeOverlayColor(VoiceTranscriptColorBox.Text, out var voiceTranscriptColor) ||
            (!currentAuto && !TryNormalizeOverlayColor(CurrentTranslatedColorBox.Text, out _)))
        {
            OverlayColorMessage.Text = "颜色格式应为 #RRGGBB，例如 #FFE066。";
            OverlayColorMessage.Foreground = (Brush)FindResource("WarningBrush");
            return;
        }

        var currentTranslated = currentAuto
            ? OverlayVisualRules.DeriveCurrentTranslationColorHex(translated)
            : CurrentTranslatedColorBox.Text.Trim();
        if (currentTranslated.Length == 6) currentTranslated = "#" + currentTranslated;
        currentTranslated = currentTranslated.ToUpperInvariant();
        var o = AppServices.Settings.Subtitle.Overlay;
        o.OriginalColor = original;
        o.TranslatedColor = translated;
        o.CurrentTranslatedColor = currentAuto ? "" : currentTranslated;
        o.BackgroundColor = background;
        o.VoiceTranscriptColor = voiceTranscriptColor;
        OriginalColorBox.Text = original;
        TranslatedColorBox.Text = translated;
        CurrentTranslatedColorBox.Text = currentTranslated;
        BackgroundColorBox.Text = background;
        VoiceTranscriptColorBox.Text = voiceTranscriptColor;
        UpdateOverlayColorSwatches();
        AppServices.Save();
        _overlay?.ApplySettings(o);
        OverlayColorMessage.Text = "颜色已应用并保存。";
        OverlayColorMessage.Foreground = (Brush)FindResource("AccentBrush");
    }

    private void ResetOverlayColors_Click(object sender, RoutedEventArgs e)
    {
        if (!_uiReady) return;
        var o = AppServices.Settings.Subtitle.Overlay;
        o.OriginalColor = "#BDD5F5";
        o.TranslatedColor = "#FFFFFF";
        o.CurrentTranslatedColor = "";
        o.BackgroundColor = "#0A101D";
        o.VoiceTranscriptColor = "#BDD5F5";
        o.VoiceTranscriptFontSize = 14;
        LoadOverlayControlsFromSettings();
        AppServices.Save();
        _overlay?.ApplySettings(o);
        OverlayColorMessage.Text = "已恢复默认颜色。";
        OverlayColorMessage.Foreground = (Brush)FindResource("AccentBrush");
    }

    private void PickOriginalColor_Click(object sender, RoutedEventArgs e) => PickOverlayColor(OriginalColorBox);

    private void PickTranslatedColor_Click(object sender, RoutedEventArgs e) => PickOverlayColor(TranslatedColorBox);

    private void PickCurrentTranslatedColor_Click(object sender, RoutedEventArgs e)
    {
        if (!_uiReady) return;
        if (CurrentColorAutoCheck.IsChecked == true) CurrentColorAutoCheck.IsChecked = false;
        PickOverlayColor(CurrentTranslatedColorBox);
    }

    private void CurrentColorAutoCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (!_uiReady || _updatingOverlayControls) return;
        var auto = CurrentColorAutoCheck.IsChecked == true;
        CurrentTranslatedColorBox.IsEnabled = !auto;
        if (auto && TryNormalizeOverlayColor(TranslatedColorBox.Text, out var translated))
            CurrentTranslatedColorBox.Text = OverlayVisualRules.DeriveCurrentTranslationColorHex(translated);
        UpdateOverlayColorSwatches();
    }

    private void PickBackgroundColor_Click(object sender, RoutedEventArgs e) => PickOverlayColor(BackgroundColorBox);
    private void PickVoiceTranscriptColor_Click(object sender, RoutedEventArgs e) => PickOverlayColor(VoiceTranscriptColorBox);

    private void PickOverlayColor(TextBox box)
    {
        if (!_uiReady) return;
        TryNormalizeOverlayColor(box.Text, out var hex);
        if (hex.Length == 0) hex = "#FFFFFF";
        using var dialog = new Forms.ColorDialog
        {
            FullOpen = true,
            AllowFullOpen = true,
            AnyColor = true,
            Color = Drawing.ColorTranslator.FromHtml(hex),
        };
        if (dialog.ShowDialog() != Forms.DialogResult.OK) return;
        box.Text = $"#{dialog.Color.R:X2}{dialog.Color.G:X2}{dialog.Color.B:X2}";
        ApplyOverlayColors_Click(this, new RoutedEventArgs());
    }

    private void UpdateOverlayColorSwatches()
    {
        if (OriginalColorSwatch is null) return;
        OriginalColorSwatch.Background = OverlayColorBrush(OriginalColorBox.Text, Color.FromRgb(0xBD, 0xD5, 0xF5));
        TranslatedColorSwatch.Background = OverlayColorBrush(TranslatedColorBox.Text, Colors.White);
        CurrentTranslatedColorSwatch.Background = OverlayColorBrush(CurrentTranslatedColorBox.Text, Color.FromRgb(0xFF, 0x66, 0xFF));
        BackgroundColorSwatch.Background = OverlayColorBrush(BackgroundColorBox.Text, Color.FromRgb(0x0A, 0x10, 0x1D));
        VoiceTranscriptColorSwatch.Background = OverlayColorBrush(VoiceTranscriptColorBox.Text, Color.FromRgb(0xBD, 0xD5, 0xF5));
    }

    private static Brush OverlayColorBrush(string? input, Color fallback)
    {
        if (TryNormalizeOverlayColor(input, out var hex))
        {
            try { return new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex)); }
            catch { }
        }

        return new SolidColorBrush(fallback);
    }

    private static bool TryNormalizeOverlayColor(string? input, out string color)
    {
        color = "";
        var text = (input ?? "").Trim();
        if (text.Length == 6) text = "#" + text;
        if (text.Length != 7 || text[0] != '#') return false;
        for (var i = 1; i < text.Length; i++)
        {
            if (!Uri.IsHexDigit(text[i])) return false;
        }

        color = "#" + text[1..].ToUpperInvariant();
        return true;
    }

    public async Task ShutdownAsync()
    {
        _processWatchTimer.Stop();
        AppServices.SettingsSaved -= OnSettingsSaved;
        if (_pipeline is not null || _captureBusy)
        {
            if (!_captureBusy)
            {
                await StopCaptureAsync();
            }
        }

        _overlay?.Close();
        _overlay = null;
    }

    /// <summary>Called when the user turns the subtitle module off; stops audio and overlay without destroying the page.</summary>
    public async Task SuspendAsync()
    {
        for (var i = 0; i < 60 && _captureBusy; i++) await Task.Delay(100);
        if (_pipeline is not null && !_captureBusy)
        {
            await StopCaptureAsync("字幕功能已关闭");
        }
        else if (!_captureBusy)
        {
            ShowIdleStatus("字幕功能已关闭", isError: false);
        }

        _overlay?.ClearAndHide();
    }
}
