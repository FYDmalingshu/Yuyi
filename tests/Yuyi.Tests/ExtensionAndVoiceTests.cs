using Yuyi.Core;
using System.Text.Json;
using Yuyi.Core.Audio;
using Yuyi.Core.Providers;
using Yuyi.Core.Settings;
using Yuyi.VoiceCore;

namespace Yuyi.Tests;

public sealed class ExtensionAndVoiceTests
{
    [Fact]
    public void VoiceSettings_NeverSelectsSubtitleOnlyWindowsLiveCaptions()
    {
        var settings = new VoiceSettings { SelectedSttEngine = "windows-livecaptions" };
        TtsEngineCatalog.Normalize(settings);
        Assert.Equal("deepseek-asr", settings.SelectedSttEngine);
        Assert.DoesNotContain(EngineCatalog.VoiceSttEngines, x => x.Id == "windows-livecaptions");
        var live = Assert.Single(EngineCatalog.SttEngines, x => x.Id == "windows-livecaptions");
        Assert.True(live.IsLocal);
        Assert.False(live.AvailableForVoice);
        Assert.Contains("系统", live.RiskNote, StringComparison.Ordinal);
    }

    private sealed class CapturingProgress<T> : IProgress<T>
    {
        public List<T> Values { get; } = new();
        public void Report(T value) => Values.Add(value);
    }

    private sealed class FakeTtsProvider : ITextToSpeechProvider
    {
        public string Id => "fake";

        public Task<TtsAudio> SynthesizeAsync(string text, EngineConfig config, CancellationToken cancellationToken)
        {
            var pcm = new byte[3200];
            return Task.FromResult(new TtsAudio(AudioMath.BuildWav(pcm), "audio/wav"));
        }
    }

    [Fact]
    public async Task VoiceProcessor_RunsRecognizeTranslateSynthesizeWithIndependentConfig()
    {
        await using var server = new FakeHttpServer();
        server.Handler = request =>
        {
            if (request.PathOnly == "/v1/tools/asr")
            {
                Assert.Equal("Bearer voice-asr-key", request.Headers["Authorization"]);
                Assert.Contains("name=file", request.BodyText);
                return FakeHttpServer.Json(new { text = "冲啊，左侧有敌人！" });
            }
            if (request.PathOnly == "/chat/completions")
            {
                Assert.Equal("Bearer voice-chat-key", request.Headers["Authorization"]);
                using var doc = JsonDocument.Parse(request.BodyText);
                var system = doc.RootElement.GetProperty("messages")[0].GetProperty("content").GetString();
                Assert.Contains("voice chat", system);
                Assert.Equal("冲啊，左侧有敌人！", doc.RootElement.GetProperty("messages")[1].GetProperty("content").GetString());
                return FakeHttpServer.Json(new { choices = new[] { new { message = new { content = "\"Push left! Enemies on the left!\"" } } } });
            }
            return new FakeResponse(404, "{}");
        };

        var settings = new VoiceSettings();
        TtsEngineCatalog.Normalize(settings);
        settings.SelectedSttEngine = "deepseek-asr";
        settings.SelectedTranslationEngine = "deepseek-chat";
        settings.SelectedTtsEngine = "windows-sapi";
        settings.SttConfigs["deepseek-asr"].Endpoint = server.Url + "/v1/tools/asr";
        settings.SttConfigs["deepseek-asr"].ApiKey = "voice-asr-key";
        settings.TranslationConfigs["deepseek-chat"].Endpoint = server.Url + "/chat/completions";
        settings.TranslationConfigs["deepseek-chat"].ApiKey = "voice-chat-key";
        settings.TranslationConfigs["deepseek-chat"].Model = "deepseek-flash";
        var voices = TtsEngineRegistry.GetSapiVoices();
        var english = voices.FirstOrDefault(v => v.Culture.StartsWith("en", StringComparison.OrdinalIgnoreCase));
        settings.TtsConfigs["windows-sapi"].Voice = english?.Name ?? voices.FirstOrDefault()?.Name ?? "";

        var progress = new CapturingProgress<VoiceStage>();
        var result = await VoiceProcessor.ProcessAsync(AudioMath.BuildWav(new byte[3200]), settings, progress, CancellationToken.None, new FakeTtsProvider());
        Assert.Equal("冲啊，左侧有敌人！", result.Transcript);
        Assert.Equal("Push left! Enemies on the left!", result.Translation);
        Assert.Equal(new[] { VoiceStage.Recognizing, VoiceStage.Translating, VoiceStage.Synthesizing }, progress.Values);
        Assert.True(result.RecognitionMs >= 0);
        Assert.True(result.TranslationMs >= 0);
        Assert.True(result.SynthesisMs >= 0);
        Assert.True(result.Audio.Data.Length > 2000);
        Assert.Equal("RIFF", System.Text.Encoding.ASCII.GetString(result.Audio.Data, 0, 4));
        Assert.Equal(2, server.Requests.Count);
    }

    [Fact]
    public void WindowsSapi_EnumeratesVoicesAndSynthesizesWav()
    {
        var voices = TtsEngineRegistry.GetSapiVoices();
        Assert.NotEmpty(voices);
        Assert.Contains(voices, v => v.Culture.StartsWith("en", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(voices, v => v.EngineKind == "onecore");
    }

    [Fact]
    public void AudioDeviceCatalog_SeesVirtualCableDevices()
    {
        var outputs = AudioDeviceCatalog.GetOutputs();
        Assert.NotEmpty(outputs);
        Assert.Contains(outputs, x => x.IsLikelyVirtual);
        Assert.NotEmpty(AudioDeviceCatalog.GetMicrophones());
    }
}
