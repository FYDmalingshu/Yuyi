using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using Yuyi.Core.Memory;
using Yuyi.Core.Models;
using Yuyi.Core.Providers;
using Yuyi.Core.Settings;

namespace Yuyi.App.Views;

public enum EnginePageKind
{
    SpeechRecognition,
    Translation,
}

public partial class EngineSettingsPage : UserControl
{
    private readonly EnginePageKind _kind;
    private readonly bool _isStt;
    private readonly IReadOnlyList<EngineDescriptor> _descriptors;
    private EngineDescriptor? _currentDescriptor;
    private bool _loading;
    private bool _dirty;
    private bool _testing;
    private bool _loadingOptions;
    private bool _optionsDirty;
    private bool _updatingLanguageControls;
    private bool _updatingLocalModel;
    private string _pendingLocalModel = "";

    public EngineSettingsPage(EnginePageKind kind)
    {
        _kind = kind;
        _isStt = kind == EnginePageKind.SpeechRecognition;
        _descriptors = _isStt ? EngineCatalog.SttEngines : EngineCatalog.TranslationEngines;
        InitializeComponent();
        PageTitle.Text = _isStt ? "识别引擎" : "翻译引擎";
        PageDescription.Text = _isStt
            ? "把游戏语音变成文字。默认在线识别，软件本体不装模型；需要离线或不想上传音频时，再到“离线组件”安装本地引擎。"
            : "把文字翻成目标语言。可切换 DeepSeek、Google 官方/免密钥、百度、有道、OpenAI 兼容、Ollama、OpenRouter、MTranServer、LibreTranslate 或离线 Qwen；每次保存后，下次开始监听生效。";
        ConfigTitle.Text = _isStt ? "识别连接设置" : "翻译连接设置";
        TestButton.Visibility = _isStt ? Visibility.Collapsed : Visibility.Visible;
        if (_isStt)
        {
            LanguageCard.Visibility = Visibility.Visible;
            LoadLanguageControlsFromSettings();
        }
        LoadSelectionFromSettings(resetDirty: true);
        if (!_isStt)
        {
            TranslationOptionsCard.Visibility = Visibility.Visible;
            ContextCountCombo.ItemsSource = new[] { "1", "2", "3", "4", "5" };
            LoadTranslationOptions();
        }
    }

    public void OnActivated()
    {
        if (!_dirty && !_testing)
        {
            LoadSelectionFromSettings(resetDirty: true);
            if (_isStt) LoadLanguageControlsFromSettings();
        }
        if (!_isStt && !_optionsDirty) LoadTranslationOptions();
    }

    private string GetSelectedId()
    {
        var s = AppServices.Settings.Subtitle;
        return _isStt ? s.SelectedSttEngine : s.SelectedTranslationEngine;
    }

    private void SetSelectedId(string id)
    {
        var s = AppServices.Settings.Subtitle;
        if (_isStt) s.SelectedSttEngine = id;
        else s.SelectedTranslationEngine = id;
    }

    private Dictionary<string, EngineConfig> GetConfigs()
    {
        return _isStt ? AppServices.Settings.Subtitle.SttConfigs : AppServices.Settings.Subtitle.TranslationConfigs;
    }

    private void LoadSelectionFromSettings(bool resetDirty)
    {
        _loading = true;
        EngineCombo.ItemsSource = _descriptors;
        var selectedId = GetSelectedId();
        var descriptor = _descriptors.FirstOrDefault(x => x.Id.Equals(selectedId, StringComparison.OrdinalIgnoreCase)) ?? _descriptors[0];
        EngineCombo.SelectedItem = descriptor;
        _loading = false;
        _currentDescriptor = descriptor;
        SetSelectedId(descriptor.Id);
        ApplyDescriptor(descriptor);
        LoadFields(descriptor);
        UpdateLocalModelNotice();
        UpdateLanguageUi();
        UpdateOptionsSupportState();
        if (resetDirty) _dirty = false;
        ShowMessage("", false);
    }

    private void EngineCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;
        if (EngineCombo.SelectedItem is not EngineDescriptor next) return;
        if (_currentDescriptor is not null &&
            (!_currentDescriptor.IsLocal || _currentDescriptor.Id.Equals("local-qwen3-asr", StringComparison.OrdinalIgnoreCase)))
        {
            CommitFields(_currentDescriptor);
        }

