using System.Net;
using System.Net.Http.Headers;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Yuyi.Core.Settings;

namespace Yuyi.Core.Providers;

public sealed class OpenAiCompatibleTranslationProvider : ITranslationProvider, IContextualTranslationProvider
{
    private readonly bool _isDeepSeek;

    public OpenAiCompatibleTranslationProvider(string id, bool isDeepSeek = false)
    {
        Id = id;
        _isDeepSeek = isDeepSeek;
    }

    public string Id { get; }

    private IDictionary<string, object?> BuildPayload(string model, string systemPrompt, string text, IReadOnlyList<TranslationContextPair>? context)
    {
        var messages = new List<object>
        {
            new Dictionary<string, string> { ["role"] = "system", ["content"] = systemPrompt },
        };
        if (context is not null)
        {
            foreach (var pair in context)
            {
                messages.Add(new Dictionary<string, string> { ["role"] = "user", ["content"] = pair.Source });
                messages.Add(new Dictionary<string, string> { ["role"] = "assistant", ["content"] = pair.Translation });
            }
        }

        messages.Add(new Dictionary<string, string> { ["role"] = "user", ["content"] = text });
        var payload = new Dictionary<string, object?>
        {
            ["model"] = model,
            ["messages"] = messages,
            ["stream"] = false,
        };
        if (_isDeepSeek)
        {
            // DeepSeek enables thinking by default. Subtitle translation must be fast and cheap.
            payload["thinking"] = new Dictionary<string, string> { ["type"] = "disabled" };
        }

        return payload;
    }

    public async Task<string> TranslateAsync(
        string text,
        string sourceLanguage,
        string targetLanguage,
        TranslationPurpose purpose,
        EngineConfig config,
        CancellationToken cancellationToken) =>
        await TranslateCoreAsync(text, sourceLanguage, targetLanguage, purpose, config, null, null, cancellationToken).ConfigureAwait(false);

    public async Task<string> TranslateWithContextAsync(
        string text,
        string sourceLanguage,
        string targetLanguage,
        TranslationPurpose purpose,
        EngineConfig config,
        IReadOnlyList<TranslationContextPair>? context,
        IReadOnlyList<GlossaryTerm>? glossary,
        CancellationToken cancellationToken) =>
        await TranslateCoreAsync(text, sourceLanguage, targetLanguage, purpose, config, context, glossary, cancellationToken).ConfigureAwait(false);

    private async Task<string> TranslateCoreAsync(
        string text,
        string sourceLanguage,
        string targetLanguage,
        TranslationPurpose purpose,
        EngineConfig config,
        IReadOnlyList<TranslationContextPair>? context,
        IReadOnlyList<GlossaryTerm>? glossary,
        CancellationToken cancellationToken)
    {
        var endpoint = ProviderHttp.Require(config.Endpoint, "接口地址");
        var model = ProviderHttp.Require(config.Model, "模型名称");
        var systemPrompt = Prompting.AppendGlossary(Prompting.BuildSystemPrompt(purpose, sourceLanguage, targetLanguage), glossary);
        var payload = BuildPayload(model, systemPrompt, text, context);
        var body = await ProviderHttp.SendAsync(
            _isDeepSeek ? "DeepSeek 翻译" : "OpenAI 兼容翻译",
            config,
            () =>
            {
                var request = new HttpRequestMessage(HttpMethod.Post, endpoint)
                {
                    Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json"),
                };
                ProviderHttp.AddBearer(request, config.ApiKey);
                return request;
            },
            TimeSpan.FromSeconds(35),
            cancellationToken).ConfigureAwait(false);

        try
        {
            using var doc = JsonDocument.Parse(body);
            var raw = ExtractContent(doc.RootElement);
            var result = Prompting.Clean(raw);
            if (string.IsNullOrWhiteSpace(result))
            {
                throw new ProviderException("翻译服务没有返回有效译文。请换一个模型或稍后重试。");
            }

            return result;
        }
        catch (ProviderException)
        {
            throw;
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            throw new ProviderException("翻译服务返回的数据格式无法识别，请检查接口地址和模型名称。", null, ex);
        }
    }

