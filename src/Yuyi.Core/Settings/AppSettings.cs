using System.Text.Json.Serialization;
using System.Security.Cryptography;
using System.Text;

namespace Yuyi.Core.Settings;

public sealed class AppSettings
{
    public int SchemaVersion { get; set; } = 1;
    public SubtitleSettings Subtitle { get; set; } = new();
    /// <summary>When false the subtitle module stops, but its pages stay reachable and the voice module remains usable.</summary>
    public bool SubtitleEnabled { get; set; } = true;
    public bool FirstRunCompleted { get; set; }
    /// <summary>Empty means the default: the engines folder next to the portable program directory.</summary>
    public string OfflineEnginesDirectory { get; set; } = "";
    /// <summary>Off by default: clicking X exits normally unless the user explicitly opts into tray behavior.</summary>
    public bool CloseWindowToTray { get; set; }
    /// <summary>Off by default: minimizing keeps the window on the taskbar unless opted in.</summary>
    public bool MinimizeWindowToTray { get; set; }
    /// <summary>Empty means the pinned version shipped in this build; set after an in-app runtime update.</summary>
    public string WhisperRuntimeTag { get; set; } = "";
    public string LlamaRuntimeTag { get; set; } = "";
    /// <summary>
    /// SHA-256 fingerprints of credential prompts already answered (never the keys themselves).
    /// Keeps intentionally separate API keys from being prompted again after restart.
    /// </summary>
    public List<string> ApiKeySyncPrompted { get; set; } = new();
}

public sealed class EngineConfig
{
    public string Endpoint { get; set; } = "";

    [JsonConverter(typeof(DpapiStringConverter))]
    public string ApiKey { get; set; } = "";

    public string AppId { get; set; } = "";
    public string Model { get; set; } = "";
    public string Voice { get; set; } = "";
    /// <summary>Speaking-speed multiplier for TTS providers that support it (1.0 = normal).</summary>
    public double Speed { get; set; } = 1.0;
    public string RequestTemplate { get; set; } = "";
    public string ResponsePath { get; set; } = "";
    public string HeadersJson { get; set; } = "";
    /// <summary>Optional local Python runtime directory for the experimental Qwen3-ASR engine.</summary>
    public string RuntimePath { get; set; } = "";
    public string ProxyUrl { get; set; } = "";

    public EngineConfig Clone() => (EngineConfig)MemberwiseClone();
}

public static class SubtitleCaptureModes
{
    public const string Window = "window";
    public const string PlaybackDevice = "playback-device";
}

public sealed class SubtitleSettings
{
    public string SelectedSttEngine { get; set; } = "deepseek-asr";
    /// <summary>"window" uses process loopback; "playback-device" captures one selected playback endpoint.</summary>
    public string AudioSourceKind { get; set; } = SubtitleCaptureModes.Window;
    public string CaptureOutputDeviceId { get; set; } = "";
    public string CaptureOutputDeviceName { get; set; } = "";
    public string SelectedTranslationEngine { get; set; } = "deepseek-chat";
    public Dictionary<string, EngineConfig> SttConfigs { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, EngineConfig> TranslationConfigs { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public string SourceLanguage { get; set; } = "en";
    public string TargetLanguage { get; set; } = "zh-CN";
    public int Sensitivity { get; set; } = 55;
    public int EndSilenceMs { get; set; } = 550;
    public int MaxSegmentSeconds { get; set; } = 12;
    /// <summary>Shared Silero VAD preset: loose, standard, or strict.</summary>
    public string VadPreset { get; set; } = "standard";
    public OverlaySettings Overlay { get; set; } = new();
    public bool ContextAwareEnabled { get; set; }
    public int ContextSentenceCount { get; set; } = 3;
    public List<GlossaryTerm> Glossary { get; set; } = new();
    /// <summary>Local translation memory is opt-in. Off means neither candidates nor lookups are used.</summary>
    public bool TranslationMemoryEnabled { get; set; }
}

public sealed class GlossaryTerm
{
    public string Source { get; set; } = "";
    public string Target { get; set; } = "";
}

public sealed class OverlaySettings
{
    public bool Enabled { get; set; } = true;
    public bool ShowOriginal { get; set; } = true;
    /// <summary>How many completed translations precede the current one in the merged paragraph.</summary>
    public int RecentLines { get; set; } = 4;
    public double FontSize { get; set; } = 30;
    public double OriginalFontSize { get; set; } = 20;
    public double Width { get; set; } = 980;
    public double BottomOffset { get; set; } = 96;
    public double BackgroundOpacity { get; set; } = 0.84;
    public int HideAfterSeconds { get; set; } = 8;
    /// <summary>Manual overlay position in WPF device-independent pixels; null means bottom-center.</summary>
    public double? CustomLeft { get; set; }
    public double? CustomTop { get; set; }
    public string OriginalColor { get; set; } = "#BDD5F5";
    public string TranslatedColor { get; set; } = "#FFFFFF";
    /// <summary>Empty means auto: the current translation uses LCT's derived contrast color.</summary>
    public string CurrentTranslatedColor { get; set; } = "";
    public string BackgroundColor { get; set; } = "#0A101D";
    public double VoiceTranscriptFontSize { get; set; } = 14;
    public string VoiceTranscriptColor { get; set; } = "#BDD5F5";
    /// <summary>When true the overlay (including its drag handle) is completely click-through.</summary>
    public bool Locked { get; set; } = true;
}

public sealed class DpapiStringConverter : JsonConverter<string>
{
    private const string Prefix = "dpapi:";
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("Yuyi.Settings.v1");

    public override string Read(ref System.Text.Json.Utf8JsonReader reader, Type typeToConvert, System.Text.Json.JsonSerializerOptions options)
    {
        var value = reader.GetString() ?? "";
        if (!value.StartsWith(Prefix, StringComparison.Ordinal)) return value;
        try
        {
            var protectedBytes = Convert.FromBase64String(value[Prefix.Length..]);
            var bytes = ProtectedData.Unprotect(protectedBytes, Entropy, DataProtectionScope.CurrentUser);
            return Encoding.UTF8.GetString(bytes);
        }
        catch
        {
            // A settings file copied from another Windows account cannot be decrypted.
            return "";
        }
    }

    public override void Write(System.Text.Json.Utf8JsonWriter writer, string value, System.Text.Json.JsonSerializerOptions options)
    {
        if (string.IsNullOrEmpty(value))
        {
            writer.WriteStringValue("");
            return;
        }

        var encrypted = ProtectedData.Protect(Encoding.UTF8.GetBytes(value), Entropy, DataProtectionScope.CurrentUser);
        writer.WriteStringValue(Prefix + Convert.ToBase64String(encrypted));
    }
}