        _currentDescriptor = next;
        SetSelectedId(next.Id);
        _loading = true;
        ApplyDescriptor(next);
        LoadFields(next);
        UpdateLocalModelNotice();
        UpdateLanguageUi();
        UpdateOptionsSupportState();
        _loading = false;
        _dirty = false;
        AppServices.Save();
        ShowMessage($"已切换到“{next.DisplayName}”。", false);
        TestResultCard.Visibility = Visibility.Collapsed;
    }

    private void ApplyDescriptor(EngineDescriptor descriptor)
    {
        EngineBadgeText.Text = descriptor.Badge;
        EngineSummaryText.Text = descriptor.Summary;
        RiskNoticePanel.Visibility = string.IsNullOrWhiteSpace(descriptor.RiskNote) ? Visibility.Collapsed : Visibility.Visible;
        RiskNoticeText.Text = descriptor.RiskNote ?? "";
        var id = descriptor.Id.ToLowerInvariant();
        var isLocal = descriptor.IsLocal;
        OnlineFieldsPanel.Visibility = isLocal ? Visibility.Collapsed : Visibility.Visible;
        LocalNoticePanel.Visibility = isLocal ? Visibility.Visible : Visibility.Collapsed;
        QwenLocalPanel.Visibility = Visibility.Collapsed;
        if (isLocal)
        {
            if (id == "local-qwen3-asr")
            {
                LocalModelPanel.Visibility = Visibility.Collapsed;
                QwenLocalPanel.Visibility = Visibility.Visible;
                ConfigSubtitle.Text = "实验性离线方式：使用 Qwen3-ASR-GGUF 运行目录和模型文件夹；语译本体不包含这套运行时。";
                LocalNoticePanel.Background = (Brush)FindResource("WarningSoftBrush");
                LocalNoticePanel.BorderBrush = (Brush)FindResource("WarningBrush");
                LocalNoticeText.Foreground = (Brush)FindResource("WarningBrush");
                LocalNoticeText.Text = "请先选择包含 python.exe 和 qwen_asr_gguf 的运行目录，以及包含编码器 ONNX 和 GGUF 文件的 Qwen3-ASR-GGUF 模型文件夹。当前是实验性本地识别，支持 DirectML 加速。";
                return;
            }
            if (id == "windows-livecaptions")
            {
                LocalModelPanel.Visibility = Visibility.Collapsed;
                LocalNoticePanel.Background = (Brush)FindResource("WarningSoftBrush");
                LocalNoticePanel.BorderBrush = (Brush)FindResource("WarningBrush");
                LocalNoticeText.Foreground = (Brush)FindResource("WarningBrush");
                LocalNoticeText.Text = "使用前先按 Win+Ctrl+L 打开 Windows“实时字幕”，确认语言包已下载、字幕源语言与语译一致（默认英语）。语译只读取它显示的文字，不会自动打开、修改或关闭它；这里不需要 API Key，也不需要下载本软件的离线模型。";
                ConfigSubtitle.Text = "系统级文字源：识别由 Windows 完成；它采集系统整体播放声音，不是按进程隔离。";
            }
            else
            {
                PopulateLocalModelChoices(descriptor);
                ConfigSubtitle.Text = "离线方式：安装后可断网使用，不消耗 API 费用。";
            }
            return;
        }
        LocalModelPanel.Visibility = Visibility.Collapsed;
        LocalModelCombo.ItemsSource = null;
        _pendingLocalModel = "";

        var showAppId = id is "baidu" or "youdao";
        var apiUrl = ApiKeyLinks.UrlFor(id);
        GetApiKeyButton.Visibility = apiUrl is null ? Visibility.Collapsed : Visibility.Visible;
        GetApiKeyButton.ToolTip = ApiKeyLinks.TooltipFor(id);
        var showModel = id is "deepseek-chat" or "openai-chat" or "openai-asr" or "ollama-chat" or "openrouter-chat";
        AppIdPanel.Visibility = showAppId ? Visibility.Visible : Visibility.Collapsed;
        ModelPanel.Visibility = showModel ? Visibility.Visible : Visibility.Collapsed;
        if (showModel && !showAppId)
        {
            Grid.SetColumn(ModelPanel, 0);
            Grid.SetColumnSpan(ModelPanel, 3);
        }
        else
        {
            Grid.SetColumnSpan(ModelPanel, 1);
        }

        if (showAppId) Grid.SetColumn(AppIdPanel, 0);
        var showApiKey = id is not ("google-free" or "google-backup" or "ollama-chat");
        ApiKeyPanel.Visibility = showApiKey ? Visibility.Visible : Visibility.Collapsed;
        ProxyPanel.Visibility = Visibility.Visible;
        CustomPanel.Visibility = id == "custom-http" ? Visibility.Visible : Visibility.Collapsed;
        EndpointPanel.Visibility = Visibility.Visible;

        ApiKeyLabel.Text = "API Key";
        ApiKeyHint.Text = "密钥由 Windows 当前用户加密后保存在本机，不会出现在日志或界面回显中。";
        if (id == "baidu")
        {
            ApiKeyLabel.Text = "密钥（Secret Key）";
            ApiKeyHint.Text = "这里填的是百度翻译开放平台的密钥，不是 APP ID。APP ID 填在上方。";
            EndpointHint.Text = "默认地址为百度翻译开放平台通用文本翻译接口，一般不需要修改。";
            ConfigSubtitle.Text = "使用百度翻译开放平台的 APP ID 和密钥；国内网络可直接访问。";
        }
        else if (id == "google-cloud")
        {
            ApiKeyHint.Text = "需要在 Google Cloud 中启用 Cloud Translation API 并开通结算。程序会自动将 Key 追加到请求地址。";
            EndpointHint.Text = "官方 Basic v2 地址；一般不需要修改。";
            ConfigSubtitle.Text = "Google 官方翻译 API。每月前 50 万字符免费，超出按量计费；国内直连可能超时，可在下方填写代理。";
        }
        else if (id == "google-free")
        {
            EndpointHint.Text = "免密钥网页接口地址；如遇限流或网络拦截，可改用 Google Cloud、百度或 DeepSeek。";
            ConfigSubtitle.Text = "无需账号，适合临时使用；非官方接口可能被限流、验证码拦截或随时失效。";
        }
        else if (id == "google-backup")
        {
            EndpointHint.Text = "clients5 备用免密钥地址；如失效可换回普通 Google 免密钥、Google Cloud 官方或带 Key 的引擎。";
            ConfigSubtitle.Text = "第二条免账号网页线路；同样是非官方接口，只适合临时切换。";
        }
        else if (id == "youdao")
        {
            ApiKeyLabel.Text = "应用密钥（App Secret）";
            ApiKeyHint.Text = "有道开放平台应用的密钥，不是应用 ID；应用 ID 填在上方。";
            EndpointHint.Text = "默认是 https://openapi.youdao.com/api，一般不需要修改。";
            ConfigSubtitle.Text = "有道开放平台官方文本翻译，使用应用 ID + 应用密钥并按 v3 签名请求；额度和计费以有道平台为准。";
        }
        else if (id == "deepseek-chat")
        {
            ApiKeyHint.Text = "DeepSeek API Key；与识别引擎可以共用同一个 Key。";
            EndpointHint.Text = "默认使用 DeepSeek 的聊天补全地址。程序会关闭深度思考，以便尽快显示字幕。";
            ConfigSubtitle.Text = "默认翻译引擎。在线、按 Token 计费；DeepSeek 的一个 Key 可以同时用于识别、翻译和语音转译模块的音色。";
        }
        else if (id == "openai-chat")
        {
            ApiKeyLabel.Text = "API Key（本机无鉴权服务可留空）";
            ApiKeyHint.Text = "OpenAI 或兼容服务商的 Key；本机 LM Studio / llama.cpp / Ollama 等无鉴权服务可以留空。";
            EndpointHint.Text = "完整地址，例如 https://api.openai.com/v1/chat/completions 或 http://127.0.0.1:11434/v1/chat/completions。";
            ConfigSubtitle.Text = "OpenAI 兼容的 Chat Completions 接口；可接 OpenAI、OpenRouter、硅基流动，也可接本机 LM Studio / llama.cpp / Ollama。";
        }
        else if (id == "ollama-chat")
        {
            EndpointHint.Text = "默认 http://127.0.0.1:11434/v1/chat/completions；一般保留默认地址即可。";
            ConfigSubtitle.Text = "使用你自己安装的 Ollama 和已拉取的聊天模型。Ollama 在 NVIDIA 显卡上通常自动使用 GPU，否则用 CPU；本程序不附带这些模型。";
        }
        else if (id == "openrouter-chat")
        {
            ApiKeyHint.Text = "OpenRouter API Key。模型可用免费或付费的 OpenRouter 模型 ID。";
            EndpointHint.Text = "默认 https://openrouter.ai/api/v1/chat/completions；一般无需修改。";
            ConfigSubtitle.Text = "OpenRouter 统一接口；默认模型 openrouter/auto。按所选模型计费/限额，请自行确认免费额度。";
        }
        else if (id == "openai-asr")
        {
            EndpointHint.Text = "自己填完整地址，例如 https://api.openai.com/v1/audio/transcriptions，或本机 GPU Whisper 兼容服务（Speaches / faster-whisper-server）的地址。";
            ApiKeyHint.Text = "填你自己的 Key（OpenAI / Groq / 硅基流动等）；本机无鉴权服务可以留空（程序会对本机回环地址跳过 Key 检查）。";
            ConfigSubtitle.Text = "自定义入口：只支持 OpenAI 风格的 /audio/transcriptions 接口（multipart 上传音频，返回 JSON text）。不是这个协议的厂商接口不能直接用；请用支持该协议的官方或中转地址。";
        }
        else if (id == "deepseek-asr")
        {
            EndpointHint.Text = "DeepSeek 语音识别接口地址，默认已填好；一般不需要修改。";
            ConfigSubtitle.Text = "DeepSeek 在线语音识别；自动判断中文、英语等语种，按音频时长计费。";
        }
        else if (id == "deepl")
        {
            ApiKeyHint.Text = "DeepL API 密钥。";
            EndpointHint.Text = "API Free 默认地址为 https://api-free.deepl.com/v2/translate；Pro 请改为 https://api.deepl.com/v2/translate。";
            ConfigSubtitle.Text = "DeepL 官方翻译接口；使用 Free 密钥时请保持默认的 api-free 地址。";
        }
        else if (id == "libretranslate")
        {
            ApiKeyLabel.Text = "API Key（可选）";
            ApiKeyHint.Text = "公共实例或自建服务要求时填写，可留空。";
            EndpointHint.Text = "公共实例或自建的完整 /translate 地址。";
            ConfigSubtitle.Text = "开源机器翻译服务；可接公共实例，也可在局域网或本机自建。";
        }
        else if (id == "mtranserver")
        {
            ApiKeyLabel.Text = "API Key（可选）";
            ApiKeyHint.Text = "自建 MTranServer 若启用鉴权，在这里填写 Bearer 令牌；没有鉴权可留空。";
            EndpointHint.Text = "默认 http://localhost:8989/translate；请改成你实际部署的 MTranServer 完整 /translate 地址。";
            ConfigSubtitle.Text = "MTranServer 是独立的开源自建翻译服务；需自行安装/运行，本程序只连接它，不附带服务端和模型。";
        }
        else if (id == "custom-http")
        {
            ApiKeyLabel.Text = "API Key（可选）";
            ApiKeyHint.Text = "不会自动发送；如果接口需要鉴权，请在请求头中用 {{apiKey}} 占位符引用。";
            EndpointHint.Text = "你的 HTTP POST 接口地址。程序会发送 JSON 请求并解析 JSON 响应。";
            ConfigSubtitle.Text = "高级适配器：自定义 JSON 请求体和返回值路径，可接入大多数 JSON HTTP 翻译接口。";
        }
        else
        {
            EndpointHint.Text = "请填写完整接口 URL。";
        }
    }

    private void LoadLanguageControlsFromSettings()
    {
        if (!_isStt) return;
        var options = Languages.All.Where(x => x.Code != "auto").ToList();
        _updatingLanguageControls = true;
        try
        {
            SubtitleSourceLanguageCombo.ItemsSource = options;
            SubtitleTargetLanguageCombo.ItemsSource = options;
            var s = AppServices.Settings.Subtitle;
            SubtitleSourceLanguageCombo.SelectedItem = options.FirstOrDefault(x => x.Code == s.SourceLanguage) ?? options[0];
            SubtitleTargetLanguageCombo.SelectedItem = options.FirstOrDefault(x => x.Code == s.TargetLanguage) ?? options.FirstOrDefault(x => x.Code == "zh-CN") ?? options[0];
            LanguageChangeMessage.Text = "";
        }
        finally { _updatingLanguageControls = false; }
        UpdateLanguageUi();
    }

    private bool IsEnglishOnlyWhisperSelected()
    {
        if (!_isStt) return false;
        var s = AppServices.Settings.Subtitle;
        if (!s.SelectedSttEngine.Equals("local-whisper", StringComparison.OrdinalIgnoreCase)) return false;
        var model = _pendingLocalModel;
        if (string.IsNullOrWhiteSpace(model) && GetConfigs().TryGetValue("local-whisper", out var cfg)) model = cfg.Model;
        return LocalEngineLocator.IsEnglishOnlyWhisperModel(model);
    }

    private void UpdateLanguageUi()
    {
        if (!_isStt) return;
        var s = AppServices.Settings.Subtitle;
        var live = s.SelectedSttEngine.Equals("windows-livecaptions", StringComparison.OrdinalIgnoreCase);
        var englishOnly = IsEnglishOnlyWhisperSelected();
        LiveLanguagePanel.Visibility = live ? Visibility.Visible : Visibility.Collapsed;
        SubtitleSourceLanguageLabel.Text = live ? "系统实时字幕识别语言" : "语音识别语言";
        EnglishOnlyLanguageNotice.Visibility = englishOnly ? Visibility.Visible : Visibility.Collapsed;
        SubtitleSourceLanguageCombo.IsEnabled = !englishOnly;
        if (englishOnly)
        {
            var english = (SubtitleSourceLanguageCombo.ItemsSource as System.Collections.IEnumerable)?
                .Cast<LanguageOption>().FirstOrDefault(x => x.Code.Equals("en", StringComparison.OrdinalIgnoreCase));
            _updatingLanguageControls = true;
            try { SubtitleSourceLanguageCombo.SelectedItem = english; }
            finally { _updatingLanguageControls = false; }
            if (english is not null && !string.Equals(s.SourceLanguage, english.Code, StringComparison.OrdinalIgnoreCase))
            {
                s.SourceLanguage = english.Code;
                AppServices.Save();
                LanguageChangeMessage.Text = "当前 Whisper 模型是英语专用，已把语音识别语言固定为英语。";
            }
        }
    }

    private void SubtitleLanguage_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_isStt || _loading || _updatingLanguageControls) return;
        var s = AppServices.Settings.Subtitle;
        var changed = false;
        if (SubtitleSourceLanguageCombo.SelectedItem is LanguageOption source && !string.Equals(s.SourceLanguage, source.Code, StringComparison.OrdinalIgnoreCase))
        {
            s.SourceLanguage = source.Code;
            changed = true;
        }
        if (SubtitleTargetLanguageCombo.SelectedItem is LanguageOption target && !string.Equals(s.TargetLanguage, target.Code, StringComparison.OrdinalIgnoreCase))
        {
            s.TargetLanguage = target.Code;
            changed = true;
        }
        if (!changed) return;
        AppServices.Save();
        LanguageChangeMessage.Text = "已保存；后续识别/翻译会使用新语言。正在监听时，建议停止后重新开始监听以确保新语言生效。";
    }

    private void PopulateLocalModelChoices(EngineDescriptor descriptor)
    {
        _updatingLocalModel = true;
        try
        {
            var config = GetConfigs()[descriptor.Id];
            _pendingLocalModel = config.Model ?? "";
            LocalModelPanel.Visibility = Visibility.Visible;
            LocalModelLabel.Text = _isStt ? "本机已安装的 Whisper 模型" : "本机已安装的翻译模型";
            var runtimeReady = _isStt ? LocalEngineLocator.IsWhisperRuntimeInstalled : LocalEngineLocator.IsLlamaRuntimeInstalled;
            var installed = _isStt ? LocalEngineLocator.GetInstalledWhisperModels() : LocalEngineLocator.GetInstalledLlamaModels();
            var choices = new List<LocalModelChoice>();
            if (runtimeReady)
            {
                foreach (var path in installed)
                {
                    var fileName = Path.GetFileName(path);
                    var builtIn = _isStt
                        ? OfflineEngineCatalog.WhisperModels.FirstOrDefault(x => x.FileName.Equals(fileName, StringComparison.OrdinalIgnoreCase))
                        : null;
                    var llamaBuiltIn = !_isStt
                        ? OfflineEngineCatalog.LlamaModels.FirstOrDefault(x => x.FileName.Equals(fileName, StringComparison.OrdinalIgnoreCase))
                        : null;
                    var specName = builtIn?.DisplayName ?? llamaBuiltIn?.DisplayName;
                    var englishOnly = _isStt && LocalEngineLocator.IsEnglishOnlyWhisperModel(fileName);
                    var label = specName is not null
                        ? specName + (englishOnly && !specName.Contains("英语") ? " · 英语专用" : "")
                        : (_isStt ? "自定义 Whisper · " : "自定义翻译模型 · ") + fileName + (englishOnly ? "（英语专用，未验证）" : "（未验证）");
                    choices.Add(new LocalModelChoice(fileName, label));
                }
            }
            LocalModelCombo.ItemsSource = choices;
            var configuredName = Path.GetFileName(_pendingLocalModel);
            var match = choices.FirstOrDefault(x => x.FileName.Equals(configuredName, StringComparison.OrdinalIgnoreCase));
            LocalModelCombo.SelectedItem = match;
            _pendingLocalModel = match?.FileName ?? "";
            LocalModelHint.Text = !runtimeReady
                ? (installed.Count > 0
                    ? $"检测到 {installed.Count} 个模型文件，但缺少对应的运行库，暂时不能选择。请先到左侧“离线组件”补装运行库。"
                    : "还没有检测到对应的运行库和模型。请先到左侧“离线组件”下载或导入。")
                : choices.Count == 0
                    ? "还没有已安装的模型。请到左侧“离线组件”下载或导入模型。"
                    : _isStt
                        ? "这里只列出本机已安装的 Whisper 模型。模型保存并应用后，下次开始监听生效。"
                        : "这里只列出本机已安装的翻译模型。模型保存并应用后，下次开始监听生效。";
            UpdateLocalModelNotice();
        }
        finally { _updatingLocalModel = false; }
    }

    private void LocalModelCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_updatingLocalModel || _loading) return;
        if (LocalModelCombo.SelectedItem is not LocalModelChoice choice) return;
        _pendingLocalModel = choice.FileName;
        MarkDirty();
        UpdateLocalModelNotice();
        UpdateLanguageUi();
    }

    private void UpdateLocalModelNotice()
    {
        if (_currentDescriptor is null || !_currentDescriptor.IsLocal) return;
        var id = _currentDescriptor.Id.ToLowerInvariant();
        if (id == "windows-livecaptions") return;
        if (id == "local-qwen3-asr")
        {
            var qwenRuntimeReady = QwenRuntimeLooksValid(QwenRuntimeBox.Text);
            var qwenModelReady = QwenModelLooksValid(QwenModelBox.Text);
            var qwenReady = qwenRuntimeReady && qwenModelReady;
            LocalNoticePanel.Background = (Brush)FindResource(qwenReady ? "SuccessSoftBrush" : "WarningSoftBrush");
            LocalNoticePanel.BorderBrush = (Brush)FindResource(qwenReady ? "SuccessBrush" : "WarningBrush");
            LocalNoticeText.Foreground = (Brush)FindResource(qwenReady ? "SuccessBrush" : "WarningBrush");
            LocalNoticeText.Text = qwenReady
                ? "运行目录和模型文件夹已选择。点击“保存并应用”后，下次开始监听会启动 Qwen3-ASR 本地服务；首次加载模型可能需要几秒。"
                : !qwenRuntimeReady
                    ? "请选择包含 python.exe 和 qwen_asr_gguf 的运行目录。"
                    : "请选择包含编码器 ONNX 和 GGUF 文件的 Qwen3-ASR-GGUF 模型文件夹。";
            return;
        }
        var runtimeReady = _isStt ? LocalEngineLocator.IsWhisperRuntimeInstalled : LocalEngineLocator.IsLlamaRuntimeInstalled;
        var choice = LocalModelCombo.SelectedItem as LocalModelChoice;
        var ready = runtimeReady && choice is not null;
        LocalNoticePanel.Background = (Brush)FindResource(ready ? "SuccessSoftBrush" : "WarningSoftBrush");
        LocalNoticePanel.BorderBrush = (Brush)FindResource(ready ? "SuccessBrush" : "WarningBrush");
        LocalNoticeText.Foreground = (Brush)FindResource(ready ? "SuccessBrush" : "WarningBrush");
        if (ready)
        {
            LocalNoticeText.Text = _isStt
                ? $"当前选择：{choice!.DisplayName}。点击下方“保存并应用”后，下次开始监听就会使用它；识别在本机运行，不调用 API。"
                : $"当前选择：{choice!.DisplayName}。点击下方“保存并应用”后，下次开始监听就会使用它；本地运行，不消耗 API 额度。";
        }
        else
        {
            LocalNoticeText.Text = !runtimeReady
                ? (_isStt ? "还没有可用的 Whisper 运行库。请先到左侧“离线组件”补装运行库。" : "还没有可用的 llama.cpp 运行库。请先到左侧“离线组件”补装运行库。")
                : (_isStt ? "请先选择本机已安装的 Whisper 模型，再保存并应用。" : "请先选择本机已安装的翻译模型，再保存并应用。");
        }
    }

    private void LoadFields(EngineDescriptor descriptor)
    {
        var config = GetConfigs()[descriptor.Id];
        var wasLoading = _loading;
        _loading = true;
        EndpointBox.Text = config.Endpoint;
        ApiKeyBox.Password = config.ApiKey;
        AppIdBox.Text = config.AppId;
        ModelBox.Text = config.Model;
        HeadersBox.Text = config.HeadersJson;
        RequestTemplateBox.Text = config.RequestTemplate;
        ResponsePathBox.Text = config.ResponsePath;
        ProxyUrlBox.Text = config.ProxyUrl;
        QwenRuntimeBox.Text = config.RuntimePath;
        QwenModelBox.Text = config.Model;
        _loading = wasLoading;
    }

    private void CommitFields(EngineDescriptor descriptor)
    {
        if (!descriptor.IsLocal)
        {
            var config = GetConfigs()[descriptor.Id];
            config.Endpoint = EndpointBox.Text.Trim();
            config.ApiKey = ApiKeyBox.Password.Trim();
            config.AppId = AppIdBox.Text.Trim();
            config.Model = ModelBox.Text.Trim();
            config.HeadersJson = HeadersBox.Text.Trim();
            config.RequestTemplate = RequestTemplateBox.Text;
            config.ResponsePath = ResponsePathBox.Text.Trim();
            config.ProxyUrl = ProxyUrlBox.Text.Trim();
        }
        else if (descriptor.Id.Equals("local-qwen3-asr", StringComparison.OrdinalIgnoreCase))
        {
            var config = GetConfigs()[descriptor.Id];
            config.RuntimePath = QwenRuntimeBox.Text.Trim();
            config.Model = QwenModelBox.Text.Trim();
        }
    }

    private void Field_Changed(object sender, TextChangedEventArgs e) => MarkDirty();

    private void QwenField_Changed(object sender, TextChangedEventArgs e)
    {
        MarkDirty();
        if (!_loading && _currentDescriptor is not null) UpdateLocalModelNotice();
    }

    private void QwenRuntimeBrowseButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "选择包含 python.exe 和 qwen_asr_gguf 的运行目录" };
        if (dialog.ShowDialog(Window.GetWindow(this)) == true) QwenRuntimeBox.Text = dialog.FolderName;
    }

    private void QwenModelBrowseButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "选择 Qwen3-ASR-GGUF 模型文件夹" };
        if (dialog.ShowDialog(Window.GetWindow(this)) == true) QwenModelBox.Text = dialog.FolderName;
    }

    private static bool QwenRuntimeLooksValid(string path)
    {
        try
        {
            var root = (path ?? "").Trim();
            return root.Length > 0 &&
                   File.Exists(Path.Combine(root, "python.exe")) &&
                   Directory.Exists(Path.Combine(root, "Lib", "site-packages", "qwen_asr_gguf"));
        }
        catch { return false; }
    }

    private static bool QwenModelLooksValid(string path)
    {
        try
        {
            var root = (path ?? "").Trim();
            return root.Length > 0 &&
                   Directory.Exists(root) &&
                   File.Exists(Path.Combine(root, "qwen3_asr_encoder_frontend.int4.onnx")) &&
                   File.Exists(Path.Combine(root, "qwen3_asr_encoder_backend.int4.onnx")) &&
                   File.Exists(Path.Combine(root, "qwen3_asr_llm.q4_k.gguf"));
        }
        catch { return false; }
    }

    private void ApiKeyBox_PasswordChanged(object sender, RoutedEventArgs e) => MarkDirty();

    private void MarkDirty()
    {
        if (_loading) return;
        _dirty = true;
        ShowMessage("有未保存的修改", false);
    }

    private void ShowMessage(string message, bool error)
    {
        SaveMessage.Text = message;
        SaveMessage.Foreground = (Brush)FindResource(error ? "DangerBrush" : "AccentBrush");
    }

    private void SaveButton_Click(object sender, RoutedEventArgs e)
    {
        if (_currentDescriptor is null) return;
        if (_currentDescriptor.IsLocal &&
            _currentDescriptor.Id.Equals("local-qwen3-asr", StringComparison.OrdinalIgnoreCase))
        {
            if (!QwenRuntimeLooksValid(QwenRuntimeBox.Text))
            {
                ShowMessage("请选择有效的 Qwen3-ASR-GGUF 运行目录（包含 python.exe 和 qwen_asr_gguf）。", true);
                return;
            }
            if (!QwenModelLooksValid(QwenModelBox.Text))
            {
                ShowMessage("请选择有效的 Qwen3-ASR-GGUF 模型文件夹（包含编码器 ONNX 和 GGUF 文件）。", true);
                return;
            }
            var qwenConfig = GetConfigs()[_currentDescriptor.Id];
            qwenConfig.RuntimePath = QwenRuntimeBox.Text.Trim();
            qwenConfig.Model = QwenModelBox.Text.Trim();
        }
        else if (_currentDescriptor.IsLocal && !_currentDescriptor.Id.Equals("windows-livecaptions", StringComparison.OrdinalIgnoreCase))
        {
            if (LocalModelCombo.SelectedItem is not LocalModelChoice localModel)
            {
                ShowMessage("请先选择一个本机已安装的模型，再保存。", true);
                return;
            }
            GetConfigs()[_currentDescriptor.Id].Model = localModel.FileName;
        }
        if (_isStt)
        {
            var s = AppServices.Settings.Subtitle;
            if (SubtitleSourceLanguageCombo.SelectedItem is LanguageOption source) s.SourceLanguage = source.Code;
            if (SubtitleTargetLanguageCombo.SelectedItem is LanguageOption target) s.TargetLanguage = target.Code;
        }
        var previousKey = "";
        var previousAppId = "";
        if (!_currentDescriptor.IsLocal && GetConfigs().TryGetValue(_currentDescriptor.Id, out var beforeConfig))
        {
            previousKey = beforeConfig.ApiKey ?? "";
            previousAppId = beforeConfig.AppId ?? "";
        }
        if (!_currentDescriptor.IsLocal) CommitFields(_currentDescriptor);
        AppServices.Save();
        _dirty = false;
        ShowMessage("已保存，下次开始监听时使用。", false);
        if (!_currentDescriptor.IsLocal)
        {
            var prefix = _isStt ? "subtitle.stt." : "subtitle.translation.";
            ApiKeySyncService.PromptIfNeeded(Window.GetWindow(this), prefix + _currentDescriptor.Id.ToLowerInvariant(), previousKey, previousAppId);
        }
    }

    private void GetApiKeyButton_Click(object sender, RoutedEventArgs e)
        => ApiKeyLinks.Open(Window.GetWindow(this), _currentDescriptor?.Id);

    private void LoadTranslationOptions()
    {
        if (_isStt || _loadingOptions) return;
        _loadingOptions = true;
        try
        {
            var s = AppServices.Settings.Subtitle;
            ContextAwareToggle.IsChecked = s.ContextAwareEnabled;
            ContextCountCombo.SelectedItem = Math.Clamp(s.ContextSentenceCount, 1, 5).ToString();
            GlossaryBox.Text = string.Join(Environment.NewLine,
                TranslationMemoryStore.GetGlossary(s.SourceLanguage, s.TargetLanguage).Select(x => x.Source + "=" + x.Target));
            _optionsDirty = false;
            OptionsMessage.Text = "";
        }
        finally
        {
            _loadingOptions = false;
        }
        UpdateOptionsSupportState();
    }

    private void UpdateOptionsSupportState()
    {
        if (_isStt || _loadingOptions) return;
        var supported = _currentDescriptor?.SupportsContext == true;
        ContextAwareToggle.IsEnabled = supported;
        ContextCountCombo.IsEnabled = supported && ContextAwareToggle.IsChecked == true;
        GlossaryBox.IsEnabled = supported;
        OptionsSaveButton.IsEnabled = supported;
        if (supported)
        {
            ContextSupportHint.Text = "当前引擎支持上下文续译。每句都会附带前面的上下文，增加少量 Token 和延迟；术语表只作为发送给模型的固定译名要求。";
            ContextSupportHint.Foreground = (Brush)FindResource("TextSecondaryBrush");
        }
        else
        {
            ContextSupportHint.Text = $"当前引擎“{_currentDescriptor?.DisplayName ?? "未选择"}”不支持上下文续译，也不会使用术语表。请换用 DeepSeek、OpenAI 兼容、Ollama、OpenRouter 或本地 Qwen 后再设置。";
            ContextSupportHint.Foreground = (Brush)FindResource("WarningBrush");
        }

        if (supported)
        {
            ContextCountCombo.IsEnabled = ContextAwareToggle.IsChecked == true;
        }
    }

    private void Options_Changed(object sender, RoutedEventArgs e)
    {
        if (_loadingOptions) return;
        _optionsDirty = true;
        OptionsMessage.Text = "有未保存的修改";
        OptionsMessage.Foreground = (Brush)FindResource("WarningBrush");
        UpdateOptionsSupportState();
    }

    private void OptionsCombo_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loadingOptions) return;
        _optionsDirty = true;
        OptionsMessage.Text = "有未保存的修改";
        OptionsMessage.Foreground = (Brush)FindResource("WarningBrush");
    }

    private void OptionsText_Changed(object sender, TextChangedEventArgs e)
    {
        if (_loadingOptions) return;
        _optionsDirty = true;
        OptionsMessage.Text = "有未保存的修改";
        OptionsMessage.Foreground = (Brush)FindResource("WarningBrush");
    }

    private static List<GlossaryTerm> ParseGlossary(string text)
    {
        var result = new List<GlossaryTerm>();
        foreach (var raw in text.Split(new[] { "\r\n", "\n", "\r" }, StringSplitOptions.RemoveEmptyEntries))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#')) continue;
            var separator = line.IndexOf('=');
            if (separator <= 0) continue;
            var source = line[..separator].Trim();
            var target = line[(separator + 1)..].Trim();
            if (target.StartsWith('>')) target = target[1..].Trim();
            if (source.Length == 0 || target.Length == 0) continue;
            result.Add(new GlossaryTerm { Source = source, Target = target });
        }

        return result;
    }

    private void OptionsSaveButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isStt || _currentDescriptor?.SupportsContext != true) return;
        var s = AppServices.Settings.Subtitle;
        s.ContextAwareEnabled = ContextAwareToggle.IsChecked == true;
        s.ContextSentenceCount = int.TryParse(ContextCountCombo.SelectedItem as string, out var count) ? count : 3;
        TranslationMemoryStore.SetGlossary(ParseGlossary(GlossaryBox.Text), s.SourceLanguage, s.TargetLanguage);
        AppServices.Save();
        LoadTranslationOptions();
        OptionsMessage.Text = "上下文与术语表已保存；术语表已写入本地 remembered.json，下次开始监听时使用。";
        OptionsMessage.Foreground = (Brush)FindResource("AccentBrush");
    }

    private async void TestButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isStt || _testing) return;
        var descriptor = _currentDescriptor;
        if (descriptor is null) return;
        if (descriptor.IsLocal)
        {
            if (AppServices.TranslationReady(out _))
                ShowTestResult("离线翻译引擎已安装，但它不使用在线接口，这里不能单独测试模型。请保存并应用后回到“实时字幕”页开始监听，用实际字幕验证。", false);
            else
                ShowTestResult("还没有检测到已安装的离线翻译模型。请先到“离线组件”下载或导入 Qwen 模型，再回来保存使用。", true);
            return;
        }

        CommitFields(descriptor);
        _dirty = false;
        AppServices.Save();
        _testing = true;
        TestButton.IsEnabled = false;
        SaveButton.IsEnabled = false;
        TestButton.Content = "测试中…";
        ShowMessage("正在保存并测试连接…", false);
        var cts = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        try
        {
            var config = GetConfigs()[descriptor.Id];
            var provider = EngineRegistry.CreateTranslation(descriptor.Id, config);
            var result = await provider.TranslateAsync(
                "Hello, adventurer! The bridge is safe. Let's move.",
                "en",
                AppServices.Settings.Subtitle.TargetLanguage,
                TranslationPurpose.Subtitle,
                config,
                cts.Token);
            ShowTestResult("翻译成功：\n" + result, false);
            ShowMessage("连接测试成功。", false);
        }
        catch (Exception ex)
        {
            ShowTestResult("连接测试失败：\n" + ex.Message, true);
            ShowMessage("连接测试失败。", true);
        }
        finally
        {
            cts.Dispose();
            _testing = false;
            TestButton.IsEnabled = true;
            SaveButton.IsEnabled = true;
            TestButton.Content = "测试翻译";
        }
    }

    private void ShowTestResult(string message, bool error)
    {
        TestResultCard.Visibility = Visibility.Visible;
        TestResultText.Text = message;
        TestResultText.Foreground = (Brush)FindResource(error ? "DangerBrush" : "SuccessBrush");
    }
}

public sealed class LocalModelChoice
{
    public LocalModelChoice(string fileName, string displayName)
    {
        FileName = fileName;
        DisplayName = displayName;
    }

    public string FileName { get; }
    public string DisplayName { get; }
}