    private static string ExtractContent(JsonElement root)
    {
        if (!root.TryGetProperty("choices", out var choices) || choices.ValueKind != JsonValueKind.Array || choices.GetArrayLength() == 0)
        {
            throw new ProviderException("翻译服务没有返回 choices 内容，请检查模型是否兼容聊天接口。");
        }

        var first = choices[0];
        if (first.TryGetProperty("message", out var message) && message.TryGetProperty("content", out var content))
        {
            if (content.ValueKind == JsonValueKind.String) return content.GetString() ?? "";
            if (content.ValueKind == JsonValueKind.Array)
            {
                var sb = new StringBuilder();
                foreach (var part in content.EnumerateArray())
                {
                    if (part.ValueKind == JsonValueKind.String) sb.Append(part.GetString());
                    else if (part.ValueKind == JsonValueKind.Object && part.TryGetProperty("text", out var partText) && partText.ValueKind == JsonValueKind.String)
                    {
                        sb.Append(partText.GetString());
                    }
                }

                return sb.ToString();
            }
        }

        if (first.TryGetProperty("text", out var legacy) && legacy.ValueKind == JsonValueKind.String) return legacy.GetString() ?? "";
        throw new ProviderException("翻译服务没有返回 message.content，请检查模型是否支持聊天补全接口。");
    }
}

public sealed class GoogleCloudTranslationProvider : ITranslationProvider
{
    public string Id => "google-cloud";

    public async Task<string> TranslateAsync(string text, string sourceLanguage, string targetLanguage, TranslationPurpose purpose, EngineConfig config, CancellationToken cancellationToken)
    {
        var endpoint = ProviderHttp.Require(config.Endpoint, "接口地址");
        var key = ProviderHttp.Require(config.ApiKey, "Google Cloud API Key");
        var url = endpoint + (endpoint.Contains('?') ? "&" : "?") + "key=" + Uri.EscapeDataString(key);
        var payload = new Dictionary<string, object?>
        {
            ["q"] = text,
            ["target"] = MapLanguage(targetLanguage),
            ["format"] = "text",
        };
        if (!string.Equals(sourceLanguage, "auto", StringComparison.OrdinalIgnoreCase)) payload["source"] = MapLanguage(sourceLanguage);

        var body = await ProviderHttp.SendAsync(
            "Google Cloud 翻译",
            config,
            () => new HttpRequestMessage(HttpMethod.Post, url)
            {
                Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json"),
            },
            TimeSpan.FromSeconds(20),
            cancellationToken).ConfigureAwait(false);
        try
        {
            using var doc = JsonDocument.Parse(body);
            var translated = doc.RootElement.GetProperty("data").GetProperty("translations")[0].GetProperty("translatedText").GetString() ?? "";
            var cleaned = Prompting.Clean(WebUtility.HtmlDecode(translated));
            if (string.IsNullOrWhiteSpace(cleaned)) throw new ProviderException("Google Cloud 翻译返回了空译文。");
            return cleaned;
        }
        catch (ProviderException) { throw; }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException or IndexOutOfRangeException)
        {
            throw new ProviderException("Google Cloud 翻译返回的数据格式无法识别。", null, ex);
        }
    }

    internal static string MapLanguage(string code)
    {
        var lower = code.Trim().ToLowerInvariant();
        return lower switch
        {
            "zh-cn" or "zh-hans" or "zh" => "zh-CN",
            "zh-tw" or "zh-hant" => "zh-TW",
            "en" => "en",
            "ja" => "ja",
            "ko" => "ko",
            "fr" => "fr",
            "de" => "de",
            "es" => "es",
            "ru" => "ru",
            "pt" => "pt",
            "it" => "it",
            "auto" => "auto",
            _ => code,
        };
    }
}

