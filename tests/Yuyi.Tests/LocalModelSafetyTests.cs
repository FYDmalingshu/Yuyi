using Yuyi.Core.Models;
using Yuyi.Core.Providers;

namespace Yuyi.Tests;

public sealed class LocalModelSafetyTests
{
    [Fact]
    public async Task OfficialModelWithWrongSize_IsReportedAsCorruptAndCached()
    {
        var dir = Path.Combine(Path.GetTempPath(), "yuyi-model-integrity-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var path = Path.Combine(dir, "ggml-base.en.bin");
            await File.WriteAllBytesAsync(path, new byte[16]);
            var result = await LocalModelIntegrity.ValidateAsync(path);
            Assert.True(result.IsOfficial);
            Assert.False(result.IsValid);
            Assert.Contains("大小不一致", result.Message);
            Assert.NotNull(LocalModelIntegrity.KnownCorruptMessage(path));
            Assert.NotNull(LocalModelIntegrity.TryGetCached(path));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task CustomNamedModel_IsAllowedButMarkedUnverified()
    {
        var dir = Path.Combine(Path.GetTempPath(), "yuyi-model-integrity-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var path = Path.Combine(dir, "my-custom-model.bin");
            await File.WriteAllBytesAsync(path, new byte[16]);
            var result = await LocalModelIntegrity.ValidateAsync(path);
            Assert.False(result.IsOfficial);
            Assert.True(result.IsValid);
            Assert.Null(LocalModelIntegrity.KnownCorruptMessage(path));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task OfficialModelDetectedAsCorrupt_IsRejectedByProviderValidation()
    {
        var dir = Path.Combine(Path.GetTempPath(), "yuyi-model-integrity-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var path = Path.Combine(dir, "ggml-small.en.bin");
            await File.WriteAllBytesAsync(path, new byte[32]);
            using var provider = new LocalWhisperSttProvider(path);
            var ex = await Assert.ThrowsAsync<ProviderException>(() => provider.ValidateModelAsync());
            Assert.Contains("损坏", ex.Message);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void WindowTargetLabels_ShowMinimizedAndFallbackStates()
    {
        var untitled = new WindowTarget(1, 0x1234, "", "game", "", IsMinimized: true);
        Assert.Contains("无标题窗口", untitled.DisplayLabel);
        Assert.Contains("已最小化", untitled.DisplayLabel);
        var background = new WindowTarget(2, 0, "", "renderer", "", IsWindowlessProcess: true);
        Assert.Contains("后台/无窗口进程", background.DisplayLabel);
        Assert.Contains("PID 2", background.DisplayLabel);
    }
}
