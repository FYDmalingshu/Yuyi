using System.Text;
using Yuyi.Core.Models;
using Yuyi.Core.Providers;
using Yuyi.Core.Settings;
using Yuyi.VoiceCore;

namespace Yuyi.Tests;

public sealed class SettingsAndTextTests
{
    [Fact]
    public void DpapiSettingsRoundTrip_DoesNotStorePlaintext()
    {
        using var temp = new TempScope();
        var path = temp.Combine("settings.json");
        var store = new SettingsStore<AppSettings>(path);
        var settings = new AppSettings();
        settings.Subtitle.TranslationConfigs["deepseek-chat"] = new EngineConfig { ApiKey = "sk-secret-test-key-12345", Endpoint = "https://api.deepseek.com/chat/completions" };
        store.Save(settings);
        var raw = File.ReadAllText(path);
        Assert.DoesNotContain("sk-secret-test-key-12345", raw);
        Assert.Contains("dpapi:", raw);
        var loaded = store.Load();
        Assert.Equal("sk-secret-test-key-12345", loaded.Subtitle.TranslationConfigs["deepseek-chat"].ApiKey);
    }

    [Fact]
    public void EngineCatalogNormalize_ProvidesDefaultsForEveryOnlineProvider()
    {
        var settings = new AppSettings();
        EngineCatalog.Normalize(settings);
        Assert.Equal("deepseek-asr", settings.Subtitle.SelectedSttEngine);
        Assert.Equal("deepseek-chat", settings.Subtitle.SelectedTranslationEngine);
        foreach (var descriptor in EngineCatalog.SttEngines) Assert.True(settings.Subtitle.SttConfigs.ContainsKey(descriptor.Id));
        foreach (var descriptor in EngineCatalog.TranslationEngines) Assert.True(settings.Subtitle.TranslationConfigs.ContainsKey(descriptor.Id));
        Assert.Equal("https://api.deepseek.com/v1/tools/asr", settings.Subtitle.SttConfigs["deepseek-asr"].Endpoint);
        Assert.Equal("deepseek-flash", settings.Subtitle.TranslationConfigs["deepseek-chat"].Model);
        Assert.Equal("https://translation.googleapis.com/language/translate/v2", settings.Subtitle.TranslationConfigs["google-cloud"].Endpoint);
        settings.Subtitle.Sensitivity = 500;
        settings.Subtitle.SourceLanguage = "";
        settings.Subtitle.Overlay.BackgroundOpacity = 5;
        EngineCatalog.Normalize(settings);
        Assert.Equal(100, settings.Subtitle.Sensitivity);
        Assert.Equal("en", settings.Subtitle.SourceLanguage);
        Assert.Equal(1.0, settings.Subtitle.Overlay.BackgroundOpacity);
    }

    [Fact]
    public void PromptCleanup_RemovesThinkingAndWrapping()
    {
        Assert.Equal("你好，冒险者！", Prompting.Clean("  \"你好，冒险者！\"  "));
        Assert.Equal("You are ready.", Prompting.Clean("<think>internal chain</think>\nTranslation: “You are ready.”"));
        Assert.Equal("第一行\n第二行", Prompting.Clean("```text\n第一行\n第二行\n```"));
    }

    [Fact]
    public void VoiceSettingsNormalize_IsIndependentAndClampsValues()
    {
        var settings = new VoiceSettings();
        settings.PttKey = "NotAKey";
        settings.PlaybackVolumePercent = 500;
        settings.MaxRecordingSeconds = 1;
        TtsEngineCatalog.Normalize(settings);
        Assert.Equal("F9", settings.PttKey);
        Assert.Equal(100, settings.PlaybackVolumePercent);
        Assert.Equal(5, settings.MaxRecordingSeconds);
        Assert.Equal("deepseek-asr", settings.SelectedSttEngine);
        Assert.Equal("windows-sapi", settings.SelectedTtsEngine);
        foreach (var descriptor in TtsEngineCatalog.Engines) Assert.True(settings.TtsConfigs.ContainsKey(descriptor.Id));
        Assert.Equal("tide", settings.TtsConfigs["deepseek-tts"].Voice);
        Assert.Equal("alloy", settings.TtsConfigs["openai-tts"].Voice);
    }