/// <summary>Uses the unofficial web endpoint. It requires no key but is not covered by any SLA.</summary>
public sealed class GoogleFreeTranslationProvider : ITranslationProvider
{
    public string Id => "google-free";

    public async Task<string> TranslateAsync(string text, string sourceLanguage, string targetLanguage, TranslationPurpose purpose, EngineConfig config, CancellationToken cancellationToken)
    {
        var endpoint = string.IsNullOrWhiteSpace(config.Endpoint) ? "https://translate.googleapis.com/translate_a/single" : config.Endpoint.Trim();
        var source = string.Equals(sourceLanguage, "auto", StringComparison.OrdinalIgnoreCase) ? "auto" : Languages2.Iso(sourceLanguage);
        var target = targetLanguage.Equals("zh-CN", StringComparison.OrdinalIgnoreCase) ? "zh-CN" : targetLanguage.Equals("zh-TW", StringComparison.OrdinalIgnoreCase) ? "zh-TW" : Languages2.Iso(targetLanguage);
        var separator = endpoint.Contains('?') ? "&" : "?";
        var url = endpoint + separator
            + "client=gtx&dt=t&sl=" + Uri.EscapeDataString(source)
            + "&tl=" + Uri.EscapeDataString(target)
            + "&q=" + Uri.EscapeDataString(text);
        var body = await ProviderHttp.SendAsync(
            "Google 翻译免密钥接口",
            config,
            () => new HttpRequestMessage(HttpMethod.Get, url),
            TimeSpan.FromSeconds(18),
            cancellationToken).ConfigureAwait(false);
        try
        {
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Array || root.GetArrayLength() == 0) throw new JsonException("unexpected response");
            var sb = new StringBuilder();
            foreach (var segment in root[0].EnumerateArray())
            {
                if (segment.ValueKind == JsonValueKind.Array && segment.GetArrayLength() > 0 && segment[0].ValueKind == JsonValueKind.String)
                {
                    sb.Append(segment[0].GetString());
                }
            }

            var result = Prompting.Clean(sb.ToString());
            if (string.IsNullOrWhiteSpace(result)) throw new ProviderException("Google 免密钥接口返回了空译文，可能已被限流。");
            return result;
        }
        catch (ProviderException) { throw; }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            throw new ProviderException("Google 免密钥接口不可用（可能被限流或被网络拦截）。请改用 Google Cloud 官方接口或百度/DeepSeek。", null, ex);
        }
    }
}

/// <summary>Second keyless Google route (clients5 dict-chrome-ex). Unofficial, no SLA, may be throttled.</summary>
public sealed class GoogleBackupFreeTranslationProvider : ITranslationProvider
{
    public string Id => "google-backup";

    public async Task<string> TranslateAsync(string text, string sourceLanguage, string targetLanguage, TranslationPurpose purpose, EngineConfig config, CancellationToken cancellationToken)
    {
        var endpoint = string.IsNullOrWhiteSpace(config.Endpoint) ? "https://clients5.google.com/translate_a/t" : config.Endpoint.Trim();
        var source = string.Equals(sourceLanguage, "auto", StringComparison.OrdinalIgnoreCase) ? "auto" : Languages2.Iso(sourceLanguage);
        var target = targetLanguage.Equals("zh-CN", StringComparison.OrdinalIgnoreCase) ? "zh-CN"
            : targetLanguage.Equals("zh-TW", StringComparison.OrdinalIgnoreCase) ? "zh-TW" : Languages2.Iso(targetLanguage);
        var separator = endpoint.Contains('?') ? "&" : "?";
        var url = endpoint + separator
            + "client=dict-chrome-ex&sl=" + Uri.EscapeDataString(source)
            + "&tl=" + Uri.EscapeDataString(target)
            + "&q=" + Uri.EscapeDataString(text);
        var body = await ProviderHttp.SendAsync(
            "Google 备用免密钥接口",
            config,
            () => new HttpRequestMessage(HttpMethod.Get, url),
            TimeSpan.FromSeconds(18),
            cancellationToken).ConfigureAwait(false);
        try
        {
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            string? translated = null;
            if (root.ValueKind == JsonValueKind.Array && root.GetArrayLength() > 0)
            {
                var first = root[0];
                if (first.ValueKind == JsonValueKind.Array && first.GetArrayLength() > 0)
                {
                    var cell = first[0];
                    if (cell.ValueKind == JsonValueKind.String) translated = cell.GetString();
                    else if (cell.ValueKind == JsonValueKind.Array && cell.GetArrayLength() > 0 && cell[0].ValueKind == JsonValueKind.String)
                        translated = cell[0].GetString();
                }
                else if (first.ValueKind == JsonValueKind.String)
                {
                    translated = first.GetString();
                }
            }

            var result = Prompting.Clean(translated);
            if (string.IsNullOrWhiteSpace(result)) throw new ProviderException("Google 备用免密钥接口返回了空译文，可能已被限流。");
            return result;
        }
        catch (ProviderException) { throw; }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            throw new ProviderException("Google 备用免密钥接口不可用（可能被限流或被网络拦截）。可以换回普通 Google 免密钥、Google Cloud 官方或带 Key 的引擎。", null, ex);
        }
    }
}

