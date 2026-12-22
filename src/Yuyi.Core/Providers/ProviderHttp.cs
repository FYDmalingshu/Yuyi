using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Yuyi.Core.Settings;

namespace Yuyi.Core.Providers;

internal static class ProviderHttp
{
    private static readonly ConcurrentDictionary<string, HttpClient> ProxiedClients = new(StringComparer.OrdinalIgnoreCase);
    private static readonly HttpClient DirectClient = Create(null);

    private static HttpClient Create(string? proxyUrl)
    {
        var handler = new HttpClientHandler();
        if (!string.IsNullOrWhiteSpace(proxyUrl))
        {
            var uri = new Uri(proxyUrl);
            handler.Proxy = new WebProxy(uri);
            handler.UseProxy = true;
        }

        var client = new HttpClient(handler, disposeHandler: true)
        {
            Timeout = Timeout.InfiniteTimeSpan,
        };
        return client;
    }

    private static HttpClient GetClient(EngineConfig config)
    {
        if (string.IsNullOrWhiteSpace(config.ProxyUrl)) return DirectClient;
        try
        {
            return ProxiedClients.GetOrAdd(config.ProxyUrl.Trim(), proxy => Create(proxy));
        }
        catch (Exception ex)
        {
            throw new ProviderException("代理地址格式无效。请使用如 http://127.0.0.1:7890 的地址。", null, ex);
        }
    }

    public static async Task<string> SendAsync(
        string providerName,
        EngineConfig config,
        Func<HttpRequestMessage> requestFactory,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        using var request = requestFactory();
        request.Headers.UserAgent.ParseAdd("Yuyi/1.0 (Windows)");
        request.Headers.Accept.ParseAdd("application/json");
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(timeout);
        try
        {
            using var response = await GetClient(config).SendAsync(request, HttpCompletionOption.ResponseContentRead, timeoutCts.Token).ConfigureAwait(false);
            var body = await response.Content.ReadAsStringAsync(timeoutCts.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                throw new ProviderException(DescribeHttpError(providerName, response.StatusCode, body), (int)response.StatusCode);
            }

            return body;
        }
        catch (ProviderException)
        {
            throw;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new ProviderException($"{providerName} 请求超时（{Math.Max(1, (int)timeout.TotalSeconds)} 秒）。请检查网络或代理。");
        }
        catch (HttpRequestException ex)
        {
            throw new ProviderException($"{providerName} 连接失败：{ex.Message}", null, ex);
        }
    }

    public static void AddBearer(HttpRequestMessage request, string apiKey)
    {
        if (string.IsNullOrWhiteSpace(apiKey)) return;
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey.Trim());
    }

    public static string Require(string? value, string what)
    {
        if (string.IsNullOrWhiteSpace(value)) throw new ProviderException($"还没有填写{what}。");
        return value.Trim();
    }

    private static string DescribeHttpError(string providerName, HttpStatusCode statusCode, string body)
    {
        var detail = ExtractErrorDetail(body);
        var hint = statusCode switch
        {
            HttpStatusCode.Unauthorized => "请检查 API Key 是否为该服务商的有效密钥。",
            HttpStatusCode.Forbidden => "服务拒绝访问，请检查账号权限、实名认证或地区限制。",
            HttpStatusCode.TooManyRequests => "请求过于频繁或额度不足，请稍后再试。",
            _ => "",
        };
        var result = $"{providerName} 返回 HTTP {(int)statusCode}";
        if (!string.IsNullOrWhiteSpace(detail)) result += "：" + detail;
        if (!string.IsNullOrWhiteSpace(hint)) result += " " + hint;
        return result;
    }

    private static string ExtractErrorDetail(string body)
    {
        var trimmed = (body ?? "").Trim();
        if (trimmed.Length == 0) return "";
        try
        {
            using var doc = JsonDocument.Parse(trimmed);
            var root = doc.RootElement;
            foreach (var path in new[] { "error.message", "error.msg", "message", "error_msg", "detail", "msg", "error" })
            {
                if (TrySelect(root, path, out var value))
                {
                    var text = value.ValueKind == JsonValueKind.String ? value.GetString() : value.GetRawText();
                    if (!string.IsNullOrWhiteSpace(text)) return Truncate(text.Trim(), 500);
                }
            }
        }
        catch
        {
            // Fall through and show a short non-JSON body.
        }

        return Truncate(trimmed.Replace("\r", " ").Replace("\n", " "), 500);
    }

    private static string Truncate(string text, int max) => text.Length <= max ? text : text[..max] + "…";

    public static bool TrySelect(JsonElement root, string path, out JsonElement value)
    {
        value = root;
        if (string.IsNullOrWhiteSpace(path)) return true;
        foreach (var rawPart in path.Split('.', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (value.ValueKind == JsonValueKind.Array)
            {
                if (!int.TryParse(rawPart, out var index) || index < 0 || index >= value.GetArrayLength()) return false;
                value = value[index];
                continue;
            }

            if (value.ValueKind != JsonValueKind.Object) return false;
            if (value.TryGetProperty(rawPart, out var exact))
            {
                value = exact;
                continue;
            }

            var found = false;
            foreach (var property in value.EnumerateObject())
            {
                if (string.Equals(property.Name, rawPart, StringComparison.OrdinalIgnoreCase))
                {
                    value = property.Value;
                    found = true;
                    break;
                }
            }

            if (!found) return false;
        }

        return true;
    }

    public static byte[] DecodeDataUrlOrBase64(string value)
    {
        var comma = value.IndexOf(',');
        var payload = value.StartsWith("data:", StringComparison.OrdinalIgnoreCase) && comma >= 0 ? value[(comma + 1)..] : value;
        return Convert.FromBase64String(payload);
    }
}
