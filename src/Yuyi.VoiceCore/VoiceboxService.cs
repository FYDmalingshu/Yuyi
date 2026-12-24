using System.Diagnostics;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Win32;
using Yuyi.Core.Providers;
using Yuyi.Core.Settings;

namespace Yuyi.VoiceCore;

public sealed record VoiceboxConnection(bool Connected, string Message, string? Version = null);

public sealed record VoiceboxRelease(string TagName, string AssetName, long Size, string DownloadUrl, string Sha256);

public sealed record VoiceboxDownloadProgress(long Bytes, long Total);

/// <summary>
/// Helpers for the optional external Voicebox TTS application. Voicebox owns its own
/// installer, models and voice/tone settings; 语译 only talks to its local HTTP API.
/// </summary>
public static class VoiceboxService
{
    public const string DefaultBaseUrl = "http://127.0.0.1:17493";
    public const string DefaultSpeechEndpoint = DefaultBaseUrl + "/v1/audio/speech";
    public const string DownloadPageUrl = "https://github.com/jamiepine/voicebox/releases/latest";
    public const string WebsiteUrl = "https://voicebox.sh";

    private static readonly HttpClient Client = CreateClient();
    private static readonly HttpClient ReleaseClient = CreateReleaseClient();
    private static readonly string[] ProcessNames = { "Voicebox", "voicebox" };
    private const string LatestReleaseUrl = "https://api.github.com/repos/jamiepine/voicebox/releases/latest";

    private static HttpClient CreateClient()
    {
        var handler = new HttpClientHandler { UseProxy = false };
        var client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Yuyi/1.31 (Windows)");
        return client;
    }

    private static HttpClient CreateReleaseClient()
    {
        var client = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Yuyi/1.31 (Windows)");
        return client;
    }

