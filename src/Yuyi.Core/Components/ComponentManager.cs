using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using Yuyi.Core.Logging;
using Yuyi.Core.Providers;

namespace Yuyi.Core.Components;

public sealed record ComponentProgress(string Stage, long ReceivedBytes, long TotalBytes, double Fraction, string Detail)
{
    public string SizeText => TotalBytes > 0 ? $"{FormatBytes(ReceivedBytes)} / {FormatBytes(TotalBytes)}" : FormatBytes(ReceivedBytes);

    public static string FormatBytes(long bytes)
    {
        if (bytes >= 1L << 30) return $"{bytes / (double)(1L << 30):0.00} GB";
        if (bytes >= 1L << 20) return $"{bytes / (double)(1L << 20):0.0} MB";
        if (bytes >= 1L << 10) return $"{bytes / 1024.0:0.0} KB";
        return $"{bytes} B";
    }
}

/// <summary>
/// Optional engine downloads. Nothing is downloaded until the user chooses a component.
/// Archives and model files are verified before they become visible to the engine locator.
/// </summary>
public static class ComponentManager
{
    private static readonly HttpClient Http = CreateClient();
    private static readonly SemaphoreSlim InstallGate = new(1, 1);

    private static HttpClient CreateClient()
    {
        var handler = new HttpClientHandler
        {
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
        };
        return new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
    }

    public static bool IsWhisperModelInstalled(WhisperModelSpec spec) =>
        File.Exists(Path.Combine(LocalEngineLocator.WhisperModelsDirectory, spec.FileName));

    public static bool IsLlamaModelInstalled(LlamaModelSpec spec) =>
        File.Exists(Path.Combine(LocalEngineLocator.LlamaModelsDirectory, spec.FileName));

    public static bool IsQwenAsrModelInstalled(QwenAsrModelSpec spec) =>
        LocalEngineLocator.IsQwenAsrModelInstalled(spec);

    public static string GetQwenAsrModelArchivePath(QwenAsrModelSpec spec) =>
        Path.Combine(AppPaths.TempDirectory, $"qwen3-asr-{spec.FolderName}.zip");

    public static async Task InstallWhisperAsync(WhisperModelSpec spec, IProgress<ComponentProgress>? progress, CancellationToken cancellationToken, bool forceDownload = false)
    {
        await InstallGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!LocalEngineLocator.IsWhisperRuntimeInstalled)
            {
                await InstallArchiveAsync(
                    "Whisper 运行库",
                    OfflineEngineCatalog.WhisperRuntimeUrl,
                    OfflineEngineCatalog.WhisperRuntimeZipBytes,
                    OfflineEngineCatalog.WhisperRuntimeSha256,
                    "whisper-server.exe",
                    LocalEngineLocator.WhisperRuntimeDirectory,
                    progress,
                    cancellationToken).ConfigureAwait(false);
            }

            var target = Path.Combine(LocalEngineLocator.WhisperModelsDirectory, spec.FileName);
            if (!File.Exists(target) || forceDownload)
            {
                Directory.CreateDirectory(LocalEngineLocator.WhisperModelsDirectory);
                await DownloadFileAsync(
                    $"{spec.DisplayName} 模型",
                    new[] { spec.DownloadUrl, spec.FallbackUrl },
                    target,
                    spec.SizeBytes,
                    spec.Sha256,
                    progress,
                    cancellationToken).ConfigureAwait(false);
                LocalModelIntegrity.Forget(target);
                AppLog.Info(forceDownload ? $"repaired optional whisper model {spec.FileName}" : $"installed optional whisper model {spec.FileName}");
            }

