using Yuyi.Core;
using Yuyi.Core.Components;
using Yuyi.Core.Logging;
using Yuyi.Core.Providers;
using Yuyi.Core.Settings;

namespace Yuyi.App;

/// <summary>Application-wide settings owned by the small subtitle host.</summary>
public static class AppServices
{
    public static AppSettings Settings { get; private set; } = new();

    public static SettingsStore<AppSettings> Store { get; private set; } = null!;

    public static event Action? SettingsSaved;

    /// <summary>Raised after a subtitle session ends, when the memory page should show candidates.</summary>
    public static event Action? MemoryReviewRequested;

    public static void RequestMemoryReview() => MemoryReviewRequested?.Invoke();

    public static void Initialize()
    {
        AppPaths.EnsureCreated();
        Store = new SettingsStore<AppSettings>(AppPaths.SettingsFile);
        Settings = Store.Load();
        EngineCatalog.Normalize(Settings);
        OfflineEnginePaths.Configure(Settings.OfflineEnginesDirectory);
        OfflineEnginePaths.SetLegacyFallback(OfflineEngineMigration.ShouldUseLegacyFallback());
        EnsureEngineDirectories();
    }

    public static void Save()
    {
        EngineCatalog.Normalize(Settings);
        OfflineEnginePaths.Configure(Settings.OfflineEnginesDirectory);
        OfflineEnginePaths.SetLegacyFallback(OfflineEngineMigration.ShouldUseLegacyFallback());
        EnsureEngineDirectories();
        Store.Save(Settings);
        SettingsSaved?.Invoke();
    }

    private static void EnsureEngineDirectories()
    {
        try { OfflineEnginePaths.EnsureCreated(); }
        catch (Exception ex) { AppLog.Warn("offline engine directory unavailable: " + ex.Message); }
    }

    public static bool SttReady(out string message)
    {
        var s = Settings.Subtitle;
        var cfg = s.SttConfigs[s.SelectedSttEngine];
        var descriptor = EngineCatalog.GetStt(s.SelectedSttEngine);
        if (descriptor.Id.Equals("windows-livecaptions", StringComparison.OrdinalIgnoreCase))
        {
            if (WindowsLiveCaptionsReader.IsAvailable)
            {
                message = "";
                return true;
            }

            message = "当前系统缺少 Windows 实时字幕组件；它需要 Windows 11 22H2 或更高版本并启用“实时字幕”辅助功能。";
            return false;
        }

        if (descriptor.IsLocal)
        {
            if (descriptor.Id.Equals("local-qwen3-asr", StringComparison.OrdinalIgnoreCase))
            {
                if (LocalQwenAsrSttProvider.IsRuntimeDirectoryValid(cfg.RuntimePath) &&
                    LocalQwenAsrSttProvider.IsModelDirectoryValid(cfg.Model))
                {
                    message = "";
                    return true;
                }
                message = "Qwen3-ASR 离线识别还需要有效的 Qwen3-ASR-GGUF 运行目录和模型文件夹，请到“识别引擎”页配置后再开始监听。";
                return false;
            }

            if (LocalEngineLocator.LocalWhisperReady(cfg.Model))
            {
                message = "";
                return true;
            }

            message = "离线识别引擎尚未安装，或没有检测到 Whisper 模型。";
            return false;
        }

        if (descriptor.NeedsApiKey && string.IsNullOrWhiteSpace(cfg.ApiKey) && !IsLoopbackEndpoint(cfg.Endpoint))
        {
            message = $"识别引擎“{descriptor.DisplayName}”还没有填写 API Key。";
            return false;
        }

        message = "";
        return true;
    }

    public static bool TranslationReady(out string message)
    {
        var s = Settings.Subtitle;
        var cfg = s.TranslationConfigs[s.SelectedTranslationEngine];
        var descriptor = EngineCatalog.GetTranslation(s.SelectedTranslationEngine);
        if (descriptor.IsLocal)
        {
            if (LocalEngineLocator.LocalLlamaReady(cfg.Model))
            {
                message = "";
                return true;
            }

            message = "离线翻译引擎尚未安装，或没有检测到 Qwen 模型。";
            return false;
        }

        if (descriptor.NeedsApiKey && string.IsNullOrWhiteSpace(cfg.ApiKey) && !IsLoopbackEndpoint(cfg.Endpoint))
        {
            message = $"翻译引擎“{descriptor.DisplayName}”还没有填写密钥。";
            return false;
        }

        if (s.SelectedTranslationEngine.Equals("baidu", StringComparison.OrdinalIgnoreCase) && string.IsNullOrWhiteSpace(cfg.AppId))
        {
            message = "百度翻译还没有填写 APP ID。";
            return false;
        }

        if (s.SelectedTranslationEngine.Equals("youdao", StringComparison.OrdinalIgnoreCase) && string.IsNullOrWhiteSpace(cfg.AppId))
        {
            message = "有道翻译还没有填写应用 ID。";
            return false;
        }

        message = "";
        return true;
    }

    private static bool IsLoopbackEndpoint(string? endpoint)
    {
        try
        {
            return Uri.TryCreate(endpoint, UriKind.Absolute, out var uri) && uri.IsLoopback;
        }
        catch
        {
            return false;
        }
    }
}