    /// <summary>Fetches the latest official Voicebox Windows x64 MSI release and its SHA-256 digest.</summary>
    public static async Task<VoiceboxRelease> GetLatestInstallerAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(20));
            using var response = await ReleaseClient.GetAsync(LatestReleaseUrl, timeout.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                throw new ProviderException($"读取 Voicebox 最新版本失败（HTTP {(int)response.StatusCode}）。可以改用官网下载页面。");
            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false));
            var root = doc.RootElement;
            var tag = root.TryGetProperty("tag_name", out var tagValue) ? tagValue.GetString() ?? "" : "";
            if (!root.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array)
                throw new ProviderException("Voicebox 发布信息里没有安装包。请改用官网下载页面。");

            JsonElement? chosen = null;
            var fallback = false;
            foreach (var asset in assets.EnumerateArray())
            {
                if (asset.ValueKind != JsonValueKind.Object) continue;
                var name = asset.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
                if (!name.EndsWith(".msi", StringComparison.OrdinalIgnoreCase) || !name.Contains("x64", StringComparison.OrdinalIgnoreCase)) continue;
                var isPreferred = name.Contains("en-US", StringComparison.OrdinalIgnoreCase);
                if (chosen is null || (isPreferred && !fallback))
                {
                    chosen = asset;
                    fallback = !isPreferred;
                }
            }
            if (chosen is null)
                throw new ProviderException("Voicebox 最新版本没有 Windows x64 MSI 安装包。请改用官网下载页面。");
            var selected = chosen.Value;
            var assetName = selected.GetProperty("name").GetString() ?? "";
            var url = selected.TryGetProperty("browser_download_url", out var urlValue) ? urlValue.GetString() ?? "" : "";
            var size = selected.TryGetProperty("size", out var sizeValue) && sizeValue.TryGetInt64(out var parsedSize) ? parsedSize : 0;
            var digest = selected.TryGetProperty("digest", out var digestValue) && digestValue.ValueKind == JsonValueKind.String
                ? digestValue.GetString() ?? ""
                : "";
            if (!digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
                throw new ProviderException("Voicebox 发布信息没有提供 MSI 的 SHA-256，已拒绝自动下载。请改用官网下载页面。");
            if (url.Length == 0) throw new ProviderException("Voicebox 安装包下载地址为空。");
            return new VoiceboxRelease(tag, assetName, size, url, digest["sha256:".Length..].Trim().ToLowerInvariant());
        }
        catch (ProviderException) { throw; }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new ProviderException("检查 Voicebox 最新版本超时。请检查网络，或改用官网下载页面。");
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException)
        {
            throw new ProviderException("无法连接 GitHub 获取 Voicebox 版本信息。请检查网络，或改用官网下载页面。", null, ex);
        }
    }

    /// <summary>Downloads the official MSI into the selected offline-engine directory and verifies SHA-256.</summary>
    public static async Task<string> DownloadInstallerAsync(
        VoiceboxRelease release,
        IProgress<VoiceboxDownloadProgress>? progress,
        CancellationToken cancellationToken)
    {
        var directory = Path.Combine(OfflineEnginePaths.Root, "tts", "voicebox");
        Directory.CreateDirectory(directory);
        var target = Path.Combine(directory, Path.GetFileName(release.AssetName));
        if (File.Exists(target) && await HashMatchesAsync(target, release.Sha256, cancellationToken).ConfigureAwait(false))
        {
            progress?.Report(new VoiceboxDownloadProgress(release.Size, release.Size));
            return target;
        }

        var part = target + ".part";
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromMinutes(30));
            using var response = await ReleaseClient.GetAsync(release.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            var total = response.Content.Headers.ContentLength ?? release.Size;
            await using (var input = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false))
            await using (var output = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None, 131072, useAsync: true))
            {
                var buffer = new byte[131072];
                long written = 0;
                long lastReport = 0;
                while (true)
                {
                    var read = await input.ReadAsync(buffer, timeout.Token).ConfigureAwait(false);
                    if (read == 0) break;
                    await output.WriteAsync(buffer.AsMemory(0, read), timeout.Token).ConfigureAwait(false);
                    written += read;
                    if (written - lastReport >= 2 * 1024 * 1024 || written == total)
                    {
                        progress?.Report(new VoiceboxDownloadProgress(written, total));
                        lastReport = written;
                    }
                }
            }

            if (!await HashMatchesAsync(part, release.Sha256, cancellationToken).ConfigureAwait(false))
            {
                TryDelete(part);
                throw new ProviderException("Voicebox 安装包 SHA-256 校验失败，文件可能不完整或被篡改，已删除下载内容。");
            }
            File.Move(part, target, overwrite: true);
            progress?.Report(new VoiceboxDownloadProgress(total, total));
            return target;
        }
        catch (ProviderException) { throw; }
        catch (OperationCanceledException) { TryDelete(part); throw; }
        catch (Exception ex) when (ex is HttpRequestException or IOException)
        {
            TryDelete(part);
            throw new ProviderException("下载 Voicebox 安装包失败：" + ex.Message, null, ex);
        }
    }

    private static async Task<bool> HashMatchesAsync(string path, string expectedSha256, CancellationToken cancellationToken)
    {
        try
        {
            await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 131072, useAsync: true);
            var hash = await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false);
            return string.Equals(Convert.ToHexString(hash), expectedSha256, StringComparison.OrdinalIgnoreCase);
        }
        catch (OperationCanceledException) { throw; }
        catch { return false; }
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }

    public static string GetInstallerDirectory() => Path.Combine(OfflineEnginePaths.Root, "tts", "voicebox");

    public static string BaseUrl(string? speechEndpoint)
    {
        if (!Uri.TryCreate((speechEndpoint ?? "").Trim(), UriKind.Absolute, out var uri)) return DefaultBaseUrl;
        return $"{uri.Scheme}://{uri.Authority}";
    }

    public static async Task<VoiceboxConnection> CheckAsync(EngineConfig config, CancellationToken cancellationToken = default)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromMilliseconds(1800));
            using var request = new HttpRequestMessage(HttpMethod.Get, BaseUrl(config.Endpoint) + "/health");
            using var response = await Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                return new VoiceboxConnection(false, $"Voicebox 服务返回 HTTP {(int)response.StatusCode}。");
            var body = await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
            string? version = null;
            try
            {
                using var doc = JsonDocument.Parse(body);
                if (doc.RootElement.ValueKind == JsonValueKind.Object)
                {
                    if (doc.RootElement.TryGetProperty("version", out var value) && value.ValueKind == JsonValueKind.String)
                        version = value.GetString();
                    else if (doc.RootElement.TryGetProperty("app_version", out value) && value.ValueKind == JsonValueKind.String)
                        version = value.GetString();
                }
            }
            catch (JsonException) { }
            return new VoiceboxConnection(true, "Voicebox 服务已连接。", version);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new VoiceboxConnection(false, "未检测到 Voicebox 服务（连接超时）。请先启动 Voicebox。");
        }
        catch (HttpRequestException)
        {
            return new VoiceboxConnection(false, "未检测到 Voicebox 服务。请先启动 Voicebox。");
        }
        catch (Exception ex)
        {
            return new VoiceboxConnection(false, "连接 Voicebox 失败：" + ex.Message);
        }
    }

    public static async Task<IReadOnlyList<string>> GetVoicesAsync(EngineConfig config, CancellationToken cancellationToken = default)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(4));
            using var request = new HttpRequestMessage(HttpMethod.Get, BaseUrl(config.Endpoint) + "/v1/audio/voices");
            using var response = await Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                throw new ProviderException($"Voicebox 读取音色列表失败（HTTP {(int)response.StatusCode}）。请确认 Voicebox 已启动且版本兼容。");
            var body = await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
            return ParseVoices(body);
        }
        catch (ProviderException) { throw; }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new ProviderException("Voicebox 读取音色列表超时。请确认 Voicebox 已启动。");
        }
        catch (HttpRequestException ex)
        {
            throw new ProviderException("连接不上本地 Voicebox 服务。请先启动 Voicebox，再点“刷新音色”。", null, ex);
        }
    }

    private static IReadOnlyList<string> ParseVoices(string body)
    {
        using var doc = JsonDocument.Parse(body);
        var array = doc.RootElement;
        if (array.ValueKind == JsonValueKind.Object && array.TryGetProperty("voices", out var nested)) array = nested;
        if (array.ValueKind != JsonValueKind.Array) return Array.Empty<string>();

        var result = new List<string>();
        foreach (var item in array.EnumerateArray())
        {
            string? id = null;
            if (item.ValueKind == JsonValueKind.String) id = item.GetString();
            else if (item.ValueKind == JsonValueKind.Object)
            {
                if (item.TryGetProperty("id", out var value) && value.ValueKind == JsonValueKind.String) id = value.GetString();
                if (string.IsNullOrWhiteSpace(id) && item.TryGetProperty("name", out value) && value.ValueKind == JsonValueKind.String) id = value.GetString();
            }
            id = (id ?? "").Trim();
            if (id.Length > 0 && !result.Contains(id, StringComparer.OrdinalIgnoreCase)) result.Add(id);
        }
        return result;
    }

    /// <summary>Finds a Voicebox executable from the saved path, common install locations and the Windows uninstall/App Paths registry.</summary>
    public static string? FindExecutable(VoiceSettings settings)
    {
        if (!string.IsNullOrWhiteSpace(settings.VoiceboxExecutablePath) && File.Exists(settings.VoiceboxExecutablePath))
            return settings.VoiceboxExecutablePath;

        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var programs = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var programsX86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        var candidates = new List<string>
        {
            Path.Combine(local, "Voicebox", "Voicebox.exe"),
            Path.Combine(local, "Programs", "Voicebox", "Voicebox.exe"),
            Path.Combine(local, "Programs", "voicebox", "voicebox.exe"),
            Path.Combine(programs, "Voicebox", "Voicebox.exe"),
            Path.Combine(programsX86, "Voicebox", "Voicebox.exe"),
        };
        foreach (var candidate in candidates)
            if (File.Exists(candidate)) return candidate;

        foreach (var root in new[] { Registry.CurrentUser, Registry.LocalMachine })
        {
            foreach (var path in new[]
            {
                @"Software\Microsoft\Windows\CurrentVersion\App Paths\Voicebox.exe",
                @"Software\Microsoft\Windows\CurrentVersion\App Paths\voicebox.exe",
            })
            {
                try
                {
                    using var key = root.OpenSubKey(path);
                    var value = (key?.GetValue("") as string ?? "").Trim().Trim('"');
                    if (value.Length > 0 && File.Exists(value)) return value;
                }
                catch { }
            }
        }

        foreach (var root in new[] { Registry.CurrentUser, Registry.LocalMachine })
        {
            try
            {
                using var uninstall = root.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Uninstall");
                if (uninstall is null) continue;
                foreach (var subName in uninstall.GetSubKeyNames())
                {
                    using var sub = uninstall.OpenSubKey(subName);
                    if (sub is null) continue;
                    var display = sub.GetValue("DisplayName") as string ?? "";
                    if (!display.Contains("Voicebox", StringComparison.OrdinalIgnoreCase)) continue;
                    var location = (sub.GetValue("InstallLocation") as string ?? "").Trim().Trim('"');
                    if (location.Length > 0)
                    {
                        foreach (var name in new[] { "Voicebox.exe", "voicebox.exe" })
                        {
                            var candidate = Path.Combine(location, name);
                            if (File.Exists(candidate)) return candidate;
                        }
                    }
                    var icon = (sub.GetValue("DisplayIcon") as string ?? "").Trim();
                    var comma = icon.LastIndexOf(',');
                    if (comma > 0) icon = icon[..comma];
                    icon = icon.Trim().Trim('"');
                    if (icon.Length > 0 && File.Exists(icon) && Path.GetFileName(icon).Contains("voicebox", StringComparison.OrdinalIgnoreCase))
                        return icon;
                }
            }
            catch { }
        }
        return null;
    }

    /// <summary>Opens Voicebox's own Windows uninstaller; 语译 never silently removes the external app.</summary>
    public static bool TryOpenUninstaller(out string message)
    {
        try
        {
            foreach (var root in new[] { Registry.CurrentUser, Registry.LocalMachine })
            {
                using var uninstall = root.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Uninstall");
                if (uninstall is null) continue;
                foreach (var subName in uninstall.GetSubKeyNames())
                {
                    using var sub = uninstall.OpenSubKey(subName);
                    if (sub is null) continue;
                    var display = sub.GetValue("DisplayName") as string ?? "";
                    if (!display.Contains("Voicebox", StringComparison.OrdinalIgnoreCase)) continue;
                    var command = (sub.GetValue("UninstallString") as string
                                   ?? sub.GetValue("QuietUninstallString") as string
                                   ?? "").Trim();
                    if (command.Length == 0) continue;
                    Process.Start(new ProcessStartInfo(command) { UseShellExecute = true });
                    message = "已打开 Voicebox 自己的卸载程序，请按它的向导完成卸载。";
                    return true;
                }
            }
            message = "没有找到 Voicebox 的系统卸载入口。它可能没有通过安装程序安装，请到 Voicebox 自己的目录或 Windows“已安装的应用”里处理。";
            return false;
        }
        catch (Exception ex)
        {
            message = "无法打开 Voicebox 卸载程序：" + ex.Message;
            return false;
        }
    }

    /// <summary>Brings an already running Voicebox to the foreground, or starts the installed application.</summary>
    public static bool TryOpenSettings(VoiceSettings settings, out string message)
    {
        try
        {
            foreach (var name in ProcessNames)
            {
                foreach (var process in Process.GetProcessesByName(name))
                {
                    try
                    {
                        if (process.MainWindowHandle != nint.Zero)
                        {
                            ShowWindowAsync(process.MainWindowHandle, SwRestore);
                            SetForegroundWindow(process.MainWindowHandle);
                            message = "已把 Voicebox 窗口调到前台。";
                            return true;
                        }
                    }
                    finally { process.Dispose(); }
                }
            }

            var executable = FindExecutable(settings);
            if (string.IsNullOrWhiteSpace(executable))
            {
                message = "没有找到 Voicebox 程序。请从 Voicebox 的托盘图标打开，或到“离线组件 → 本地语音合成”选择已安装的 Voicebox.exe。";
                return false;
            }
            Process.Start(new ProcessStartInfo(executable)
            {
                UseShellExecute = true,
                WorkingDirectory = Path.GetDirectoryName(executable) ?? "",
            });
            message = "正在打开 Voicebox。首次启动可能需要先加载界面和模型。";
            return true;
        }
        catch (Exception ex)
        {
            message = "无法打开 Voicebox：" + ex.Message;
            return false;
        }
    }

    private const int SwRestore = 9;

    [DllImport("user32.dll")]
    private static extern bool ShowWindowAsync(nint hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(nint hWnd);
}
