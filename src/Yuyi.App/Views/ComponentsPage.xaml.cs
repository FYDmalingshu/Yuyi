using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using Yuyi.Core;
using Yuyi.App.Modules.Voice;
using Yuyi.Core.Components;
using Yuyi.Core.Logging;
using Yuyi.Core.Providers;
using Yuyi.Core.Settings;
using Yuyi.VoiceCore;
using Forms = System.Windows.Forms;

namespace Yuyi.App.Views;

public sealed class ComponentItemVm
{
    public string Kind { get; init; } = "";
    public string FileName { get; init; } = "";
    public string DisplayName { get; init; } = "";
    public string Description { get; init; } = "";
    public string SizeText { get; init; } = "";
    public string StateLabel { get; init; } = "";
    public Brush StateBackground { get; init; } = Brushes.Transparent;
    public Brush StateForeground { get; init; } = Brushes.White;
    public string InstallLabel { get; init; } = "";
    public Visibility InstallVisibility { get; init; }
    public Visibility InstalledVisibility { get; init; }
    public string SetDefaultLabel { get; init; } = "";
    public bool CanSetDefault { get; init; }
    public bool IsCustom { get; init; }
    public bool NeedsRepair { get; init; }
}

public sealed class RuntimeVersionRowVm
{
    public string VersionText { get; init; } = "";
    public string MetaText { get; init; } = "";
    public Visibility LatestVisibility { get; init; }
    public Visibility CurrentVisibility { get; init; }
    public string ActionLabel { get; init; } = "";
    public bool CanInstall { get; init; }
    public string Kind { get; init; } = "";
    public RuntimeLatestRelease? Release { get; init; }
}

public partial class ComponentsPage : UserControl
{
    private readonly ObservableCollection<ComponentItemVm> _whisperItems = new();
    private readonly ObservableCollection<ComponentItemVm> _llamaItems = new();
    private readonly ObservableCollection<ComponentItemVm> _qwenAsrItems = new();
    private bool _busy;
    private CancellationTokenSource? _downloadCts;
    private bool _migrationReminderDismissed;
    private bool _isDownloadingModel;
    private bool _discardPartialOnCancel;
    private bool _engineExpansionInitialized;
    private List<RuntimeLatestRelease> _whisperRuntimeVersions = new();
    private List<RuntimeLatestRelease> _llamaRuntimeVersions = new();
    private readonly HashSet<string> _queuedValidations = new(StringComparer.OrdinalIgnoreCase);
    private int _voiceboxStatusRefreshId;

    public ComponentsPage()
    {
        InitializeComponent();
        WhisperList.ItemsSource = _whisperItems;
        LlamaList.ItemsSource = _llamaItems;
        QwenAsrList.ItemsSource = _qwenAsrItems;
        RefreshView();
    }

    public void OnActivated()
    {
        _migrationReminderDismissed = false;
        if (!_busy) RefreshView();
    }

