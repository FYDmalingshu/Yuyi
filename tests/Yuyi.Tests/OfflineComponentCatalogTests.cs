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
        var defaults = new AppSettings();
        Assert.False(defaults.CloseWindowToTray);
        Assert.False(defaults.MinimizeWindowToTray);
    }
}
