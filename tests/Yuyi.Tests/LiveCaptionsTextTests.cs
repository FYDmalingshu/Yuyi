using Yuyi.Core.Providers;

namespace Yuyi.Tests;

public sealed class LiveCaptionsTextTests
{
    [Fact]
    public void ExtractLatestCompleteSentence_HandlesRollingTranscriptAndEdgeCases()
    {
        Assert.Null(WindowsLiveCaptionsText.ExtractLatestCompleteSentence(""));
        Assert.Null(WindowsLiveCaptionsText.ExtractLatestCompleteSentence("no punctuation yet"));
        Assert.Null(WindowsLiveCaptionsText.ExtractLatestCompleteSentence("..."));

        Assert.Equal("Hello adventurer.", WindowsLiveCaptionsText.ExtractLatestCompleteSentence("Old line. Hello adventurer. Next words without punctuation"));
        Assert.Equal("Welcome back.", WindowsLiveCaptionsText.ExtractLatestCompleteSentence("Old line. Hello adventurer. Welcome back."));
        Assert.Equal("Version 2.0 is out.", WindowsLiveCaptionsText.ExtractLatestCompleteSentence("Version 2.0 is out. Next"));
        Assert.Equal("He said \"Hello.\"", WindowsLiveCaptionsText.ExtractLatestCompleteSentence("He said \"Hello.\" Next"));
        Assert.Equal("今天天气不错？", WindowsLiveCaptionsText.ExtractLatestCompleteSentence("你好。今天天气不错？"));
        Assert.Equal("First line Second line.", WindowsLiveCaptionsText.ExtractLatestCompleteSentence("First line\nSecond line."));
    }

    [Fact]
    public void ExtractCurrentPartial_ReturnsOnlyTheUnfinishedTail()
    {
        Assert.Null(WindowsLiveCaptionsText.ExtractCurrentPartial(""));
        Assert.Null(WindowsLiveCaptionsText.ExtractCurrentPartial("Hello world."));
        Assert.Equal("Next words without punctuation", WindowsLiveCaptionsText.ExtractCurrentPartial("Old line. Hello adventurer. Next words without punctuation"));
        Assert.Equal("Next", WindowsLiveCaptionsText.ExtractCurrentPartial("Version 2.0 is out. Next"));
        Assert.Equal("Next", WindowsLiveCaptionsText.ExtractCurrentPartial("He said \"Hello.\" Next"));
        Assert.Equal("今天", WindowsLiveCaptionsText.ExtractCurrentPartial("你好。今天"));
        Assert.Equal("Hello, world", WindowsLiveCaptionsText.ExtractCurrentPartial("Hello, world"));
        Assert.True(WindowsLiveCaptionsText.IsNearDuplicate("Hello world.", "Hello, world!"));
        Assert.True(WindowsLiveCaptionsText.IsNearDuplicate("我想是的，在活动结束时，有点，哦，它会背叛他吗？", "我想是的 在活动结束时 有点 哦 它会背叛他吗"));
        Assert.False(WindowsLiveCaptionsText.IsNearDuplicate("Hello world.", "Goodbye everyone."));
    }
}