    [Fact]
    public void OfflineCatalog_AllModelsHaveIntegrityMetadata()
    {
        Assert.NotEmpty(OfflineEngineCatalog.WhisperModels);
        Assert.NotEmpty(OfflineEngineCatalog.LlamaModels);
        foreach (var spec in OfflineEngineCatalog.WhisperModels)
        {
            Assert.Matches("^[0-9a-f]{64}$", spec.Sha256);
            Assert.True(spec.SizeBytes > 100_000_000);
            Assert.StartsWith("https://", spec.DownloadUrl);
        }
        foreach (var spec in OfflineEngineCatalog.LlamaModels)
        {
            Assert.Matches("^[0-9a-f]{64}$", spec.Sha256);
            Assert.True(spec.SizeBytes > 1_000_000_000);
            Assert.StartsWith("https://", spec.DownloadUrl);
        }
        Assert.Matches("^[0-9a-f]{64}$", OfflineEngineCatalog.WhisperRuntimeSha256);
        Assert.Matches("^[0-9a-f]{64}$", OfflineEngineCatalog.LlamaRuntimeSha256);
    }

    [Fact]
    public void SubtitleContextAndGlossary_NormalizeSafely()
    {
        var settings = new AppSettings();
        settings.Subtitle.ContextSentenceCount = 99;
        settings.Subtitle.Overlay.CustomLeft = double.NaN;
        settings.Subtitle.Overlay.CustomTop = 123.5;
        settings.Subtitle.Overlay.OriginalFontSize = 2;
        settings.Subtitle.Overlay.RecentLines = 99;
        settings.Subtitle.Overlay.OriginalColor = "bad";
        settings.Subtitle.Overlay.TranslatedColor = "ffcc00";
        settings.Subtitle.Overlay.CurrentTranslatedColor = "ab12ef";
        settings.Subtitle.Overlay.BackgroundColor = "#12345G";
        settings.Subtitle.Overlay.BackgroundOpacity = 0;
        settings.Subtitle.Overlay.Locked = false;
        settings.Subtitle.Glossary = new()
        {
            new GlossaryTerm { Source = " Mantis ", Target = " 曼蒂斯 " },
            new GlossaryTerm { Source = "mantis", Target = "螳螂" },
            new GlossaryTerm { Source = " ", Target = "bad" },
        };
        EngineCatalog.Normalize(settings);
        Assert.Equal(5, settings.Subtitle.ContextSentenceCount);
        Assert.Null(settings.Subtitle.Overlay.CustomLeft);
        Assert.Equal(123.5, settings.Subtitle.Overlay.CustomTop);
        Assert.Equal(12, settings.Subtitle.Overlay.OriginalFontSize);
        Assert.Equal(8, settings.Subtitle.Overlay.RecentLines);
        Assert.Equal("#BDD5F5", settings.Subtitle.Overlay.OriginalColor);
        Assert.Equal("#FFCC00", settings.Subtitle.Overlay.TranslatedColor);
        Assert.Equal("#AB12EF", settings.Subtitle.Overlay.CurrentTranslatedColor);
        Assert.Equal("#0A101D", settings.Subtitle.Overlay.BackgroundColor);
        Assert.Equal(0.0, settings.Subtitle.Overlay.BackgroundOpacity);
        Assert.False(settings.Subtitle.Overlay.Locked);
        var term = Assert.Single(settings.Subtitle.Glossary);
        Assert.Equal("mantis", term.Source);
        Assert.Equal("螳螂", term.Target);
        settings.Subtitle.Overlay.CurrentTranslatedColor = "bad";
        EngineCatalog.Normalize(settings);
        Assert.Equal("", settings.Subtitle.Overlay.CurrentTranslatedColor);
    }
}
