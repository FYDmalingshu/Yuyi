using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Web;
using Yuyi.Core.Audio;
using Yuyi.Core.Providers;
using Yuyi.Core.Settings;

namespace Yuyi.Tests;

public sealed class ProviderAdapterTests
{
    private static Dictionary<string, string> ParseForm(string body)
    {
        return body.Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Select(part => part.Split('=', 2))
            .ToDictionary(pair => HttpUtility.UrlDecode(pair[0]), pair => pair.Length > 1 ? HttpUtility.UrlDecode(pair[1].Replace('+', ' ')) : "");
    }

    [Fact]
    public async Task DeepSeekChat_DisablesThinkingAndCleansAnswer()
    {
        await using var server = new FakeHttpServer();
        server.Handler = _ => FakeHttpServer.Json(new
        {
            choices = new[] { new { message = new { content = "  \"你好，冒险者！\"  " } } },
        });
        var config = new EngineConfig { Endpoint = server.Url + "/chat/completions", ApiKey = "sk-test-chat", Model = "deepseek-flash" };
        var provider = new OpenAiCompatibleTranslationProvider("deepseek-chat", isDeepSeek: true);
        var result = await provider.TranslateAsync("Hello, adventurer!", "en", "zh-CN", TranslationPurpose.Subtitle, config, CancellationToken.None);
        Assert.Equal("你好，冒险者！", result);
        var request = Assert.Single(server.Requests);
        Assert.Equal("/chat/completions", request.PathOnly);
        Assert.Equal("Bearer sk-test-chat", request.Headers["Authorization"]);
        Assert.Contains("application/json", request.Headers["Content-Type"]);
        using var doc = JsonDocument.Parse(request.BodyText);
        var root = doc.RootElement;
        Assert.Equal("deepseek-flash", root.GetProperty("model").GetString());
        Assert.False(root.GetProperty("stream").GetBoolean());
        Assert.Equal("disabled", root.GetProperty("thinking").GetProperty("type").GetString());
        Assert.False(root.TryGetProperty("temperature", out _));
        var messages = root.GetProperty("messages");
        Assert.Equal("system", messages[0].GetProperty("role").GetString());
        Assert.Contains("subtitle", messages[0].GetProperty("content").GetString());
        Assert.Equal("Hello, adventurer!", messages[1].GetProperty("content").GetString());
    }

    [Fact]
    public async Task ContextualTranslation_SendsPreviousPairsAndFixedGlossary()
    {
        await using var server = new FakeHttpServer();
        server.Handler = _ => FakeHttpServer.Json(new
        {
            choices = new[] { new { message = new { content = "击杀曼蒂斯。" } } },
        });
        var config = new EngineConfig { Endpoint = server.Url + "/chat/completions", ApiKey = "sk-test-chat", Model = "deepseek-flash" };
        var provider = new OpenAiCompatibleTranslationProvider("deepseek-chat", isDeepSeek: true);
        var context = new[] { new TranslationContextPair("First line.", "第一句。") };
        var glossary = new[] { new GlossaryTerm { Source = "Mantis", Target = "曼蒂斯" } };
        var result = await provider.TranslateWithContextAsync("Kill Mantis.", "en", "zh-CN", TranslationPurpose.Subtitle, config, context, glossary, CancellationToken.None);
        Assert.Equal("击杀曼蒂斯。", result);
        var request = Assert.Single(server.Requests);
        using var doc = JsonDocument.Parse(request.BodyText);
        var messages = doc.RootElement.GetProperty("messages");
        Assert.Equal(4, messages.GetArrayLength());
        Assert.Contains("Mantis => 曼蒂斯", messages[0].GetProperty("content").GetString());
        Assert.Equal("user", messages[1].GetProperty("role").GetString());
        Assert.Equal("First line.", messages[1].GetProperty("content").GetString());
        Assert.Equal("assistant", messages[2].GetProperty("role").GetString());
        Assert.Equal("第一句。", messages[2].GetProperty("content").GetString());
        Assert.Equal("Kill Mantis.", messages[3].GetProperty("content").GetString());
    }

