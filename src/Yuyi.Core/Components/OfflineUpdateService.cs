using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;
using Yuyi.Core.Providers;

namespace Yuyi.Core.Components;

public sealed record RuntimeLatestRelease(
    string Kind,
    string Tag,
    string VersionLabel,
    string AssetName,
    string AssetUrl,
    long SizeBytes,
    string Sha256,
    string PageUrl,
    DateTimeOffset? PublishedAt)
{
    public bool CanInstall => SizeBytes > 0 && Sha256.Length == 64;
}

public sealed record ModelUpstreamStatus(
    string Kind,
    string FileName,
    string DisplayName,
    bool FoundUpstream,
    bool SameAsBundled,
    long UpstreamSizeBytes,
    string UpstreamSha256);

/// <summary>
/// Online-only "check for newer versions": GitHub releases for the two runtimes and the
/// allow-listed Hugging Face model repositories for the pinned model files.
/// Nothing is downloaded or replaced here.
/// </summary>
public static class OfflineUpdateService
{
    private const string GithubApi = "https://api.github.com/repos/";
    private static readonly HttpClient Http = CreateClient();
    private static readonly Regex LlamaRuntimeAsset = new(@"^llama-.+-bin-win-cpu-x64\.zip$", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    public static async Task<RuntimeLatestRelease> CheckWhisperRuntimeAsync(CancellationToken cancellationToken = default) =>
        (await CheckWhisperRuntimeVersionsAsync(cancellationToken).ConfigureAwait(false)).FirstOrDefault()
        ?? throw new InvalidOperationException("没有在官方发布中找到带可下载 Windows x64 资产的最新稳定版。");

    public static async Task<RuntimeLatestRelease> CheckLlamaRuntimeAsync(CancellationToken cancellationToken = default) =>
        (await CheckLlamaRuntimeVersionsAsync(cancellationToken).ConfigureAwait(false)).FirstOrDefault()
        ?? throw new InvalidOperationException("没有在官方发布中找到带可下载 Windows x64 资产的最新稳定版。");

    public static Task<IReadOnlyList<RuntimeLatestRelease>> CheckWhisperRuntimeVersionsAsync(CancellationToken cancellationToken = default) =>
        CheckRuntimeVersionsAsync("whisper", "ggml-org/whisper.cpp", name => name.Equals("whisper-bin-x64.zip", StringComparison.OrdinalIgnoreCase), false, cancellationToken);

    public static Task<IReadOnlyList<RuntimeLatestRelease>> CheckLlamaRuntimeVersionsAsync(CancellationToken cancellationToken = default) =>
        // llama.cpp marks its rolling b135xx Windows builds as GitHub prereleases.
        CheckRuntimeVersionsAsync("llama", "ggml-org/llama.cpp", name => LlamaRuntimeAsset.IsMatch(name), true, cancellationToken);

    public static async Task<IReadOnlyList<ModelUpstreamStatus>> CheckModelsAsync(CancellationToken cancellationToken = default)
    {
        var result = new List<ModelUpstreamStatus>();
        var repositories = new Dictionary<string, Dictionary<string, HfFile>>(StringComparer.OrdinalIgnoreCase);
        foreach (var spec in OfflineEngineCatalog.WhisperModels)
        {
            const string repo = "ggerganov/whisper.cpp";
            if (!repositories.TryGetValue(repo, out var files))
            {
                files = await FetchHuggingFaceTreeAsync(repo, cancellationToken).ConfigureAwait(false);
                repositories[repo] = files;
            }
            result.Add(CompareModel("whisper", spec.FileName, spec.DisplayName, spec.SizeBytes, spec.Sha256, files, cancellationToken));
        }

        foreach (var spec in OfflineEngineCatalog.LlamaModels)
        {
            var repo = spec.FileName.StartsWith("Qwen3-1.7B", StringComparison.OrdinalIgnoreCase)
                ? "unsloth/Qwen3-1.7B-GGUF"
                : "unsloth/Qwen3-4B-GGUF";
            if (!repositories.TryGetValue(repo, out var files))
            {
                files = await FetchHuggingFaceTreeAsync(repo, cancellationToken).ConfigureAwait(false);
                repositories[repo] = files;
            }
            result.Add(CompareModel("llama", spec.FileName, spec.DisplayName, spec.SizeBytes, spec.Sha256, files, cancellationToken));
        }

        return result;
    }

    private static ModelUpstreamStatus CompareModel(
        string kind,
        string fileName,
        string displayName,
        long expectedSize,
        string expectedSha256,
        Dictionary<string, HfFile> files,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!files.TryGetValue(fileName, out var file))
            return new ModelUpstreamStatus(kind, fileName, displayName, false, false, 0, "");
        var same = file.Size == expectedSize && !string.IsNullOrWhiteSpace(file.Sha256) &&
                   file.Sha256.Equals(expectedSha256, StringComparison.OrdinalIgnoreCase);
        return new ModelUpstreamStatus(kind, fileName, displayName, true, same, file.Size, file.Sha256);
    }