/// <summary>Youdao official text translation API (v3 signature).</summary>
public sealed class YoudaoTranslationProvider : ITranslationProvider
{
    public string Id => "youdao";

    public async Task<string> TranslateAsync(string text, string sourceLanguage, string targetLanguage, TranslationPurpose purpose, EngineConfig config, CancellationToken cancellationToken)
    {
        var endpoint = ProviderHttp.Require(config.Endpoint, "接口地址");
        var appKey = ProviderHttp.Require(config.AppId, "有道应用 ID");
        var appSecret = ProviderHttp.Require(config.ApiKey, "有道应用密钥");
        var salt = Guid.NewGuid().ToString("N");
        var curtime = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
        var input = text.Length <= 20 ? text : text[..10] + text.Length.ToString(CultureInfo.InvariantCulture) + text[^10..];
        var signInput = appKey + input + salt + curtime + appSecret;
        var sign = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(signInput))).ToLowerInvariant();
        var form = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["q"] = text,
            ["from"] = string.Equals(sourceLanguage, "auto", StringComparison.OrdinalIgnoreCase) ? "auto" : MapLanguage(sourceLanguage),
            ["to"] = MapLanguage(targetLanguage),
            ["appKey"] = appKey,
            ["salt"] = salt,
            ["sign"] = sign,
            ["signType"] = "v3",
            ["curtime"] = curtime,
        });
        var body = await ProviderHttp.SendAsync(
            "有道翻译",
            config,
            () => new HttpRequestMessage(HttpMethod.Post, endpoint) { Content = form },
            TimeSpan.FromSeconds(22),
            cancellationToken).ConfigureAwait(false);
        try
        {
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            var code = root.TryGetProperty("errorCode", out var codeElement) ? codeElement.GetString() ?? "" : "";
            if (code != "0")
            {
                var hint = code switch
                {
                    "101" or "102" => "应用 ID 无效",
                    "108" => "应用 ID 或应用密钥无效",
                    "103" => "请求过于频繁，已被限流",
                    "110" => "无权限访问该接口或账号欠费",
                    "111" => "账号欠费",
                    "113" => "请求频率超限",
                    "202" => "签名校验失败，请检查应用 ID 和应用密钥",
                    "401" => "目标语言不受支持",
                    "411" => "访问频率受限",
                    _ => "请检查应用 ID、应用密钥、余额和请求频率",
                };
                throw new ProviderException($"有道翻译返回错误代码 {code}：{hint}。");
            }

            if (!root.TryGetProperty("translation", out var translations) || translations.ValueKind != JsonValueKind.Array)
                throw new ProviderException("有道翻译没有返回译文。");
            var sb = new StringBuilder();
            foreach (var part in translations.EnumerateArray())
            {
                if (part.ValueKind == JsonValueKind.String) sb.Append(part.GetString());
            }

            var cleaned = Prompting.Clean(sb.ToString());
            if (string.IsNullOrWhiteSpace(cleaned)) throw new ProviderException("有道翻译返回了空译文。");
            return cleaned;
        }
        catch (ProviderException) { throw; }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            throw new ProviderException("有道翻译返回的数据格式无法识别。", null, ex);
        }
    }

    private static string MapLanguage(string code)
    {
        var lower = code.Trim().ToLowerInvariant();
        return lower switch
        {
            "zh-cn" or "zh-hans" or "zh" => "zh-CHS",
            "zh-tw" or "zh-hant" => "zh-CHT",
            "en" or "en-us" or "en-gb" => "en",
            _ => Languages2.Iso(code),
        };
    }
}

