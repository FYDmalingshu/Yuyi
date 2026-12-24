using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using Yuyi.App.Views;
using Yuyi.Core;
using Yuyi.Core.Models;
using Yuyi.Core.Providers;
using Yuyi.Core.Settings;

namespace Yuyi.App.Modules.Voice.Views;

public partial class VoiceEnginesPage : UserControl
{
    private EngineDescriptor? _currentStt;
    private EngineDescriptor? _currentTranslation;
    private bool _uiReady;
    private bool _loading;
    private bool _dirty;
    private bool _updatingLocalSttModel;
    private bool _updatingLocalTranslationModel;

    public VoiceEnginesPage()
    {
        InitializeComponent();
        _uiReady = true;
        var voiceLanguages = Languages.All.Where(x => x.Code != "auto").ToList();
        InputLanguageCombo.ItemsSource = voiceLanguages;
        OutputLanguageCombo.ItemsSource = voiceLanguages;
        LoadFromSettings();
    }

    public void OnActivated()
    {
        if (!_dirty) LoadFromSettings();
    }

    private void LoadFromSettings()
    {
        var s = VoiceModuleServices.Settings;
        _loading = true;
        InputLanguageCombo.SelectedItem = Languages.All.FirstOrDefault(x => x.Code == s.SourceLanguage && x.Code != "auto") ?? Languages.All.First(x => x.Code == "zh-CN");
        OutputLanguageCombo.SelectedItem = Languages.All.FirstOrDefault(x => x.Code == s.TargetLanguage && x.Code != "auto") ?? Languages.All.First(x => x.Code == "en");
        SttCombo.ItemsSource = EngineCatalog.VoiceSttEngines;
        var stt = EngineCatalog.VoiceSttEngines.FirstOrDefault(x => x.Id.Equals(s.SelectedSttEngine, StringComparison.OrdinalIgnoreCase)) ?? EngineCatalog.VoiceSttEngines[0];
        SttCombo.SelectedItem = stt;
        _currentStt = stt;
        ApplySttDescriptor(stt);
        LoadSttFields(stt);
        UpdateSttLocalNotice();
        TranslationCombo.ItemsSource = EngineCatalog.TranslationEngines;
        var translation = EngineCatalog.GetTranslation(s.SelectedTranslationEngine);
        TranslationCombo.SelectedItem = translation;
        _currentTranslation = translation;
        ApplyTranslationDescriptor(translation);
        LoadTranslationFields(translation);
        _loading = false;
        _dirty = false;
        SaveMessage.Text = "";
    }

