using Yuyi.Core.Providers;
using Yuyi.Core.Settings;

namespace Yuyi.Tests;

public sealed class OfflineComponentCatalogTests
{
    [Fact]
    public void Catalog_MirrorUrlsUseDownloadQueryAndTrayDefaultsAreOff()
    {
        Assert.NotEmpty(OfflineEngineCatalog.WhisperModels);
        Assert.NotEmpty(OfflineEngineCatalog.LlamaModels);
        Assert.All(OfflineEngineCatalog.WhisperModels, model =>
        {
            Assert.Contains("hf-mirror.com", model.DownloadUrl);
            Assert.Contains("?download=true", model.DownloadUrl);
            Assert.True(model.SizeBytes > 0);
            Assert.NotEmpty(model.Sha256);
            Assert.Contains("huggingface.co", model.PageUrl);
        });
        Assert.All(OfflineEngineCatalog.LlamaModels, model =>
        {
            Assert.Contains("hf-mirror.com", model.DownloadUrl);
            Assert.Contains("?download=true", model.DownloadUrl);
            Assert.True(model.SizeBytes > 0);
            Assert.NotEmpty(model.Sha256);
            Assert.Contains("huggingface.co", model.PageUrl);
        });
        Assert.Equal(2, OfflineEngineCatalog.QwenAsrModels.Count);
        Assert.All(OfflineEngineCatalog.QwenAsrModels, model =>
        {
            Assert.Contains("Qwen3-ASR-GGUF", model.DownloadUrl);
            Assert.Contains("Qwen3-ASR-GGUF", model.PageUrl);
            Assert.True(model.SizeBytes > 0);
            Assert.NotEmpty(model.Sha256);
            Assert.Equal(3, model.Files.Count);
            Assert.All(model.Files, file => Assert.True(file.SizeBytes > 0));
        });
        Assert.Equal(143_585_692, OfflineEngineCatalog.QwenAsrRuntime.SizeBytes);
        Assert.Contains("v1.36.0", OfflineEngineCatalog.QwenAsrRuntime.DownloadUrl);
        var defaults = new AppSettings();
        Assert.False(defaults.CloseWindowToTray);
        Assert.False(defaults.MinimizeWindowToTray);
    }
}