/// <summary>Connects to a self-hosted MTranServer instance using its JSON /translate API.</summary>
public sealed class MTranServerTranslationProvider : ITranslationProvider
{
    public string Id => "mtranserver";

    public async Task<string> TranslateAsync(string text, string sourceLanguage, string targetLanguage, TranslationPurpose purpose, EngineConfig config, CancellationToken cancellationToken)
    {
        var endpoint = ProviderHttp.Require(config.Endpoint, "接口地址");
        var payload = new Dictionary<string, object?>
        {
            ["text"] = text,
            ["from"] = Languages2.IsoOrAuto(sourceLanguage),
            ["to"] = Languages2.Iso(targetLanguage),
        };
        var body = await ProviderHttp.SendAsync(
            "MTranServer",
            config,
            () =>
            {
                var request = new HttpRequestMessage(HttpMethod.Post, endpoint)
                {
                    Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json"),
                };
                if (!string.IsNullOrWhiteSpace(config.ApiKey)) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", config.ApiKey);
                return request;
            },
            TimeSpan.FromSeconds(25),
            cancellationToken).ConfigureAwait(false);
        try
        {
            using var doc = JsonDocument.Parse(body);
            var result = Prompting.Clean(doc.RootElement.GetProperty("result").GetString());
            if (string.IsNullOrWhiteSpace(result)) throw new ProviderException("MTranServer 返回了空译文。");
            return result;
        }
        catch (ProviderException) { throw; }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            throw new ProviderException("MTranServer 返回的数据格式无法识别。请确认服务已部署并返回 {\"result\": \"...\"}。", null, ex);
        }
    }
}

public sealed class BaiduTranslationProvider : ITranslationProvider
{
    public string Id => "baidu";

