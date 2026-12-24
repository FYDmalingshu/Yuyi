using Yuyi.Core.Pipeline;

namespace Yuyi.Tests;

public sealed class TranscriptRepeatGuardTests
{
    [Fact]
    public void LongIdenticalText_IsSuppressedWithinWindow()
    {
        var guard = new TranscriptRepeatGuard();
        var now = DateTimeOffset.UtcNow;
        const string text = "This is a long repeated sentence.";

        Assert.False(guard.ShouldSuppress(text, now));
        Assert.True(guard.ShouldSuppress("This is a long repeated sentence!", now.AddSeconds(5)));
        Assert.False(guard.ShouldSuppress("A different long sentence is here.", now.AddSeconds(6)));
    }

    [Fact]
    public void ShortText_CanBeRepeatedNaturally()
    {
        var guard = new TranscriptRepeatGuard();
        var now = DateTimeOffset.UtcNow;

        Assert.False(guard.ShouldSuppress("Okay.", now));
        Assert.False(guard.ShouldSuppress("Okay.", now.AddSeconds(2)));
    }

    [Fact]
    public void Repetition_AfterWindow_IsAcceptedAgain()
    {
        var guard = new TranscriptRepeatGuard();
        var now = DateTimeOffset.UtcNow;
        const string text = "This is a long repeated sentence.";

        Assert.False(guard.ShouldSuppress(text, now));
        Assert.True(guard.ShouldSuppress(text, now.AddSeconds(5)));
        Assert.False(guard.ShouldSuppress(text, now.AddSeconds(21)));
    }

    [Fact]
    public void Reset_ClearsRememberedText()
    {
        var guard = new TranscriptRepeatGuard();
        var now = DateTimeOffset.UtcNow;
        const string text = "This is a long repeated sentence.";

        Assert.False(guard.ShouldSuppress(text, now));
        guard.Reset();
        Assert.False(guard.ShouldSuppress(text, now.AddSeconds(1)));
    }
}
