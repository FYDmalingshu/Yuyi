using Yuyi.Core.Audio;
using Yuyi.Core.Settings;

namespace Yuyi.Core.Providers;

public static class EngineCatalog
{
    public static IReadOnlyList<EngineDescriptor> SttEngines { get; } = new List<EngineDescriptor>
    {
        new("deepseek-asr", "DeepSeek 语音识别", "在线识别，按音频时长计费；语种自动判断，需要 DeepSeek API Key。", "在线", NeedsApiKey: true),
        new("openai-asr", "自定义 / OpenAI 兼容语音识别", "自己填接口地址、API Key 和模型名称；适用于 OpenAI 风格 /audio/transcriptions 的云端或本地中转服务（OpenAI、Groq、硅基流动、faster-whisper、Speaches 等）。", "在线", NeedsApiKey: true),
        new("local-whisper", "Whisper 离线识别", "安装离线识别组件后可用；音频不离开本机。", "离线", IsLocal: true),
        new("local-qwen3-asr", "Qwen3-ASR 离线识别（GGUF，实验性）", "使用 Qwen3-ASR-GGUF 运行时和模型文件夹；需要选择运行目录和模型文件夹。支持 DirectML 加速，可用于字幕和语音转译；两边选择同一运行时和模型时共享一个本地服务。", "离线", IsLocal: true,
            RiskNote: "实验性功能。需要 Qwen3-ASR-GGUF 运行环境（含 Python、qwen_asr_gguf、ONNX Runtime 和 llama.cpp 文件）以及对应的 Qwen3-ASR-GGUF 模型文件夹；语译不会自动下载这套运行时。字幕和语音转译可以选择不同引擎或不同模型，也可以共用同一份；共用时语音请求优先。", AvailableForVoice: true),
        new("windows-livecaptions", "Windows 实时字幕（系统级）", "复用 Windows 11 自带的设备端语音识别：免费、无需 API Key，但会采集系统整体播放声音，不能按游戏进程隔离。", "系统本机", IsLocal: true,
            RiskNote: "这项识别不是只采所选游戏：Windows 实时字幕采集的是系统正在播放的声音，可能混入开黑语音、音乐或浏览器。使用前请先按 Win+Ctrl+L 打开“实时字幕”，安装所需语言包，并把实时字幕的源语言设为与语译一致（默认英语）。开始监听后，语译会自动最小化 Windows 实时字幕窗口，只显示语译浮窗；停止监听时会恢复系统窗口。本程序不控制 Windows 的识别模型、语言或准确度。",
            AvailableForVoice: false),
    };

    /// <summary>Recognition engines that can transcribe the voice module's microphone utterance.</summary>
    public static IReadOnlyList<EngineDescriptor> VoiceSttEngines { get; } =
        SttEngines.Where(x => x.AvailableForVoice).ToList();