    public async Task<string> TranslateAsync(string text, string sourceLanguage, string targetLanguage, TranslationPurpose purpose, EngineConfig config, CancellationToken cancellationToken)
    {
        var endpoint = ProviderHttp.Require(config.Endpoint, "接口地址");
        var appId = ProviderHttp.Require(config.AppId, "百度翻译 APP ID");
        var secret = ProviderHttp.Require(config.ApiKey, "百度翻译密钥");
        var salt = Guid.NewGuid().ToString("N")[..12];
        var signSource = appId + text + salt + secret;
        var sign = Convert.ToHexString(MD5.HashData(Encoding.UTF8.GetBytes(signSource))).ToLowerInvariant();
        var form = new Dictionary<string, string>
        {
            ["q"] = text,
            ["from"] = MapLanguage(sourceLanguage),
            ["to"] = MapTarget(targetLanguage),
            ["appid"] = appId,
            ["salt"] = salt,
            ["sign"] = sign,
        };
        var body = await ProviderHttp.SendAsync(
            "百度翻译",
            config,
            () => new HttpRequestMessage(HttpMethod.Post, endpoint) { Content = new FormUrlEncodedContent(form) },
            TimeSpan.FromSeconds(20),
            cancellationToken).ConfigureAwait(false);
        try
        {
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            if (root.TryGetProperty("error_code", out var errCode) && !string.IsNullOrWhiteSpace(errCode.ToString()))
            {
                var errMsg = root.TryGetProperty("error_msg", out var msg) ? msg.GetString() : "";
                var hint = errCode.ToString() switch
                {
                    "54001" => "签名错误，请检查 APP ID 与密钥是否配对。",
                    "54003" => "调用频率超限。",
                    "54004" => "账户余额不足。",
                    "52001" or "52002" or "52003" => "请求超时或服务不可用，请稍后再试。",
                    _ => "",
                };
                throw new ProviderException($"百度翻译错误 {errCode}：{errMsg} {hint}".Trim());
            }

            if (!root.TryGetProperty("trans_result", out var results) || results.ValueKind != JsonValueKind.Array) throw new ProviderException("百度翻译没有返回译文。");
            var lines = results.EnumerateArray().Select(x => x.TryGetProperty("dst", out var dst) ? dst.GetString() ?? "" : "").Where(x => x.Length > 0);
            var result = Prompting.Clean(string.Join("\n", lines));
            if (string.IsNullOrWhiteSpace(result)) throw new ProviderException("百度翻译返回了空译文。");
            return result;
        }
        catch (ProviderException) { throw; }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            throw new ProviderException("百度翻译返回的数据格式无法识别。", null, ex);
        }
    }

    private static string MapLanguage(string code) => code.ToLowerInvariant() switch
    {
        "auto" => "auto",
        "zh-cn" or "zh-hans" or "zh" => "zh",
        "zh-tw" or "zh-hant" => "cht",
        "en" => "en",
        "ja" => "jp",
        "ko" => "kor",
        "fr" => "fra",
        "de" => "de",
        "es" => "spa",
        "ru" => "ru",
        "pt" => "pt",
        "it" => "it",
        _ => code,
    };

    private static string MapTarget(string code) => code.Equals("zh-TW", StringComparison.OrdinalIgnoreCase) ? "cht" : MapLanguage(code);
}

public sealed class DeepLTranslationProvider : ITranslationProvider
{
    public string Id => "deepl";

    public async Task<string> TranslateAsync(string text, string sourceLanguage, string targetLanguage, TranslationPurpose purpose, EngineConfig config, CancellationToken cancellationToken)
    {
        var endpoint = ProviderHttp.Require(config.Endpoint, "接口地址");
        var key = ProviderHttp.Require(config.ApiKey, "DeepL Auth Key");
        var payload = new Dictionary<string, object?>
        {
            ["text"] = new[] { text },
            ["target_lang"] = MapTarget(targetLanguage),
        };
        if (!string.Equals(sourceLanguage, "auto", StringComparison.OrdinalIgnoreCase)) payload["source_lang"] = MapSource(sourceLanguage);
        var body = await ProviderHttp.SendAsync(
            "DeepL",
            config,
            () =>
            {
                var request = new HttpRequestMessage(HttpMethod.Post, endpoint)
                {
                    Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json"),
                };
                request.Headers.Authorization = new AuthenticationHeaderValue("DeepL-Auth-Key", key);
                return request;
            },
            TimeSpan.FromSeconds(20),
            cancellationToken).ConfigureAwait(false);
        try
        {
            using var doc = JsonDocument.Parse(body);
            var result = Prompting.Clean(doc.RootElement.GetProperty("translations")[0].GetProperty("text").GetString());
            if (string.IsNullOrWhiteSpace(result)) throw new ProviderException("DeepL 返回了空译文。");
            return result;
        }
        catch (ProviderException) { throw; }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException)
        {
            throw new ProviderException("DeepL 返回的数据格式无法识别。", null, ex);
        }
    }

    private static string MapSource(string code) => code.ToLowerInvariant() switch
    {
        "zh-cn" or "zh-hans" or "zh" => "ZH",
        "zh-tw" or "zh-hant" => "ZH",
        "en" => "EN",
        "ja" => "JA",
        "ko" => "KO",
        "fr" => "FR",
        "de" => "DE",
        "es" => "ES",
        "ru" => "RU",
        "pt" => "PT",
        "it" => "IT",
        _ => code.ToUpperInvariant(),
    };

    private static string MapTarget(string code) => code.ToLowerInvariant() switch
    {
        "zh-cn" or "zh-hans" or "zh" => "ZH-HANS",
        "zh-tw" or "zh-hant" => "ZH-HANT",
        "en" => "EN-US",
        "ja" => "JA",
        "ko" => "KO",
        "fr" => "FR",
        "de" => "DE",
        "es" => "ES",
        "ru" => "RU",
        "pt" => "PT-BR",
        "it" => "IT",
        _ => code.ToUpperInvariant(),
    };
}

