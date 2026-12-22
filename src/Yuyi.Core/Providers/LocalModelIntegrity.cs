using System.Collections.Concurrent;
using System.Security.Cryptography;
using Yuyi.Core.Logging;

namespace Yuyi.Core.Providers;

public sealed record LocalModelIntegrityResult(bool IsOfficial, bool IsValid, string Message);

/// <summary>
/// Validates official local model files before they are listed as usable or handed to whisper.cpp / llama.cpp.
/// Custom models have no pinned hash and remain explicitly unverified. Results are cached by path, size and mtime.
/// </summary>
public static class LocalModelIntegrity
{
    private sealed record CacheEntry(long Length, DateTime LastWriteUtc, bool IsValid, string Message);

    private static readonly ConcurrentDictionary<string, CacheEntry> Cache = new(StringComparer.OrdinalIgnoreCase);

    public static bool TryGetOfficial(string? path, out long expectedBytes, out string expectedSha256)
    {
        expectedBytes = 0;
        expectedSha256 = "";
        if (string.IsNullOrWhiteSpace(path)) return false;
        var fileName = Path.GetFileName(path);
        var whisper = OfflineEngineCatalog.FindWhisper(fileName);
        if (whisper is not null)
        {
            expectedBytes = whisper.SizeBytes;
            expectedSha256 = whisper.Sha256;
            return true;
        }

        var llama = OfflineEngineCatalog.FindLlama(fileName);
        if (llama is not null)
        {
            expectedBytes = llama.SizeBytes;
            expectedSha256 = llama.Sha256;
            return true;
        }

        return false;
    }

    /// <summary>Returns a cached result only when the file's size and modification time still match.</summary>
    public static LocalModelIntegrityResult? TryGetCached(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        string full;
        try { full = Path.GetFullPath(path); } catch { return null; }
        if (!TryGetOfficial(full, out _, out _)) return new LocalModelIntegrityResult(false, true, "自定义模型（未验证）");
        FileInfo info;
        try { info = new FileInfo(full); } catch { return null; }
        if (!info.Exists) return null;
        if (Cache.TryGetValue(full, out var entry) &&
            entry.Length == info.Length &&
            entry.LastWriteUtc == info.LastWriteTimeUtc)
            return new LocalModelIntegrityResult(true, entry.IsValid, entry.Message);
        return null;
    }

    /// <summary>Returns a cached corrupt verdict without starting a hash; valid/unknown return null.</summary>
    public static string? KnownCorruptMessage(string path)
    {
        var cached = TryGetCached(path);
        return cached is { IsOfficial: true, IsValid: false } ? cached.Message : null;
    }

    public static void Forget(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        try { Cache.TryRemove(Path.GetFullPath(path), out _); } catch { }
    }

    public static async Task<LocalModelIntegrityResult> ValidateAsync(string path, CancellationToken cancellationToken = default)
    {
        var full = Path.GetFullPath(path);
        FileInfo info;
        try { info = new FileInfo(full); } catch
        {
            return new LocalModelIntegrityResult(false, false, "没有找到离线模型文件。");
        }

        if (!info.Exists)
            return new LocalModelIntegrityResult(false, false, "没有找到离线模型文件。请到“离线组件”里重新下载或导入。");
        if (!TryGetOfficial(full, out var expectedBytes, out var expectedSha256))
            return new LocalModelIntegrityResult(false, true, "自定义模型（未验证）");

        var length = info.Length;
        var mtime = info.LastWriteTimeUtc;
        if (Cache.TryGetValue(full, out var entry) && entry.Length == length && entry.LastWriteUtc == mtime)
            return new LocalModelIntegrityResult(true, entry.IsValid, entry.Message);

        if (expectedBytes > 0 && length != expectedBytes)
        {
            var badSize = $"离线模型“{Path.GetFileName(full)}”文件大小不一致（期望 {expectedBytes} 字节，实际 {length} 字节），文件可能损坏。请到“离线组件”里重新下载或修复该模型。";
            Cache[full] = new CacheEntry(length, mtime, false, badSize);
            AppLog.Warn($"local model integrity failed (size): {Path.GetFileName(full)}");
            return new LocalModelIntegrityResult(true, false, badSize);
        }

        string actualHash;
        try
        {
            actualHash = await Task.Run(() =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                using var stream = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.Read, 1024 * 1024, FileOptions.SequentialScan);
                return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
            }, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            var message = $"读取离线模型“{Path.GetFileName(full)}”失败，无法验证文件是否完整：{ex.Message}";
            AppLog.Warn($"local model integrity read failed: {Path.GetFileName(full)}");
            return new LocalModelIntegrityResult(true, false, message);
        }

        var valid = actualHash.Equals(expectedSha256, StringComparison.OrdinalIgnoreCase);
        var resultMessage = valid
            ? "模型文件校验通过。"
            : $"离线模型“{Path.GetFileName(full)}”文件损坏（SHA-256 与官方不一致）。请到“离线组件”里重新下载或修复该模型。";
        Cache[full] = new CacheEntry(length, mtime, valid, resultMessage);
        if (!valid) AppLog.Warn($"local model integrity failed (sha256): {Path.GetFileName(full)}");
        return new LocalModelIntegrityResult(true, valid, resultMessage);
    }
}
