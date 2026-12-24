using Yuyi.Core.Audio;

namespace Yuyi.Tests;

public sealed class VadTests
{
    [Fact]
    public void Presets_MapToThreeAccessibleThresholds()
    {
        Assert.Equal(VadPresets.Loose, VadPresets.Normalize("LOOSE"));
        Assert.Equal(VadPresets.Standard, VadPresets.Normalize("unknown"));
        Assert.Equal(VadPresets.Strict, VadPresets.Normalize("strict"));
        Assert.Equal("宽松", VadPresets.DisplayName("loose"));
        Assert.Equal("标准", VadPresets.DisplayName("standard"));
        Assert.Equal("严格", VadPresets.DisplayName("strict"));
        Assert.Equal(0.35, VadPresets.Threshold("loose"));
        Assert.Equal(0.50, VadPresets.Threshold("standard"));
        Assert.Equal(0.65, VadPresets.Threshold("strict"));
    }

    [Fact]
    public void SharedVadGate_LoadsEmbeddedModelAndRejectsSilence()
    {
        using var gate = SileroVadGate.TryCreate("standard", out var error);
        Assert.Null(error);
        Assert.NotNull(gate);
        Assert.False(gate!.ContainsSpeech(new short[16000]));
    }
}
