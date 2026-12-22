using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Yuyi.Core.Models;
using Yuyi.Core.Settings;

namespace Yuyi.Core.Providers;

public sealed class DeepSeekAsrProvider : ITranscriptionProvider
{
    public string Id => "deepseek-asr";

    public async Task<string> TranscribeAsync(byte[] wavBytes, string language, EngineConfig config, CancellationToken cancellationToken)
    {
        var endpoint = ProviderHttp.Require(config.Endpoint, "接口地址");
        var key = ProviderHttp.Require(config.ApiKey, "DeepSeek API Key");
        var body = await ProviderHttp.SendAsync(
            "DeepSeek 语音识别",
            config,
            () =>
            {
                var request = new HttpRequestMessage(HttpMethod.Post, endpoint);
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
                var form = new MultipartFormDataContent();
                form.Add(new ByteArrayContent(wavBytes), "file", "speech.wav");
                request.Content = form;
                return request;
            },
            TimeSpan.FromSeconds(75),
            cancellationToken).ConfigureAwait(false);
        return ParseTextResponse("DeepSeek 语音识别", body);
    }

    private static string ParseTextResponse(string provider, string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (!doc.RootElement.TryGetProperty("text", out var text) || text.ValueKind != JsonValueKind.String) throw new ProviderException($"{provider}没有返回 text 字段。");
            return (text.GetString() ?? "").Trim();
        }
        catch (ProviderException) { throw; }
        catch (JsonException ex)
        {
            throw new ProviderException($"{provider}返回的数据格式无法识别。", null, ex);
        }
    }
}

public sealed class OpenAiCompatibleAsrProvider : ITranscriptionProvider
{
    public string Id => "openai-asr";

    public async Task<string> TranscribeAsync(byte[] wavBytes, string language, EngineConfig config, CancellationToken cancellationToken)
    {
        var endpoint = ProviderHttp.Require(config.Endpoint, "接口地址");
        var model = ProviderHttp.Require(config.Model, "模型名称");
        var body = await ProviderHttp.SendAsync(
            "自定义 / OpenAI 兼容语音识别",
            config,
            () =>
            {
                var request = new HttpRequestMessage(HttpMethod.Post, endpoint);
                ProviderHttp.AddBearer(request, config.ApiKey);
                var form = new MultipartFormDataContent();
                var fileContent = new ByteArrayContent(wavBytes);
                fileContent.Headers.ContentType = new MediaTypeHeaderValue("audio/wav");
                form.Add(fileContent, "file", "speech.wav");
                form.Add(new StringContent(model, Encoding.UTF8), "model");
                form.Add(new StringContent("json", Encoding.UTF8), "response_format");
                if (!string.IsNullOrWhiteSpace(language) && !language.Equals("auto", StringComparison.OrdinalIgnoreCase))
                {
                    form.Add(new StringContent(Languages.Iso6391(language), Encoding.UTF8), "language");
                }

                request.Content = form;
                return request;
            },
            TimeSpan.FromSeconds(90),
            cancellationToken).ConfigureAwait(false);
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (!doc.RootElement.TryGetProperty("text", out var text) || text.ValueKind != JsonValueKind.String)
            {
                throw new ProviderException("自定义 / OpenAI 兼容语音识别没有返回 text 字段。");
            }

            return (text.GetString() ?? "").Trim();
        }
        catch (ProviderException) { throw; }
        catch (JsonException ex)
        {
            throw new ProviderException("自定义 / OpenAI 兼容语音识别返回的数据格式无法识别。", null, ex);
        }
    }
}
