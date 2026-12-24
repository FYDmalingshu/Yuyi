using Yuyi.Core.Pipeline;

namespace Yuyi.Tests;

public sealed class TranscriptionCleanerTests
{
    [Theory]
    [InlineData("♪")]
    [InlineData("♪ ♪ ♫")]
    [InlineData("[Music]")]
    [InlineData("(Applause)")]
    [InlineData("Thank you for watching.")]
    [InlineData("Thanks for watching")]
    [InlineData("no no no no no no")]
    public void Clean_RemovesMusicAnnotationsAndKnownHallucinations(string input)
    {
        Assert.Equal("", TranscriptionCleaner.Clean(input));
    }

    [Theory]
    [InlineData("Hello, squad.", "Hello, squad.")]
    [InlineData("Thank you.", "Thank you.")]
    [InlineData("♪ Hello, squad. ♪", "Hello, squad.")]
    [InlineData("I'm here.", "I'm here.")]
    public void Clean_LeavesNormalSpeechAlone(string input, string expected)
    {
        Assert.Equal(expected, TranscriptionCleaner.Clean(input));
    }

    [Theory]
    [InlineData("you", 0.5, true)]
    [InlineData("The.", 0.8, true)]
    [InlineData("Uh", 0.4, true)]
    [InlineData("you", 1.2, false)]
    [InlineData("Thank you.", 0.7, false)]
    [InlineData("Go.", 0.5, false)]
    [InlineData("Hello, squad.", 0.5, false)]
    public void WhisperShortArtifactFilter_OnlyDropsNarrowShortCases(string text, double duration, bool expected)
    {
        Assert.Equal(expected, TranscriptionCleaner.IsLikelyWhisperShortArtifact(text, duration));
    }
}