    public static IReadOnlyList<EngineDescriptor> TranslationEngines { get; } = new List<EngineDescriptor>
    {
        new("deepseek-chat", "DeepSeek 翻译", "默认在线引擎；一个字幕 Key 同时用于识别和翻译，低延迟、低费用。", "在线", NeedsApiKey: true, SupportsContext: true),
        new("google-cloud", "Google Cloud 翻译（官方）", "官方翻译 API；需要 Google Cloud 项目和 API Key，每月有免费字符额度。", "在线", NeedsApiKey: true),
        new("google-free", "Google 翻译（免密钥）", "非官方网页接口，不需要账号，但可能被限流、拦截或失效。", "免密钥",
            RiskNote: "非官方免密钥接口，不受 Google 官方支持，可能随时被限流、要求验证码或失效。只建议临时使用；长期请换 Google Cloud 官方或带 Key 的引擎。"),
        new("google-backup", "Google 翻译 · 备用免密钥", "clients5 备用网页线路；免账号、可临时切换，但同样是非官方接口。", "免密钥",
            RiskNote: "非官方备用线路，同样可能被限流、验证码拦截或随时失效；不要作为唯一长期方案。"),
        new("baidu", "百度翻译", "百度翻译开放平台；填写 APP ID 和密钥，国内网络可直接使用。", "在线", NeedsApiKey: true),
        new("youdao", "有道翻译（官方）", "有道开放平台文本翻译；需要应用 ID 和应用密钥，按平台额度/规则计费。", "在线", NeedsApiKey: true),
        new("openai-chat", "OpenAI / 兼容 AI 翻译", "可接 OpenAI、OpenRouter、硅基流动，以及本机 LM Studio / llama.cpp / Ollama 的聊天接口；本机无鉴权服务可不填 Key。", "在线", NeedsApiKey: true, SupportsContext: true),
        new("ollama-chat", "Ollama 本地模型（可选 GPU）", "连接本机 Ollama 的聊天接口；需先安装 Ollama 并拉取模型。NVIDIA 显卡可自动加速，也可用 CPU；无内置模型。", "本地可选", SupportsContext: true),
        new("openrouter-chat", "OpenRouter AI 翻译", "OpenRouter 的统一模型接口；需要 OpenRouter API Key，可选免费或付费模型。", "在线", NeedsApiKey: true, SupportsContext: true),
        new("deepl", "DeepL", "适合欧洲语言互译；使用 DeepL API Free 或 Pro 密钥。", "在线", NeedsApiKey: true),
        new("libretranslate", "LibreTranslate", "开源机器翻译接口，可使用公共实例或自建服务。", "在线/自建"),
        new("mtranserver", "MTranServer（自建）", "连接自行部署的 MTranServer 本地/局域网服务；需要先运行服务并填入完整 /translate 地址，可留空 Key。", "自建"),
        new("custom-http", "自定义 HTTP 接口", "高级：自己填写 JSON 请求模板、请求头和返回路径，几乎可接任意 JSON API。", "自定义"),
        new("local-llm", "Qwen 离线翻译", "安装离线翻译组件后可用；断网也可翻译，速度取决于电脑性能。", "离线", IsLocal: true, SupportsContext: true),
    };

    public static IEnumerable<EngineDescriptor> All => SttEngines.Concat(TranslationEngines);

    public static EngineDescriptor GetStt(string id) =>
        SttEngines.FirstOrDefault(x => x.Id.Equals(id, StringComparison.OrdinalIgnoreCase))
        ?? SttEngines[0];

    public static EngineDescriptor GetVoiceStt(string id) =>
        VoiceSttEngines.FirstOrDefault(x => x.Id.Equals(id, StringComparison.OrdinalIgnoreCase))
        ?? VoiceSttEngines[0];

    public static EngineDescriptor GetTranslation(string id) =>
        TranslationEngines.FirstOrDefault(x => x.Id.Equals(id, StringComparison.OrdinalIgnoreCase))
        ?? TranslationEngines[0];

