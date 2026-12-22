using Yuyi.Core.Components;

namespace Yuyi.Tests;

public sealed class OfflineEngineMigrationTests
{
    [Fact]
    public async Task MigrateRootAsync_CopiesEnginesThenRemovesOnlyOldCopies()
    {
        var root = Path.Combine(Path.GetTempPath(), "yuyi-migration-" + Guid.NewGuid().ToString("N"));
        var source = Path.Combine(root, "legacy");
        var target = Path.Combine(root, "engines");
        try
        {
            var legacyModel = Path.Combine(source, "models", "whisper", "ggml-test.bin");
            var legacyRuntime = Path.Combine(source, "runtimes", "llama", "llama-server.exe");
            Directory.CreateDirectory(Path.GetDirectoryName(legacyModel)!);
            Directory.CreateDirectory(Path.GetDirectoryName(legacyRuntime)!);
            File.WriteAllBytes(legacyModel, new byte[64 * 1024]);
            File.WriteAllText(legacyRuntime, "runtime");
            Assert.True(OfflineEngineMigration.HasEngineFiles(source));

            var oldFilesRemoved = await OfflineEngineMigration.MigrateRootAsync(source, target, null, CancellationToken.None);

            Assert.True(oldFilesRemoved);
            Assert.True(File.Exists(Path.Combine(target, "models", "whisper", "ggml-test.bin")));
            Assert.Equal("runtime", File.ReadAllText(Path.Combine(target, "runtimes", "llama", "llama-server.exe")));
            Assert.False(File.Exists(legacyModel));
            Assert.False(File.Exists(legacyRuntime));
            Assert.True(OfflineEngineMigration.HasEngineFiles(target));
            Assert.False(OfflineEngineMigration.HasEngineFiles(source));
        }
        finally
        {
            try { if (Directory.Exists(root)) Directory.Delete(root, true); } catch { }
        }
    }
}