    [Fact]
    public async Task DeepSeekChat_ReportsHttpErrorWithoutLeakingKey()
    {
        await using var server = new FakeHttpServer();
        server.Handler = _ => FakeHttpServer.Json(401, new { error = new { message = "Incorrect API key provided" } });
        var config = new EngineConfig { Endpoint = server.Url + "/chat/completions", ApiKey = "sk-very-secret-key", Model = "deepseek-flash" };
        var provider = new OpenAiCompatibleTranslationProvider("deepseek-chat", isDeepSeek: true);
        var ex = await Assert.ThrowsAsync<ProviderException>(() => provider.TranslateAsync("Hi", "en", "zh-CN", TranslationPurpose.Subtitle, config, CancellationToken.None));
        Assert.Equal(401, ex.StatusCode);
        Assert.Contains("Incorrect API key provided", ex.Message);
        Assert.Contains("检查 API Key", ex.Message);
        Assert.DoesNotContain("sk-very-secret-key", ex.Message);
    }

    [Fact]
    public async Task OpenAiAsr_SendsMultipartAndParsesText()
    {
        await using var server = new FakeHttpServer();
        server.Handler = _ => FakeHttpServer.Json(new { text = "  hello world  " });
        var config = new EngineConfig { Endpoint = server.Url + "/audio/transcriptions", ApiKey = "asr-key", Model = "whisper-1" };
        var wav = AudioMath.BuildWav(new byte[3200]);
        var provider = new OpenAiCompatibleAsrProvider();
        var result = await provider.TranscribeAsync(wav, "en", config, CancellationToken.None);
        Assert.Equal("hello world", result);
        var request = Assert.Single(server.Requests);
        Assert.Equal("/audio/transcriptions", request.PathOnly);
        Assert.Equal("Bearer asr-key", request.Headers["Authorization"]);
        Assert.Contains("multipart/form-data", request.Headers["Content-Type"]);
        Assert.Contains("name=file", request.BodyText);
        Assert.Contains("filename=speech.wav", request.BodyText);
        Assert.Contains("name=model", request.BodyText);
        Assert.Contains("whisper-1", request.BodyText);
        Assert.Contains("name=language", request.BodyText);
        Assert.Contains("response_format", request.BodyText);
    }

    [Fact]
    public async Task DeepSeekAsr_UsesToolsPathAndReturnsText()
    {
        await using var server = new FakeHttpServer();
        server.Handler = _ => FakeHttpServer.Json(new { text = "上海今天天气怎么样？", duration_ms = 3200 });
        var config = new EngineConfig { Endpoint = server.Url + "/v1/tools/asr", ApiKey = "deepseek-asr-key" };
        var provider = new DeepSeekAsrProvider();
        var result = await provider.TranscribeAsync(AudioMath.BuildWav(new byte[3200]), "zh-CN", config, CancellationToken.None);
        Assert.Equal("上海今天天气怎么样？", result);
        var request = Assert.Single(server.Requests);
        Assert.Equal("/v1/tools/asr", request.PathOnly);
        Assert.Equal("Bearer deepseek-asr-key", request.Headers["Authorization"]);
        Assert.Contains("name=file", request.BodyText);
    }

    [Fact]
    public async Task GoogleCloud_DecodesHtmlEntitiesAndSendsSourceTarget()
    {
        await using var server = new FakeHttpServer();
        server.Handler = _ => FakeHttpServer.Json(new { data = new { translations = new[] { new { translatedText = "你好 &amp; 欢迎回来" } } } });
        var config = new EngineConfig { Endpoint = server.Url + "/language/translate/v2", ApiKey = "g-cloud-key" };
        var provider = new GoogleCloudTranslationProvider();
        var result = await provider.TranslateAsync("Hello & welcome back", "en", "zh-CN", TranslationPurpose.Subtitle, config, CancellationToken.None);
        Assert.Equal("你好 & 欢迎回来", result);
        var request = Assert.Single(server.Requests);
        Assert.Equal("/language/translate/v2", request.PathOnly);
        Assert.Contains("key=g-cloud-key", request.Query);
        using var doc = JsonDocument.Parse(request.BodyText);
        Assert.Equal("Hello & welcome back", doc.RootElement.GetProperty("q").GetString());
        Assert.Equal("en", doc.RootElement.GetProperty("source").GetString());
        Assert.Equal("zh-CN", doc.RootElement.GetProperty("target").GetString());
        Assert.Equal("text", doc.RootElement.GetProperty("format").GetString());
    }

