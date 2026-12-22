using System.Text;
using System.Text.Json;
using Yuyi.Core.Logging;
using Yuyi.Core.Settings;

namespace Yuyi.Core.Providers;

/// <summary>Runs llama-server with a local Qwen3 GGUF for fully offline text translation.</summary>
public sealed class LocalLlamaTranslationProvider : ITranslationProvider, IContextualTranslationProvider, IDisposable
{
    private readonly string _modelPath;
    private readonly SemaphoreSlim _startGate = new(1, 1);
    private readonly SemaphoreSlim _requestGate = new(1, 1);
    private const long MemoryLimitBytes = 6L * 1024 * 1024 * 1024;
    private const long MinimumAvailableBytes = 1L * 1024 * 1024 * 1024;
    private readonly HttpClient _http = new() { Timeout = Timeout.InfiniteTimeSpan };
    private LocalServerProcess? _server;
    private int _disposed;
    private string? _startupFailure;

    public LocalLlamaTranslationProvider(string modelPath) => _modelPath = modelPath;

    public string Id => "local-llm";

    public void ResetFailure() => _startupFailure = null;

    public async Task ValidateModelAsync(CancellationToken cancellationToken = default)
    {
        var integrity = await LocalModelIntegrity.ValidateAsync(_modelPath, cancellationToken).ConfigureAwait(false);
        if (!integrity.IsValid) throw new ProviderException(integrity.Message);
    }

    public Task<string> TranslateAsync(string text, string sourceLanguage, string targetLanguage, TranslationPurpose purpose, EngineConfig config, CancellationToken cancellationToken) =>
        TranslateCoreAsync(text, sourceLanguage, targetLanguage, purpose, config, null, null, cancellationToken);

    public Task<string> TranslateWithContextAsync(string text, string sourceLanguage, string targetLanguage, TranslationPurpose purpose, EngineConfig config, IReadOnlyList<TranslationContextPair>? context, IReadOnlyList<GlossaryTerm>? glossary, CancellationToken cancellationToken) =>
        TranslateCoreAsync(text, sourceLanguage, targetLanguage, purpose, config, context, glossary, cancellationToken);

    private async Task<string> TranslateCoreAsync(string text, string sourceLanguage, string targetLanguage, TranslationPurpose purpose, EngineConfig config, IReadOnlyList<TranslationContextPair>? context, IReadOnlyList<GlossaryTerm>? glossary, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed != 0, this);
        await _requestGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var server = await EnsureServerAsync(cancellationToken).ConfigureAwait(false);
            var systemPrompt = Prompting.AppendGlossary(Prompting.BuildSystemPrompt(purpose, sourceLanguage, targetLanguage), glossary);
            var messages = new List<object>
            {
                new Dictionary<string, string> { ["role"] = "system", ["content"] = systemPrompt + "\n/no_think" },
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
                ["model"] = "local-translation",
                ["messages"] = messages,
                ["temperature"] = purpose == TranslationPurpose.Subtitle ? 0.1 : 0.3,
                ["max_tokens"] = purpose == TranslationPurpose.Subtitle ? 256 : 220,
                ["stream"] = false,
                ["chat_template_kwargs"] = new Dictionary<string, object?> { ["enable_thinking"] = false },
            };