    private static async Task<IReadOnlyList<RuntimeLatestRelease>> CheckRuntimeVersionsAsync(
        string kind,
        string repo,
        Func<string, bool> assetMatches,
        bool allowPrerelease,
        CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"{GithubApi}{repo}/releases?per_page=30");
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        using var response = await Http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException($"GitHub 返回 HTTP {(int)response.StatusCode}，可能被限流或网络不可用。");
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false));
        if (document.RootElement.ValueKind != JsonValueKind.Array)
            throw new InvalidOperationException("GitHub 返回了无法识别的发布信息。");

        var result = new List<RuntimeLatestRelease>();
        var seenTags = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var release in document.RootElement.EnumerateArray())
        {
            if (GetBool(release, "draft") || (!allowPrerelease && GetBool(release, "prerelease"))) continue;
            var tag = GetString(release, "tag_name");
            if (string.IsNullOrWhiteSpace(tag)) continue;
            if (!seenTags.Add(tag)) continue;
            if (!release.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array) continue;
            foreach (var asset in assets.EnumerateArray())
            {
                var name = GetString(asset, "name");
                if (!assetMatches(name)) continue;
                var url = GetString(asset, "browser_download_url");
                var size = TryGetInt64(asset, "size");
                var sha = GetString(asset, "digest");
                if (sha.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase)) sha = sha[7..];
                var publishedText = GetString(release, "published_at");
                DateTimeOffset? published = DateTimeOffset.TryParse(publishedText, out var parsed) ? parsed : null;
                var label = kind == "whisper"
                    ? $"whisper.cpp {tag} (win-x64)"
                    : $"llama.cpp {tag} (win-cpu-x64)";
                result.Add(new RuntimeLatestRelease(kind, tag, label, name, url, size, sha, GetString(release, "html_url"), published));
                break;
            }
        }

        if (result.Count == 0)
            throw new InvalidOperationException("没有在官方发布中找到带可下载 Windows x64 资产的稳定版。");
        return result;
    }

    private static async Task<Dictionary<string, HfFile>> FetchHuggingFaceTreeAsync(string repo, CancellationToken cancellationToken)
    {
        Exception? lastError = null;
        foreach (var host in new[] { "https://hf-mirror.com", "https://huggingface.co" })
        {
            try
            {
                using var response = await Http.GetAsync($"{host}/api/models/{repo}/tree/main?recursive=true&expand=false", cancellationToken).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode) throw new InvalidOperationException($"HTTP {(int)response.StatusCode}");
                using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false));
                if (document.RootElement.ValueKind != JsonValueKind.Array) throw new InvalidOperationException("返回格式无法识别");
                var result = new Dictionary<string, HfFile>(StringComparer.OrdinalIgnoreCase);
                foreach (var item in document.RootElement.EnumerateArray())
                {
                    var path = GetString(item, "path");
                    if (path.Length == 0) continue;
                    var size = TryGetInt64(item, "size");
                    var sha = "";
                    if (item.TryGetProperty("lfs", out var lfs) && lfs.ValueKind == JsonValueKind.Object)
                        sha = GetString(lfs, "oid");
                    result[path] = new HfFile(size, sha);
                }
                if (result.Count > 0) return result;
                throw new InvalidOperationException("返回的文件列表为空");
            }
            catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException or JsonException or TaskCanceledException)
            {
                lastError = ex;
            }
        }

        throw new InvalidOperationException("无法读取模型官方文件信息：" + (lastError?.Message ?? "网络不可用"));
    }

    private static bool GetBool(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;

    private static string GetString(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : "";

    private static long TryGetInt64(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.TryGetInt64(out var number) ? number : 0;

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Yuyi/1.18");
        return client;
    }

    private sealed record HfFile(long Size, string Sha256);
}