    private void SttCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_uiReady || _loading) return;
        if (SttCombo.SelectedItem is not EngineDescriptor next || _currentStt is null || next.Id == _currentStt.Id) return;
        CommitSttFields(_currentStt);
        VoiceModuleServices.Settings.SelectedSttEngine = next.Id;
        _currentStt = next;
        _loading = true;
        ApplySttDescriptor(next);
        LoadSttFields(next);
        UpdateSttLocalNotice();
        _loading = false;
        _dirty = false;
        VoiceModuleServices.Save();
        ShowSaveMessage($"识别引擎已切换为“{next.DisplayName}”。", false);
    }

    private void TranslationCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_uiReady || _loading) return;
        if (TranslationCombo.SelectedItem is not EngineDescriptor next || _currentTranslation is null || next.Id == _currentTranslation.Id) return;
        CommitTranslationFields(_currentTranslation);
        VoiceModuleServices.Settings.SelectedTranslationEngine = next.Id;
        _currentTranslation = next;
        _loading = true;
        ApplyTranslationDescriptor(next);
        LoadTranslationFields(next);
        _loading = false;
        _dirty = false;
        VoiceModuleServices.Save();
        ShowSaveMessage($"翻译引擎已切换为“{next.DisplayName}”。", false);
    }

    private void ApplySttDescriptor(EngineDescriptor descriptor)
    {
        SttSummaryText.Text = descriptor.Summary;
        var local = descriptor.IsLocal;
        var isQwen = descriptor.Id.Equals("local-qwen3-asr", StringComparison.OrdinalIgnoreCase);
        SttFieldsPanel.Visibility = local ? Visibility.Collapsed : Visibility.Visible;
        SttLocalNotice.Visibility = local ? Visibility.Visible : Visibility.Collapsed;
        SttQwenPanel.Visibility = isQwen ? Visibility.Visible : Visibility.Collapsed;
        PopulateLocalSttModelChoices(descriptor);
        UpdateSttLocalNotice();
        var showModel = descriptor.Id.Equals("openai-asr", StringComparison.OrdinalIgnoreCase);
        SttApiKeyLabel.Text = showModel ? "API Key（本机无鉴权服务可留空）" : "DeepSeek API Key";
        SttModelPanel.Visibility = showModel ? Visibility.Visible : Visibility.Collapsed;
        Grid.SetColumnSpan(SttApiKeyPanel, showModel ? 1 : 3);
        GetSttApiKeyButton.Visibility = ApiKeyLinks.UrlFor(descriptor.Id) is null ? Visibility.Collapsed : Visibility.Visible;
        GetSttApiKeyButton.ToolTip = ApiKeyLinks.TooltipFor(descriptor.Id);
    }

    private void PopulateLocalSttModelChoices(EngineDescriptor descriptor)
    {
        _updatingLocalSttModel = true;
        try
        {
            if (!descriptor.Id.Equals("local-whisper", StringComparison.OrdinalIgnoreCase))
            {
                SttLocalModelPanel.Visibility = Visibility.Collapsed;
                SttLocalModelCombo.ItemsSource = null;
                return;
            }
            SttLocalModelPanel.Visibility = Visibility.Visible;
            var runtimeReady = LocalEngineLocator.IsWhisperRuntimeInstalled;
            var installed = LocalEngineLocator.GetInstalledWhisperModels();
            var choices = new List<LocalModelChoice>();
            if (runtimeReady)
            {
                foreach (var path in installed)
                {
                    var fileName = Path.GetFileName(path);
                    var spec = OfflineEngineCatalog.WhisperModels.FirstOrDefault(x => x.FileName.Equals(fileName, StringComparison.OrdinalIgnoreCase));
                    var englishOnly = LocalEngineLocator.IsEnglishOnlyWhisperModel(fileName);
                    var label = spec is not null
                        ? spec.DisplayName + (englishOnly && !spec.DisplayName.Contains("英语") ? " · 英语专用" : "")
                        : "自定义 Whisper · " + fileName + (englishOnly ? "（英语专用，未验证）" : "（未验证）");
                    choices.Add(new LocalModelChoice(fileName, label));
                }
            }
            SttLocalModelCombo.ItemsSource = choices;
            var configured = VoiceModuleServices.Settings.SttConfigs.TryGetValue("local-whisper", out var cfg) ? cfg.Model : "";
            var configuredName = Path.GetFileName(configured ?? "");
            SttLocalModelCombo.SelectedItem = choices.FirstOrDefault(x => x.FileName.Equals(configuredName, StringComparison.OrdinalIgnoreCase));
            SttLocalModelHint.Text = !runtimeReady
                ? (installed.Count > 0 ? "检测到模型文件，但缺少 Whisper 运行库。请先到语译的“离线组件”补装运行库。" : "还没有安装 Whisper 运行库和模型。请先到语译的“离线组件”下载或导入。")
                : choices.Count == 0
                    ? "还没有已安装的 Whisper 模型。请先到语译的“离线组件”下载或导入。"
                    : "这里只列出本机已安装的 Whisper 模型；语音转译模块单独保存这个选择，不会改变语译字幕正在用的模型。";
        }
        finally { _updatingLocalSttModel = false; }
    }

    private void UpdateSttLocalNotice()
    {
        if (_currentStt is null) return;
        var isQwen = _currentStt.Id.Equals("local-qwen3-asr", StringComparison.OrdinalIgnoreCase);
        if (!isQwen && !_currentStt.Id.Equals("local-whisper", StringComparison.OrdinalIgnoreCase)) return;

        bool ready;
        string message;
        if (isQwen)
        {
            var runtime = SttQwenRuntimeBox.Text.Trim();
            var model = SttQwenModelBox.Text.Trim();
            ready = LocalQwenAsrSttProvider.IsRuntimeDirectoryValid(runtime) &&
                    LocalQwenAsrSttProvider.IsModelDirectoryValid(model);
            message = ready
                ? "语音转译会使用这个 Qwen3-ASR 运行时和模型。只有字幕选择同一路径时，两边才共用一份本地服务；否则会各自加载。"
                : "请填写有效的 Qwen3-ASR 运行目录和模型文件夹，再保存。";
        }
        else
        {
            var choice = SttLocalModelCombo.SelectedItem as LocalModelChoice;
            var runtimeReady = LocalEngineLocator.IsWhisperRuntimeInstalled;
            var language = (InputLanguageCombo.SelectedItem as LanguageOption)?.Code ?? VoiceModuleServices.Settings.SourceLanguage;
            var englishOnly = choice is not null && LocalEngineLocator.IsEnglishOnlyWhisperModel(choice.FileName);
            var mismatch = englishOnly && !language.StartsWith("en", StringComparison.OrdinalIgnoreCase);
            ready = runtimeReady && choice is not null && !mismatch;
            message = !runtimeReady
                ? "还没有可用的 Whisper 运行库。请先到语译的“离线组件”补装运行库。"
                : choice is null
                    ? "请先选择本机已安装的 Whisper 模型，再点“保存引擎设置”。"
                    : mismatch
                        ? $"当前选的是英语专用模型“{choice.DisplayName}”，但“你说的语言”不是英语，不能用它识别。请把输入语言改成英语（例如英文→中文），或改选多语言 Whisper 模型。"
                        : $"语音转译单独使用“{choice.DisplayName}”。修改后点“保存引擎设置”，下一句喊话生效；语译字幕的模型不会跟着改变。";
        }

        SttLocalNotice.Background = (Brush)FindResource(ready ? "SuccessSoftBrush" : "WarningSoftBrush");
        SttLocalNotice.BorderBrush = (Brush)FindResource(ready ? "SuccessBrush" : "WarningBrush");
        SttLocalNoticeText.Foreground = (Brush)FindResource(ready ? "SuccessBrush" : "WarningBrush");
        SttLocalNoticeText.Text = message;
    }

    private void ApplyTranslationDescriptor(EngineDescriptor descriptor)
    {
        TranslationSummaryText.Text = descriptor.Summary;
        TranslationRiskNotice.Visibility = string.IsNullOrWhiteSpace(descriptor.RiskNote) ? Visibility.Collapsed : Visibility.Visible;
        TranslationRiskText.Text = descriptor.RiskNote ?? "";
        var local = descriptor.IsLocal;
        TranslationFieldsPanel.Visibility = local ? Visibility.Collapsed : Visibility.Visible;
        TranslationLocalNotice.Visibility = local ? Visibility.Visible : Visibility.Collapsed;
        PopulateLocalTranslationModelChoices(descriptor);
        UpdateTranslationLocalNotice();
        var id = descriptor.Id.ToLowerInvariant();
        var showAppId = id is "baidu" or "youdao";
        var showModel = id is "deepseek-chat" or "openai-chat" or "ollama-chat" or "openrouter-chat";
        var showApiKey = id is not ("google-free" or "google-backup" or "ollama-chat");
        TranslationAppIdPanel.Visibility = showAppId ? Visibility.Visible : Visibility.Collapsed;
        TranslationModelPanel.Visibility = showModel ? Visibility.Visible : Visibility.Collapsed;
        TranslationApiKeyPanel.Visibility = showApiKey ? Visibility.Visible : Visibility.Collapsed;
        TranslationSpecialHint.Visibility = id == "custom-http" ? Visibility.Visible : Visibility.Collapsed;
        if (showModel && !showAppId)
        {
            Grid.SetColumn(TranslationModelPanel, 0);
            Grid.SetColumnSpan(TranslationModelPanel, 3);
        }
        else
        {
            Grid.SetColumnSpan(TranslationModelPanel, 1);
        }

        TranslationApiKeyLabel.Text = id switch
        {
            "baidu" => "密钥（Secret Key）",
            "youdao" => "应用密钥（App Secret）",
            "openai-chat" or "mtranserver" => "API Key（本机/自建无鉴权服务可留空）",
            "custom-http" => "API Key（可选，用于 {{apiKey}} 占位符）",
            _ => "API Key",
        };
        GetTranslationApiKeyButton.Visibility = ApiKeyLinks.UrlFor(id) is null ? Visibility.Collapsed : Visibility.Visible;
        GetTranslationApiKeyButton.ToolTip = ApiKeyLinks.TooltipFor(id);
    }

    private void PopulateLocalTranslationModelChoices(EngineDescriptor descriptor)
    {
        _updatingLocalTranslationModel = true;
        try
        {
            if (!descriptor.Id.Equals("local-llm", StringComparison.OrdinalIgnoreCase))
            {
                TranslationLocalModelPanel.Visibility = Visibility.Collapsed;
                TranslationLocalModelCombo.ItemsSource = null;
                return;
            }
            TranslationLocalModelPanel.Visibility = Visibility.Visible;
            var runtimeReady = LocalEngineLocator.IsLlamaRuntimeInstalled;
            var installed = LocalEngineLocator.GetInstalledLlamaModels();
            var choices = new List<LocalModelChoice>();
            if (runtimeReady)
            {
                foreach (var path in installed)
                {
                    var fileName = Path.GetFileName(path);
                    var spec = OfflineEngineCatalog.LlamaModels.FirstOrDefault(x => x.FileName.Equals(fileName, StringComparison.OrdinalIgnoreCase));
                    var label = spec is not null
                        ? spec.DisplayName
                        : "自定义翻译模型 · " + fileName + "（未验证）";
                    choices.Add(new LocalModelChoice(fileName, label));
                }
            }
            TranslationLocalModelCombo.ItemsSource = choices;
            var configured = VoiceModuleServices.Settings.TranslationConfigs.TryGetValue("local-llm", out var cfg) ? cfg.Model : "";
            var configuredName = Path.GetFileName(configured ?? "");
            TranslationLocalModelCombo.SelectedItem = choices.FirstOrDefault(x => x.FileName.Equals(configuredName, StringComparison.OrdinalIgnoreCase));
            TranslationLocalModelHint.Text = !runtimeReady
                ? (installed.Count > 0 ? "检测到模型文件，但缺少 llama.cpp 运行库。请先到语译的“离线组件”补装运行库。" : "还没有安装 llama.cpp 运行库和本地翻译模型。请先到语译的“离线组件”下载或导入。")
                : choices.Count == 0
                    ? "还没有已安装的本地翻译模型。请先到语译的“离线组件”下载或导入。"
                    : "这里只列出本机已安装的本地翻译模型；语音转译模块单独保存这个选择，不会改变语译字幕正在用的模型。";
        }
        finally { _updatingLocalTranslationModel = false; }
    }

    private void UpdateTranslationLocalNotice()
    {
        if (_currentTranslation is null || !_currentTranslation.Id.Equals("local-llm", StringComparison.OrdinalIgnoreCase)) return;
        var choice = TranslationLocalModelCombo.SelectedItem as LocalModelChoice;
        var ready = LocalEngineLocator.IsLlamaRuntimeInstalled && choice is not null;
        TranslationLocalNotice.Background = (Brush)FindResource(ready ? "SuccessSoftBrush" : "WarningSoftBrush");
        TranslationLocalNotice.BorderBrush = (Brush)FindResource(ready ? "SuccessBrush" : "WarningBrush");
        TranslationLocalNoticeText.Foreground = (Brush)FindResource(ready ? "SuccessBrush" : "WarningBrush");
        TranslationLocalNoticeText.Text = !LocalEngineLocator.IsLlamaRuntimeInstalled
            ? "还没有可用的 llama.cpp 运行库。请先到语译的“离线组件”补装运行库。"
            : choice is null
                ? "请先选择本机已安装的本地翻译模型，再点“保存引擎设置”。"
                : $"语音转译单独使用“{choice.DisplayName}”。修改后点“保存引擎设置”，下一句喊话生效；语译字幕的模型不会跟着改变。";
    }

    private void SttLocalModelCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_updatingLocalSttModel || _loading) return;
        MarkDirty();
        UpdateSttLocalNotice();
    }

    private void TranslationLocalModelCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_updatingLocalTranslationModel || _loading) return;
        MarkDirty();
        UpdateTranslationLocalNotice();
    }

    private void LoadSttFields(EngineDescriptor descriptor)
    {
        var cfg = VoiceModuleServices.Settings.SttConfigs[descriptor.Id];
        SttEndpointBox.Text = cfg.Endpoint;
        SttApiKeyBox.Password = cfg.ApiKey;
        SttModelBox.Text = cfg.Model;
        SttProxyBox.Text = cfg.ProxyUrl;
        SttQwenRuntimeBox.Text = cfg.RuntimePath;
        SttQwenModelBox.Text = cfg.Model;
    }

    private void CommitSttFields(EngineDescriptor descriptor)
    {
        var cfg = VoiceModuleServices.Settings.SttConfigs[descriptor.Id];
        if (descriptor.Id.Equals("local-qwen3-asr", StringComparison.OrdinalIgnoreCase))
        {
            cfg.RuntimePath = SttQwenRuntimeBox.Text.Trim();
            cfg.Model = SttQwenModelBox.Text.Trim();
            return;
        }
        if (descriptor.IsLocal) return;
        cfg.Endpoint = SttEndpointBox.Text.Trim();
        cfg.ApiKey = SttApiKeyBox.Password.Trim();
        cfg.ProxyUrl = SttProxyBox.Text.Trim();
        if (descriptor.Id.Equals("openai-asr", StringComparison.OrdinalIgnoreCase)) cfg.Model = SttModelBox.Text.Trim();
    }

    private void LoadTranslationFields(EngineDescriptor descriptor)
    {
        var cfg = VoiceModuleServices.Settings.TranslationConfigs[descriptor.Id];
        TranslationEndpointBox.Text = cfg.Endpoint;
        TranslationAppIdBox.Text = cfg.AppId;
        TranslationModelBox.Text = cfg.Model;
        TranslationApiKeyBox.Password = cfg.ApiKey;
        TranslationProxyBox.Text = cfg.ProxyUrl;
    }

    private void CommitTranslationFields(EngineDescriptor descriptor)
    {
        if (descriptor.IsLocal) return;
        var cfg = VoiceModuleServices.Settings.TranslationConfigs[descriptor.Id];
        cfg.Endpoint = TranslationEndpointBox.Text.Trim();
        cfg.ApiKey = TranslationApiKeyBox.Password.Trim();
        cfg.ProxyUrl = TranslationProxyBox.Text.Trim();
        var id = descriptor.Id.ToLowerInvariant();
        if (id is "baidu" or "youdao") cfg.AppId = TranslationAppIdBox.Text.Trim();
        if (id is "deepseek-chat" or "openai-chat" or "ollama-chat" or "openrouter-chat") cfg.Model = TranslationModelBox.Text.Trim();
    }

    private void SttField_Changed(object sender, TextChangedEventArgs e)
    {
        MarkDirty();
        if (!_loading) UpdateSttLocalNotice();
    }

    private void SttQwenRuntimeBrowseButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "选择包含 python.exe 和 qwen_asr_gguf 的运行目录" };
        if (dialog.ShowDialog(Window.GetWindow(this)) == true) SttQwenRuntimeBox.Text = dialog.FolderName;
    }

    private void SttQwenModelBrowseButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "选择 Qwen3-ASR-GGUF 模型文件夹" };
        if (dialog.ShowDialog(Window.GetWindow(this)) == true) SttQwenModelBox.Text = dialog.FolderName;
    }
    private void SttApiKeyBox_PasswordChanged(object sender, RoutedEventArgs e) => MarkDirty();
    private void TranslationField_Changed(object sender, TextChangedEventArgs e) => MarkDirty();
    private void TranslationApiKeyBox_PasswordChanged(object sender, RoutedEventArgs e) => MarkDirty();
    private void LanguageCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        UpdateSttLocalNotice();
        MarkDirty();
    }

    private void MarkDirty()
    {
        if (!_uiReady || _loading) return;
        _dirty = true;
        ShowSaveMessage("有未保存的修改。点击“保存引擎设置”后，下一句喊话生效。", false);
    }

    private void SaveButton_Click(object sender, RoutedEventArgs e)
    {
        if (_currentStt is null || _currentTranslation is null) return;
        var s = VoiceModuleServices.Settings;
        if (_currentStt.Id.Equals("local-whisper", StringComparison.OrdinalIgnoreCase))
        {
            if (SttLocalModelCombo.SelectedItem is not LocalModelChoice sttModel)
            {
                ShowSaveMessage("请先选择一个本机已安装的 Whisper 模型，再保存。", true);
                return;
            }
            var inputCode = (InputLanguageCombo.SelectedItem as LanguageOption)?.Code ?? s.SourceLanguage;
            if (LocalEngineLocator.IsEnglishOnlyWhisperModel(sttModel.FileName) && !inputCode.StartsWith("en", StringComparison.OrdinalIgnoreCase))
            {
                ShowSaveMessage("当前 Whisper 模型是英语专用模型，不能识别你现在选择的非英语输入。请把“你说的语言”改成英语，或改选多语言 Whisper 模型。", true);
                return;
            }
            s.SttConfigs["local-whisper"].Model = sttModel.FileName;
        }
        if (_currentStt.Id.Equals("local-qwen3-asr", StringComparison.OrdinalIgnoreCase))
        {
            var runtimePath = SttQwenRuntimeBox.Text.Trim();
            var modelPath = SttQwenModelBox.Text.Trim();
            if (!LocalQwenAsrSttProvider.IsRuntimeDirectoryValid(runtimePath))
            {
                ShowSaveMessage("Qwen3-ASR 运行目录无效。请选择包含 python.exe 和 qwen_asr_gguf 包的目录。", true);
                return;
            }
            if (!LocalQwenAsrSttProvider.IsModelDirectoryValid(modelPath))
            {
                ShowSaveMessage("Qwen3-ASR-GGUF 模型目录无效。请选择包含编码器 ONNX 文件和 qwen3_asr_llm.q4_k.gguf 的模型文件夹。", true);
                return;
            }
            s.SttConfigs["local-qwen3-asr"].RuntimePath = runtimePath;
            s.SttConfigs["local-qwen3-asr"].Model = modelPath;
        }
        if (_currentTranslation.Id.Equals("local-llm", StringComparison.OrdinalIgnoreCase))
        {
            if (TranslationLocalModelCombo.SelectedItem is not LocalModelChoice localTranslationModel)
            {
                ShowSaveMessage("请先选择一个本机已安装的本地翻译模型，再保存。", true);
                return;
            }
            s.TranslationConfigs["local-llm"].Model = localTranslationModel.FileName;
        }
        var oldSttConfig = VoiceModuleServices.Settings.SttConfigs[_currentStt.Id];
        var oldTranslationConfig = VoiceModuleServices.Settings.TranslationConfigs[_currentTranslation.Id];
        var oldSttKey = oldSttConfig.ApiKey ?? "";
        var oldSttAppId = oldSttConfig.AppId ?? "";
        var oldTranslationKey = oldTranslationConfig.ApiKey ?? "";
        var oldTranslationAppId = oldTranslationConfig.AppId ?? "";
        CommitSttFields(_currentStt);
        CommitTranslationFields(_currentTranslation);
        var newSttKey = oldSttConfig.ApiKey ?? "";
        var newSttAppId = oldSttConfig.AppId ?? "";
        var newTranslationKey = oldTranslationConfig.ApiKey ?? "";
        var newTranslationAppId = oldTranslationConfig.AppId ?? "";
        var sttChanged = !_currentStt.IsLocal &&
                         (!string.Equals(oldSttKey, newSttKey, StringComparison.Ordinal) ||
                          !string.Equals(oldSttAppId, newSttAppId, StringComparison.Ordinal));
        var translationChanged = !_currentTranslation.IsLocal &&
                                 (!string.Equals(oldTranslationKey, newTranslationKey, StringComparison.Ordinal) ||
                                  !string.Equals(oldTranslationAppId, newTranslationAppId, StringComparison.Ordinal));
        if (InputLanguageCombo.SelectedItem is LanguageOption input && input.Code != "auto") s.SourceLanguage = input.Code;
        if (OutputLanguageCombo.SelectedItem is LanguageOption output && output.Code != "auto") s.TargetLanguage = output.Code;
        VoiceModuleServices.Save();
        _dirty = false;
        ShowSaveMessage("已保存。下一句实际喊话会使用新的引擎、语言和密钥。", false);
        UpdateSummary();
        UpdateSttLocalNotice();
        UpdateTranslationLocalNotice();
        var window = Window.GetWindow(this);
        var syncedAny = false;
        if (sttChanged)
            syncedAny |= ApiKeySyncService.PromptIfNeeded(window, "voice.stt." + _currentStt.Id.ToLowerInvariant(), oldSttKey, oldSttAppId);
        if (translationChanged &&
            string.Equals(oldTranslationConfig.ApiKey ?? "", newTranslationKey, StringComparison.Ordinal) &&
            string.Equals(oldTranslationConfig.AppId ?? "", newTranslationAppId, StringComparison.Ordinal))
            syncedAny |= ApiKeySyncService.PromptIfNeeded(window, "voice.translation." + _currentTranslation.Id.ToLowerInvariant(), oldTranslationKey, oldTranslationAppId);
        if (syncedAny)
        {
            LoadFromSettings();
            ShowSaveMessage("已保存，并已同步所选凭据；界面已显示同步后的凭据。", false);
        }
    }

    private void GetSttApiKeyButton_Click(object sender, RoutedEventArgs e)
        => ApiKeyLinks.Open(Window.GetWindow(this), _currentStt?.Id);

    private void GetTranslationApiKeyButton_Click(object sender, RoutedEventArgs e)
        => ApiKeyLinks.Open(Window.GetWindow(this), _currentTranslation?.Id);

    private void UpdateSummary()
    {
        var s = VoiceModuleServices.Settings;
        TranslationSummaryText.Text = EngineCatalog.GetTranslation(s.SelectedTranslationEngine).Summary;
        SttSummaryText.Text = EngineCatalog.GetVoiceStt(s.SelectedSttEngine).Summary;
    }

    private void ShowSaveMessage(string message, bool error)
    {
        SaveMessage.Text = message;
        SaveMessage.Foreground = (Brush)FindResource(error ? "DangerBrush" : "TextSecondaryBrush");
    }

    private void ImportButton_Click(object sender, RoutedEventArgs e)
    {
        if (!File.Exists(AppPaths.SettingsFile))
        {
            ShowBanner("没有找到语译的配置文件。请先启动一次语译，再到“识别引擎”或“翻译引擎”保存好设置。", true);
            return;
        }

        try
        {
            var store = new SettingsStore<AppSettings>(AppPaths.SettingsFile);
            var imported = store.Load();
            EngineCatalog.Normalize(imported);
            var s = VoiceModuleServices.Settings;
            var previousWhisperModel = s.SttConfigs.TryGetValue("local-whisper", out var beforeWhisper) ? beforeWhisper.Model ?? "" : "";
            var previousLlamaModel = s.TranslationConfigs.TryGetValue("local-llm", out var beforeLlama) ? beforeLlama.Model ?? "" : "";
            s.SelectedSttEngine = imported.Subtitle.SelectedSttEngine;
            s.SelectedTranslationEngine = imported.Subtitle.SelectedTranslationEngine;
            s.SttConfigs = imported.Subtitle.SttConfigs.ToDictionary(kv => kv.Key, kv => kv.Value.Clone(), StringComparer.OrdinalIgnoreCase);
            s.TranslationConfigs = imported.Subtitle.TranslationConfigs.ToDictionary(kv => kv.Key, kv => kv.Value.Clone(), StringComparer.OrdinalIgnoreCase);
            if (s.SttConfigs.TryGetValue("local-whisper", out var importedWhisper)) importedWhisper.Model = previousWhisperModel;
            if (s.TranslationConfigs.TryGetValue("local-llm", out var importedLlama)) importedLlama.Model = previousLlamaModel;
            VoiceModuleServices.Save();
            _dirty = false;
            LoadFromSettings();
            ShowBanner("已导入语译的识别/翻译引擎、密钥、代理和 Qwen 路径。语音转译自己的输入/输出语言、Whisper 和本地翻译模型选择保持不变；语译的配置没有改变。", false);
        }
        catch (Exception ex)
        {
            ShowBanner("导入失败：" + ex.Message, true);
        }
    }

    private void ShowBanner(string message, bool error)
    {
        MessageCard.Visibility = Visibility.Visible;
        MessageText.Text = message;
        MessageCard.Background = (Brush)FindResource(error ? "DangerSoftBrush" : "SuccessSoftBrush");
        MessageCard.BorderBrush = error ? new SolidColorBrush(Color.FromRgb(0x69, 0x33, 0x46)) : new SolidColorBrush(Color.FromRgb(0x28, 0x5A, 0x4B));
        MessageCard.BorderThickness = new Thickness(1);
        MessageText.Foreground = (Brush)FindResource(error ? "DangerBrush" : "SuccessBrush");
    }
}
