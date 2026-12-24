using System.Text.Json;
using Yuyi.Core.Memory;
using Yuyi.Core.Pipeline;
using Yuyi.Core.Providers;
using Yuyi.Core.Settings;
using Yuyi.VoiceCore;

namespace Yuyi.Tests;

public sealed class LocalLanguageStoreTests
{
    private static async Task WithTempHomeAsync(Func<Task> action)
    {
        var previous = Environment.GetEnvironmentVariable("YUYI_HOME");
        using var scope = new TempScope("language-store");
        Environment.SetEnvironmentVariable("YUYI_HOME", scope.Path);
        try
        {
            await action();
        }
        finally
        {
            Environment.SetEnvironmentVariable("YUYI_HOME", previous);
        }
    }

    [Fact]
    public async Task RememberedStore_LookupPrefersCorrection_FindsConflicts_AndKeepsTermsSeparate()
    {
        await WithTempHomeAsync(async () =>
        {
            Assert.False(File.Exists(TranslationMemoryStore.FilePath));
            TranslationMemoryStore.Save(new[]
            {
                new TranslationMemoryEntry { Type = RememberedTypes.Memory, Source = "Enemy spotted.", Translation = "左边发现敌人。", SourceLanguage = "en", TargetLanguage = "zh-CN" },
                new TranslationMemoryEntry { Type = RememberedTypes.Correction, Source = "Enemy spotted.", Translation = "左侧发现敌人。", SourceLanguage = "en", TargetLanguage = "zh-CN" },
                new TranslationMemoryEntry { Type = RememberedTypes.Term, Source = "Mantis", Translation = "曼蒂斯", SourceLanguage = "en", TargetLanguage = "zh-CN" },
            });

            Assert.True(File.Exists(TranslationMemoryStore.FilePath));
            Assert.True(TranslationMemoryStore.TryLookup("  ENEMY spotted! ", "en", "zh-CN", out var translation, out var type));
            Assert.Equal("左侧发现敌人。", translation);
            Assert.Equal(RememberedTypes.Correction, type);
            Assert.Contains(TranslationMemoryStore.GetGlossary("en", "zh-CN"), x => x.Source == "Mantis" && x.Target == "曼蒂斯");
            var conflict = Assert.Single(TranslationMemoryStore.FindConflicts());
            Assert.Equal("《Enemy spotted.》有冲突翻译内容", conflict.Message);
        });
    }

    [Fact]
    public async Task RememberedStore_ExportImportKeepsEntryTypes()
    {
        await WithTempHomeAsync(() =>
        {
            var entries = new[]
            {
                new TranslationMemoryEntry { Type = RememberedTypes.Correction, Source = "Hello.", Translation = "你好。", SourceLanguage = "en", TargetLanguage = "zh-CN" },
                new TranslationMemoryEntry { Type = RememberedTypes.Term, Source = "Mantis", Translation = "曼蒂斯", SourceLanguage = "en", TargetLanguage = "zh-CN" },
            };
            var parsed = TranslationMemoryStore.ParseJson(TranslationMemoryStore.ExportJson(entries));
            Assert.Equal(2, parsed.Count);
            Assert.Contains(parsed, x => x.Type == RememberedTypes.Correction);
            Assert.Contains(parsed, x => x.Type == RememberedTypes.Term);
            return Task.CompletedTask;
        });
    }

    [Fact]
    public async Task HistoryStore_MergesGameAndMicrophoneSources_AndCapsAt40()
    {
        await WithTempHomeAsync(() =>
        {
            Assert.False(File.Exists(LanguageHistoryStore.FilePath));
            var now = DateTimeOffset.Now;
            for (var i = 0; i < 45; i++)
            {
                var source = i % 2 == 0 ? CaptionSources.Window : CaptionSources.Microphone;
                LanguageHistoryStore.Upsert(new CaptionEntry(Guid.NewGuid(), now.AddSeconds(i), $"source {i}", $"译文 {i}",
                    CaptionStage.Completed, null, 1, 1, 1, 3, "test", source));
            }
            var history = LanguageHistoryStore.Load();
            Assert.Equal(40, history.Count);
            Assert.Contains(history, x => x.SourceLabel == CaptionSources.Microphone);
            Assert.Contains(history, x => x.SourceLabel == CaptionSources.Window);
            Assert.Equal(40, history.Select(x => x.Id).Distinct().Count());
            LanguageHistoryStore.Clear();
            Assert.Empty(LanguageHistoryStore.Load());
            Assert.False(File.Exists(LanguageHistoryStore.FilePath));
            return Task.CompletedTask;
        });
    }

    [Fact]
    public async Task VoiceboxApi_ChecksHealthAndListsVoiceProfiles()
    {
        await using var server = new FakeHttpServer();
        server.Handler = request => request.PathOnly switch
        {
            "/health" => new FakeResponse(200, JsonSerializer.Serialize(new { version = "0.7.3" })),
            "/v1/audio/voices" => new FakeResponse(200, JsonSerializer.Serialize(new
            {
                voices = new[] { new { id = "af_heart", name = "Heart" }, new { id = "narrator", name = "Narrator" } },
            })),
            _ => new FakeResponse(404, "{}"),
        };
        var config = new EngineConfig { Endpoint = server.Url + "/v1/audio/speech", Model = "tts-1" };

        var connection = await VoiceboxService.CheckAsync(config);
        Assert.True(connection.Connected);
        Assert.Equal("0.7.3", connection.Version);
        var voices = await VoiceboxService.GetVoicesAsync(config);
        Assert.Equal(new[] { "af_heart", "narrator" }, voices);
    }

    [Fact]
    public async Task VoiceboxProvider_SendsSelectedVoiceAndSpeed()
    {
        await using var server = new FakeHttpServer();
        server.Handler = request => request.PathOnly == "/v1/audio/speech"
            ? new FakeResponse(200, new string('x', 300), "audio/wav")
            : new FakeResponse(404, "{}");
        var config = new EngineConfig
        {
            Endpoint = server.Url + "/v1/audio/speech",
            Model = "tts-1",
            Voice = "af_heart",
            Speed = 1.25,
        };

        var audio = await TtsEngineRegistry.Create("voicebox-tts").SynthesizeAsync("Hello world.", config, CancellationToken.None);
        Assert.Equal(300, audio.Data.Length);
        var request = Assert.Single(server.Requests);
        using var doc = JsonDocument.Parse(request.BodyText);
        Assert.Equal("tts-1", doc.RootElement.GetProperty("model").GetString());
        Assert.Equal("af_heart", doc.RootElement.GetProperty("voice").GetString());
        Assert.Equal(1.25, doc.RootElement.GetProperty("speed").GetDouble(), 3);
        Assert.Equal("wav", doc.RootElement.GetProperty("response_format").GetString());
    }
}