            var payloadJson = JsonSerializer.Serialize(payload);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(165));
            var body = "";
            try
            {
                while (true)
                {
                    using var request = new HttpRequestMessage(HttpMethod.Post, $"http://127.0.0.1:{server.Port}/v1/chat/completions")
                    {
                        Content = new StringContent(payloadJson, Encoding.UTF8, "application/json"),
                    };
                    using var response = await _http.SendAsync(request, timeout.Token).ConfigureAwait(false);
                    body = await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
                    if (response.IsSuccessStatusCode) break;
                    if ((int)response.StatusCode == 503 && body.Contains("Loading model", StringComparison.OrdinalIgnoreCase))
                    {
                        // Some llama.cpp builds report health as OK before the weights are ready.
                        await Task.Delay(300, timeout.Token).ConfigureAwait(false);
                        continue;
                    }

                    throw new ProviderException($"本地翻译服务返回 HTTP {(int)response.StatusCode}：{Shorten(body)}");
                }
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                throw new ProviderException("本地翻译超时。可以先换更小的模型，或关闭占用内存/CPU 的其他程序。");
            }
            catch (HttpRequestException ex)
            {
                var limit = server.ResourceLimitReason;
                if (limit is not null)
                {
                    _startupFailure = limit;
                    throw new ProviderException(limit, null, ex);
                }
                throw new ProviderException("无法连接本地翻译服务：" + ex.Message, null, ex);
            }

            try
            {
                using var doc = JsonDocument.Parse(body);
                var content = doc.RootElement.GetProperty("choices")[0].GetProperty("message").GetProperty("content").GetString();
                var cleaned = Prompting.Clean(content);
                if (string.IsNullOrWhiteSpace(cleaned))
                {
                    throw new ProviderException("本地翻译模型没有返回译文。可以重试一次或换用在线引擎。");
                }

                return cleaned;
            }
            catch (ProviderException) { throw; }
            catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException or IndexOutOfRangeException)
            {
                throw new ProviderException("本地翻译服务返回的数据格式无法识别。", null, ex);
            }
        }
        finally
        {
            _requestGate.Release();
        }
    }

    private async Task<LocalServerProcess> EnsureServerAsync(CancellationToken cancellationToken)
    {
        var existing = _server;
        if (existing is not null && !existing.Process.HasExited) return existing;
        await _startGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_server is not null && !_server.Process.HasExited) return _server;
            _server?.Dispose();
            _server = null;
            if (!string.IsNullOrWhiteSpace(_startupFailure)) throw new ProviderException(_startupFailure);
            if (!LocalEngineLocator.IsLlamaRuntimeInstalled)
            {
                throw new ProviderException("还没有安装离线翻译运行库。请到“离线组件”里下载。");
            }

            if (!File.Exists(_modelPath))
            {
                throw new ProviderException("没有找到离线翻译模型文件。请到“离线组件”里重新安装。");
            }

            try
            {
                var integrity = await LocalModelIntegrity.ValidateAsync(_modelPath, cancellationToken).ConfigureAwait(false);
                if (!integrity.IsValid) throw new ProviderException(integrity.Message);
                long modelBytes = 0;
                try { modelBytes = new FileInfo(_modelPath).Length; } catch { }
                var requiredMemory = Math.Min(MemoryLimitBytes, Math.Max(MinimumAvailableBytes, modelBytes + MinimumAvailableBytes));
                LocalServerProcess.EnsureEnoughAvailableMemory(requiredMemory, "本地 Qwen 翻译");

                var port = LocalServerProcess.GetFreeLoopbackPort();
                var threads = Math.Clamp(Environment.ProcessorCount / 2, 2, 8);
                // Keep the model argument ASCII: llama.cpp on Windows can crash on a
                // non-ASCII absolute model path such as "Desktop\语译-...".
                var modelDirectory = Path.GetDirectoryName(Path.GetFullPath(_modelPath))!;
                var modelFileName = Path.GetFileName(_modelPath);
                var args = new List<string>
                {
                    "-m", modelFileName,
                    "--host", "127.0.0.1",
                    "--port", port.ToString(),
                    "-c", "2048",
                    "-t", threads.ToString(),
                    "--parallel", "1",
                    "--alias", "local-translation",
                };
                AppLog.Info($"starting local llama server model={Path.GetFileName(_modelPath)} threads={threads}");
                var server = await LocalServerProcess.StartAsync(
                    "本地 Qwen 翻译",
                    LocalEngineLocator.LlamaServerExe,
                    modelDirectory,
                    args,
                    port,
                    TimeSpan.FromSeconds(120),
                    MemoryLimitBytes,
                    cancellationToken).ConfigureAwait(false);
                try
                {
                    await WaitUntilReadyAsync(server, cancellationToken).ConfigureAwait(false);
                    _server = server;
                    return server;
                }
                catch
                {
                    server.Dispose();
                    throw;
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _server?.Dispose();
                _server = null;
                _startupFailure = ex.Message;
                throw;
            }
        }
        finally
        {
            _startGate.Release();
        }
    }

    /// <summary>llama-server opens its port before the GGUF finishes loading; /health reports when it is usable.</summary>
    private static async Task WaitUntilReadyAsync(LocalServerProcess server, CancellationToken cancellationToken)
    {
        using var probe = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(150);
        while (DateTime.UtcNow < deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (server.Process.HasExited)
            {
                var limit = server.ResourceLimitReason;
                if (!string.IsNullOrWhiteSpace(limit)) throw new ProviderException(limit);
                throw new ProviderException("本地 Qwen 翻译服务在加载模型时退出，可能是内存不足。请尝试较小的 1.7B 模型。");
            }

            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeout.CancelAfter(TimeSpan.FromSeconds(3));
                using var response = await probe.GetAsync($"http://127.0.0.1:{server.Port}/health", timeout.Token).ConfigureAwait(false);
                if (response.IsSuccessStatusCode) return;
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                // Still loading; keep polling.
            }
            catch (HttpRequestException)
            {
                // Still starting; keep polling.
            }

            await Task.Delay(300, cancellationToken).ConfigureAwait(false);
        }

        throw new ProviderException("本地 Qwen 翻译模型加载超时。可以关闭其他占用内存的程序后再试。");
    }

    private static string Shorten(string value)
    {
        var oneLine = (value ?? "").Replace("\r", " ").Replace("\n", " ").Trim();
        return oneLine.Length <= 400 ? oneLine : oneLine[..400] + "…";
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
