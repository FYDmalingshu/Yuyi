using Yuyi.Core.Logging;
using Yuyi.Core.Providers;

namespace Yuyi.Core.Components;

/// <summary>Copies offline engines out of the old userdata folder only after explicit confirmation.</summary>
public static class OfflineEngineMigration
{
    private static readonly string[] EngineSubdirectories =
    {
        Path.Combine("models", "whisper"),
        Path.Combine("models", "llm"),
        Path.Combine("runtimes", "whisper"),
        Path.Combine("runtimes", "llama"),
        "components",
    };

    public static bool LegacyEnginesPresent() => HasEngineFiles(AppPaths.Root);

    public static bool ShouldUseLegacyFallback() =>
        LegacyEnginesPresent() &&
        !OfflineEnginePaths.PathsEqual(AppPaths.Root, OfflineEnginePaths.TargetRoot) &&
        !LegacyIsFullyMirrored(AppPaths.Root, OfflineEnginePaths.TargetRoot);

    public static bool HasEngineFiles(string root)
    {
        try
        {
            var whisperRuntime = Path.Combine(root, "runtimes", "whisper", "whisper-server.exe");
            var llamaRuntime = Path.Combine(root, "runtimes", "llama", "llama-server.exe");
            var whisperModels = Path.Combine(root, "models", "whisper");
            var llamaModels = Path.Combine(root, "models", "llm");
            return File.Exists(whisperRuntime) || File.Exists(llamaRuntime) ||
                   (Directory.Exists(whisperModels) && Directory.EnumerateFiles(whisperModels, "*.bin").Any()) ||
                   (Directory.Exists(llamaModels) && Directory.EnumerateFiles(llamaModels, "*.gguf").Any());
        }
        catch
        {
            return false;
        }
    }

    private static bool LegacyIsFullyMirrored(string sourceRoot, string targetRoot)
    {
        try
        {
            var files = EnumerateEngineFiles(sourceRoot).ToList();
            return files.Count > 0 && files.All(file =>
            {
                var destination = Path.Combine(targetRoot, Path.GetRelativePath(sourceRoot, file.FullName));
                return File.Exists(destination) && new FileInfo(destination).Length == file.Length;
            });
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Migrate old userdata engines to the target directory; old files are deleted only after all copies succeed.</summary>
    public static Task<bool> MigrateLegacyAsync(IProgress<ComponentProgress>? progress, CancellationToken cancellationToken) =>
        MigrateRootAsync(AppPaths.Root, OfflineEnginePaths.TargetRoot, progress, cancellationToken);

    public static async Task<bool> MigrateRootAsync(
        string sourceRoot,
        string targetRoot,
        IProgress<ComponentProgress>? progress,
        CancellationToken cancellationToken)
    {
        if (OfflineEnginePaths.PathsEqual(sourceRoot, targetRoot)) return true;
        var files = EnumerateEngineFiles(sourceRoot).ToList();
        if (files.Count == 0) return true;

        Directory.CreateDirectory(targetRoot);
        var total = files.Sum(file => file.Length);
        long copied = 0;
        for (var index = 0; index < files.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var source = files[index];
            var relative = Path.GetRelativePath(sourceRoot, source.FullName);
            var destination = Path.Combine(targetRoot, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            if (File.Exists(destination) && new FileInfo(destination).Length == source.Length)
            {
                copied += source.Length;
                continue;
            }

            progress?.Report(new ComponentProgress(
                "迁移离线引擎",
                copied,
                total,
                total > 0 ? copied / (double)total : 0,
                $"正在复制 {index + 1}/{files.Count}：{source.Name}"));
            await using var input = new FileStream(source.FullName, FileMode.Open, FileAccess.Read, FileShare.Read);
            await using var output = new FileStream(destination, FileMode.Create, FileAccess.Write, FileShare.None);
            var buffer = new byte[1024 * 1024];
            int read;
            while ((read = await input.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
            {
                await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                copied += read;
                progress?.Report(new ComponentProgress(
                    "迁移离线引擎",
                    copied,
                    total,
                    total > 0 ? copied / (double)total : 0,
                    $"正在复制 {index + 1}/{files.Count}：{source.Name}"));
            }
        }

        // The target now has every file. Deleting the old copies is best-effort; a locked
        // leftover must not make the fully migrated target look unusable.
        var allRemoved = true;
        foreach (var source in files)
        {
            try { if (File.Exists(source.FullName)) File.Delete(source.FullName); }
            catch { allRemoved = false; }
        }
        foreach (var subdirectory in EngineSubdirectories)
        {
            var directory = Path.Combine(sourceRoot, subdirectory);
            try
            {
                if (Directory.Exists(directory) && !Directory.EnumerateFileSystemEntries(directory).Any())
                    Directory.Delete(directory);
            }
            catch { }
        }

        progress?.Report(new ComponentProgress("完成", total, total, 1, "离线引擎迁移完成"));
        AppLog.Info($"offline engines migrated: files={files.Count} bytes={total} oldRemoved={allRemoved}");
        return allRemoved;
    }

    private static IEnumerable<FileInfo> EnumerateEngineFiles(string root)
    {
        foreach (var subdirectory in EngineSubdirectories)
        {
            var directory = Path.Combine(root, subdirectory);
            if (!Directory.Exists(directory)) continue;
            foreach (var file in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories))
            {
                FileInfo info;
                try { info = new FileInfo(file); } catch { continue; }
                if (info.Exists) yield return info;
            }
        }
    }
}