public sealed class LibreTranslateProvider : ITranslationProvider
{
    public string Id => "libretranslate";

    public async Task<string> TranslateAsync(string text, string sourceLanguage, string targetLanguage, TranslationPurpose purpose, EngineConfig config, CancellationToken cancellationToken)
    {
        var endpoint = ProviderHttp.Require(config.Endpoint, "接口地址");
        var payload = new Dictionary<string, object?>
        {
            ["q"] = text,
            ["source"] = Languages2.IsoOrAuto(sourceLanguage),
            ["target"] = Languages2.Iso(targetLanguage),
            ["format"] = "text",
        };
        if (!string.IsNullOrWhiteSpace(config.ApiKey)) payload["api_key"] = config.ApiKey;
        var body = await ProviderHttp.SendAsync(
            "LibreTranslate",
            config,
            () => new HttpRequestMessage(HttpMethod.Post, endpoint)
            {
                Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json"),
            },
            TimeSpan.FromSeconds(20),
            cancellationToken).ConfigureAwait(false);
        try
        {
            using var doc = JsonDocument.Parse(body);
            var result = Prompting.Clean(doc.RootElement.GetProperty("translatedText").GetString());
            if (string.IsNullOrWhiteSpace(result)) throw new ProviderException("LibreTranslate 返回了空译文。");
            return result;
        }
        catch (ProviderException) { throw; }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            throw new ProviderException("LibreTranslate 返回的数据格式无法识别。", null, ex);
        }
    }
}

/// <summary>
/// Advanced adapter for JSON HTTP APIs. The body template accepts {{text_json}}, {{source_json}},
/// {{target_json}} (full JSON strings) or {{text}}, {{source}}, {{target}} (escaped inner text).
/// HeadersJson uses {{apiKey}} as a raw placeholder. ResponsePath is a dot/index path.
/// </summary>
public sealed class CustomHttpTranslationProvider : ITranslationProvider
{
    public string Id => "custom-http";

