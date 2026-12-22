using Yuyi.Core.Memory;
using Yuyi.VoiceCore;

namespace Yuyi.Tests;

public sealed class PttKeysAndMemoryTests
{
    [Theory]
    [InlineData("F9", "F9")]
    [InlineData("shift+ctrl+v", "Ctrl+Shift+V")]
    [InlineData("Alt+Q", "Alt+Q")]
    [InlineData("Ctrl+Shift+Alt+Win+OemPlus", "Ctrl+Shift+Alt+Win+OemPlus")]
    public void PttKeys_NormalizeArbitrarySingleKeysAndCombos(string input, string expected)
    {
        Assert.True(PttKeys.TryNormalize(input, out var normalized));
        Assert.Equal(expected, normalized);
    }

    [Theory]
    [InlineData("")]
    [InlineData("Ctrl+Shift")]
    [InlineData("A+B")]
    [InlineData("Ctrl+Ctrl+V")]
    [InlineData("NotAKey")]
    public void PttKeys_RejectsInvalidHotkeys(string input)
    {
        Assert.False(PttKeys.TryNormalize(input, out _));
    }

    [Fact]
    public void PttKeys_DisplayNameShowsReadableSymbolAndFallsBack()
    {
        Assert.Equal("Ctrl+=", PttKeys.DisplayName("Ctrl+OemPlus"));
        Assert.Equal("F9", PttKeys.NormalizeOrDefault("NotAKey"));
    }

    [Fact]
    public void TranslationMemory_NormalizesSourceForExactLookup()
    {
        Assert.Equal("hello, world", TranslationMemoryStore.NormalizeSource("  HELLO,   world!?  "));
        Assert.Equal("", TranslationMemoryStore.NormalizeSource(" ... "));
        Assert.NotEqual(
            TranslationMemoryStore.NormalizeSource("Open the door."),
            TranslationMemoryStore.NormalizeSource("Open the door now."));
    }

    [Fact]
    public void TranslationMemory_ExportImportRoundTrip_RejectsUnrelatedJson()
    {
        var source = new[]
        {
            new TranslationMemoryEntry { Source = "Enemy spotted.", Translation = "发现敌人。", SourceLanguage = "en", TargetLanguage = "zh-CN" },
        };
        var parsed = TranslationMemoryStore.ParseJson(TranslationMemoryStore.ExportJson(source));
        var entry = Assert.Single(parsed);
        Assert.Equal("Enemy spotted.", entry.Source);
        Assert.Equal("发现敌人。", entry.Translation);
        Assert.Throws<InvalidDataException>(() => TranslationMemoryStore.ParseJson("{\"kind\":\"other\",\"version\":1}"));
        Assert.Throws<InvalidDataException>(() => TranslationMemoryStore.ParseJson("not json"));
    }
}
