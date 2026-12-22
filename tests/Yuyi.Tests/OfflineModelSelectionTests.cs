using Yuyi.Core.Providers;
using Yuyi.Core.Settings;
using Yuyi.VoiceCore;

namespace Yuyi.Tests;

public sealed class OfflineModelSelectionTests
{
    [Theory]
    [InlineData("ggml-base.en.bin", true)]
    [InlineData("ggml-small.en.bin", true)]
    [InlineData("ggml-large-v3-turbo-q5_0.bin", false)]
    [InlineData("custom-whisper.bin", false)]
    public void EnglishOnlyWhisperDetection_UsesEnSuffix(string fileName, bool expected)
    {
        Assert.Equal(expected, LocalEngineLocator.IsEnglishOnlyWhisperModel(fileName));
    }

    [Fact]
    public void VoiceSettingsNormalize_RemovesWithdrawnBaiduVoiceEngineSelection()
    {
        var settings = new VoiceSettings { SelectedSttEngine = "baidu-speech-translation" };
        settings.SttConfigs["baidu-speech-translation"] = new EngineConfig();
        TtsEngineCatalog.Normalize(settings);
        Assert.Equal("deepseek-asr", settings.SelectedSttEngine);
        Assert.False(settings.SttConfigs.ContainsKey("baidu-speech-translation"));
        Assert.DoesNotContain(EngineCatalog.VoiceSttEngines, x => x.Id == "baidu-speech-translation");
    }

    [Fact]
    public void VoiceSettings_ColorBlindLampPaletteDefaultsOffAndSurvivesNormalize()
    {
        var settings = new VoiceSettings();
        Assert.False(settings.VoiceLampColorBlindFriendly);
        settings.VoiceLampColorBlindFriendly = true;
        TtsEngineCatalog.Normalize(settings);
        Assert.True(settings.VoiceLampColorBlindFriendly);
    }

    [Fact]
    public void SubtitleEnglishOnlyWhisper_LocksSourceLanguageToEnglish()
    {
        var app = new AppSettings();
        app.Subtitle.SelectedSttEngine = "local-whisper";
        app.Subtitle.SourceLanguage = "zh-CN";
        app.Subtitle.SttConfigs["local-whisper"] = new EngineConfig { Model = "ggml-small.en.bin" };
        EngineCatalog.Normalize(app);
        Assert.Equal("en", app.Subtitle.SourceLanguage);
    }

    [Fact]
    public void VoiceTranscriptOverlayStyle_HasDefaultsAndMinMax()
    {
        var app = new AppSettings();
        Assert.Equal(14, app.Subtitle.Overlay.VoiceTranscriptFontSize);
        Assert.Equal("#BDD5F5", app.Subtitle.Overlay.VoiceTranscriptColor);
        app.Subtitle.Overlay.VoiceTranscriptFontSize = 100;
        app.Subtitle.Overlay.VoiceTranscriptColor = "bad";
        EngineCatalog.Normalize(app);
        Assert.Equal(44, app.Subtitle.Overlay.VoiceTranscriptFontSize);
        Assert.Equal("#BDD5F5", app.Subtitle.Overlay.VoiceTranscriptColor);
    }
}