    public async Task<string> TranslateAsync(string text, string sourceLanguage, string targetLanguage, TranslationPurpose purpose, EngineConfig config, CancellationToken cancellationToken)
    {
        var endpoint = ProviderHttp.Require(config.Endpoint, "接口地址");
        var template = string.IsNullOrWhiteSpace(config.RequestTemplate)
            ? """{"q": {{text_json}}, "source": {{source_json}}, "target": {{target_json}}}"""
            : config.RequestTemplate;
        var bodyTemplate = ApplyPlaceholders(template, text, sourceLanguage, targetLanguage, config.ApiKey, jsonContext: true);
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (!string.IsNullOrWhiteSpace(config.HeadersJson))
        {
            try
            {
                using var headersDoc = JsonDocument.Parse(config.HeadersJson);
                if (headersDoc.RootElement.ValueKind != JsonValueKind.Object) throw new JsonException("headers must be an object");
                foreach (var prop in headersDoc.RootElement.EnumerateObject())
                {
                    var value = prop.Value.ValueKind == JsonValueKind.String ? prop.Value.GetString() ?? "" : prop.Value.GetRawText();
                    var replaced = ApplyPlaceholders(value, text, sourceLanguage, targetLanguage, config.ApiKey, jsonContext: false);
                    if (replaced.Length > 0) headers[prop.Name] = replaced;
                }
            }
            catch (JsonException ex)
            {
                throw new ProviderException("自定义请求头不是有效的 JSON 对象。", null, ex);
            }
        }

        var raw = await ProviderHttp.SendAsync(
            "自定义 HTTP 接口",
            config,
            () =>
            {
                var request = new HttpRequestMessage(HttpMethod.Post, endpoint)
                {
                    Content = new StringContent(bodyTemplate, Encoding.UTF8, "application/json"),
                };
                foreach (var header in headers)
                {
                    if (header.Key.Equals("Content-Type", StringComparison.OrdinalIgnoreCase))
                    {
                        request.Content.Headers.ContentType = MediaTypeHeaderValue.Parse(header.Value);
                    }
                    else if (!request.Headers.TryAddWithoutValidation(header.Key, header.Value))
                    {
                        request.Content.Headers.TryAddWithoutValidation(header.Key, header.Value);
                    }
                }

                return request;
            },
            TimeSpan.FromSeconds(30),
            cancellationToken).ConfigureAwait(false);

        try
        {
            JsonDocument? doc = null;
            try { doc = JsonDocument.Parse(raw); } catch (JsonException) { }
            string? translated;
            if (doc is null)
            {
                if (!string.IsNullOrWhiteSpace(config.ResponsePath)) throw new ProviderException("自定义接口返回的不是 JSON，但已设置返回路径。");
                translated = raw;
            }
            else
            {
                using (doc)
                {
                    var path = string.IsNullOrWhiteSpace(config.ResponsePath) ? (doc.RootElement.ValueKind == JsonValueKind.String ? "" : "translation") : config.ResponsePath.Trim();
                    if (!ProviderHttp.TrySelect(doc.RootElement, path, out var value)) throw new ProviderException($"在响应中找不到返回路径“{path}”。");
                    translated = value.ValueKind == JsonValueKind.String ? value.GetString() : value.GetRawText();
                }
            }

            var cleaned = Prompting.Clean(translated);
            if (string.IsNullOrWhiteSpace(cleaned)) throw new ProviderException("自定义接口返回了空译文。");
            return cleaned;
        }
        catch (ProviderException) { throw; }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            throw new ProviderException("自定义接口返回的数据无法解析。", null, ex);
        }
    }

    internal static string ApplyPlaceholders(string template, string text, string source, string target, string apiKey, bool jsonContext)
    {
        var textJson = JsonSerializer.Serialize(text);
        var sourceJson = JsonSerializer.Serialize(source);
        var targetJson = JsonSerializer.Serialize(target);
        var apiKeyJson = JsonSerializer.Serialize(apiKey);
        var textInner = textJson[1..^1];
        var sourceInner = sourceJson[1..^1];
        var targetInner = targetJson[1..^1];
        var apiKeyInner = apiKeyJson[1..^1];
        var result = template
            .Replace("{{text_json}}", textJson, StringComparison.Ordinal)
            .Replace("{{text}}", jsonContext ? textInner : text, StringComparison.Ordinal)
            .Replace("{{source_json}}", sourceJson, StringComparison.Ordinal)
            .Replace("{{source}}", jsonContext ? sourceInner : source, StringComparison.Ordinal)
            .Replace("{{target_json}}", targetJson, StringComparison.Ordinal)
            .Replace("{{target}}", jsonContext ? targetInner : target, StringComparison.Ordinal)
            .Replace("{{apiKey_json}}", apiKeyJson, StringComparison.Ordinal)
            .Replace("{{apiKey}}", jsonContext ? apiKeyInner : apiKey, StringComparison.Ordinal);
        return result;
    }
}

internal static class Languages2
{
    public static string Iso(string code) => Yuyi.Core.Models.Languages.Iso6391(code);

    public static string IsoOrAuto(string code) => code.Equals("auto", StringComparison.OrdinalIgnoreCase) ? "auto" : Iso(code);
}