    public static EngineConfig CreateDefault(string id) => id.ToLowerInvariant() switch
    {
        "deepseek-asr" => new EngineConfig { Endpoint = "https://api.deepseek.com/v1/tools/asr" },
        "openai-asr" => new EngineConfig { Endpoint = "https://api.openai.com/v1/audio/transcriptions", Model = "whisper-1" },
        "local-whisper" => new EngineConfig(),
        "local-qwen3-asr" => new EngineConfig(),
        "deepseek-chat" => new EngineConfig { Endpoint = "https://api.deepseek.com/chat/completions", Model = "deepseek-flash" },
        "google-cloud" => new EngineConfig { Endpoint = "https://translation.googleapis.com/language/translate/v2" },
        "google-free" => new EngineConfig { Endpoint = "https://translate.googleapis.com/translate_a/single" },
        "google-backup" => new EngineConfig { Endpoint = "https://clients5.google.com/translate_a/t" },
        "baidu" => new EngineConfig { Endpoint = "https://fanyi-api.baidu.com/api/trans/vip/translate" },
        "youdao" => new EngineConfig { Endpoint = "https://openapi.youdao.com/api" },
        "openai-chat" => new EngineConfig { Endpoint = "https://api.openai.com/v1/chat/completions", Model = "gpt-4o-mini" },
        "ollama-chat" => new EngineConfig { Endpoint = "http://127.0.0.1:11434/v1/chat/completions", Model = "qwen3:4b" },
        "openrouter-chat" => new EngineConfig { Endpoint = "https://openrouter.ai/api/v1/chat/completions", Model = "openrouter/auto" },
        "deepl" => new EngineConfig { Endpoint = "https://api-free.deepl.com/v2/translate" },
        "libretranslate" => new EngineConfig { Endpoint = "https://libretranslate.com/translate" },
        "mtranserver" => new EngineConfig { Endpoint = "http://localhost:8989/translate" },
        "custom-http" => new EngineConfig
        {
            Endpoint = "",
            RequestTemplate = "{\"q\": {{text_json}}, \"source\": {{source_json}}, \"target\": {{target_json}}}",
            ResponsePath = "translation",
            HeadersJson = "{}",
        },
        "local-llm" => new EngineConfig(),
        _ => new EngineConfig(),
    };