            progress?.Report(new ComponentProgress("完成", spec.SizeBytes, spec.SizeBytes, 1, $"{spec.DisplayName} 已安装，可离线使用"));
        }
        finally
        {
            InstallGate.Release();
        }
    }

    public static async Task InstallLlamaAsync(LlamaModelSpec spec, IProgress<ComponentProgress>? progress, CancellationToken cancellationToken, bool forceDownload = false)
    {
        await InstallGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!LocalEngineLocator.IsLlamaRuntimeInstalled)
            {
                await InstallArchiveAsync(
                    "Qwen 离线翻译运行库",
                    OfflineEngineCatalog.LlamaRuntimeUrl,
                    OfflineEngineCatalog.LlamaRuntimeZipBytes,
                    OfflineEngineCatalog.LlamaRuntimeSha256,
                    "llama-server.exe",
                    LocalEngineLocator.LlamaRuntimeDirectory,
                    progress,
                    cancellationToken).ConfigureAwait(false);
            }

            var target = Path.Combine(LocalEngineLocator.LlamaModelsDirectory, spec.FileName);
            if (!File.Exists(target) || forceDownload)
            {
                Directory.CreateDirectory(LocalEngineLocator.LlamaModelsDirectory);
                await DownloadFileAsync(
                    $"{spec.DisplayName} 模型",
                    new[] { spec.DownloadUrl, spec.FallbackUrl },
                    target,
                    spec.SizeBytes,
                    spec.Sha256,
                    progress,
                    cancellationToken).ConfigureAwait(false);
                LocalModelIntegrity.Forget(target);
                AppLog.Info(forceDownload ? $"repaired optional llama model {spec.FileName}" : $"installed optional llama model {spec.FileName}");
            }

            progress?.Report(new ComponentProgress("完成", spec.SizeBytes, spec.SizeBytes, 1, $"{spec.DisplayName} 已安装，可离线使用"));
        }
        finally
        {
            InstallGate.Release();
        }
    }

    public static async Task InstallQwenAsrRuntimeAsync(QwenAsrRuntimeSpec spec, IProgress<ComponentProgress>? progress, CancellationToken cancellationToken, bool forceDownload = false)
    {
        await InstallGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await InstallQwenAsrRuntimeCoreAsync(progress, cancellationToken, forceDownload).ConfigureAwait(false);
            progress?.Report(new ComponentProgress("完成", spec.SizeBytes, spec.SizeBytes, 1, "Qwen3-ASR 运行环境已安装"));
        }
        finally
        {
            InstallGate.Release();
        }
    }

    public static async Task InstallQwenAsrModelAsync(QwenAsrModelSpec spec, IProgress<ComponentProgress>? progress, CancellationToken cancellationToken, bool forceDownload = false)
    {
        await InstallGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!LocalEngineLocator.IsQwenAsrRuntimeInstalled)
                await InstallQwenAsrRuntimeCoreAsync(progress, cancellationToken, false).ConfigureAwait(false);

            var target = LocalEngineLocator.QwenAsrModelDirectory(spec.FolderName);
            if (!LocalEngineLocator.IsQwenAsrModelInstalled(spec) || forceDownload)
            {
                var archive = GetQwenAsrModelArchivePath(spec);
                Directory.CreateDirectory(AppPaths.TempDirectory);
                await DownloadFileAsync(
                    $"{spec.DisplayName} 模型",
                    new[] { spec.DownloadUrl },
                    archive,
                    spec.SizeBytes,
                    spec.Sha256,
                    progress,
                    cancellationToken).ConfigureAwait(false);
                await InstallDirectoryArchiveAsync(
                    $"{spec.DisplayName} 模型",
                    archive,
                    spec.SizeBytes,
                    spec.Sha256,
                    FindQwenAsrModelRoot,
                    target,
                    progress,
                    cancellationToken).ConfigureAwait(false);
                if (!LocalEngineLocator.IsQwenAsrModelInstalled(spec))
                    throw new InvalidDataException($"{spec.DisplayName} 的模型文件不完整，请重新下载。");
                TryDeleteFile(archive);
                TryDeleteFile(archive + ".part");
                AppLog.Info(forceDownload ? $"repaired optional qwen3-asr model {spec.FolderName}" : $"installed optional qwen3-asr model {spec.FolderName}");
            }

            var size = LocalEngineLocator.IsQwenAsrRuntimeInstalled ? spec.SizeBytes : 0;
            var detail = LocalEngineLocator.IsQwenAsrRuntimeInstalled
                ? $"{spec.DisplayName} 已安装，可离线使用"
                : $"{spec.DisplayName} 已安装；Qwen3-ASR 运行环境尚未就绪，请补装运行环境。";
            progress?.Report(new ComponentProgress("完成", size, size, 1, detail));
        }
        finally
        {
            InstallGate.Release();
        }
    }

    public static async Task ImportQwenAsrRuntimeAsync(string zipPath, IProgress<ComponentProgress>? progress, CancellationToken cancellationToken)
    {
        await InstallGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await InstallDirectoryArchiveAsync(
                "Qwen3-ASR 运行环境",
                zipPath,
                OfflineEngineCatalog.QwenAsrRuntimeZipBytes,
                OfflineEngineCatalog.QwenAsrRuntimeSha256,
                FindQwenAsrRuntimeRoot,
                LocalEngineLocator.QwenAsrRuntimeDirectory,
                progress,
                cancellationToken).ConfigureAwait(false);
            if (!LocalEngineLocator.IsQwenAsrRuntimeInstalled)
                throw new InvalidDataException("Qwen3-ASR 运行环境文件不完整，请重新下载。");
        }
        finally
        {
            InstallGate.Release();
        }
    }

    public static async Task ImportQwenAsrModelAsync(QwenAsrModelSpec spec, string zipPath, IProgress<ComponentProgress>? progress, CancellationToken cancellationToken)
    {
        await InstallGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await InstallDirectoryArchiveAsync(
                $"{spec.DisplayName} 模型",
                zipPath,
                spec.SizeBytes,
                spec.Sha256,
                FindQwenAsrModelRoot,
                LocalEngineLocator.QwenAsrModelDirectory(spec.FolderName),
                progress,
                cancellationToken).ConfigureAwait(false);
            if (!LocalEngineLocator.IsQwenAsrModelInstalled(spec))
                throw new InvalidDataException($"{spec.DisplayName} 的模型文件不完整，请重新下载。");
        }
        finally
        {
            InstallGate.Release();
        }
    }

    public static Task ImportWhisperModelAsync(WhisperModelSpec spec, string sourcePath, IProgress<ComponentProgress>? progress, CancellationToken cancellationToken) =>
        ImportModelFileAsync(
            $"{spec.DisplayName} 模型",
            sourcePath,
            Path.Combine(LocalEngineLocator.WhisperModelsDirectory, spec.FileName),
            spec.SizeBytes,
            spec.Sha256,
            progress,
            cancellationToken);

    public static Task ImportLlamaModelAsync(LlamaModelSpec spec, string sourcePath, IProgress<ComponentProgress>? progress, CancellationToken cancellationToken) =>
        ImportModelFileAsync(
            $"{spec.DisplayName} 模型",
            sourcePath,
            Path.Combine(LocalEngineLocator.LlamaModelsDirectory, spec.FileName),
            spec.SizeBytes,
            spec.Sha256,
            progress,
            cancellationToken);

    public static async Task ImportWhisperRuntimeAsync(string zipPath, IProgress<ComponentProgress>? progress, CancellationToken cancellationToken)
    {
        await InstallGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await InstallArchiveFromZipAsync(
                "Whisper 运行库",
                zipPath,
                OfflineEngineCatalog.WhisperRuntimeZipBytes,
                OfflineEngineCatalog.WhisperRuntimeSha256,
                "whisper-server.exe",
                LocalEngineLocator.WhisperRuntimeDirectory,
                progress,
                cancellationToken).ConfigureAwait(false);
        }
        finally { InstallGate.Release(); }
    }

    public static async Task ImportLlamaRuntimeAsync(string zipPath, IProgress<ComponentProgress>? progress, CancellationToken cancellationToken)
    {
        await InstallGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await InstallArchiveFromZipAsync(
                "Qwen 离线翻译运行库",
                zipPath,
                OfflineEngineCatalog.LlamaRuntimeZipBytes,
                OfflineEngineCatalog.LlamaRuntimeSha256,
                "llama-server.exe",
                LocalEngineLocator.LlamaRuntimeDirectory,
                progress,
                cancellationToken).ConfigureAwait(false);
        }
        finally { InstallGate.Release(); }
    }

    public static Task InstallWhisperRuntimeUpdateAsync(RuntimeLatestRelease release, IProgress<ComponentProgress>? progress, CancellationToken cancellationToken) =>
        InstallRuntimeUpdateAsync(
            "Whisper 运行库",
            release,
            "whisper-server.exe",
            LocalEngineLocator.WhisperRuntimeDirectory,
            progress,
            cancellationToken);

    public static Task InstallLlamaRuntimeUpdateAsync(RuntimeLatestRelease release, IProgress<ComponentProgress>? progress, CancellationToken cancellationToken) =>
        InstallRuntimeUpdateAsync(
            "Qwen 离线翻译运行库",
            release,
            "llama-server.exe",
            LocalEngineLocator.LlamaRuntimeDirectory,
            progress,
            cancellationToken);

    private static async Task InstallRuntimeUpdateAsync(
        string label,
        RuntimeLatestRelease release,
        string requiredExe,
        string targetDirectory,
        IProgress<ComponentProgress>? progress,
        CancellationToken cancellationToken)
    {
        await InstallGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        var zipPath = Path.Combine(AppPaths.TempDirectory, $"runtime-update-{Guid.NewGuid():N}.zip");
        Directory.CreateDirectory(AppPaths.TempDirectory);
        try
        {
            await DownloadFileAsync(
                label,
                new[] { release.AssetUrl },
                zipPath,
                release.SizeBytes,
                release.Sha256,
                progress,
                cancellationToken).ConfigureAwait(false);
            await InstallArchiveFromZipAsync(
                label,
                zipPath,
                release.SizeBytes,
                release.Sha256,
                requiredExe,
                targetDirectory,
                progress,
                cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            TryDeleteFile(zipPath);
            TryDeleteFile(zipPath + ".part");
            InstallGate.Release();
        }
    }

    public static bool UninstallWhisperModel(WhisperModelSpec spec, out string message)
    {
        return TryRemoveModel(Path.Combine(LocalEngineLocator.WhisperModelsDirectory, spec.FileName), out message);
    }

    public static bool UninstallLlamaModel(LlamaModelSpec spec, out string message)
    {
        return TryRemoveModel(Path.Combine(LocalEngineLocator.LlamaModelsDirectory, spec.FileName), out message);
    }

    public static bool UninstallWhisperRuntime(out string message) =>
        TryRemoveDirectory(LocalEngineLocator.WhisperRuntimeDirectory, "Whisper 运行库", out message);

    public static bool UninstallLlamaRuntime(out string message) =>
        TryRemoveDirectory(LocalEngineLocator.LlamaRuntimeDirectory, "Qwen 离线翻译运行库", out message);

    public static bool UninstallQwenAsrRuntime(out string message) =>
        TryRemoveDirectory(LocalEngineLocator.QwenAsrRuntimeDirectory, "Qwen3-ASR 运行环境", out message);

    public static bool UninstallQwenAsrModel(QwenAsrModelSpec spec, out string message) =>
        TryRemoveDirectory(LocalEngineLocator.QwenAsrModelDirectory(spec.FolderName), $"{spec.DisplayName} 模型", out message);

    private static bool TryRemoveModel(string path, out string message)
    {
        try
        {
            if (!File.Exists(path))
            {
                message = "模型已经不在磁盘上。";
                return true;
            }

            File.Delete(path);
            message = "已卸载模型并释放磁盘空间。";
            return true;
        }
        catch (Exception ex)
        {
            message = "卸载失败，可能正被本地引擎使用。请先关闭字幕监听或语音转译模块，再重试。" + ex.Message;
            return false;
        }
    }

    private static bool TryRemoveDirectory(string path, string label, out string message)
    {
        try
        {
            if (!Directory.Exists(path))
            {
                message = label + "已经不在磁盘上。";
                return true;
            }

            Directory.Delete(path, recursive: true);
            message = "已卸载" + label + "并释放磁盘空间。";
            return true;
        }
        catch (Exception ex)
        {
            message = label + "卸载失败，可能正被本地引擎使用。请先停止字幕监听并关闭语音转译，再重试。" + ex.Message;
            return false;
        }
    }

    private static async Task ImportModelFileAsync(
        string label,
        string sourcePath,
        string targetPath,
        long expectedBytes,
        string expectedSha256,
        IProgress<ComponentProgress>? progress,
        CancellationToken cancellationToken)
    {
        await InstallGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        var staging = targetPath + ".importing";
        try
        {
            TryDeleteFile(staging);
            Directory.CreateDirectory(Path.GetDirectoryName(targetPath)!);
            await CopyAndVerifyAsync(label, sourcePath, staging, expectedBytes, expectedSha256, progress, cancellationToken).ConfigureAwait(false);
            try { File.Move(staging, targetPath, overwrite: true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw new ProviderException("无法写入模型文件，可能它正被本地引擎使用。请先停止字幕监听或语音转译模块，再重试。", null, ex);
            }

            // A manually imported model supersedes any partial built-in download for the same file.
            TryDeleteFile(targetPath + ".part");
            AppLog.Info($"imported optional model {Path.GetFileName(targetPath)}");
            progress?.Report(new ComponentProgress("完成", expectedBytes, expectedBytes, 1, label + " 已导入"));
        }
        finally
        {
            TryDeleteFile(staging);
            InstallGate.Release();
        }
    }

    private static async Task InstallQwenAsrRuntimeCoreAsync(IProgress<ComponentProgress>? progress, CancellationToken cancellationToken, bool forceDownload)
    {
        if (LocalEngineLocator.IsQwenAsrRuntimeInstalled && !forceDownload) return;
        var spec = OfflineEngineCatalog.QwenAsrRuntime;
        var zipPath = Path.Combine(AppPaths.TempDirectory, $"qwen3-asr-runtime-{Guid.NewGuid():N}.zip");
        Directory.CreateDirectory(AppPaths.TempDirectory);
        try
        {
            await DownloadFileAsync(
                "Qwen3-ASR 运行环境",
                new[] { spec.DownloadUrl },
                zipPath,
                spec.SizeBytes,
                spec.Sha256,
                progress,
                cancellationToken).ConfigureAwait(false);
            await InstallDirectoryArchiveAsync(
                "Qwen3-ASR 运行环境",
                zipPath,
                spec.SizeBytes,
                spec.Sha256,
                FindQwenAsrRuntimeRoot,
                LocalEngineLocator.QwenAsrRuntimeDirectory,
                progress,
                cancellationToken).ConfigureAwait(false);
            if (!LocalEngineLocator.IsQwenAsrRuntimeInstalled)
                throw new InvalidDataException("Qwen3-ASR 运行环境文件不完整，请重新下载。");
            AppLog.Info("installed optional qwen3-asr runtime");
        }
        finally
        {
            TryDeleteFile(zipPath);
            TryDeleteFile(zipPath + ".part");
        }
    }

    private static async Task InstallDirectoryArchiveAsync(
        string label,
        string zipPath,
        long expectedBytes,
        string expectedSha256,
        Func<string, string?> findRoot,
        string targetDirectory,
        IProgress<ComponentProgress>? progress,
        CancellationToken cancellationToken)
    {
        await VerifyFileAsync(label, zipPath, expectedBytes, expectedSha256, progress, cancellationToken).ConfigureAwait(false);
        var id = Guid.NewGuid().ToString("N");
        var extractDir = Path.Combine(AppPaths.TempDirectory, $"extract-dir-{id}");
        var parent = Path.GetDirectoryName(targetDirectory)!;
        var staging = Path.Combine(parent, $".staging-{id}");
        Directory.CreateDirectory(AppPaths.TempDirectory);
        Directory.CreateDirectory(parent);
        try
        {
            progress?.Report(new ComponentProgress("解压 " + label, expectedBytes, expectedBytes, 0.98, "正在准备文件…"));
            ZipFile.ExtractToDirectory(zipPath, extractDir, overwriteFiles: true);
            var sourceRoot = findRoot(extractDir) ?? throw new InvalidDataException("压缩包里找不到所需的运行文件或模型文件。");
            CopyDirectory(sourceRoot, staging);
            try
            {
                if (Directory.Exists(targetDirectory)) Directory.Delete(targetDirectory, recursive: true);
                Directory.Move(staging, targetDirectory);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw new ProviderException("无法替换离线文件，可能它正在运行。请先停止字幕监听并关闭语音转译，再重试。", null, ex);
            }

            progress?.Report(new ComponentProgress("完成", expectedBytes, expectedBytes, 1, label + " 已安装"));
        }
        finally
        {
            TryDeleteDirectory(extractDir);
            TryDeleteDirectory(staging);
        }
    }

    private static string? FindQwenAsrRuntimeRoot(string extractDirectory)
    {
        foreach (var candidate in SelfAndDescendants(extractDirectory))
        {
            if (LocalQwenAsrSttProvider.IsRuntimeDirectoryValid(candidate)) return candidate;
        }
        return null;
    }

    private static string? FindQwenAsrModelRoot(string extractDirectory)
    {
        foreach (var candidate in SelfAndDescendants(extractDirectory))
        {
            if (LocalQwenAsrSttProvider.IsModelDirectoryValid(candidate)) return candidate;
        }
        return null;
    }

    private static IEnumerable<string> SelfAndDescendants(string directory)
    {
        yield return directory;
        foreach (var child in Directory.EnumerateDirectories(directory, "*", SearchOption.AllDirectories)) yield return child;
    }

    private static void CopyDirectory(string source, string target)
    {
        Directory.CreateDirectory(target);
        foreach (var file in Directory.EnumerateFiles(source))
        {
            File.Copy(file, Path.Combine(target, Path.GetFileName(file)), overwrite: true);
        }
        foreach (var child in Directory.EnumerateDirectories(source))
        {
            CopyDirectory(child, Path.Combine(target, Path.GetFileName(child)));
        }
    }

    private static async Task InstallArchiveAsync(
        string label,
        string url,
        long expectedBytes,
        string expectedSha256,
        string requiredExe,
        string targetDirectory,
        IProgress<ComponentProgress>? progress,
        CancellationToken cancellationToken)
    {
        var id = Guid.NewGuid().ToString("N");
        var zipPath = Path.Combine(AppPaths.TempDirectory, $"component-{id}.zip");
        Directory.CreateDirectory(AppPaths.TempDirectory);
        try
        {
            await DownloadFileAsync(label, new[] { url }, zipPath, expectedBytes, expectedSha256, progress, cancellationToken).ConfigureAwait(false);
            await InstallArchiveFromZipAsync(label, zipPath, expectedBytes, expectedSha256, requiredExe, targetDirectory, progress, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            TryDeleteFile(zipPath);
            TryDeleteFile(zipPath + ".part");
        }
    }

    private static async Task InstallArchiveFromZipAsync(
        string label,
        string zipPath,
        long expectedBytes,
        string expectedSha256,
        string requiredExe,
        string targetDirectory,
        IProgress<ComponentProgress>? progress,
        CancellationToken cancellationToken)
    {
        await VerifyFileAsync(label, zipPath, expectedBytes, expectedSha256, progress, cancellationToken).ConfigureAwait(false);
        var id = Guid.NewGuid().ToString("N");
        var extractDir = Path.Combine(AppPaths.TempDirectory, $"extract-{id}");
        var staging = Path.Combine(OfflineEnginePaths.RuntimesDirectory, $".staging-{id}");
        Directory.CreateDirectory(AppPaths.TempDirectory);
        Directory.CreateDirectory(OfflineEnginePaths.RuntimesDirectory);
        try
        {
            progress?.Report(new ComponentProgress("解压 " + label, expectedBytes, expectedBytes, 0.98, "正在准备运行文件…"));
            ZipFile.ExtractToDirectory(zipPath, extractDir, overwriteFiles: true);
            var exe = Directory.EnumerateFiles(extractDir, requiredExe, SearchOption.AllDirectories).FirstOrDefault();
            if (exe is null) throw new InvalidDataException($"压缩包中找不到 {requiredExe}。");
            var sourceDir = Path.GetDirectoryName(exe)!;
            Directory.CreateDirectory(staging);
            foreach (var file in Directory.EnumerateFiles(sourceDir))
            {
                File.Copy(file, Path.Combine(staging, Path.GetFileName(file)), overwrite: true);
            }

            try
            {
                if (Directory.Exists(targetDirectory)) Directory.Delete(targetDirectory, recursive: true);
                Directory.Move(staging, targetDirectory);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw new ProviderException("无法替换离线运行库，可能它正在运行。请先关闭正在监听的字幕或语音转译模块，再重试。", null, ex);
            }

            AppLog.Info($"installed optional runtime {label}");
            progress?.Report(new ComponentProgress("完成", expectedBytes, expectedBytes, 1, label + " 已安装"));
        }
        finally
        {
            TryDeleteDirectory(extractDir);
            TryDeleteDirectory(staging);
        }
    }

    private static async Task DownloadFileAsync(
        string label,
        IReadOnlyList<string> sources,
        string targetPath,
        long expectedBytes,
        string expectedSha256,
        IProgress<ComponentProgress>? progress,
        CancellationToken cancellationToken)
    {
        Exception? lastError = null;
        var partPath = targetPath + ".part";
        Directory.CreateDirectory(Path.GetDirectoryName(targetPath)!);

        // A previous attempt may already have the complete file; verify before touching the network.
        if (expectedBytes > 0 && File.Exists(partPath) && new FileInfo(partPath).Length == expectedBytes)
        {
            try
            {
                await VerifyFileAsync(label, partPath, expectedBytes, expectedSha256, progress, cancellationToken).ConfigureAwait(false);
                ReplaceVerifiedFile(partPath, targetPath);
                progress?.Report(new ComponentProgress("下载 " + label, expectedBytes, expectedBytes, 1, "已使用上次下载的文件，校验通过"));
                return;
            }
            catch (ProviderException ex)
            {
                lastError = ex;
                TryDeleteFile(partPath);
            }
        }

        var sourceList = sources.Where(x => !string.IsNullOrWhiteSpace(x)).ToList();
        var sourceIndex = 0;
        foreach (var source in sourceList)
        {
            sourceIndex++;
            try
            {
                var existing = File.Exists(partPath) ? new FileInfo(partPath).Length : 0;
                if (existing > expectedBytes && expectedBytes > 0)
                {
                    TryDeleteFile(partPath);
                    existing = 0;
                }

                if (sourceIndex > 1)
                {
                    progress?.Report(new ComponentProgress(
                        "切换下载线路",
                        existing,
                        expectedBytes,
                        expectedBytes > 0 ? Math.Clamp(existing / (double)expectedBytes, 0, 1) : 0,
                        "上一个下载线路失败，正在尝试备用线路…"));
                }

                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeout.CancelAfter(TimeSpan.FromMinutes(30));
                using var request = new HttpRequestMessage(HttpMethod.Get, source);
                if (existing > 0) request.Headers.Range = new RangeHeaderValue(existing, null);
                using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
                if (response.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable)
                {
                    TryDeleteFile(partPath);
                    throw new ProviderException("续传位置无效，已清除未完成的临时文件。");
                }

                if (!response.IsSuccessStatusCode)
                {
                    throw new ProviderException($"下载源返回 HTTP {(int)response.StatusCode}。");
                }

                var resuming = existing > 0 && response.StatusCode == HttpStatusCode.PartialContent;
                if (!resuming) existing = 0;
                var total = expectedBytes > 0 ? expectedBytes : existing + (response.Content.Headers.ContentLength ?? 0);
                await using (var input = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false))
                await using (var output = new FileStream(partPath, resuming ? FileMode.Append : FileMode.Create, FileAccess.Write, FileShare.None, 1024 * 1024, useAsync: true))
                {
                    var buffer = new byte[1024 * 1024];
                    long received = existing;
                    var lastReport = DateTime.UtcNow;
                    while (true)
                    {
                        var read = await input.ReadAsync(buffer.AsMemory(0, buffer.Length), timeout.Token).ConfigureAwait(false);
                        if (read == 0) break;
                        if (expectedBytes > 0)
                        {
                            var remaining = expectedBytes - received;
                            if (remaining <= 0) break;
                            if (read > remaining) read = (int)remaining;
                        }
                        await output.WriteAsync(buffer.AsMemory(0, read), timeout.Token).ConfigureAwait(false);
                        received += read;
                        if ((DateTime.UtcNow - lastReport).TotalMilliseconds > 120)
                        {
                            lastReport = DateTime.UtcNow;
                            progress?.Report(new ComponentProgress("下载 " + label, received, total, total > 0 ? Math.Clamp(received / (double)total, 0, 1) : 0, resuming ? "正在续传…" : "正在下载…"));
                        }
                        if (expectedBytes > 0 && received >= expectedBytes) break;
                    }

                    await output.FlushAsync(timeout.Token).ConfigureAwait(false);
                }

                await VerifyFileAsync(label, partPath, expectedBytes, expectedSha256, progress, timeout.Token).ConfigureAwait(false);
                ReplaceVerifiedFile(partPath, targetPath);
                progress?.Report(new ComponentProgress("下载 " + label, total, total, 1, "下载完成，校验通过"));
                return;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                // Pausing keeps the partial file for resume. "Cancel and clear" is handled
                // by the page, which removes the model's .part file after cancellation.
                throw;
            }
            catch (Exception ex) when (ex is ProviderException or HttpRequestException or IOException or TaskCanceledException or UnauthorizedAccessException)
            {
                lastError = ex;
                AppLog.Warn($"optional component download attempt failed: {label} / {ex.GetType().Name}");
            }
        }

        var reason = lastError is OperationCanceledException ? "下载超时" : lastError?.Message ?? "没有可用的下载源";
        var kept = File.Exists(partPath) && new FileInfo(partPath).Length > 0
            ? "已下载的部分已保留，下次点击会继续续传。"
            : "";
        throw new ProviderException($"下载“{label}”失败：{reason} {kept}请检查网络后重试，或稍后再试。", null, lastError);
    }

    private static async Task CopyAndVerifyAsync(
        string label,
        string sourcePath,
        string destinationPath,
        long expectedBytes,
        string expectedSha256,
        IProgress<ComponentProgress>? progress,
        CancellationToken cancellationToken)
    {
        var source = new FileInfo(sourcePath);
        if (!source.Exists) throw new ProviderException("所选文件不存在。");
        if (expectedBytes > 0 && source.Length != expectedBytes)
            throw new ProviderException($"所选文件大小不一致（期望 {expectedBytes} 字节，实际 {source.Length} 字节）。");

        var total = expectedBytes > 0 ? expectedBytes : source.Length;
        Directory.CreateDirectory(Path.GetDirectoryName(destinationPath)!);
        await using (var input = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read, 1024 * 1024, useAsync: true))
        await using (var output = new FileStream(destinationPath, FileMode.Create, FileAccess.Write, FileShare.None, 1024 * 1024, useAsync: true))
        {
            var buffer = new byte[1024 * 1024];
            long done = 0;
            var lastReport = DateTime.UtcNow;
            while (true)
            {
                var read = await input.ReadAsync(buffer.AsMemory(0, buffer.Length), cancellationToken).ConfigureAwait(false);
                if (read == 0) break;
                await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                done += read;
                if ((DateTime.UtcNow - lastReport).TotalMilliseconds > 120)
                {
                    lastReport = DateTime.UtcNow;
                    progress?.Report(new ComponentProgress("导入 " + label, done, total, total > 0 ? Math.Clamp(done / (double)total, 0, 1) : 0, "正在复制…"));
                }
            }

            await output.FlushAsync(cancellationToken).ConfigureAwait(false);
        }

        await VerifyFileAsync(label, destinationPath, expectedBytes, expectedSha256, progress, cancellationToken).ConfigureAwait(false);
    }

    private static async Task VerifyFileAsync(
        string label,
        string path,
        long expectedBytes,
        string expectedSha256,
        IProgress<ComponentProgress>? progress,
        CancellationToken cancellationToken)
    {
        var file = new FileInfo(path);
        if (!file.Exists) throw new ProviderException("文件不存在。");
        if (expectedBytes > 0 && file.Length != expectedBytes)
            throw new ProviderException($"文件大小不一致（期望 {expectedBytes} 字节，实际 {file.Length} 字节）。");
        if (string.IsNullOrWhiteSpace(expectedSha256)) return;

        progress?.Report(new ComponentProgress("校验 " + label, 0, file.Length, 0, "正在校验 SHA-256…"));
        await using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1024 * 1024, useAsync: true);
        using var hash = SHA256.Create();
        var buffer = new byte[1024 * 1024];
        long done = 0;
        var lastReport = DateTime.UtcNow;
        while (true)
        {
            var read = await input.ReadAsync(buffer.AsMemory(0, buffer.Length), cancellationToken).ConfigureAwait(false);
            if (read == 0) break;
            hash.TransformBlock(buffer, 0, read, null, 0);
            done += read;
            if ((DateTime.UtcNow - lastReport).TotalMilliseconds > 150)
            {
                lastReport = DateTime.UtcNow;
                progress?.Report(new ComponentProgress("校验 " + label, done, file.Length, file.Length > 0 ? done / (double)file.Length : 0, "正在校验 SHA-256…"));
            }
        }

        hash.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
        var actualHash = Convert.ToHexString(hash.Hash!).ToLowerInvariant();
        if (!actualHash.Equals(expectedSha256, StringComparison.OrdinalIgnoreCase))
            throw new ProviderException("文件校验失败（SHA-256 不一致），文件可能下载不完整或不是官方文件。");
        progress?.Report(new ComponentProgress("校验 " + label, file.Length, file.Length, 1, "文件校验通过"));
    }

    private static void ReplaceVerifiedFile(string partPath, string targetPath)
    {
        try
        {
            File.Move(partPath, targetPath, overwrite: true);
            LocalModelIntegrity.Forget(targetPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new ProviderException("无法替换模型文件，可能它正被本地引擎使用。请先停止字幕监听或结束语音转译，再重试。已下载并校验通过的文件保留为续传缓存。", null, ex);
        }
    }

    private static void TryDeleteFile(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }

    private static void TryDeleteDirectory(string path)
    {
        try { if (Directory.Exists(path)) Directory.Delete(path, recursive: true); } catch { }
    }
}