    private void RefreshButton_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        RefreshView();
        ShowMessage("检测完成。程序会识别上方目录中已有的兼容模型。", false);
    }

    private static string CurrentWhisperRuntimeTag() =>
        string.IsNullOrWhiteSpace(AppServices.Settings.WhisperRuntimeTag)
            ? OfflineEngineCatalog.WhisperRuntimeTag
            : AppServices.Settings.WhisperRuntimeTag;

    private static string CurrentLlamaRuntimeTag() =>
        string.IsNullOrWhiteSpace(AppServices.Settings.LlamaRuntimeTag)
            ? OfflineEngineCatalog.LlamaRuntimeTag
            : AppServices.Settings.LlamaRuntimeTag;

    private static string CurrentWhisperRuntimeLabel() =>
        string.IsNullOrWhiteSpace(AppServices.Settings.WhisperRuntimeTag)
            ? OfflineEngineCatalog.WhisperRuntimeVersion
            : $"whisper.cpp {AppServices.Settings.WhisperRuntimeTag} (win-x64)";

    private static string CurrentLlamaRuntimeLabel() =>
        string.IsNullOrWhiteSpace(AppServices.Settings.LlamaRuntimeTag)
            ? OfflineEngineCatalog.LlamaRuntimeVersion
            : $"llama.cpp {AppServices.Settings.LlamaRuntimeTag} (win-cpu-x64)";

    private async void CheckUpdatesButton_Click(object sender, RoutedEventArgs e)
    {
        if (_busy)
        {
            ShowMessage("当前正在下载或导入，请等当前任务结束（下载可点暂停）后再检查更新。", true);
            return;
        }
        CheckUpdatesButton.IsEnabled = false;
        UpdateSummaryText.Visibility = Visibility.Visible;
        UpdateSummaryText.Text = "正在联网检查上游最新版本，请稍候…";
        var lines = new List<string>();
        try
        {
            try
            {
                _whisperRuntimeVersions = (await OfflineUpdateService.CheckWhisperRuntimeVersionsAsync()).ToList();
                PopulateRuntimeVersionList("whisper");
                lines.Add(DescribeRuntimeVersions("Whisper 运行库", _whisperRuntimeVersions,
                    CurrentWhisperRuntimeTag(), CurrentWhisperRuntimeLabel()));
            }
            catch (Exception ex)
            {
                _whisperRuntimeVersions.Clear();
                WhisperVersionExpander.Visibility = Visibility.Collapsed;
                lines.Add("Whisper 运行库：检查失败（" + ex.Message + "）");
            }

            try
            {
                _llamaRuntimeVersions = (await OfflineUpdateService.CheckLlamaRuntimeVersionsAsync()).ToList();
                PopulateRuntimeVersionList("llama");
                lines.Add(DescribeRuntimeVersions("Qwen 翻译运行库（llama.cpp）", _llamaRuntimeVersions,
                    CurrentLlamaRuntimeTag(), CurrentLlamaRuntimeLabel()));
            }
            catch (Exception ex)
            {
                _llamaRuntimeVersions.Clear();
                LlamaVersionExpander.Visibility = Visibility.Collapsed;
                lines.Add("Qwen 翻译运行库（llama.cpp）：检查失败（" + ex.Message + "）");
            }

            try
            {
                var models = await OfflineUpdateService.CheckModelsAsync();
                lines.Add(DescribeModels(models));
            }
            catch (Exception ex)
            {
                lines.Add("模型上游文件：检查失败（" + ex.Message + "）");
            }
        }
        finally
        {
            lines.Insert(0, "检查时间：" + DateTime.Now.ToString("HH:mm:ss"));
            UpdateSummaryText.Text = string.Join("\n", lines);
            CheckUpdatesButton.IsEnabled = true;
        }
    }

    private static string DescribeRuntimeVersions(
        string label,
        IReadOnlyList<RuntimeLatestRelease> versions,
        string currentTag,
        string currentLabel)
    {
        if (versions.Count == 0) return label + "：没有找到可用版本。";
        var latest = versions[0];
        var published = latest.PublishedAt is DateTimeOffset date ? $"（{date:yyyy-MM-dd}）" : "";
        var hasNewer = !string.Equals(currentTag, latest.Tag, StringComparison.OrdinalIgnoreCase);
        return $"{label}：当前 {currentLabel}；找到 {versions.Count} 个可用版本，最新 {latest.VersionLabel}{published}" +
               (hasNewer ? "，有可更新版本——展开“可用版本”自行选择。" : "，已是最新版本。");
    }

    private void PopulateRuntimeVersionList(string kind)
    {
        var versions = kind == "whisper" ? _whisperRuntimeVersions : _llamaRuntimeVersions;
        var expander = kind == "whisper" ? WhisperVersionExpander : LlamaVersionExpander;
        var list = kind == "whisper" ? WhisperVersionList : LlamaVersionList as ItemsControl;
        if (versions.Count == 0)
        {
            expander.Visibility = Visibility.Collapsed;
            list?.ItemsSource = null;
            return;
        }

        var currentTag = kind == "whisper" ? CurrentWhisperRuntimeTag() : CurrentLlamaRuntimeTag();
        var currentLabel = kind == "whisper" ? CurrentWhisperRuntimeLabel() : CurrentLlamaRuntimeLabel();
        var rows = new List<RuntimeVersionRowVm>();
        var sawCurrent = false;
        for (var i = 0; i < versions.Count; i++)
        {
            var release = versions[i];
            var current = string.Equals(release.Tag, currentTag, StringComparison.OrdinalIgnoreCase);
            if (current) sawCurrent = true;
            var date = release.PublishedAt is DateTimeOffset published ? published.ToString("yyyy-MM-dd") : "日期未知";
            var size = release.SizeBytes > 0 ? ComponentProgress.FormatBytes(release.SizeBytes) : "大小未知";
            rows.Add(new RuntimeVersionRowVm
            {
                VersionText = release.Tag,
                MetaText = $"{date} · {size} · {release.AssetName}",
                LatestVisibility = i == 0 ? Visibility.Visible : Visibility.Collapsed,
                CurrentVisibility = current ? Visibility.Visible : Visibility.Collapsed,
                ActionLabel = current ? "当前版本" : release.CanInstall ? "安装此版本" : "无校验信息",
                CanInstall = !current && release.CanInstall,
                Kind = kind,
                Release = release,
            });
        }

        if (!sawCurrent)
        {
            rows.Add(new RuntimeVersionRowVm
            {
                VersionText = currentTag,
                MetaText = currentLabel + " · 当前内置/已安装版本（不在本次拉取的发布列表里）",
                CurrentVisibility = Visibility.Visible,
                ActionLabel = "当前版本",
                CanInstall = false,
                Kind = kind,
            });
        }

        expander.Header = $"可用版本（{rows.Count}）";
        expander.Visibility = Visibility.Visible;
        if (list is not null) list.ItemsSource = rows;
    }

    private static string DescribeModels(IReadOnlyList<ModelUpstreamStatus> models)
    {
        var same = models.Count(x => x.FoundUpstream && x.SameAsBundled);
        var changed = models.Where(x => x.FoundUpstream && !x.SameAsBundled).Select(x => x.DisplayName).ToList();
        var missing = models.Where(x => !x.FoundUpstream).Select(x => x.DisplayName).ToList();
        var builder = new StringBuilder();
        builder.Append($"模型文件：内置清单的 {models.Count} 个文件中，{same} 个与上游一致");
        if (changed.Count > 0) builder.Append($"，{changed.Count} 个上游文件有变化（{string.Join("、", changed)}）");
        if (missing.Count > 0) builder.Append($"，{missing.Count} 个未在上游找到（{string.Join("、", missing)}）");
        builder.Append("。");
        if (changed.Count > 0) builder.Append("内置版仍可离线使用；上游变化不会自动替换，可点对应“官网页面”查看最新信息。");
        if (missing.Count > 0 && changed.Count == 0) builder.Append("可能已改名或下架；内置版仍可离线使用。");
        return builder.ToString();
    }

    private async void InstallRuntimeVersionButton_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not RuntimeVersionRowVm row || row.Release is null) return;
        await InstallRuntimeVersionAsync(row.Kind, row.Release);
    }

    private async Task InstallRuntimeVersionAsync(string kind, RuntimeLatestRelease release)
    {
        if (_busy || !release.CanInstall) return;
        BeginImportUi(kind == "whisper" ? "安装 Whisper 运行库 " + release.Tag : "安装 llama.cpp 运行库 " + release.Tag,
            $"正在准备下载 {release.VersionLabel}…", "取消安装");
        var progress = new Progress<ComponentProgress>(p =>
        {
            if (!_busy) return;
            ProgressTitle.Text = p.Stage;
            ProgressDetail.Text = p.Detail;
            ProgressSize.Text = p.SizeText;
            DownloadProgress.Value = Math.Clamp(p.Fraction * 100, 0, 100);
        });
        try
        {
            if (kind == "whisper")
                await ComponentManager.InstallWhisperRuntimeUpdateAsync(release, progress, _downloadCts!.Token);
            else
                await ComponentManager.InstallLlamaRuntimeUpdateAsync(release, progress, _downloadCts!.Token);
            if (kind == "whisper") AppServices.Settings.WhisperRuntimeTag = release.Tag;
            else AppServices.Settings.LlamaRuntimeTag = release.Tag;
            AppServices.Save();
            ShowMessage($"运行库已切换为 {release.VersionLabel}，已安装的离线模型保留。如果这个版本出现异常，可在“可用版本”里重新选择旧版安装。", false);
            UpdateSummaryText.Text = $"已安装 {release.VersionLabel}。可以在“可用版本”里切换其他版本，或再次点“检查更新”刷新列表。";
        }
        catch (OperationCanceledException)
        {
            ShowMessage("运行库更新已取消，原运行库保持不变。", true);
        }
        catch (Exception ex)
        {
            AppLog.Error("offline runtime update failed", ex);
            ShowMessage("运行库更新失败：" + ex.Message, true);
        }
        finally
        {
            EndImportUi();
            RefreshView();
            PopulateRuntimeVersionList("whisper");
            PopulateRuntimeVersionList("llama");
        }
    }

    private void RefreshView()
    {
        var whisperRuntime = LocalEngineLocator.IsWhisperRuntimeInstalled;
        var llamaRuntime = LocalEngineLocator.IsLlamaRuntimeInstalled;
        var qwenAsrRuntime = LocalEngineLocator.IsQwenAsrRuntimeInstalled;
        var whisperRuntimeExists = Directory.Exists(LocalEngineLocator.WhisperRuntimeDirectory);
        var llamaRuntimeExists = Directory.Exists(LocalEngineLocator.LlamaRuntimeDirectory);
        var qwenAsrRuntimeExists = Directory.Exists(LocalEngineLocator.QwenAsrRuntimeDirectory);
        var whisperInstalled = LocalEngineLocator.GetInstalledWhisperModels();
        var llamaInstalled = LocalEngineLocator.GetInstalledLlamaModels();
        var qwenAsrInstalled = LocalEngineLocator.GetInstalledQwenAsrModels();

        WhisperRuntimeStatus.Text = whisperRuntime ? "运行库已就绪" : "未安装运行库";
        WhisperRuntimeStatus.Foreground = (Brush)FindResource(whisperRuntime ? "SuccessBrush" : "TextSecondaryBrush");
        WhisperRuntimeDetail.Text = whisperRuntime
            ? $"{CurrentWhisperRuntimeLabel()} · 检测到 {whisperInstalled.Count} 个模型文件"
            : $"选择下方任意 Whisper 模型时会一并下载官方运行库（约 7.6 MB）。模型目录：{LocalEngineLocator.WhisperModelsDirectory}";

        LlamaRuntimeStatus.Text = llamaRuntime ? "运行库已就绪" : "未安装运行库";
        LlamaRuntimeStatus.Foreground = (Brush)FindResource(llamaRuntime ? "SuccessBrush" : "TextSecondaryBrush");
        LlamaRuntimeDetail.Text = llamaRuntime
            ? $"{CurrentLlamaRuntimeLabel()} · 检测到 {llamaInstalled.Count} 个模型文件"
            : "选择下方任意 Qwen 模型时会一并下载官方 llama.cpp CPU 运行库。模型目录：" + LocalEngineLocator.LlamaModelsDirectory;

        WhisperRuntimeUninstallButton.Visibility = whisperRuntimeExists ? Visibility.Visible : Visibility.Collapsed;
        LlamaRuntimeUninstallButton.Visibility = llamaRuntimeExists ? Visibility.Visible : Visibility.Collapsed;

        QwenAsrRuntimeStatus.Text = qwenAsrRuntime ? "运行环境已就绪" : (qwenAsrRuntimeExists ? "运行环境不完整" : "未安装运行环境");
        QwenAsrRuntimeStatus.Foreground = (Brush)FindResource(qwenAsrRuntime ? "SuccessBrush" : (qwenAsrRuntimeExists ? "WarningBrush" : "TextSecondaryBrush"));
        QwenAsrRuntimeDetail.Text = qwenAsrRuntime
            ? $"{OfflineEngineCatalog.QwenAsrRuntimeVersion} · 检测到 {qwenAsrInstalled.Count} 个模型 · {LocalEngineLocator.QwenAsrRuntimeDirectory}"
            : (qwenAsrRuntimeExists
                ? "运行环境目录存在，但文件不完整；可以“重新下载/修复”或卸载后重装。"
                : $"需要单独下载约 143 MB 的运行环境和至少一个模型。目录：{LocalEngineLocator.QwenAsrRootDirectory}");
        QwenAsrRuntimeDownloadButton.Content = qwenAsrRuntimeExists ? "重新下载/修复" : "下载并安装";
        QwenAsrRuntimeUninstallButton.Visibility = qwenAsrRuntimeExists ? Visibility.Visible : Visibility.Collapsed;

        ApplyEngineHeaderStatus(WhisperEngineStatus, WhisperEngineStatusBadge, whisperInstalled.Count, whisperRuntime, whisperRuntimeExists, "运行库");
        ApplyEngineHeaderStatus(QwenAsrEngineStatus, QwenAsrEngineStatusBadge, qwenAsrInstalled.Count, qwenAsrRuntime, qwenAsrRuntimeExists, "运行环境");
        ApplyEngineHeaderStatus(LlamaEngineStatus, LlamaEngineStatusBadge, llamaInstalled.Count, llamaRuntime, llamaRuntimeExists, "运行库");

        var s = AppServices.Settings.Subtitle;
        var v = VoiceModuleServices.Settings;
        var activeWhisper = LocalEngineLocator.ResolveWhisperModel(s.SttConfigs["local-whisper"].Model);
        var activeLlama = LocalEngineLocator.ResolveLlamaModel(s.TranslationConfigs["local-llm"].Model);
        var selectedWhisper = s.SelectedSttEngine.Equals("local-whisper", StringComparison.OrdinalIgnoreCase);
        var selectedLlama = s.SelectedTranslationEngine.Equals("local-llm", StringComparison.OrdinalIgnoreCase);
        var selectedWhisperAny = selectedWhisper || v.SelectedSttEngine.Equals("local-whisper", StringComparison.OrdinalIgnoreCase);
        var selectedLlamaAny = selectedLlama || v.SelectedTranslationEngine.Equals("local-llm", StringComparison.OrdinalIgnoreCase);
        var selectedQwenAsrAny = s.SelectedSttEngine.Equals("local-qwen3-asr", StringComparison.OrdinalIgnoreCase) ||
                                v.SelectedSttEngine.Equals("local-qwen3-asr", StringComparison.OrdinalIgnoreCase);

        var validationPaths = new List<string>();
        _whisperItems.Clear();
        foreach (var spec in OfflineEngineCatalog.WhisperModels)
        {
            var modelPath = Path.Combine(LocalEngineLocator.WhisperModelsDirectory, spec.FileName);
            var installed = File.Exists(modelPath);
            var validation = installed ? LocalModelIntegrity.TryGetCached(modelPath) : null;
            if (installed && validation is null) validationPaths.Add(modelPath);
            var pending = installed && validation is null;
            var corrupt = installed && validation is { IsValid: false };
            var ready = installed && !pending && !corrupt && whisperRuntime;
            var isCurrent = selectedWhisper && activeWhisper is not null && Path.GetFileName(activeWhisper).Equals(spec.FileName, StringComparison.OrdinalIgnoreCase);
            string state, bgKey, fgKey, installLabel;
            Visibility installVisibility, installedVisibility;
            var needsRepair = false;
            if (!installed) { state = "未安装"; bgKey = "SurfaceRaisedBrush"; fgKey = "TextSecondaryBrush"; installLabel = "下载并安装"; installVisibility = Visibility.Visible; installedVisibility = Visibility.Collapsed; }
            else if (pending) { state = "正在校验…"; bgKey = "AccentSoftBrush"; fgKey = "AccentBrush"; installLabel = "正在校验"; installVisibility = Visibility.Collapsed; installedVisibility = Visibility.Visible; }
            else if (corrupt) { state = "文件损坏"; bgKey = "WarningSoftBrush"; fgKey = "WarningBrush"; installLabel = "重新下载/修复"; installVisibility = Visibility.Visible; installedVisibility = Visibility.Visible; needsRepair = true; }
            else if (!whisperRuntime) { state = "缺少运行库"; bgKey = "WarningSoftBrush"; fgKey = "WarningBrush"; installLabel = "补装运行库"; installVisibility = Visibility.Visible; installedVisibility = Visibility.Visible; }
            else { state = "已安装"; bgKey = "SuccessSoftBrush"; fgKey = "SuccessBrush"; installLabel = "已安装"; installVisibility = Visibility.Collapsed; installedVisibility = Visibility.Visible; }
            _whisperItems.Add(new ComponentItemVm
            {
                Kind = "whisper",
                FileName = spec.FileName,
                DisplayName = spec.DisplayName,
                Description = corrupt ? spec.Description + " 当前文件可能损坏或不是官方文件，已拒绝使用。" : spec.Description,
                SizeText = $"模型 {ComponentProgress.FormatBytes(spec.SizeBytes)}  ·  {spec.FileName}",
                StateLabel = state,
                StateBackground = (Brush)FindResource(bgKey),
                StateForeground = (Brush)FindResource(fgKey),
                InstallLabel = installLabel,
                InstallVisibility = installVisibility,
                InstalledVisibility = installedVisibility,
                NeedsRepair = needsRepair,
                SetDefaultLabel = isCurrent ? "当前字幕识别" : "设为字幕识别",
                CanSetDefault = !isCurrent,
            });
        }
        var builtInWhisperNames = OfflineEngineCatalog.WhisperModels.Select(x => x.FileName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var path in whisperInstalled.Where(p => !builtInWhisperNames.Contains(Path.GetFileName(p))))
        {
            var fileName = Path.GetFileName(path);
            var isCurrent = selectedWhisper && activeWhisper is not null && Path.GetFileName(activeWhisper).Equals(fileName, StringComparison.OrdinalIgnoreCase);
            long size = 0;
            try { size = new FileInfo(path).Length; } catch { }
            _whisperItems.Add(new ComponentItemVm
            {
                Kind = "whisper",
                FileName = fileName,
                IsCustom = true,
                DisplayName = "自定义 · " + fileName,
                Description = "你自己导入的 Whisper 模型（未验证）。是否支持中文、速度和效果取决于模型本身；语译不保证兼容性。",
                SizeText = $"{ComponentProgress.FormatBytes(size)} · {fileName}",
                StateLabel = whisperRuntime ? "自定义 · 未验证" : "缺少运行库",
                StateBackground = (Brush)FindResource(whisperRuntime ? "AccentSoftBrush" : "WarningSoftBrush"),
                StateForeground = (Brush)FindResource(whisperRuntime ? "AccentBrush" : "WarningBrush"),
                InstallVisibility = Visibility.Collapsed,
                InstalledVisibility = Visibility.Visible,
                SetDefaultLabel = isCurrent ? "当前字幕识别" : "设为字幕识别",
                CanSetDefault = whisperRuntime && !isCurrent,
            });
        }

        _llamaItems.Clear();
        foreach (var spec in OfflineEngineCatalog.LlamaModels)
        {
            var modelPath = Path.Combine(LocalEngineLocator.LlamaModelsDirectory, spec.FileName);
            var installed = File.Exists(modelPath);
            var validation = installed ? LocalModelIntegrity.TryGetCached(modelPath) : null;
            if (installed && validation is null) validationPaths.Add(modelPath);
            var pending = installed && validation is null;
            var corrupt = installed && validation is { IsValid: false };
            var ready = installed && !pending && !corrupt && llamaRuntime;
            var isCurrent = selectedLlama && activeLlama is not null && Path.GetFileName(activeLlama).Equals(spec.FileName, StringComparison.OrdinalIgnoreCase);
            string state, bgKey, fgKey, installLabel;
            Visibility installVisibility, installedVisibility;
            var needsRepair = false;
            if (!installed) { state = "未安装"; bgKey = "SurfaceRaisedBrush"; fgKey = "TextSecondaryBrush"; installLabel = "下载并安装"; installVisibility = Visibility.Visible; installedVisibility = Visibility.Collapsed; }
            else if (pending) { state = "正在校验…"; bgKey = "AccentSoftBrush"; fgKey = "AccentBrush"; installLabel = "正在校验"; installVisibility = Visibility.Collapsed; installedVisibility = Visibility.Visible; }
            else if (corrupt) { state = "文件损坏"; bgKey = "WarningSoftBrush"; fgKey = "WarningBrush"; installLabel = "重新下载/修复"; installVisibility = Visibility.Visible; installedVisibility = Visibility.Visible; needsRepair = true; }
            else if (!llamaRuntime) { state = "缺少运行库"; bgKey = "WarningSoftBrush"; fgKey = "WarningBrush"; installLabel = "补装运行库"; installVisibility = Visibility.Visible; installedVisibility = Visibility.Visible; }
            else { state = "已安装"; bgKey = "SuccessSoftBrush"; fgKey = "SuccessBrush"; installLabel = "已安装"; installVisibility = Visibility.Collapsed; installedVisibility = Visibility.Visible; }
            _llamaItems.Add(new ComponentItemVm
            {
                Kind = "llama",
                FileName = spec.FileName,
                DisplayName = spec.DisplayName,
                Description = corrupt ? spec.Description + " 当前文件可能损坏或不是官方文件，已拒绝使用。" : spec.Description,
                SizeText = $"模型 {ComponentProgress.FormatBytes(spec.SizeBytes)}  ·  {spec.FileName}",
                StateLabel = state,
                StateBackground = (Brush)FindResource(bgKey),
                StateForeground = (Brush)FindResource(fgKey),
                InstallLabel = installLabel,
                InstallVisibility = installVisibility,
                InstalledVisibility = installedVisibility,
                NeedsRepair = needsRepair,
                SetDefaultLabel = isCurrent ? "当前字幕翻译" : "设为字幕翻译",
                CanSetDefault = !isCurrent,
            });
        }
        var builtInLlamaNames = OfflineEngineCatalog.LlamaModels.Select(x => x.FileName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var path in llamaInstalled.Where(p => !builtInLlamaNames.Contains(Path.GetFileName(p))))
        {
            var fileName = Path.GetFileName(path);
            var isCurrent = selectedLlama && activeLlama is not null && Path.GetFileName(activeLlama).Equals(fileName, StringComparison.OrdinalIgnoreCase);
            long size = 0;
            try { size = new FileInfo(path).Length; } catch { }
            _llamaItems.Add(new ComponentItemVm
            {
                Kind = "llama",
                FileName = fileName,
                IsCustom = true,
                DisplayName = "自定义 · " + fileName,
                Description = "你自己导入的 GGUF 模型（未验证）。必须是 llama.cpp 可加载的指令对话模型；效果、速度和兼容性不保证。",
                SizeText = $"{ComponentProgress.FormatBytes(size)} · {fileName}",
                StateLabel = llamaRuntime ? "自定义 · 未验证" : "缺少运行库",
                StateBackground = (Brush)FindResource(llamaRuntime ? "AccentSoftBrush" : "WarningSoftBrush"),
                StateForeground = (Brush)FindResource(llamaRuntime ? "AccentBrush" : "WarningBrush"),
                InstallVisibility = Visibility.Collapsed,
                InstalledVisibility = Visibility.Visible,
                SetDefaultLabel = isCurrent ? "当前字幕翻译" : "设为字幕翻译",
                CanSetDefault = llamaRuntime && !isCurrent,
            });
        }

        _qwenAsrItems.Clear();
        foreach (var spec in OfflineEngineCatalog.QwenAsrModels)
        {
            var modelDirectory = LocalEngineLocator.QwenAsrModelDirectory(spec.FolderName);
            var exists = Directory.Exists(modelDirectory);
            var installed = LocalEngineLocator.IsQwenAsrModelInstalled(spec);
            var corrupt = exists && !installed;
            var isCurrent = s.SelectedSttEngine.Equals("local-qwen3-asr", StringComparison.OrdinalIgnoreCase) &&
                            LocalEngineLocator.ResolveQwenAsrModel(s.SttConfigs["local-qwen3-asr"].Model) is { } currentModel &&
                            OfflineEnginePaths.PathsEqual(currentModel, modelDirectory);
            string state, bgKey, fgKey, installLabel;
            Visibility installVisibility, installedVisibility;
            var needsRepair = false;
            if (!exists)
            {
                state = "未安装"; bgKey = "SurfaceRaisedBrush"; fgKey = "TextSecondaryBrush";
                installLabel = "下载并安装"; installVisibility = Visibility.Visible; installedVisibility = Visibility.Collapsed;
            }
            else if (corrupt)
            {
                state = "文件损坏"; bgKey = "WarningSoftBrush"; fgKey = "WarningBrush";
                installLabel = "重新下载/修复"; installVisibility = Visibility.Visible; installedVisibility = Visibility.Visible; needsRepair = true;
            }
            else if (!qwenAsrRuntime)
            {
                state = "缺少运行库"; bgKey = "WarningSoftBrush"; fgKey = "WarningBrush";
                installLabel = "补装运行库"; installVisibility = Visibility.Visible; installedVisibility = Visibility.Visible;
            }
            else
            {
                state = "已安装"; bgKey = "SuccessSoftBrush"; fgKey = "SuccessBrush";
                installLabel = "已安装"; installVisibility = Visibility.Collapsed; installedVisibility = Visibility.Visible;
            }

            var installSize = spec.Files.Sum(x => x.SizeBytes);
            _qwenAsrItems.Add(new ComponentItemVm
            {
                Kind = "qwen-asr",
                FileName = spec.FolderName,
                DisplayName = spec.DisplayName,
                Description = corrupt
                    ? spec.Description + " 当前模型文件不完整或已损坏，请重新下载/修复，或卸载。"
                    : spec.Description,
                SizeText = $"下载包 {ComponentProgress.FormatBytes(spec.SizeBytes)} · 安装后约 {ComponentProgress.FormatBytes(installSize)}",
                StateLabel = state,
                StateBackground = (Brush)FindResource(bgKey),
                StateForeground = (Brush)FindResource(fgKey),
                InstallLabel = installLabel,
                InstallVisibility = installVisibility,
                InstalledVisibility = installedVisibility,
                NeedsRepair = needsRepair,
                SetDefaultLabel = isCurrent ? "当前 Qwen 识别" : "使用这个 Qwen 模型",
                CanSetDefault = installed && !isCurrent,
            });
        }

        var allItems = _whisperItems.Concat(_llamaItems).Concat(_qwenAsrItems).ToList();
        var readyCount = allItems.Count(x => x.StateLabel is "已安装" or "自定义 · 未验证");
        var customCount = allItems.Count(x => x.IsCustom);
        var damagedCount = allItems.Count(x => x.NeedsRepair);
        var pendingCount = allItems.Count(x => x.StateLabel == "正在校验…");
        var message = readyCount == 0
            ? "当前没有检测到可用的离线模型。默认在线引擎不受影响；需要离线时再从下面选择一个下载。"
            : $"检测到 {readyCount} 个可用的离线模型。";
        if (customCount > 0) message += $"其中 {customCount} 个是自定义导入、未经官方校验的模型。";
        if (pendingCount > 0) message += " 正在校验模型文件完整性…";
        if (damagedCount > 0) message += $" {damagedCount} 个模型文件损坏，请点对应项的“重新下载/修复”。";
        message += " 同一时间只使用你选择的那个引擎。";
        DetectionMessage.Text = message;
        DetectionMessage.Foreground = (Brush)FindResource(readyCount == 0 && pendingCount == 0 ? "TextMutedBrush" : "TextSecondaryBrush");
        if (!_engineExpansionInitialized)
        {
            WhisperEngineExpander.IsExpanded = whisperInstalled.Count > 0 || selectedWhisperAny;
            QwenAsrEngineExpander.IsExpanded = qwenAsrInstalled.Count > 0 || selectedQwenAsrAny;
            LlamaEngineExpander.IsExpanded = llamaInstalled.Count > 0 || selectedLlamaAny;
            _engineExpansionInitialized = true;
        }
        UpdateEngineDirectoryUi();
        if (validationPaths.Count > 0) _ = ValidateModelsAsync(validationPaths);
        _ = RefreshVoiceboxStatusAsync();
    }

    private void ApplyEngineHeaderStatus(TextBlock text, Border badge, int installedModels, bool runtimeReady, bool runtimeExists, string runtimeName)
    {
        string label, backgroundKey, foregroundKey;
        if (installedModels > 0 && runtimeReady)
        {
            label = $"已安装 {installedModels} 个模型";
            backgroundKey = "SuccessSoftBrush";
            foregroundKey = "SuccessBrush";
        }
        else if (installedModels > 0)
        {
            label = "缺少" + runtimeName;
            backgroundKey = "WarningSoftBrush";
            foregroundKey = "WarningBrush";
        }
        else if (runtimeReady)
        {
            label = runtimeName + "已就绪";
            backgroundKey = "SuccessSoftBrush";
            foregroundKey = "SuccessBrush";
        }
        else if (runtimeExists)
        {
            label = runtimeName + "不完整";
            backgroundKey = "WarningSoftBrush";
            foregroundKey = "WarningBrush";
        }
        else
        {
            label = "未安装";
            backgroundKey = "SurfaceRaisedBrush";
            foregroundKey = "TextSecondaryBrush";
        }

        text.Text = label;
        text.Foreground = (Brush)FindResource(foregroundKey);
        badge.Background = (Brush)FindResource(backgroundKey);
    }

    private async Task ValidateModelsAsync(IReadOnlyList<string> paths)
    {
        var todo = new List<string>();
        foreach (var path in paths)
            if (_queuedValidations.Add(path)) todo.Add(path);
        if (todo.Count == 0) return;
        var changed = false;
        try
        {
            foreach (var path in todo)
            {
                try
                {
                    await LocalModelIntegrity.ValidateAsync(path).ConfigureAwait(true);
                    changed = true;
                }
                catch (OperationCanceledException) { }
                catch (Exception ex) { AppLog.Warn("model validation failed: " + ex.GetType().Name); }
                _queuedValidations.Remove(path);
            }
        }
        finally
        {
            foreach (var path in todo) _queuedValidations.Remove(path);
        }
        if (changed && !_busy) RefreshView();
    }

    private async Task RefreshVoiceboxStatusAsync()
    {
        var requestId = ++_voiceboxStatusRefreshId;
        var cfg = VoiceModuleServices.Settings.TtsConfigs.TryGetValue("voicebox-tts", out var voiceboxConfig)
            ? voiceboxConfig
            : new EngineConfig { Endpoint = VoiceboxService.DefaultSpeechEndpoint, Model = "tts-1" };
        VoiceboxStatusText.Text = "正在检测 Voicebox…";
        VoiceboxStatusText.Foreground = (Brush)FindResource("TextSecondaryBrush");
        VoiceboxDetailText.Text = "正在检查本机 Voicebox 安装状态和本地服务。";
        var connection = await VoiceboxService.CheckAsync(cfg);
        if (requestId != _voiceboxStatusRefreshId) return;
        var executable = VoiceboxService.FindExecutable(VoiceModuleServices.Settings);
        if (connection.Connected)
        {
            VoiceboxStatusText.Text = "服务已连接";
            VoiceboxStatusText.Foreground = (Brush)FindResource("SuccessBrush");
            VoiceboxDetailText.Text = (string.IsNullOrWhiteSpace(connection.Version) ? connection.Message : $"{connection.Message} 版本 {connection.Version}。")
                + " 音色、音调和高级效果请在 Voicebox 里设置。";
        }
        else if (!string.IsNullOrWhiteSpace(executable))
        {
            VoiceboxStatusText.Text = "已安装，但服务没有启动";
            VoiceboxStatusText.Foreground = (Brush)FindResource("WarningBrush");
            VoiceboxDetailText.Text = $"程序：{executable}。请先打开 Voicebox，等到它的本地服务就绪后再点“重新检测”。";
        }
        else
        {
            VoiceboxStatusText.Text = "未安装";
            VoiceboxStatusText.Foreground = (Brush)FindResource("TextSecondaryBrush");
            VoiceboxDetailText.Text = "点击“下载并安装…”会下载 Voicebox 官方安装包，校验 SHA-256 后由你确认安装。";
        }
        VoiceboxOpenSettingsButton.IsEnabled = connection.Connected || !string.IsNullOrWhiteSpace(executable);
    }

    private async void ImportWhisperDownloadedButton_Click(object sender, RoutedEventArgs e) => await ImportDownloadedModelAsync("whisper");

    private async void ImportLlamaDownloadedButton_Click(object sender, RoutedEventArgs e) => await ImportDownloadedModelAsync("llama");

    private async Task ImportDownloadedModelAsync(string kind)
    {
        if (_busy)
        {
            ShowMessage("当前有下载或导入任务。请先等它完成，再导入已下载的文件。", true);
            return;
        }
        var dialog = new OpenFileDialog
        {
            Title = kind == "whisper" ? "选择已下载的 Whisper 模型文件" : "选择已下载的 Qwen3 模型文件",
            CheckFileExists = true,
            Multiselect = false,
            Filter = kind == "whisper"
                ? "Whisper 模型 (*.bin)|*.bin|所有文件 (*.*)|*.*"
                : "Qwen 模型 (*.gguf)|*.gguf|所有文件 (*.*)|*.*",
        };
        if (dialog.ShowDialog() != true) return;
        var fileName = Path.GetFileName(dialog.FileName);
        var isBuiltIn = kind == "whisper"
            ? OfflineEngineCatalog.WhisperModels.Any(x => x.FileName.Equals(fileName, StringComparison.OrdinalIgnoreCase))
            : OfflineEngineCatalog.LlamaModels.Any(x => x.FileName.Equals(fileName, StringComparison.OrdinalIgnoreCase));
        if (isBuiltIn)
        {
            RefreshView();
            var item = (kind == "whisper" ? _whisperItems : _llamaItems).FirstOrDefault(x => x.FileName.Equals(fileName, StringComparison.OrdinalIgnoreCase));
            if (item is not null)
            {
                await RunModelImportAsync(item, dialog.FileName);
                return;
            }
        }
        await ImportCustomModelAsync(dialog.FileName);
    }

    private void ImportVoiceboxDownloadedButton_Click(object sender, RoutedEventArgs e)
    {
        if (_busy)
        {
            ShowMessage("当前有下载或导入任务。请先等它完成，再选择 Voicebox 安装包。", true);
            return;
        }
        var dialog = new OpenFileDialog
        {
            Title = "选择已下载的 Voicebox 安装包或已安装的 Voicebox.exe",
            CheckFileExists = true,
            Multiselect = false,
            Filter = "Voicebox 安装包或程序 (*.msi;*.exe)|*.msi;*.exe|所有文件 (*.*)|*.*",
        };
        if (dialog.ShowDialog() != true) return;
        var path = dialog.FileName;
        var name = Path.GetFileName(path);
        var ext = Path.GetExtension(path).ToLowerInvariant();
        if (!name.Contains("voicebox", StringComparison.OrdinalIgnoreCase))
        {
            ShowMessage("请选择 Voicebox 的安装包（.msi）或 Voicebox.exe。", true);
            return;
        }

        if (ext == ".exe" && name.Equals("Voicebox.exe", StringComparison.OrdinalIgnoreCase))
        {
            VoiceModuleServices.Settings.VoiceboxExecutablePath = path;
            VoiceModuleServices.Save();
            ShowMessage("已记录 Voicebox 程序路径。点击“打开 TTS 设置”即可打开它。", false);
            _ = RefreshVoiceboxStatusAsync();
            return;
        }

        if (ext is ".msi" or ".exe")
        {
            var confirm = MessageBox.Show(
                "即将打开所选的 Voicebox 安装包/安装程序。安装过程由 Voicebox 自己的安装向导处理，语译不会静默安装。\n\n继续吗？",
                "打开 Voicebox 安装程序", MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (confirm != MessageBoxResult.Yes) return;
            try
            {
                Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
                ShowMessage("已打开 Voicebox 安装程序。安装完成后回到这里点“重新检测”。", false);
            }
            catch (Exception ex)
            {
                ShowMessage("无法打开 Voicebox 安装程序：" + ex.Message, true);
            }
            return;
        }
        ShowMessage("Voicebox 只支持选择 .msi 安装包或 Voicebox.exe。", true);
    }

    private async void VoiceboxDownloadButton_Click(object sender, RoutedEventArgs e)
    {
        if (_busy)
        {
            ShowMessage("当前有下载或导入任务，请等它结束再下载 Voicebox。", true);
            return;
        }
        _isDownloadingModel = false;
        BeginImportUi("准备下载 Voicebox…", "正在查询 Voicebox 官方最新版本…", "取消下载");
        try
        {
            var release = await VoiceboxService.GetLatestInstallerAsync(_downloadCts!.Token);
            ProgressTitle.Text = $"下载 Voicebox {release.TagName}";
            ProgressDetail.Text = "正在下载官方安装包，完成后会校验 SHA-256。";
            var progress = new Progress<VoiceboxDownloadProgress>(p =>
            {
                if (!_busy) return;
                DownloadProgress.Value = p.Total > 0 ? Math.Clamp(p.Bytes * 100.0 / p.Total, 0, 100) : 0;
                ProgressSize.Text = $"{ComponentProgress.FormatBytes(p.Bytes)} / {ComponentProgress.FormatBytes(p.Total)}";
            });
            var path = await VoiceboxService.DownloadInstallerAsync(release, progress, _downloadCts.Token);
            ProgressDetail.Text = "下载完成，SHA-256 校验通过。";
            var answer = MessageBox.Show(
                $"Voicebox {release.TagName} 安装包已下载到：\n{path}\n\nSHA-256 校验通过。现在打开安装程序吗？\n安装过程由 Voicebox 自己的安装向导处理。",
                "Voicebox 安装包", MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (answer == MessageBoxResult.Yes)
            {
                try
                {
                    Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
                    ShowMessage("已打开 Voicebox 安装程序。安装完成后回到这里点“重新检测”。", false);
                }
                catch (Exception ex)
                {
                    ShowMessage("安装包已下载并通过校验，但无法打开安装程序：" + ex.Message + "\n文件位置：" + path, true);
                }
            }
            else
            {
                ShowMessage("Voicebox 安装包已下载并通过 SHA-256 校验，可稍后点击“+ 导入本地已下载…”打开它。", false);
            }
            UpdateSummaryText.Visibility = Visibility.Visible;
            UpdateSummaryText.Text = $"Voicebox 安装包已保存到：{path}";
        }
        catch (OperationCanceledException)
        {
            ShowMessage("Voicebox 下载已取消，未完成的临时文件已清理。", true);
        }
        catch (Exception ex)
        {
            AppLog.Error("voicebox installer download failed", ex);
            ShowMessage("Voicebox 下载失败：" + ex.Message, true);
        }
        finally
        {
            EndImportUi();
            RefreshView();
        }
    }

    private void VoiceboxUninstallButton_Click(object sender, RoutedEventArgs e)
    {
        if (_busy)
        {
            ShowMessage("当前有下载或导入任务，请等它结束再操作 Voicebox。", true);
            return;
        }
        var confirm = MessageBox.Show(
            "将打开 Voicebox 自己的卸载程序。卸载由 Voicebox 的安装向导处理，语译不会静默删除它。\n\n继续吗？",
            "卸载 Voicebox", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (confirm != MessageBoxResult.Yes) return;
        var ok = VoiceboxService.TryOpenUninstaller(out var message);
        ShowMessage(message, !ok);
        _ = RefreshVoiceboxStatusAsync();
    }

    private void VoiceboxOpenSettingsButton_Click(object sender, RoutedEventArgs e)
    {
        var ok = VoiceboxService.TryOpenSettings(VoiceModuleServices.Settings, out var message);
        ShowMessage(message, !ok);
        _ = RefreshVoiceboxStatusAsync();
    }

    private void VoiceboxOfficialPageButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo(VoiceboxService.DownloadPageUrl) { UseShellExecute = true });
            ShowMessage("已在浏览器打开 Voicebox 官方页面。", false);
        }
        catch (Exception ex)
        {
            ShowMessage("无法打开浏览器，请手动访问：" + VoiceboxService.DownloadPageUrl + "（" + ex.Message + "）", true);
        }
    }

    private void VoiceboxRefreshButton_Click(object sender, RoutedEventArgs e)
    {
        RefreshView();
        ShowMessage("正在重新检测本地引擎和 Voicebox 服务。", false);
    }

    private void UpdateEngineDirectoryUi()
    {
        EngineDirectoryText.Text = OfflineEnginePaths.Root;
        ResetEngineDirectoryButton.IsEnabled = OfflineEnginePaths.IsCustom;
        var legacy = OfflineEnginePaths.UsingLegacy && OfflineEngineMigration.LegacyEnginesPresent();
        MigrationCard.Visibility = legacy && !_migrationReminderDismissed ? Visibility.Visible : Visibility.Collapsed;
        if (legacy)
        {
            MigrationText.Text = $"检测到旧版 userdata 中的离线引擎（{AppPaths.Root}）。不会自动移动大文件；当前暂时继续使用旧目录中的引擎。\n目标引擎目录：{OfflineEnginePaths.TargetRoot}\n迁移完成前会保留旧文件，期间仍可继续使用旧引擎。";
            EngineDirectoryHint.Text = _migrationReminderDismissed
                ? "你已选择暂不迁移：当前继续使用旧 userdata 中的离线引擎；下次打开本页会再次提醒。"
                : "当前临时使用旧版 userdata 中的离线引擎；迁移完成后将改用当前目标引擎目录。";
        }
        else if (OfflineEnginePaths.IsCustom)
        {
            EngineDirectoryHint.Text = OfflineEnginePaths.TargetInsideProgramDirectory
                ? "自定义目录位于语译程序文件夹内：删除整个语译文件夹时，离线模型和运行库会随它一起删除。设置和密钥仍保存在 userdata。"
                : "自定义目录在语译程序文件夹之外：删除、移动或升级语译都不会删除这里的模型和运行库，以后不用时需要你单独清理此目录。设置和密钥仍保存在 userdata。";
        }
        else
        {
            EngineDirectoryHint.Text = "默认目录位于语译程序文件夹内：删除整个语译文件夹时，离线模型和运行库会一起删除。设置和密钥仍保存在 userdata。Whisper/llama 模型在 models 下，运行库在 runtimes 下；Qwen3-ASR 的 py310 和 models 在 qwen3-asr 下。";
        }
    }

    private void OpenEngineDirectory_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(OfflineEnginePaths.Root);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{OfflineEnginePaths.Root}\"") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            ShowMessage("无法打开离线引擎目录：" + ex.Message, true);
        }
    }

    private void ChangeEngineDirectory_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        using var dialog = new Forms.FolderBrowserDialog
        {
            Description = "选择离线引擎目录（模型和运行库会保存在这里）",
            UseDescriptionForTitle = true,
            ShowNewFolderButton = true,
            SelectedPath = OfflineEnginePaths.TargetRoot,
        };
        if (dialog.ShowDialog() != Forms.DialogResult.OK) return;
        ApplyEngineDirectoryChoice(dialog.SelectedPath);
    }

    private void ResetEngineDirectory_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || !OfflineEnginePaths.IsCustom) return;
        ApplyEngineDirectoryChoice(OfflineEnginePaths.DefaultRoot);
    }

    private void ApplyEngineDirectoryChoice(string selectedPath)
    {
        string fullPath;
        try { fullPath = Path.GetFullPath(selectedPath); }
        catch (Exception ex)
        {
            ShowMessage("无效的目录：" + ex.Message, true);
            return;
        }

        if (OfflineEnginePaths.PathsEqual(fullPath, OfflineEnginePaths.TargetRoot))
        {
            ShowMessage("已经在使用这个离线引擎目录。", false);
            return;
        }

        var inside = OfflineEnginePaths.IsInsideProgramDirectory(fullPath);
        var warning = inside
            ? $"所选目录在语译程序文件夹内：\n{fullPath}\n\n删除整个语译文件夹时，这里的离线模型和运行库会随它一起删除。"
            : $"所选目录在语译程序文件夹之外：\n{fullPath}\n\n删除、移动或升级语译都不会删除这里的模型和运行库；以后不再使用时，需要你单独清理这个目录。";
        warning += "\n\n设置和密钥仍保存在语译的 userdata 里。\n\n确定使用这个目录吗？";
        if (MessageBox.Show(warning, "离线引擎目录", MessageBoxButton.OKCancel, MessageBoxImage.Warning) != MessageBoxResult.OK)
            return;

        var previousRoot = OfflineEnginePaths.Root;
        var hadEngines = OfflineEngineMigration.HasEngineFiles(previousRoot);
        AppServices.Settings.OfflineEnginesDirectory =
            OfflineEnginePaths.PathsEqual(fullPath, OfflineEnginePaths.DefaultRoot) ? "" : fullPath;
        AppServices.Save();
        RefreshView();
        var text = "离线引擎目录已保存：" + OfflineEnginePaths.Root;
        if (OfflineEnginePaths.UsingLegacy)
            text += "。仍有旧版引擎尚未迁移，暂时继续使用旧目录；请先在上方迁移。";
        else if (hadEngines && !OfflineEnginePaths.PathsEqual(previousRoot, OfflineEnginePaths.Root))
            text += "。旧目录里的离线引擎不会自动移动，旧文件仍在原处；需要时请手动复制或重新下载。";
        ShowMessage(text, false);
    }

    private void LaterMigrationButton_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        _migrationReminderDismissed = true;
        RefreshView();
        ShowMessage("已暂不迁移：语译会继续使用旧 userdata 中的离线引擎，旧文件保持原位。再次打开本页时会重新提醒。", false);
    }

    private async void MigrateButton_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        if (!OfflineEnginePaths.UsingLegacy || !OfflineEngineMigration.LegacyEnginesPresent()) return;
        var message = $"将把旧版 userdata 中的离线引擎迁移到：\n{OfflineEnginePaths.TargetRoot}\n\n" +
                      "会复制模型和运行库，全部复制成功后才删除旧文件；可中途取消，取消时旧文件不会删除。\n" +
                      "迁移前建议先停止正在监听的字幕/语音转译，避免本地引擎文件被占用。\n\n确定开始迁移吗？";
        if (MessageBox.Show(message, "迁移离线引擎", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK)
            return;
        await MigrateLegacyEnginesAsync();
    }

    private async Task MigrateLegacyEnginesAsync()
    {
        _busy = true;
        _downloadCts = new CancellationTokenSource();
        WhisperList.IsEnabled = false;
        LlamaList.IsEnabled = false;
        RefreshButton.IsEnabled = false;
        MessageCard.Visibility = Visibility.Collapsed;
        ProgressCard.Visibility = Visibility.Visible;
        DownloadProgress.Value = 0;
        ProgressTitle.Text = "准备迁移离线引擎…";
        ProgressDetail.Text = "正在统计旧版离线引擎文件…";
        ProgressSize.Text = "";
        CancelDownloadButton.IsEnabled = true;
        CancelDownloadButton.Content = "取消迁移";
        PauseDownloadButton.Visibility = Visibility.Collapsed;
        var progress = new Progress<ComponentProgress>(p =>
        {
            if (!_busy) return;
            ProgressTitle.Text = p.Stage;
            ProgressDetail.Text = p.Detail;
            ProgressSize.Text = p.SizeText;
            DownloadProgress.Value = Math.Clamp(p.Fraction * 100, 0, 100);
        });
        try
        {
            var allRemoved = await OfflineEngineMigration.MigrateLegacyAsync(progress, _downloadCts.Token);
            OfflineEnginePaths.SetLegacyFallback(false);
            AppServices.Save();
            _migrationReminderDismissed = false;
            ShowMessage(allRemoved
                ? "旧版离线引擎已迁移到新目录，旧文件已清理。现在直接使用新的引擎目录。"
                : "离线引擎已复制到新目录并可检测；旧目录仍有文件未能删除，可稍后手动清理。现在使用新的引擎目录。", false);
        }
        catch (OperationCanceledException)
        {
            ShowMessage("迁移已取消。已经复制的部分留在新目录，旧文件没有删除；可以稍后重试迁移。", true);
        }
        catch (Exception ex)
        {
            AppLog.Error("offline engine migration failed", ex);
            ShowMessage("迁移失败：" + ex.Message, true);
        }
        finally
        {
            _busy = false;
            _downloadCts?.Dispose();
            _downloadCts = null;
            ProgressCard.Visibility = Visibility.Collapsed;
            CancelDownloadButton.Content = "取消下载";
            PauseDownloadButton.Visibility = Visibility.Collapsed;
            WhisperList.IsEnabled = true;
            LlamaList.IsEnabled = true;
            RefreshButton.IsEnabled = true;
            RefreshView();
        }
    }

    private void ManualDownloadButton_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not ComponentItemVm item) return;
        var url = item.Kind switch
        {
            "whisper" => OfflineEngineCatalog.WhisperModels.FirstOrDefault(x => x.FileName == item.FileName)?.DownloadUrl,
            "qwen-asr" => OfflineEngineCatalog.QwenAsrModels.FirstOrDefault(x => x.FolderName == item.FileName)?.DownloadUrl,
            _ => OfflineEngineCatalog.LlamaModels.FirstOrDefault(x => x.FileName == item.FileName)?.DownloadUrl,
        };
        OpenDownloadPage(url ?? "", item.DisplayName + " 下载地址");
    }

    private void OpenModelOfficialPage_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not ComponentItemVm item) return;
        var url = item.Kind switch
        {
            "whisper" => OfflineEngineCatalog.WhisperModels.FirstOrDefault(x => x.FileName == item.FileName)?.PageUrl,
            "qwen-asr" => OfflineEngineCatalog.QwenAsrModels.FirstOrDefault(x => x.FolderName == item.FileName)?.PageUrl,
            _ => OfflineEngineCatalog.LlamaModels.FirstOrDefault(x => x.FileName == item.FileName)?.PageUrl,
        };
        OpenDownloadPage(url ?? "", item.DisplayName + " 官方页面");
    }

    private void ManualRuntimeDownloadButton_Click(object sender, RoutedEventArgs e)
    {
        var kind = (sender as FrameworkElement)?.Tag as string;
        var url = kind switch
        {
            "qwen-asr" => OfflineEngineCatalog.QwenAsrRuntimeUrl,
            "whisper" => OfflineEngineCatalog.WhisperRuntimeUrl,
            _ => OfflineEngineCatalog.LlamaRuntimeUrl,
        };
        var label = kind switch
        {
            "qwen-asr" => "Qwen3-ASR 运行环境下载地址",
            "whisper" => "Whisper 运行库下载地址",
            _ => "llama.cpp 运行库下载地址",
        };
        OpenDownloadPage(url, label);
    }

    private void OpenRuntimeOfficialPage_Click(object sender, RoutedEventArgs e)
    {
        var kind = (sender as FrameworkElement)?.Tag as string;
        var url = kind switch
        {
            "qwen-asr" => OfflineEngineCatalog.QwenAsrRuntimePageUrl,
            "whisper" => OfflineEngineCatalog.WhisperRuntimePageUrl,
            _ => OfflineEngineCatalog.LlamaRuntimePageUrl,
        };
        var label = kind switch
        {
            "qwen-asr" => "Qwen3-ASR 官方项目页",
            "whisper" => "whisper.cpp 官方发布页",
            _ => "llama.cpp 官方发布页",
        };
        OpenDownloadPage(url, label);
    }

    private void OpenDownloadPage(string url, string label)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            ShowMessage("没有可用的下载地址。", true);
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            ShowMessage("已在浏览器打开" + label + "。下载完成后回到这里点“导入已下载文件…”或“导入运行库…”，选择下载到的文件。", false);
        }
        catch (Exception ex)
        {
            ShowMessage("无法打开浏览器，请手动下载：" + url + "（" + ex.Message + "）", true);
        }
    }

    private async void ImportModelButton_Click(object sender, RoutedEventArgs e)
    {
        if (_busy)
        {
            ShowMessage("当前有下载或导入任务。请先暂停或等它完成，再导入已下载的文件。", true);
            return;
        }
        if ((sender as FrameworkElement)?.DataContext is not ComponentItemVm item) return;
        var dialog = new OpenFileDialog
        {
            Title = "选择已下载的“" + item.DisplayName + "”模型文件",
            CheckFileExists = true,
            Multiselect = false,
            Filter = item.Kind switch
            {
                "whisper" => "Whisper 模型 (*.bin)|*.bin|所有文件 (*.*)|*.*",
                "qwen-asr" => "Qwen3-ASR 模型压缩包 (*.zip)|*.zip|所有文件 (*.*)|*.*",
                _ => "Qwen 模型 (*.gguf)|*.gguf|所有文件 (*.*)|*.*",
            },
        };
        if (dialog.ShowDialog() != true) return;
        await RunModelImportAsync(item, dialog.FileName);
    }

    private async Task RunModelImportAsync(ComponentItemVm item, string sourcePath)
    {
        BeginImportUi(item.Kind switch
            {
                "whisper" => "导入 Whisper 离线识别模型",
                "qwen-asr" => "导入 Qwen3-ASR 语音识别模型",
                _ => "导入 Qwen 离线翻译模型",
            },
            "正在校验所选文件的大小和 SHA-256…", "取消导入");
        var succeeded = false;
        var progress = new Progress<ComponentProgress>(p =>
        {
            if (!_busy) return;
            ProgressTitle.Text = p.Stage;
            ProgressDetail.Text = p.Detail;
            ProgressSize.Text = p.SizeText;
            DownloadProgress.Value = Math.Clamp(p.Fraction * 100, 0, 100);
        });
        try
        {
            if (item.Kind == "whisper")
            {
                var spec = OfflineEngineCatalog.WhisperModels.First(x => x.FileName == item.FileName);
                await ComponentManager.ImportWhisperModelAsync(spec, sourcePath, progress, _downloadCts!.Token);
                var runtimeReady = LocalEngineLocator.IsWhisperRuntimeInstalled;
                ShowMessage(runtimeReady
                ? $"“{item.DisplayName}”已校验并导入。请到左侧“识别引擎”页选择“Whisper 离线识别”，再选择这个模型。"
                : $"“{item.DisplayName}”已校验并导入；识别运行库还没装。请点这一项右边的“补装运行库”，装好后再到“识别引擎”页选择这个模型。", false);
            }
            else if (item.Kind == "qwen-asr")
            {
                var spec = OfflineEngineCatalog.QwenAsrModels.First(x => x.FolderName == item.FileName);
                await ComponentManager.ImportQwenAsrModelAsync(spec, sourcePath, progress, _downloadCts!.Token);
                AutoFillQwenAsrPaths(spec.FolderName);
                ShowMessage(LocalEngineLocator.IsQwenAsrRuntimeInstalled
                    ? $"“{item.DisplayName}”已校验并导入，Qwen 路径已自动填入识别引擎和语音转译。"
                    : $"“{item.DisplayName}”已校验并导入；Qwen3-ASR 运行环境还没装。请点这一项右边的“补装运行库”，装好后再到“识别引擎”页选择它。", false);
            }
            else
            {
                var spec = OfflineEngineCatalog.LlamaModels.First(x => x.FileName == item.FileName);
                await ComponentManager.ImportLlamaModelAsync(spec, sourcePath, progress, _downloadCts!.Token);
                var runtimeReady = LocalEngineLocator.IsLlamaRuntimeInstalled;
                ShowMessage(runtimeReady
                ? $"“{item.DisplayName}”已校验并导入。请到左侧“翻译引擎”页选择“Qwen 离线翻译”，再选择这个模型。"
                : $"“{item.DisplayName}”已校验并导入；翻译运行库还没装。请点这一项右边的“补装运行库”，装好后再到“翻译引擎”页选择这个模型。", false);
            }
            succeeded = true;
        }
        catch (OperationCanceledException)
        {
            ShowMessage("导入已取消；目标目录没有被改写。", true);
        }
        catch (Exception ex)
        {
            AppLog.Error("offline model import failed", ex);
            ShowMessage("导入失败：" + ex.Message, true);
        }
        finally
        {
            EndImportUi();
            RefreshView();
            if (succeeded) ScrollToComponent(item.Kind, item.FileName);
        }
    }

    private void ScrollToComponent(string kind, string fileName)
    {
        var list = kind switch
        {
            "whisper" => WhisperList,
            "qwen-asr" => QwenAsrList,
            _ => LlamaList,
        };
        var items = kind switch
        {
            "whisper" => _whisperItems,
            "qwen-asr" => _qwenAsrItems,
            _ => _llamaItems,
        };
        var item = items.FirstOrDefault(x => string.Equals(x.FileName, fileName, StringComparison.OrdinalIgnoreCase));
        if (item is null) return;
        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (list.ItemContainerGenerator.ContainerFromItem(item) is FrameworkElement container)
                container.BringIntoView();
        }));
    }

    /// <summary>Handles files dropped anywhere on the main window (already switched to this page).</summary>
    public async Task HandleDroppedFilesAsync(string[] files)
    {
        if (files.Length == 0) return;
        if (files.Length > 1)
        {
            ShowMessage("一次请拖入一个文件：模型 .bin / .gguf，或运行库 .zip。请逐个拖入。", true);
            return;
        }

        if (_busy)
        {
            ShowMessage("当前正在下载或导入。请先暂停或等当前任务结束，再把文件拖进来。", true);
            return;
        }

        var path = files[0];
        if (!File.Exists(path))
        {
            ShowMessage("找不到拖入的文件。", true);
            return;
        }

        var size = new FileInfo(path).Length;
        var extension = Path.GetExtension(path).ToLowerInvariant();
        if (extension == ".bin")
        {
            var spec = OfflineEngineCatalog.WhisperModels.FirstOrDefault(x => x.SizeBytes == size);
            if (spec is null)
            {
                await ImportCustomModelAsync(path);
                return;
            }
            RefreshView();
            var item = _whisperItems.FirstOrDefault(x => x.FileName == spec.FileName);
            if (item is not null) await RunModelImportAsync(item, path);
            return;
        }

        if (extension == ".gguf")
        {
            var spec = OfflineEngineCatalog.LlamaModels.FirstOrDefault(x => x.SizeBytes == size);
            if (spec is null)
            {
                await ImportCustomModelAsync(path);
                return;
            }
            RefreshView();
            var item = _llamaItems.FirstOrDefault(x => x.FileName == spec.FileName);
            if (item is not null) await RunModelImportAsync(item, path);
            return;
        }

        if (extension == ".zip" && size == OfflineEngineCatalog.WhisperRuntimeZipBytes)
        {
            await RunRuntimeImportAsync("whisper", path);
            return;
        }
        if (extension == ".zip" && size == OfflineEngineCatalog.LlamaRuntimeZipBytes)
        {
            await RunRuntimeImportAsync("llama", path);
            return;
        }
        if (extension == ".zip" && size == OfflineEngineCatalog.QwenAsrRuntimeZipBytes)
        {
            await RunRuntimeImportAsync("qwen-asr", path);
            return;
        }
        var qwenSpec = extension == ".zip"
            ? OfflineEngineCatalog.QwenAsrModels.FirstOrDefault(x => x.SizeBytes == size)
            : null;
        if (qwenSpec is not null)
        {
            RefreshView();
            var qwenItem = _qwenAsrItems.FirstOrDefault(x => x.FileName.Equals(qwenSpec.FolderName, StringComparison.OrdinalIgnoreCase));
            if (qwenItem is not null)
            {
                await RunModelImportAsync(qwenItem, path);
                return;
            }
        }
        if (extension == ".zip")
        {
            ShowMessage("这个 .zip 的大小与内置组件清单不一致：它不是受支持的 Whisper 运行库、llama.cpp 运行库、Qwen3-ASR 运行环境或 Qwen3-ASR 模型压缩包。", true);
            return;
        }

        ShowMessage("只能拖入模型文件（.bin / .gguf）或受支持的 .zip 运行库/Qwen3-ASR 压缩包。", true);
    }

    private async void ImportCustomModelButton_Click(object sender, RoutedEventArgs e)
    {
        if (_busy)
        {
            ShowMessage("当前有下载或导入任务。请先等它结束，再导入自定义模型。", true);
            return;
        }
        var dialog = new OpenFileDialog
        {
            Title = "导入自定义模型（未验证）",
            Filter = "Whisper .bin 或 llama.cpp .gguf (*.bin;*.gguf)|*.bin;*.gguf|所有文件 (*.*)|*.*",
            CheckFileExists = true,
            Multiselect = false,
        };
        if (dialog.ShowDialog() != true) return;
        await ImportCustomModelAsync(dialog.FileName);
    }

    private async Task ImportCustomModelAsync(string sourcePath)
    {
        if (_busy)
        {
            ShowMessage("当前有下载或导入任务。请先等它结束，再导入自定义模型。", true);
            return;
        }
        if (!File.Exists(sourcePath))
        {
            ShowMessage("找不到要导入的模型文件。", true);
            return;
        }

        var extension = Path.GetExtension(sourcePath).ToLowerInvariant();
        if (extension is not (".bin" or ".gguf"))
        {
            ShowMessage("自定义模型只支持 .bin（Whisper）或 .gguf（llama.cpp）文件。", true);
            return;
        }
        var kind = extension == ".bin" ? "whisper" : "llama";
        var fileName = Path.GetFileName(sourcePath);
        var isBuiltInName = kind == "whisper"
            ? OfflineEngineCatalog.WhisperModels.Any(x => x.FileName.Equals(fileName, StringComparison.OrdinalIgnoreCase))
            : OfflineEngineCatalog.LlamaModels.Any(x => x.FileName.Equals(fileName, StringComparison.OrdinalIgnoreCase));
        if (isBuiltInName)
        {
            ShowMessage("这个文件名属于内置模型，但文件大小与内置清单不一致。不能用它覆盖内置模型；请将文件改名后作为自定义模型导入，或重新下载完整的官方文件。", true);
            return;
        }

        var directory = kind == "whisper" ? LocalEngineLocator.WhisperModelsDirectory : LocalEngineLocator.LlamaModelsDirectory;
        var destination = Path.Combine(directory, fileName);
        if (Path.GetFullPath(sourcePath).Equals(Path.GetFullPath(destination), StringComparison.OrdinalIgnoreCase))
        {
            ShowMessage("这个文件已经在离线模型目录里。", false);
            return;
        }

        if (File.Exists(destination))
        {
            var overwrite = MessageBox.Show(
                $"模型目录里已经有同名文件：\n{fileName}\n\n继续会用你选择的文件覆盖它，是否继续？",
                "导入自定义模型", MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (overwrite != MessageBoxResult.Yes) return;
        }

        var confirm = MessageBox.Show(
            $"即将导入自定义模型：\n{fileName}\n\n这不是内置清单里的模型，无法核对 SHA-256，也没有经过兼容性和效果测试。语言能力、速度、内存占用和能否使用取决于模型本身。\n\n" +
            (kind == "whisper"
                ? "如果它不是多语言模型（例如文件名带 .en），仍然不能可靠识别中文。"
                : "它必须是 llama.cpp 可加载的指令对话 GGUF 模型；任意 GGUF 不保证能翻译。") +
            "\n\n继续导入吗？",
            "导入自定义模型（未验证）", MessageBoxButton.YesNo, MessageBoxImage.Warning);
        if (confirm != MessageBoxResult.Yes) return;

        _busy = true;
        RefreshButton.IsEnabled = false;
        ImportWhisperDownloadedButton.IsEnabled = false;
        ImportLlamaDownloadedButton.IsEnabled = false;
        ImportVoiceboxDownloadedButton.IsEnabled = false;
        VoiceboxDownloadButton.IsEnabled = false;
        WhisperList.IsEnabled = false;
        LlamaList.IsEnabled = false;
        try
        {
            Directory.CreateDirectory(directory);
            ShowMessage("正在复制自定义模型文件，请稍候…", false);
            await Task.Run(() => File.Copy(sourcePath, destination, overwrite: true));
            var runtimeReady = kind == "whisper" ? LocalEngineLocator.IsWhisperRuntimeInstalled : LocalEngineLocator.IsLlamaRuntimeInstalled;
            ShowMessage(runtimeReady
                ? $"自定义模型“{fileName}”已导入。请到左侧“{(kind == "whisper" ? "识别引擎" : "翻译引擎")}”页选择它；它标有“自定义 · 未验证”。"
                : $"自定义模型“{fileName}”已导入；但对应的运行库还没有安装。请先安装运行库，再回“{(kind == "whisper" ? "识别引擎" : "翻译引擎")}”页选择它。", false);
        }
        catch (Exception ex)
        {
            AppLog.Error("custom model import failed", ex);
            ShowMessage("导入自定义模型失败：" + ex.Message, true);
        }
        finally
        {
            _busy = false;
            RefreshButton.IsEnabled = true;
            ImportWhisperDownloadedButton.IsEnabled = true;
            ImportLlamaDownloadedButton.IsEnabled = true;
            ImportVoiceboxDownloadedButton.IsEnabled = true;
            VoiceboxDownloadButton.IsEnabled = true;
            WhisperList.IsEnabled = true;
            LlamaList.IsEnabled = true;
            RefreshView();
            ScrollToComponent(kind, fileName);
        }
    }

    private async void ImportQwenAsrModelArchiveButton_Click(object sender, RoutedEventArgs e)
    {
        if (_busy)
        {
            ShowMessage("当前有下载或导入任务，请等它结束再导入 Qwen3-ASR 模型。", true);
            return;
        }
        var dialog = new OpenFileDialog
        {
            Title = "选择已下载的 Qwen3-ASR 模型压缩包（0.6B 或 1.7B）",
            CheckFileExists = true,
            Multiselect = false,
            Filter = "Qwen3-ASR 模型压缩包 (*.zip)|*.zip|所有文件 (*.*)|*.*",
        };
        if (dialog.ShowDialog() != true) return;
        var size = new FileInfo(dialog.FileName).Length;
        var spec = OfflineEngineCatalog.QwenAsrModels.FirstOrDefault(x => x.SizeBytes == size);
        if (spec is null)
        {
            ShowMessage("这个 zip 的大小与 Qwen3-ASR 0.6B / 1.7B 官方模型压缩包不一致，无法导入。", true);
            return;
        }
        RefreshView();
        var item = _qwenAsrItems.FirstOrDefault(x => x.FileName.Equals(spec.FolderName, StringComparison.OrdinalIgnoreCase));
        if (item is not null) await RunModelImportAsync(item, dialog.FileName);
    }

    private async void QwenAsrRuntimeDownloadButton_Click(object sender, RoutedEventArgs e)
    {
        if (_busy)
        {
            ShowMessage("当前有下载或导入任务，请等它结束再安装 Qwen3-ASR 运行环境。", true);
            return;
        }
        _isDownloadingModel = false;
        BeginImportUi("下载 Qwen3-ASR 运行环境", "正在下载运行环境和运行文件，完成后会校验大小与 SHA-256。", "取消下载");
        try
        {
            var spec = OfflineEngineCatalog.QwenAsrRuntime;
            var progress = new Progress<ComponentProgress>(p =>
            {
                if (!_busy) return;
                ProgressTitle.Text = p.Stage;
                ProgressDetail.Text = p.Detail;
                ProgressSize.Text = p.SizeText;
                DownloadProgress.Value = Math.Clamp(p.Fraction * 100, 0, 100);
            });
            await ComponentManager.InstallQwenAsrRuntimeAsync(spec, progress, _downloadCts!.Token, LocalEngineLocator.IsQwenAsrRuntimeInstalled);
            AutoFillQwenAsrPaths(null);
            ShowMessage("Qwen3-ASR 运行环境已安装并通过校验；路径已自动填入识别引擎和语音转译。", false);
        }
        catch (OperationCanceledException)
        {
            ShowMessage("Qwen3-ASR 运行环境下载已取消。", true);
        }
        catch (Exception ex)
        {
            AppLog.Error("qwen3-asr runtime installation failed", ex);
            ShowMessage("Qwen3-ASR 运行环境安装失败：" + ex.Message, true);
        }
        finally
        {
            EndImportUi();
            RefreshView();
        }
    }

    private async void ImportRuntimeButton_Click(object sender, RoutedEventArgs e)
    {
        if (_busy)
        {
            ShowMessage("当前有下载或导入任务。请先暂停或等它完成，再导入运行库。", true);
            return;
        }
        var kind = (sender as FrameworkElement)?.Tag as string;
        if (kind is not ("whisper" or "llama" or "qwen-asr")) return;
        var dialog = new OpenFileDialog
        {
            Title = kind switch
            {
                "whisper" => "选择 whisper.cpp 官方 win-x64 运行库 zip",
                "qwen-asr" => "选择 Qwen3-ASR 运行环境 zip",
                _ => "选择 llama.cpp 官方 win-cpu-x64 运行库 zip",
            },
            CheckFileExists = true,
            Multiselect = false,
            Filter = "运行库压缩包 (*.zip)|*.zip|所有文件 (*.*)|*.*",
        };
        if (dialog.ShowDialog() != true) return;
        await RunRuntimeImportAsync(kind, dialog.FileName);
    }

    private async Task RunRuntimeImportAsync(string kind, string sourcePath)
    {
        BeginImportUi(kind switch
            {
                "whisper" => "导入 Whisper 运行库",
                "qwen-asr" => "导入 Qwen3-ASR 运行环境",
                _ => "导入 Qwen 离线翻译运行库",
            },
            "正在校验运行库压缩包的大小和 SHA-256…", "取消导入");
        var progress = new Progress<ComponentProgress>(p =>
        {
            if (!_busy) return;
            ProgressTitle.Text = p.Stage;
            ProgressDetail.Text = p.Detail;
            ProgressSize.Text = p.SizeText;
            DownloadProgress.Value = Math.Clamp(p.Fraction * 100, 0, 100);
        });
        try
        {
            if (kind == "whisper")
                await ComponentManager.ImportWhisperRuntimeAsync(sourcePath, progress, _downloadCts!.Token);
            else if (kind == "qwen-asr")
            {
                await ComponentManager.ImportQwenAsrRuntimeAsync(sourcePath, progress, _downloadCts!.Token);
                AutoFillQwenAsrPaths(null);
            }
            else
                await ComponentManager.ImportLlamaRuntimeAsync(sourcePath, progress, _downloadCts!.Token);
            if (kind == "whisper") AppServices.Settings.WhisperRuntimeTag = "";
            else if (kind == "llama") AppServices.Settings.LlamaRuntimeTag = "";
            if (kind is "whisper" or "llama") AppServices.Save();
            ShowMessage(kind switch
            {
                "whisper" => "Whisper 运行库已校验并导入；现在可配合已安装的 Whisper 模型使用。",
                "qwen-asr" => "Qwen3-ASR 运行环境已校验并导入；路径已自动填入识别引擎和语音转译。",
                _ => "Qwen 离线翻译运行库已校验并导入；现在可配合已安装的 Qwen 模型使用。",
            }, false);
        }
        catch (OperationCanceledException)
        {
            ShowMessage("导入已取消；原运行库没有被替换。", true);
        }
        catch (Exception ex)
        {
            AppLog.Error("offline runtime import failed", ex);
            ShowMessage("运行库导入失败：" + ex.Message, true);
        }
        finally
        {
            EndImportUi();
            RefreshView();
        }
    }

    private void BeginImportUi(string title, string detail, string cancelLabel)
    {
        _busy = true;
        _downloadCts = new CancellationTokenSource();
        ImportWhisperDownloadedButton.IsEnabled = false;
        ImportLlamaDownloadedButton.IsEnabled = false;
        ImportVoiceboxDownloadedButton.IsEnabled = false;
        VoiceboxDownloadButton.IsEnabled = false;
        WhisperList.IsEnabled = false;
        LlamaList.IsEnabled = false;
        QwenAsrList.IsEnabled = false;
        QwenAsrRuntimeDownloadButton.IsEnabled = false;
        QwenAsrRuntimeUninstallButton.IsEnabled = false;
        RefreshButton.IsEnabled = false;
        MessageCard.Visibility = Visibility.Collapsed;
        ProgressCard.Visibility = Visibility.Visible;
        DownloadProgress.Value = 0;
        ProgressTitle.Text = title;
        ProgressDetail.Text = detail;
        ProgressSize.Text = "";
        CancelDownloadButton.IsEnabled = true;
        CancelDownloadButton.Content = cancelLabel;
        PauseDownloadButton.Visibility = Visibility.Collapsed;
    }

    private void EndImportUi()
    {
        _busy = false;
        _downloadCts?.Dispose();
        _downloadCts = null;
        ProgressCard.Visibility = Visibility.Collapsed;
        CancelDownloadButton.Content = "取消下载";
        PauseDownloadButton.Visibility = Visibility.Collapsed;
        ImportWhisperDownloadedButton.IsEnabled = true;
        ImportLlamaDownloadedButton.IsEnabled = true;
        ImportVoiceboxDownloadedButton.IsEnabled = true;
        VoiceboxDownloadButton.IsEnabled = true;
        WhisperList.IsEnabled = true;
        LlamaList.IsEnabled = true;
        QwenAsrList.IsEnabled = true;
        QwenAsrRuntimeDownloadButton.IsEnabled = true;
        QwenAsrRuntimeUninstallButton.IsEnabled = true;
        RefreshButton.IsEnabled = true;
    }

    private async void InstallButton_Click(object sender, RoutedEventArgs e)
    {
        if (_busy)
        {
            ShowMessage("当前有下载或导入任务，请等它结束再点安装。", true);
            return;
        }
        if ((sender as FrameworkElement)?.DataContext is not ComponentItemVm item) return;
        await InstallAsync(item);
    }

    private async Task InstallAsync(ComponentItemVm item)
    {
        var isRepair = item.NeedsRepair;
        if (!isRepair && item.Kind == "whisper" && item.FileName == "ggml-large-v3-turbo-q5_0.bin")
        {
            var multilingualConfirm = MessageBox.Show(
                "Whisper Large v3 Turbo · 多语言 是实验性模型，不属于语译本地识别的正式支持范围。\n\n内置 Base.en / Small.en 是英语专用，不能可靠识别中文；多语言模型的中文识别效果、速度和兼容性也不保证。Windows 实时字幕同样是单语言，需要识别中文时要在它自己的设置里切换到中文并安装语言包。\n\n仍要下载并安装这个多语言模型吗？",
                "安装多语言 Whisper（实验性）", MessageBoxButton.YesNo, MessageBoxImage.Warning);
            if (multilingualConfirm != MessageBoxResult.Yes) return;
        }
        _busy = true;
        _downloadCts = new CancellationTokenSource();
        _isDownloadingModel = true;
        _discardPartialOnCancel = false;
        RefreshButton.IsEnabled = false;
        MessageCard.Visibility = Visibility.Collapsed;
        ProgressCard.Visibility = Visibility.Visible;
        DownloadProgress.Value = 0;
        ProgressTitle.Text = "准备下载…";
        ProgressDetail.Text = "正在连接下载源。";
        ProgressSize.Text = "";
        CancelDownloadButton.IsEnabled = true;
        CancelDownloadButton.Content = "取消并清除";
        PauseDownloadButton.Visibility = Visibility.Visible;
        PauseDownloadButton.IsEnabled = true;

        var progress = new Progress<ComponentProgress>(p =>
        {
            if (!_busy) return;
            ProgressTitle.Text = p.Stage;
            ProgressDetail.Text = p.Detail;
            ProgressSize.Text = p.SizeText;
            DownloadProgress.Value = Math.Clamp(p.Fraction * 100, 0, 100);
        });
        var succeeded = false;
        try
        {
            if (item.Kind == "whisper")
            {
                var spec = OfflineEngineCatalog.WhisperModels.First(x => x.FileName == item.FileName);
                await ComponentManager.InstallWhisperAsync(spec, progress, _downloadCts.Token, isRepair);
            }
            else if (item.Kind == "qwen-asr")
            {
                var spec = OfflineEngineCatalog.QwenAsrModels.First(x => x.FolderName == item.FileName);
                await ComponentManager.InstallQwenAsrModelAsync(spec, progress, _downloadCts.Token, isRepair);
                AutoFillQwenAsrPaths(spec.FolderName);
            }
            else
            {
                var spec = OfflineEngineCatalog.LlamaModels.First(x => x.FileName == item.FileName);
                await ComponentManager.InstallLlamaAsync(spec, progress, _downloadCts.Token, isRepair);
            }

            ShowMessage(isRepair
                ? $"“{item.DisplayName}”已重新下载并通过 SHA-256 校验，修复完成。"
                : item.Kind == "whisper"
                    ? $"“{item.DisplayName}”安装完成。请到左侧“识别引擎”页选择“Whisper 离线识别”，再选择这个模型；然后回“实时字幕”页开始监听。"
                    : item.Kind == "qwen-asr"
                        ? $"“{item.DisplayName}”安装完成。已自动填入识别引擎和语音转译的 Qwen 路径；到对应页面选择 Qwen3-ASR 即可使用。"
                        : $"“{item.DisplayName}”安装完成。请到左侧“翻译引擎”页选择“Qwen 离线翻译”，再选择这个模型。", false);
            succeeded = true;
        }
        catch (OperationCanceledException)
        {
            if (_discardPartialOnCancel)
            {
                TryDeleteModelPart(item);
                ShowMessage("下载已取消，未完成的临时文件已清理。已安装的运行库和模型保留。", true);
            }
            else
            {
                ShowMessage("下载已暂停，已下载的部分已保留。下次点“下载并安装”会继续续传。", true);
            }
        }
        catch (Exception ex)
        {
            AppLog.Error("offline component installation failed", ex);
            ShowMessage("安装失败：" + ex.Message, true);
        }
        finally
        {
            _busy = false;
            _isDownloadingModel = false;
            _discardPartialOnCancel = false;
            _downloadCts?.Dispose();
            _downloadCts = null;
            ProgressCard.Visibility = Visibility.Collapsed;
            PauseDownloadButton.Visibility = Visibility.Collapsed;
            PauseDownloadButton.IsEnabled = true;
            CancelDownloadButton.Content = "取消下载";
            CancelDownloadButton.IsEnabled = true;
            RefreshButton.IsEnabled = true;
            RefreshView();
            if (succeeded) ScrollToComponent(item.Kind, item.FileName);
        }
    }

    private void CancelDownloadButton_Click(object sender, RoutedEventArgs e)
    {
        if (_downloadCts is null) return;
        CancelDownloadButton.IsEnabled = false;
        PauseDownloadButton.IsEnabled = false;
        if (_isDownloadingModel) _discardPartialOnCancel = true;
        ProgressDetail.Text = _isDownloadingModel ? "正在取消并清除未完成的文件…" : "正在取消…";
        _downloadCts.Cancel();
    }

    private void PauseDownloadButton_Click(object sender, RoutedEventArgs e)
    {
        if (_downloadCts is null || !_isDownloadingModel) return;
        PauseDownloadButton.IsEnabled = false;
        CancelDownloadButton.IsEnabled = false;
        ProgressDetail.Text = "正在暂停，已下载的部分会保留…";
        _downloadCts.Cancel();
    }

    private void TryDeleteModelPart(ComponentItemVm item)
    {
        try
        {
            if (item.Kind == "qwen-asr")
            {
                var spec = OfflineEngineCatalog.QwenAsrModels.FirstOrDefault(x => x.FolderName.Equals(item.FileName, StringComparison.OrdinalIgnoreCase));
                if (spec is not null)
                {
                    var archive = ComponentManager.GetQwenAsrModelArchivePath(spec);
                    if (File.Exists(archive)) File.Delete(archive);
                    if (File.Exists(archive + ".part")) File.Delete(archive + ".part");
                }
                return;
            }
            var directory = item.Kind == "whisper"
                ? LocalEngineLocator.WhisperModelsDirectory
                : LocalEngineLocator.LlamaModelsDirectory;
            var part = Path.Combine(directory, item.FileName + ".part");
            if (File.Exists(part)) File.Delete(part);
        }
        catch { }
    }

    private void SetDefaultButton_Click(object sender, RoutedEventArgs e)
    {
        if (_busy)
        {
            ShowMessage("当前有下载或导入任务，请等它结束（下载可点暂停）再切换引擎。", true);
            return;
        }
        if ((sender as FrameworkElement)?.DataContext is not ComponentItemVm item) return;
        var s = AppServices.Settings.Subtitle;
        if (item.Kind == "whisper")
        {
            if (!LocalEngineLocator.LocalWhisperReady(item.FileName))
            {
                ShowMessage("这个离线识别模型还没有准备好，请先完成安装。", true);
                return;
            }

            s.SttConfigs["local-whisper"].Model = item.FileName;
            s.SelectedSttEngine = "local-whisper";
            AppServices.Save();
            ShowMessage($"已把“{item.DisplayName}”设为字幕识别引擎。回到“实时字幕”开始监听即可；首次加载模型可能需要几秒。", false);
        }
        else
        {
            if (!LocalEngineLocator.LocalLlamaReady(item.FileName))
            {
                ShowMessage("这个离线翻译模型还没有准备好，请先完成安装。", true);
                return;
            }

            s.TranslationConfigs["local-llm"].Model = item.FileName;
            s.SelectedTranslationEngine = "local-llm";
            AppServices.Save();
            ShowMessage($"已把“{item.DisplayName}”设为字幕翻译引擎。回到“实时字幕”开始监听即可；本地翻译比在线慢一些。", false);
        }

        RefreshView();
    }

    private void UninstallRuntimeButton_Click(object sender, RoutedEventArgs e)
    {
        if (_busy)
        {
            ShowMessage("当前有下载或导入任务，请先暂停或等它结束，再卸载运行库。", true);
            return;
        }
        var kind = (sender as FrameworkElement)?.Tag as string;
        if (kind is not ("whisper" or "llama" or "qwen-asr")) return;
        var s = AppServices.Settings.Subtitle;
        var v = VoiceModuleServices.Settings;
        string message;
        bool ok;
        var switched = false;
        switch (kind)
        {
            case "whisper":
                ok = ComponentManager.UninstallWhisperRuntime(out message);
                if (ok)
                {
                    AppServices.Settings.WhisperRuntimeTag = "";
                    if (s.SelectedSttEngine.Equals("local-whisper", StringComparison.OrdinalIgnoreCase))
                    {
                        s.SelectedSttEngine = "deepseek-asr";
                        switched = true;
                    }
                    if (v.SelectedSttEngine.Equals("local-whisper", StringComparison.OrdinalIgnoreCase))
                    {
                        v.SelectedSttEngine = "deepseek-asr";
                        VoiceModuleServices.Save();
                        switched = true;
                    }
                    if (switched)
                    {
                        AppServices.Save();
                        message += " 当前使用 Whisper 的模块已切回 DeepSeek 在线识别；模型仍保留，可继续卸载不需要的模型。";
                    }
                }
                break;
            case "llama":
                ok = ComponentManager.UninstallLlamaRuntime(out message);
                if (ok)
                {
                    AppServices.Settings.LlamaRuntimeTag = "";
                    if (s.SelectedTranslationEngine.Equals("local-llm", StringComparison.OrdinalIgnoreCase))
                    {
                        s.SelectedTranslationEngine = "deepseek-chat";
                        switched = true;
                    }
                    if (v.SelectedTranslationEngine.Equals("local-llm", StringComparison.OrdinalIgnoreCase))
                    {
                        v.SelectedTranslationEngine = "deepseek-chat";
                        VoiceModuleServices.Save();
                        switched = true;
                    }
                    if (switched)
                    {
                        AppServices.Save();
                        message += " 当前使用本地翻译的模块已切回 DeepSeek 在线翻译；模型仍保留，可继续卸载不需要的模型。";
                    }
                }
                break;
            default:
                ok = ComponentManager.UninstallQwenAsrRuntime(out message);
                if (ok)
                {
                    if (s.SelectedSttEngine.Equals("local-qwen3-asr", StringComparison.OrdinalIgnoreCase))
                    {
                        s.SelectedSttEngine = "deepseek-asr";
                        switched = true;
                    }
                    if (v.SelectedSttEngine.Equals("local-qwen3-asr", StringComparison.OrdinalIgnoreCase))
                    {
                        v.SelectedSttEngine = "deepseek-asr";
                        VoiceModuleServices.Save();
                        switched = true;
                    }
                    if (switched)
                    {
                        AppServices.Save();
                        message += " 当前使用 Qwen3-ASR 的模块已切回 DeepSeek 在线识别；模型仍保留，可继续卸载不需要的模型。";
                    }
                }
                break;
        }
        ShowMessage(message, !ok);
        RefreshView();
    }

    private void UninstallButton_Click(object sender, RoutedEventArgs e)
    {
        if (_busy)
        {
            ShowMessage("当前有下载或导入任务，请先暂停或等它结束，再卸载模型。", true);
            return;
        }
        if ((sender as FrameworkElement)?.DataContext is not ComponentItemVm item) return;
        var s = AppServices.Settings.Subtitle;
        var v = VoiceModuleServices.Settings;
        if (item.IsCustom)
        {
            var customWasActive = false;
            var directory = item.Kind == "whisper" ? LocalEngineLocator.WhisperModelsDirectory : LocalEngineLocator.LlamaModelsDirectory;
            var path = Path.Combine(directory, item.FileName);
            try
            {
                if (item.Kind == "whisper")
                {
                    if (s.SelectedSttEngine.Equals("local-whisper", StringComparison.OrdinalIgnoreCase) &&
                        Path.GetFileName(LocalEngineLocator.ResolveWhisperModel(s.SttConfigs["local-whisper"].Model) ?? "").Equals(item.FileName, StringComparison.OrdinalIgnoreCase))
                    {
                        s.SelectedSttEngine = "deepseek-asr";
                        s.SttConfigs["local-whisper"].Model = "";
                        customWasActive = true;
                    }
                    if (v.SelectedSttEngine.Equals("local-whisper", StringComparison.OrdinalIgnoreCase) &&
                        Path.GetFileName(LocalEngineLocator.ResolveWhisperModel(v.SttConfigs["local-whisper"].Model) ?? "").Equals(item.FileName, StringComparison.OrdinalIgnoreCase))
                    {
                        v.SelectedSttEngine = "deepseek-asr";
                        v.SttConfigs["local-whisper"].Model = "";
                        customWasActive = true;
                    }
                }
                else
                {
                    if (s.SelectedTranslationEngine.Equals("local-llm", StringComparison.OrdinalIgnoreCase) &&
                        Path.GetFileName(LocalEngineLocator.ResolveLlamaModel(s.TranslationConfigs["local-llm"].Model) ?? "").Equals(item.FileName, StringComparison.OrdinalIgnoreCase))
                    {
                        s.SelectedTranslationEngine = "deepseek-chat";
                        s.TranslationConfigs["local-llm"].Model = "";
                        customWasActive = true;
                    }
                    if (v.SelectedTranslationEngine.Equals("local-llm", StringComparison.OrdinalIgnoreCase) &&
                        Path.GetFileName(LocalEngineLocator.ResolveLlamaModel(v.TranslationConfigs["local-llm"].Model) ?? "").Equals(item.FileName, StringComparison.OrdinalIgnoreCase))
                    {
                        v.SelectedTranslationEngine = "deepseek-chat";
                        v.TranslationConfigs["local-llm"].Model = "";
                        customWasActive = true;
                    }
                }
                if (File.Exists(path)) File.Delete(path);
                if (customWasActive)
                {
                    AppServices.Save();
                    VoiceModuleServices.Save();
                }
                ShowMessage("已删除自定义模型。" + (customWasActive ? "它之前是当前引擎，已切回在线默认引擎。" : ""), false);
            }
            catch (Exception ex)
            {
                ShowMessage("删除自定义模型失败：" + ex.Message, true);
            }
            RefreshView();
            return;
        }

        string message;
        bool ok;
        var switched = false;
        if (item.Kind == "whisper")
        {
            var spec = OfflineEngineCatalog.WhisperModels.First(x => x.FileName == item.FileName);
            var wasSubtitleActive = s.SelectedSttEngine.Equals("local-whisper", StringComparison.OrdinalIgnoreCase) &&
                                    Path.GetFileName(LocalEngineLocator.ResolveWhisperModel(s.SttConfigs["local-whisper"].Model) ?? "").Equals(spec.FileName, StringComparison.OrdinalIgnoreCase);
            var wasVoiceActive = v.SelectedSttEngine.Equals("local-whisper", StringComparison.OrdinalIgnoreCase) &&
                                 Path.GetFileName(LocalEngineLocator.ResolveWhisperModel(v.SttConfigs["local-whisper"].Model) ?? "").Equals(spec.FileName, StringComparison.OrdinalIgnoreCase);
            ok = ComponentManager.UninstallWhisperModel(spec, out message);
            if (ok)
            {
                if (wasSubtitleActive)
                {
                    s.SelectedSttEngine = "deepseek-asr";
                    s.SttConfigs["local-whisper"].Model = "";
                    switched = true;
                }
                if (wasVoiceActive)
                {
                    v.SelectedSttEngine = "deepseek-asr";
                    v.SttConfigs["local-whisper"].Model = "";
                    switched = true;
                }
            }
        }
        else if (item.Kind == "qwen-asr")
        {
            var spec = OfflineEngineCatalog.QwenAsrModels.First(x => x.FolderName == item.FileName);
            var targetDirectory = LocalEngineLocator.QwenAsrModelDirectory(spec.FolderName);
            var wasSubtitleActive = s.SelectedSttEngine.Equals("local-qwen3-asr", StringComparison.OrdinalIgnoreCase) &&
                                    OfflineEnginePaths.PathsEqual(s.SttConfigs["local-qwen3-asr"].Model, targetDirectory);
            var wasVoiceActive = v.SelectedSttEngine.Equals("local-qwen3-asr", StringComparison.OrdinalIgnoreCase) &&
                                 OfflineEnginePaths.PathsEqual(v.SttConfigs["local-qwen3-asr"].Model, targetDirectory);
            ok = ComponentManager.UninstallQwenAsrModel(spec, out message);
            if (ok)
            {
                if (wasSubtitleActive)
                {
                    s.SelectedSttEngine = "deepseek-asr";
                    s.SttConfigs["local-qwen3-asr"].Model = "";
                    switched = true;
                }
                if (wasVoiceActive)
                {
                    v.SelectedSttEngine = "deepseek-asr";
                    v.SttConfigs["local-qwen3-asr"].Model = "";
                    switched = true;
                }
            }
        }
        else
        {
            var spec = OfflineEngineCatalog.LlamaModels.First(x => x.FileName == item.FileName);
            var wasSubtitleActive = s.SelectedTranslationEngine.Equals("local-llm", StringComparison.OrdinalIgnoreCase) &&
                                    Path.GetFileName(LocalEngineLocator.ResolveLlamaModel(s.TranslationConfigs["local-llm"].Model) ?? "").Equals(spec.FileName, StringComparison.OrdinalIgnoreCase);
            var wasVoiceActive = v.SelectedTranslationEngine.Equals("local-llm", StringComparison.OrdinalIgnoreCase) &&
                                 Path.GetFileName(LocalEngineLocator.ResolveLlamaModel(v.TranslationConfigs["local-llm"].Model) ?? "").Equals(spec.FileName, StringComparison.OrdinalIgnoreCase);
            ok = ComponentManager.UninstallLlamaModel(spec, out message);
            if (ok)
            {
                if (wasSubtitleActive)
                {
                    s.SelectedTranslationEngine = "deepseek-chat";
                    s.TranslationConfigs["local-llm"].Model = "";
                    switched = true;
                }
                if (wasVoiceActive)
                {
                    v.SelectedTranslationEngine = "deepseek-chat";
                    v.TranslationConfigs["local-llm"].Model = "";
                    switched = true;
                }
            }
        }

        if (switched)
        {
            AppServices.Save();
            VoiceModuleServices.Save();
            message += " 它之前是正在使用的模型，已切回在线默认引擎。";
        }
        ShowMessage(message, !ok);
        RefreshView();
    }

    private static void AutoFillQwenAsrPaths(string? preferredModelFolder)
    {
        if (!LocalEngineLocator.IsQwenAsrRuntimeInstalled) return;
        var runtime = LocalEngineLocator.QwenAsrRuntimeDirectory;
        var preferred = string.IsNullOrWhiteSpace(preferredModelFolder)
            ? null
            : OfflineEngineCatalog.FindQwenAsr(preferredModelFolder);
        if (preferred is not null && !LocalEngineLocator.IsQwenAsrModelInstalled(preferred)) preferred = null;
        var fallback = LocalEngineLocator.ResolveQwenAsrModel(null);
        var desiredModel = preferred is not null
            ? LocalEngineLocator.QwenAsrModelDirectory(preferred.FolderName)
            : fallback;
        var changed = false;
        changed |= FillQwenAsrConfig(AppServices.Settings.Subtitle.SttConfigs, runtime, desiredModel);
        changed |= FillQwenAsrConfig(VoiceModuleServices.Settings.SttConfigs, runtime, desiredModel);
        if (!changed) return;
        AppServices.Save();
        VoiceModuleServices.Save();
    }

    private static bool FillQwenAsrConfig(Dictionary<string, EngineConfig> configs, string runtime, string? model)
    {
        if (!configs.TryGetValue("local-qwen3-asr", out var cfg) || cfg is null)
        {
            cfg = EngineCatalog.CreateDefault("local-qwen3-asr");
            configs["local-qwen3-asr"] = cfg;
        }
        var changed = false;
        if (!LocalQwenAsrSttProvider.IsRuntimeDirectoryValid(cfg.RuntimePath))
        {
            cfg.RuntimePath = runtime;
            changed = true;
        }
        if (model is not null && !LocalQwenAsrSttProvider.IsModelDirectoryValid(cfg.Model))
        {
            cfg.Model = model;
            changed = true;
        }
        return changed;
    }

    private void ShowMessage(string message, bool error)
    {
        MessageCard.Visibility = Visibility.Visible;
        MessageText.Text = message;
        MessageCard.Background = (Brush)FindResource(error ? "DangerSoftBrush" : "SuccessSoftBrush");
        MessageCard.BorderBrush = error ? new SolidColorBrush(Color.FromRgb(0x69, 0x33, 0x46)) : new SolidColorBrush(Color.FromRgb(0x28, 0x5A, 0x4B));
        MessageText.Foreground = (Brush)FindResource(error ? "DangerBrush" : "SuccessBrush");
    }
}
