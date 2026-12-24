using Yuyi.Core.Providers;
using Yuyi.Core.Settings;

namespace Yuyi.VoiceCore;

/// <summary>Settings owned by the built-in voice translation module; independent from 语译's subtitle settings.</summary>
public sealed class VoiceSettings
{
    public bool Enabled { get; set; } = true;
    public string PttKey { get; set; } = "F9";
    public int MaxRecordingSeconds { get; set; } = 30;
    public int MicrophoneDeviceNumber { get; set; } = 0;
    public string MicrophoneName { get; set; } = "";
    public string MonitorOutputDeviceId { get; set; } = "";
    public string ActualOutputDeviceId { get; set; } = "";
    public int PlaybackVolumePercent { get; set; } = 85;
    public string SelectedSttEngine { get; set; } = "deepseek-asr";
    public string SelectedTranslationEngine { get; set; } = "deepseek-chat";
    public string SelectedTtsEngine { get; set; } = "windows-sapi";
    public Dictionary<string, EngineConfig> SttConfigs { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, EngineConfig> TranslationConfigs { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, EngineConfig> TtsConfigs { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public string SourceLanguage { get; set; } = "zh-CN";
    public string TargetLanguage { get; set; } = "en";
    public bool VoiceLampColorBlindFriendly { get; set; }
    /// <summary>When true, push-to-talk keeps working outside the voice page and while hidden to tray.</summary>
    public bool BackgroundHotkey { get; set; }
    public string AuditionText { get; set; } = "Enemy spotted on the left flank. I'm moving to cover you.";
    /// <summary>Optional user-selected Voicebox executable path; empty means auto-detect.</summary>
    public string VoiceboxExecutablePath { get; set; } = "";
}

public sealed record TtsEngineDescriptor(string Id, string DisplayName, string Summary, string Badge)
{
    public override string ToString() => DisplayName;
}

public static class TtsEngineCatalog
{
    public static IReadOnlyList<TtsEngineDescriptor> Engines { get; } = new List<TtsEngineDescriptor>
    {
        new("windows-sapi", "Windows 离线音色", "使用 Windows 自带语音，无需联网和密钥；音色取决于系统已安装的语音包。", "离线"),
        new("voicebox-tts", "本地 TTS 服务（Voicebox）", "连接本机 Voicebox；音色、音调和高级效果在 Voicebox 里设置，语译负责调用和播放。", "本地"),
        new("deepseek-tts", "DeepSeek 语音合成", "在线合成，提供 stella（女声）和 tide（男声），使用 DeepSeek API Key。", "在线"),
        new("openai-tts", "OpenAI 兼容语音合成", "在线合成，可填写 OpenAI 等服务的音色名，自定义程度最高。", "在线"),
    };

    public static TtsEngineDescriptor Get(string id) =>
        Engines.FirstOrDefault(x => x.Id.Equals(id, StringComparison.OrdinalIgnoreCase)) ?? Engines[0];

    public static EngineConfig CreateDefault(string id) => id.ToLowerInvariant() switch
    {
        "windows-sapi" => new EngineConfig { Voice = "" },
        "voicebox-tts" => new EngineConfig { Endpoint = "http://127.0.0.1:17493/v1/audio/speech", Model = "tts-1", Voice = "", Speed = 1.0 },
        "deepseek-tts" => new EngineConfig { Endpoint = "https://api.deepseek.com/v1/tools/tts", Voice = "tide", Model = "" },
        "openai-tts" => new EngineConfig { Endpoint = "https://api.openai.com/v1/audio/speech", Model = "tts-1", Voice = "alloy" },
        _ => new EngineConfig(),
    };

    public static void Normalize(VoiceSettings s)
    {
        s.SttConfigs = new Dictionary<string, EngineConfig>(s.SttConfigs ?? new(), StringComparer.OrdinalIgnoreCase);
        s.TranslationConfigs = new Dictionary<string, EngineConfig>(s.TranslationConfigs ?? new(), StringComparer.OrdinalIgnoreCase);
        s.TtsConfigs = new Dictionary<string, EngineConfig>(s.TtsConfigs ?? new(), StringComparer.OrdinalIgnoreCase);
        foreach (var desc in EngineCatalog.VoiceSttEngines)
        {
            if (!s.SttConfigs.TryGetValue(desc.Id, out var cfg) || cfg is null)
            {
                s.SttConfigs[desc.Id] = EngineCatalog.CreateDefault(desc.Id);
                continue;
            }

            var defaults = EngineCatalog.CreateDefault(desc.Id);
            if (string.IsNullOrWhiteSpace(cfg.Endpoint) && desc.Id != "custom-http" && !desc.IsLocal) cfg.Endpoint = defaults.Endpoint;
            if (string.IsNullOrWhiteSpace(cfg.RequestTemplate)) cfg.RequestTemplate = defaults.RequestTemplate;
            if (string.IsNullOrWhiteSpace(cfg.ResponsePath)) cfg.ResponsePath = defaults.ResponsePath;
            if (string.IsNullOrWhiteSpace(cfg.HeadersJson)) cfg.HeadersJson = defaults.HeadersJson;
        }

        foreach (var desc in EngineCatalog.TranslationEngines)
        {
            if (!s.TranslationConfigs.TryGetValue(desc.Id, out var cfg) || cfg is null)
            {
                s.TranslationConfigs[desc.Id] = EngineCatalog.CreateDefault(desc.Id);
                continue;
            }

            var defaults = EngineCatalog.CreateDefault(desc.Id);
            if (string.IsNullOrWhiteSpace(cfg.Endpoint) && desc.Id != "custom-http" && !desc.IsLocal) cfg.Endpoint = defaults.Endpoint;
            if (string.IsNullOrWhiteSpace(cfg.RequestTemplate)) cfg.RequestTemplate = defaults.RequestTemplate;
            if (string.IsNullOrWhiteSpace(cfg.ResponsePath)) cfg.ResponsePath = defaults.ResponsePath;
            if (string.IsNullOrWhiteSpace(cfg.HeadersJson)) cfg.HeadersJson = defaults.HeadersJson;
        }

        foreach (var desc in Engines)
        {
            if (!s.TtsConfigs.TryGetValue(desc.Id, out var cfg) || cfg is null)
            {
                s.TtsConfigs[desc.Id] = CreateDefault(desc.Id);
                continue;
            }

            var defaults = CreateDefault(desc.Id);
            if (string.IsNullOrWhiteSpace(cfg.Endpoint)) cfg.Endpoint = defaults.Endpoint;
            if (string.IsNullOrWhiteSpace(cfg.Model)) cfg.Model = defaults.Model;
            if (string.IsNullOrWhiteSpace(cfg.Voice)) cfg.Voice = defaults.Voice;
            if (double.IsNaN(cfg.Speed) || double.IsInfinity(cfg.Speed) || cfg.Speed <= 0) cfg.Speed = 1.0;
            cfg.Speed = Math.Clamp(cfg.Speed, 0.25, 4.0);
        }

        var validSttIds = EngineCatalog.VoiceSttEngines.Select(x => x.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var stale in s.SttConfigs.Keys.Where(x => !validSttIds.Contains(x)).ToList()) s.SttConfigs.Remove(stale);
        if (!s.SttConfigs.ContainsKey(s.SelectedSttEngine) ||
            !EngineCatalog.VoiceSttEngines.Any(x => x.Id.Equals(s.SelectedSttEngine, StringComparison.OrdinalIgnoreCase)))
            s.SelectedSttEngine = "deepseek-asr";
        if (!s.TranslationConfigs.ContainsKey(s.SelectedTranslationEngine)) s.SelectedTranslationEngine = "deepseek-chat";
        if (!s.TtsConfigs.ContainsKey(s.SelectedTtsEngine)) s.SelectedTtsEngine = "windows-sapi";
        s.PttKey = PttKeys.NormalizeOrDefault(s.PttKey);
        s.MaxRecordingSeconds = Math.Clamp(s.MaxRecordingSeconds, 5, 60);
        s.PlaybackVolumePercent = Math.Clamp(s.PlaybackVolumePercent, 0, 100);
        s.MicrophoneDeviceNumber = Math.Max(0, s.MicrophoneDeviceNumber);
        s.MicrophoneName ??= "";
        s.MonitorOutputDeviceId ??= "";
        s.ActualOutputDeviceId ??= "";
        s.SourceLanguage = string.IsNullOrWhiteSpace(s.SourceLanguage) ? "zh-CN" : s.SourceLanguage;
        s.TargetLanguage = string.IsNullOrWhiteSpace(s.TargetLanguage) ? "en" : s.TargetLanguage;
        s.VoiceboxExecutablePath ??= "";
        if (string.IsNullOrWhiteSpace(s.AuditionText)) s.AuditionText = "Enemy spotted on the left flank. I'm moving to cover you.";
        if (s.AuditionText.Length > 500) s.AuditionText = s.AuditionText[..500];
    }
}

public sealed record PttKeyOption(string Name, int VirtualKey, bool IsModifier = false, string Display = "");

/// <summary>
/// Push-to-talk hotkeys: one main key, optionally with Ctrl/Shift/Alt/Win.
/// Stored as a readable string such as "F9" or "Ctrl+Shift+V".
/// </summary>
public static class PttKeys
{
    public const string Default = "F9";
    private static readonly Dictionary<string, PttKeyOption> ByName = new(StringComparer.OrdinalIgnoreCase);
    private static readonly string[] ModifierOrder = { "Ctrl", "Shift", "Alt", "Win" };

    static PttKeys()
    {
        Add("Ctrl", 0x11, true, "Ctrl");
        Add("Shift", 0x10, true, "Shift");
        Add("Alt", 0x12, true, "Alt");
        Add("Win", 0x5B, true, "Win");
        for (var c = 'A'; c <= 'Z'; c++) Add(c.ToString(), c);
        for (var d = 0; d <= 9; d++) Add(d.ToString(), 0x30 + d);
        for (var f = 1; f <= 24; f++) Add("F" + f, 0x6F + f);
        for (var n = 0; n <= 9; n++) Add("NumPad" + n, 0x60 + n);
        Add("Multiply", 0x6A, false, "数字键盘 *");
        Add("Add", 0x6B, false, "数字键盘 +");
        Add("Separator", 0x6C, false, "数字键盘分隔符");
        Add("Subtract", 0x6D, false, "数字键盘 -");
        Add("Decimal", 0x6E, false, "数字键盘 .");
        Add("Divide", 0x6F, false, "数字键盘 /");
        Add("Tab", 0x09);
        Add("Enter", 0x0D);
        Add("Space", 0x20);
        Add("Backspace", 0x08);
        Add("Insert", 0x2D);
        Add("Delete", 0x2E);
        Add("Home", 0x24);
        Add("End", 0x23);
        Add("PageUp", 0x21);
        Add("PageDown", 0x22);
        Add("Up", 0x26);
        Add("Down", 0x28);
        Add("Left", 0x25);
        Add("Right", 0x27);
        Add("Pause", 0x13);
        Add("ScrollLock", 0x91);
        Add("PrintScreen", 0x2C);
        Add("CapsLock", 0x14);
        Add("NumLock", 0x90);
        Add("OemSemicolon", 0xBA, false, ";");
        Add("OemPlus", 0xBB, false, "=");
        Add("OemComma", 0xBC, false, ",");
        Add("OemMinus", 0xBD, false, "-");
        Add("OemPeriod", 0xBE, false, ".");
        Add("OemQuestion", 0xBF, false, "/");
        Add("OemTilde", 0xC0, false, "`");
        Add("OemOpenBrackets", 0xDB, false, "[");
        Add("OemPipe", 0xDC, false, "\\");
        Add("OemCloseBrackets", 0xDD, false, "]");
        Add("OemQuotes", 0xDE, false, "'");
        Add("OemBackslash", 0xE2, false, "\\");
    }

    private static void Add(string name, int vk, bool modifier = false, string display = "")
        => ByName[name] = new PttKeyOption(name, vk, modifier, string.IsNullOrEmpty(display) ? name : display);

    public static bool TryParse(string? spec, out IReadOnlyList<PttKeyOption> keys)
    {
        keys = Array.Empty<PttKeyOption>();
        var tokens = (spec ?? "").Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (tokens.Length == 0 || tokens.Length > 5) return false;
        var mods = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        PttKeyOption? main = null;
        foreach (var raw in tokens)
        {
            var token = raw.Trim();
            if (!ByName.TryGetValue(token, out var key)) return false;
            if (key.IsModifier)
            {
                if (!mods.Add(key.Name)) return false;
            }
            else
            {
                if (main is not null) return false; // modifiers + exactly one main key
                main = key;
            }
        }
        if (main is null) return false;
        var list = new List<PttKeyOption>();
        foreach (var modifier in ModifierOrder)
            if (mods.Contains(modifier)) list.Add(ByName[modifier]);
        list.Add(main);
        keys = list;
        return true;
    }

    public static bool TryNormalize(string? spec, out string normalized)
    {
        if (!TryParse(spec, out var keys))
        {
            normalized = "";
            return false;
        }
        normalized = string.Join("+", keys.Select(x => x.Name));
        return true;
    }

    public static string NormalizeOrDefault(string? spec) => TryNormalize(spec, out var normalized) ? normalized : Default;

    public static string DisplayName(string? spec)
    {
        if (!TryParse(spec, out var keys)) return Default;
        return string.Join("+", keys.Select(x => string.IsNullOrEmpty(x.Display) ? x.Name : x.Display));
    }

    public static bool IsDown(string? spec)
    {
        if (!TryParse(spec, out var keys)) return false;
        return keys.All(key => key.Name switch
        {
            "Ctrl" => IsVkDown(0xA2) || IsVkDown(0xA3),
            "Shift" => IsVkDown(0xA0) || IsVkDown(0xA1),
            "Alt" => IsVkDown(0xA4) || IsVkDown(0xA5),
            "Win" => IsVkDown(0x5B) || IsVkDown(0x5C),
            _ => IsVkDown(key.VirtualKey),
        });
    }

    private static bool IsVkDown(int vk) => (GetAsyncKeyState(vk) & 0x8000) != 0;

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int virtualKey);
}
