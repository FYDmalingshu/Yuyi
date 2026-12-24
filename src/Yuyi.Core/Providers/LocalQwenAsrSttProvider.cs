using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using Yuyi.Core.Logging;
using Yuyi.Core.Models;
using Yuyi.Core.Settings;

namespace Yuyi.Core.Providers;

/// <summary>
/// Experimental offline Qwen3-ASR engine. It runs a local Python helper with a
/// user-provided runtime and model directory. The helper keeps the model loaded
/// and exposes a small loopback HTTP endpoint for one WAV segment at a time.
/// </summary>
public sealed class LocalQwenAsrSttProvider : ITranscriptionProvider, IPrioritizedTranscriptionProvider, IDisposable
{
    private readonly string _runtimeDirectory;
    private readonly string _modelDirectory;
    private readonly SemaphoreSlim _startGate = new(1, 1);
    private readonly PriorityGate _requestGate = new();
    private readonly HttpClient _http = CreateHttpClient();
    private LocalServerProcess? _server;
    private string? _startupFailure;
    private int _disposed;

    public LocalQwenAsrSttProvider(string runtimeDirectory, string modelDirectory)
    {
        _runtimeDirectory = (runtimeDirectory ?? "").Trim();
        _modelDirectory = (modelDirectory ?? "").Trim();
    }

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient(new HttpClientHandler { UseProxy = false }) { Timeout = Timeout.InfiniteTimeSpan };
        // The stdlib HTTP server used by the helper does not implement Expect: 100-continue.
        client.DefaultRequestHeaders.ExpectContinue = false;
        return client;
    }

    public string Id => "local-qwen3-asr";

    public void ResetFailure() => _startupFailure = null;

    public static bool IsRuntimeDirectoryValid(string? path)
    {
        try
        {
            var root = (path ?? "").Trim();
            return root.Length > 0 &&
                   File.Exists(Path.Combine(root, "python.exe")) &&
                   Directory.Exists(Path.Combine(root, "Lib", "site-packages", "qwen_asr_gguf"));
        }
        catch { return false; }
    }

    public static bool IsModelDirectoryValid(string? path)
    {
        try
        {
            var root = (path ?? "").Trim();
            return root.Length > 0 &&
                   Directory.Exists(root) &&
                   File.Exists(Path.Combine(root, "qwen3_asr_encoder_frontend.int4.onnx")) &&
                   File.Exists(Path.Combine(root, "qwen3_asr_encoder_backend.int4.onnx")) &&
                   File.Exists(Path.Combine(root, "qwen3_asr_llm.q4_k.gguf"));
        }
        catch { return false; }
    }

    public Task<string> TranscribeAsync(byte[] wavBytes, string language, EngineConfig config, CancellationToken cancellationToken) =>
        TranscribeAsync(wavBytes, language, config, cancellationToken, TranscriptionPriority.Normal);

    public async Task<string> TranscribeAsync(byte[] wavBytes, string language, EngineConfig config, CancellationToken cancellationToken, TranscriptionPriority priority)
    {
        ObjectDisposedException.ThrowIf(_disposed != 0, this);
        using var lease = await _requestGate.AcquireAsync(priority == TranscriptionPriority.High, cancellationToken).ConfigureAwait(false);
        var server = await EnsureServerAsync(cancellationToken).ConfigureAwait(false);
        using var content = new ByteArrayContent(wavBytes);
        content.Headers.ContentType = new MediaTypeHeaderValue("audio/wav");
        var languageCode = string.IsNullOrWhiteSpace(language) ? "auto" : language.Trim();
        var url = $"http://127.0.0.1:{server.Port}/transcribe?language={Uri.EscapeDataString(languageCode)}";
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(180));
        string body;
        try
        {
            using var response = await _http.PostAsync(url, content, timeout.Token).ConfigureAwait(false);
            body = await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                throw new ProviderException($"Qwen3-ASR 本地服务返回 HTTP {(int)response.StatusCode}：{Shorten(body)}");
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            var tail = string.IsNullOrWhiteSpace(server.Tail) ? "" : "\n" + server.Tail;
            throw new ProviderException("Qwen3-ASR 本地识别超时。可以先关闭占用 CPU/内存的其他程序，或改用更小的模型。" + tail);
        }
        catch (HttpRequestException ex)
        {
            var limit = server.ResourceLimitReason;
            if (limit is not null)
            {
                _startupFailure = limit;
                throw new ProviderException(limit, null, ex);
            }
            throw new ProviderException("无法连接 Qwen3-ASR 本地服务：" + ex.Message, null, ex);
        }

        try
        {
            using var doc = JsonDocument.Parse(body);
            if (!doc.RootElement.TryGetProperty("text", out var textElement))
            {
                throw new ProviderException("Qwen3-ASR 本地服务没有返回 text 字段。");
            }
            return (textElement.GetString() ?? "").Trim();
        }
        catch (JsonException ex)
        {
            throw new ProviderException("Qwen3-ASR 本地服务返回了无法解析的结果。", null, ex);
        }
    }

    private async Task<LocalServerProcess> EnsureServerAsync(CancellationToken cancellationToken)
    {
        if (_server is not null) return _server;
        await _startGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_server is not null) return _server;
            if (!string.IsNullOrWhiteSpace(_startupFailure))
            {
                throw new ProviderException(_startupFailure);
            }

            var pythonExe = Path.Combine(_runtimeDirectory, "python.exe");
            if (!IsRuntimeDirectoryValid(_runtimeDirectory))
            {
                throw new ProviderException("Qwen3-ASR 运行目录无效。请选择包含 python.exe 和 qwen_asr_gguf 包（Lib\\site-packages\\qwen_asr_gguf）的目录。");
            }
            if (!IsModelDirectoryValid(_modelDirectory))
            {
                throw new ProviderException("Qwen3-ASR-GGUF 模型目录无效。请选择包含编码器 ONNX 文件和 qwen3_asr_llm.q4_k.gguf 的模型文件夹。");
            }

            var helper = Path.Combine(AppContext.BaseDirectory, "qwen3-asr-helper.py");
            if (!File.Exists(helper))
            {
                throw new ProviderException("缺少 Qwen3-ASR 本地辅助脚本：" + helper);
            }

            var port = LocalServerProcess.GetFreeLoopbackPort();
            LocalServerProcess.EnsureEnoughAvailableMemory(2L * 1024 * 1024 * 1024, "Qwen3-ASR 离线识别");
            try
            {
                _server = await LocalServerProcess.StartAsync(
                    "Qwen3-ASR 离线识别",
                    pythonExe,
                    _runtimeDirectory,
                    new[]
                    {
                        helper,
                        "--model", _modelDirectory,
                        "--port", port.ToString(),
                        "--language", "English",
                    },
                    port,
                    TimeSpan.FromMinutes(3),
                    16L * 1024 * 1024 * 1024,
                    cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _startupFailure = "Qwen3-ASR 启动失败：" + ex.Message + "\n" + (ex.InnerException?.Message ?? "");
                throw new ProviderException(_startupFailure, null, ex);
            }
            AppLog.Info($"qwen3-asr local helper started port={port} model={_modelDirectory}");
            return _server;
        }
        finally
        {
            _startGate.Release();
        }
    }

    private static string Shorten(string value)
    {
        var line = (value ?? "").Replace("\r", " ").Replace("\n", " ").Trim();
        return line.Length <= 400 ? line : line[..400] + "…";
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _server?.Dispose();
        _server = null;
        _http.Dispose();
        _startGate.Dispose();
        _requestGate.Dispose();
    }
}