    [Fact]
    public async Task GoogleFree_JoinsSegmentsWithoutKey()
    {
        await using var server = new FakeHttpServer();
        server.Handler = _ => new FakeResponse(200, "[[[\"你好，世界。\",\"Hello, world.\",null,null,10]],null,\"en\"]");
        var config = new EngineConfig { Endpoint = server.Url + "/translate_a/single" };
        var provider = new GoogleFreeTranslationProvider();
        var result = await provider.TranslateAsync("Hello, world.", "en", "zh-CN", TranslationPurpose.Subtitle, config, CancellationToken.None);
        Assert.Equal("你好，世界。", result);
        var request = Assert.Single(server.Requests);
        Assert.Equal("GET", request.Method);
        Assert.Equal("/translate_a/single", request.PathOnly);
        Assert.Contains("client=gtx", request.Query);
        Assert.Contains("sl=en", request.Query);
        Assert.Contains("tl=zh-CN", request.Query);
        Assert.Contains("q=Hello%2C%20world.", request.Query);
        Assert.DoesNotContain("key=", request.Query);
    }

    [Fact]
    public async Task Baidu_SignsFormWithMd5AndJoinsLines()
    {
        await using var server = new FakeHttpServer();
        server.Handler = _ => FakeHttpServer.Json(new { trans_result = new[] { new { src = "Hello", dst = "你好" }, new { src = "world", dst = "世界" } } });
        var config = new EngineConfig { Endpoint = server.Url + "/api/trans/vip/translate", AppId = "app-123", ApiKey = "secret-456" };
        var provider = new BaiduTranslationProvider();
        var result = await provider.TranslateAsync("Hello\nworld", "en", "zh-CN", TranslationPurpose.Subtitle, config, CancellationToken.None);
        Assert.Equal("你好\n世界", result);
        var request = Assert.Single(server.Requests);
        Assert.Equal("/api/trans/vip/translate", request.PathOnly);
        Assert.Contains("application/x-www-form-urlencoded", request.Headers["Content-Type"]);
        var form = ParseForm(request.BodyText);
        Assert.Equal("Hello\nworld", form["q"]);
        Assert.Equal("app-123", form["appid"]);
        Assert.Equal("en", form["from"]);
        Assert.Equal("zh", form["to"]);
        var expected = Convert.ToHexString(MD5.HashData(Encoding.UTF8.GetBytes("app-123" + "Hello\nworld" + form["salt"] + "secret-456"))).ToLowerInvariant();
        Assert.Equal(expected, form["sign"]);
    }

    [Fact]
    public async Task CustomHttp_EscapesPlaceholdersHeadersAndReadsJsonPath()
    {
        await using var server = new FakeHttpServer();
        server.Handler = _ => FakeHttpServer.Json(new { data = new { translations = new[] { new { text = "自定义译文" } } } });
        var config = new EngineConfig
        {
            Endpoint = server.Url + "/custom",
            ApiKey = "header-secret",
            HeadersJson = "{\"Authorization\":\"Bearer {{apiKey}}\",\"X-Target\":\"{{target}}\"}",
            RequestTemplate = "{\"q\": {{text_json}}, \"src\": \"{{source}}\", \"tgt\": \"{{target}}\", \"inner\": \"{{text}}\"}",
            ResponsePath = "data.translations.0.text",
        };
        var provider = new CustomHttpTranslationProvider();
        const string original = "He said \"hi\"\nnext line";
        var result = await provider.TranslateAsync(original, "en", "zh-CN", TranslationPurpose.Subtitle, config, CancellationToken.None);
        Assert.Equal("自定义译文", result);
        var request = Assert.Single(server.Requests);
        Assert.Equal("Bearer header-secret", request.Headers["Authorization"]);
        Assert.Equal("zh-CN", request.Headers["X-Target"]);
        using var doc = JsonDocument.Parse(request.BodyText);
        Assert.Equal(original, doc.RootElement.GetProperty("q").GetString());
        Assert.Equal("en", doc.RootElement.GetProperty("src").GetString());
        Assert.Equal("zh-CN", doc.RootElement.GetProperty("tgt").GetString());
        Assert.Equal(original, doc.RootElement.GetProperty("inner").GetString());
    }