    public static void Normalize(AppSettings settings)
    {
        settings.OfflineEnginesDirectory = (settings.OfflineEnginesDirectory ?? "").Trim();
        settings.Subtitle ??= new SubtitleSettings();
        var s = settings.Subtitle;
        s.SttConfigs = new Dictionary<string, EngineConfig>(s.SttConfigs ?? new(), StringComparer.OrdinalIgnoreCase);
        s.TranslationConfigs = new Dictionary<string, EngineConfig>(s.TranslationConfigs ?? new(), StringComparer.OrdinalIgnoreCase);
        foreach (var descriptor in All)
        {
            var dict = SttEngines.Contains(descriptor) ? s.SttConfigs : s.TranslationConfigs;
            if (!dict.TryGetValue(descriptor.Id, out var cfg) || cfg is null)
            {
                dict[descriptor.Id] = CreateDefault(descriptor.Id);
                continue;
            }

            var defaults = CreateDefault(descriptor.Id);
            if (string.IsNullOrWhiteSpace(cfg.Endpoint) && descriptor.Id != "custom-http") cfg.Endpoint = defaults.Endpoint;
            if (string.IsNullOrWhiteSpace(cfg.RequestTemplate)) cfg.RequestTemplate = defaults.RequestTemplate;
            if (string.IsNullOrWhiteSpace(cfg.ResponsePath)) cfg.ResponsePath = defaults.ResponsePath;
            if (string.IsNullOrWhiteSpace(cfg.HeadersJson)) cfg.HeadersJson = defaults.HeadersJson;
        }

        if (!s.SttConfigs.ContainsKey(s.SelectedSttEngine)) s.SelectedSttEngine = "deepseek-asr";
        if (!s.TranslationConfigs.ContainsKey(s.SelectedTranslationEngine)) s.SelectedTranslationEngine = "deepseek-chat";
        s.SttConfigs.Remove(""); s.TranslationConfigs.Remove("");
        s.SourceLanguage = string.IsNullOrWhiteSpace(s.SourceLanguage) ? "en" : s.SourceLanguage;
        s.TargetLanguage = string.IsNullOrWhiteSpace(s.TargetLanguage) ? "zh-CN" : s.TargetLanguage;
        s.AudioSourceKind = string.Equals(s.AudioSourceKind, SubtitleCaptureModes.PlaybackDevice, StringComparison.OrdinalIgnoreCase)
            ? SubtitleCaptureModes.PlaybackDevice
            : SubtitleCaptureModes.Window;
        s.CaptureOutputDeviceId ??= "";
        s.CaptureOutputDeviceName ??= "";
        s.Sensitivity = Math.Clamp(s.Sensitivity, 0, 100);
        s.EndSilenceMs = Math.Clamp(s.EndSilenceMs, 250, 1600);
        s.MaxSegmentSeconds = Math.Clamp(s.MaxSegmentSeconds, 4, 30);
        s.VadPreset = VadPresets.Normalize(s.VadPreset);
        s.Overlay ??= new OverlaySettings();
        s.Overlay.RecentLines = Math.Clamp(s.Overlay.RecentLines, 1, 8);
        s.Overlay.FontSize = Math.Clamp(s.Overlay.FontSize, 16, 64);
        s.Overlay.OriginalFontSize = Math.Clamp(s.Overlay.OriginalFontSize, 12, 48);
        s.Overlay.Width = Math.Clamp(s.Overlay.Width, 480, 1600);
        s.Overlay.BottomOffset = Math.Clamp(s.Overlay.BottomOffset, 0, 900);
        s.Overlay.BackgroundOpacity = Math.Clamp(s.Overlay.BackgroundOpacity, 0.0, 1.0);
        s.Overlay.HideAfterSeconds = Math.Clamp(s.Overlay.HideAfterSeconds, 0, 40);
        if (s.Overlay.CustomLeft is double left && (double.IsNaN(left) || double.IsInfinity(left))) s.Overlay.CustomLeft = null;
        if (s.Overlay.CustomTop is double top && (double.IsNaN(top) || double.IsInfinity(top))) s.Overlay.CustomTop = null;
        s.Overlay.OriginalColor = NormalizeOverlayColor(s.Overlay.OriginalColor, "#BDD5F5");
        s.Overlay.TranslatedColor = NormalizeOverlayColor(s.Overlay.TranslatedColor, "#FFFFFF");
   s.Overlay.CurrentTranslatedColor = string.IsNullOrWhiteSpace(s.Overlay.CurrentTranslatedColor)
   ? ""
   : NormalizeOverlayColor(s.Overlay.CurrentTranslatedColor, "");
   s.Overlay.BackgroundColor = NormalizeOverlayColor(s.Overlay.BackgroundColor, "#0A101D");
   s.Overlay.VoiceTranscriptFontSize = Math.Clamp(s.Overlay.VoiceTranscriptFontSize, 10, 44);
   s.Overlay.VoiceTranscriptColor = NormalizeOverlayColor(s.Overlay.VoiceTranscriptColor, "#BDD5F5");
   if (s.SelectedSttEngine.Equals("local-whisper", StringComparison.OrdinalIgnoreCase) &&
       s.SttConfigs.TryGetValue("local-whisper", out var whisperConfig) &&
       LocalEngineLocator.IsEnglishOnlyWhisperModel(Path.GetFileName(whisperConfig.Model ?? "")))
       s.SourceLanguage = "en";
        s.ContextSentenceCount = Math.Clamp(s.ContextSentenceCount, 1, 5);
        s.Glossary = (s.Glossary ?? new())
            .Where(x => x is not null && !string.IsNullOrWhiteSpace(x.Source) && !string.IsNullOrWhiteSpace(x.Target))
            .Select(x => new GlossaryTerm { Source = x.Source.Trim(), Target = x.Target.Trim() })
            .GroupBy(x => x.Source, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.Last())
            .Take(200)
            .ToList();
        settings.ApiKeySyncPrompted = (settings.ApiKeySyncPrompted ?? new())
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Distinct(StringComparer.Ordinal)
            .TakeLast(200)
            .ToList();
    }

    private static string NormalizeOverlayColor(string? value, string fallback)
    {
        var text = (value ?? "").Trim();
        if (text.Length == 6) text = "#" + text;
        if (text.Length != 7 || text[0] != '#') return fallback;
        for (var i = 1; i < text.Length; i++)
        {
            if (!Uri.IsHexDigit(text[i])) return fallback;
        }

        return "#" + text[1..].ToUpperInvariant();
    }
}
