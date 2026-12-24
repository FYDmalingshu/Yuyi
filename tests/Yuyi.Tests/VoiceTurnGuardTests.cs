using Yuyi.VoiceCore;

namespace Yuyi.Tests;

public sealed class VoiceTurnGuardTests
{
    [Fact]
    public void LocalRepeat_IsSuppressed_ButOnlineRepeatIsNot()
    {
        var guard = new VoiceTurnGuard();
        var now = DateTimeOffset.UtcNow;
        const string text = "我们需要去卡车那里，守住左侧。";

        Assert.False(guard.ShouldSuppress(text, "local-qwen3-asr", now));
        Assert.True(guard.ShouldSuppress(text, "local-qwen3-asr", now.AddSeconds(5)));
        Assert.False(guard.ShouldSuppress(text, "deepseek-asr", now.AddSeconds(6)));
        Assert.False(guard.ShouldSuppress(text, "deepseek-asr", now.AddSeconds(7)));
    }

    [Fact]
    public void RecentTranslationEcho_IsSuppressed()
    {
        var guard = new VoiceTurnGuard();
        var now = DateTimeOffset.UtcNow;
        guard.Record("Push left! Enemies on the left!");
        guard.MarkPlaybackFinished(now);

        Assert.True(guard.ShouldSuppress("Push left, enemies on the left!", "deepseek-asr", now.AddSeconds(2)));
        Assert.False(guard.ShouldSuppress("Push left, enemies on the left!", "deepseek-asr", now.AddSeconds(8)));
    }

    [Fact]
    public void ShortEcho_IsNotSuppressed()
    {
        var guard = new VoiceTurnGuard();
        var now = DateTimeOffset.UtcNow;
        guard.Record("Okay.");
        guard.MarkPlaybackFinished(now);

        Assert.False(guard.ShouldSuppress("Okay.", "deepseek-asr", now.AddSeconds(1)));
    }
}