    [Fact]
    public async Task GoogleBackup_UsesClients5RouteAndParsesTranslationArray()
    {
        await using var server = new FakeHttpServer();
        server.Handler = _ => new FakeResponse(200, "[[[\"备用译文\",\"Backup text\",null,null,10]]]");
        var config = new EngineConfig { Endpoint = server.Url + "/translate_a/t" };
        var result = await new GoogleBackupFreeTranslationProvider().TranslateAsync("Backup text", "en", "zh-CN", TranslationPurpose.Subtitle, config, CancellationToken.None);
        Assert.Equal("备用译文", result);
        var request = Assert.Single(server.Requests);
        Assert.Equal("GET", request.Method);
        Assert.Equal("/translate_a/t", request.PathOnly);
        Assert.Contains("client=dict-chrome-ex", request.Query);
        Assert.Contains("sl=en", request.Query);
        Assert.Contains("tl=zh-CN", request.Query);
        Assert.Contains("q=Backup%20text", request.Query);
    }

    [Fact]
    public async Task Youdao_UsesOfficialV3Signature()
    {
        await using var server = new FakeHttpServer();
        server.Handler = _ => FakeHttpServer.Json(new { errorCode = "0", translation = new[] { "你好，世界。" } });
        var config = new EngineConfig { Endpoint = server.Url + "/api", AppId = "app-123", ApiKey = "secret-456" };
        var result = await new YoudaoTranslationProvider().TranslateAsync("Hello, world.", "en", "zh-CN", TranslationPurpose.Subtitle, config, CancellationToken.None);
        Assert.Equal("你好，世界。", result);
        var form = ParseForm(Assert.Single(server.Requests).BodyText);
        Assert.Equal("Hello, world.", form["q"]);
        Assert.Equal("en", form["from"]);
        Assert.Equal("zh-CHS", form["to"]);
        Assert.Equal("app-123", form["appKey"]);
        Assert.Equal("v3", form["signType"]);
        Assert.False(string.IsNullOrWhiteSpace(form["salt"]));
        Assert.False(string.IsNullOrWhiteSpace(form["curtime"]));
        var input = "app-123" + "Hello, world." + form["salt"] + form["curtime"] + "secret-456";
        var expected = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(input))).ToLowerInvariant();
        Assert.Equal(expected, form["sign"]);
    }

    [Fact]
    public async Task MTranServer_PostsTextFromAndToWithOptionalBearer()
    {
        await using var server = new FakeHttpServer();
        server.Handler = _ => FakeHttpServer.Json(new { result = "自建译文" });
        var config = new EngineConfig { Endpoint = server.Url + "/translate", ApiKey = "local-token" };
        var result = await new MTranServerTranslationProvider().TranslateAsync("Local text", "en", "zh-CN", TranslationPurpose.Subtitle, config, CancellationToken.None);
        Assert.Equal("自建译文", result);
        var request = Assert.Single(server.Requests);
        Assert.Equal("Bearer local-token", request.Headers["Authorization"]);
        using var doc = JsonDocument.Parse(request.BodyText);
        Assert.Equal("Local text", doc.RootElement.GetProperty("text").GetString());
        Assert.Equal("en", doc.RootElement.GetProperty("from").GetString());
        Assert.Equal("zh", doc.RootElement.GetProperty("to").GetString());
    }

    [Fact]
    public void Catalog_ExposesWarnedKeylessAndOptionalLocalEngines()
    {
        var google = EngineCatalog.GetTranslation("google-backup");
        Assert.Contains("非官方", google.RiskNote);
        Assert.False(google.NeedsApiKey);
        var youdao = EngineCatalog.GetTranslation("youdao");
        Assert.True(youdao.NeedsApiKey);
        Assert.Equal("https://openapi.youdao.com/api", EngineCatalog.CreateDefault("youdao").Endpoint);
        var ollama = EngineCatalog.GetTranslation("ollama-chat");
        Assert.False(ollama.IsLocal);
        Assert.False(ollama.NeedsApiKey);
        Assert.Equal("http://127.0.0.1:11434/v1/chat/completions", EngineCatalog.CreateDefault("ollama-chat").Endpoint);
        Assert.Equal("http://localhost:8989/translate", EngineCatalog.CreateDefault("mtranserver").Endpoint);
        Assert.Contains("mtranserver", EngineRegistry.OnlineTranslationIds);
        Assert.Contains("openrouter-chat", EngineRegistry.OnlineTranslationIds);
    }
}
