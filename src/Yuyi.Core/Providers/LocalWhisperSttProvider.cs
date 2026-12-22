using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Yuyi.Core.Logging;
using Yuyi.Core.Models;
using Yuyi.Core.Settings;

namespace Yuyi.Core.Providers;

/// <summary>Starts the official whisper.cpp HTTP server for the chosen local model on demand.</summary>
public sealed class LocalWhisperSttProvider : ITranscriptionProvider, IDisposable
{
    private readonly string _modelPath;
    private readonly SemaphoreSlim _startGate = new(1, 1);
    private readonly SemaphoreSlim _requestGate = new(1, 1);
    private readonly HttpClient _http = new() { Timeout = Timeout.InfiniteTimeSpan };
    private const long MemoryLimitBytes = 3L * 1024 * 1024 * 1024;
    private LocalServerProcess? _server;
    private int _disposed;
    private string? _startupFailure;

    public LocalWhisperSttProvider(string modelPath)
    {
        _modelPath = modelPath;
    }

    public string Id => "local-whisper";

    public void ResetFailure() => _startupFailure = null;

    public async Task ValidateModelAsync(CancellationToken cancellationToken = default)
    {
        var integrity = await LocalModelIntegrity.ValidateAsync(_modelPath, cancellationToken).ConfigureAwait(false);
        if (!integrity.IsValid) throw new ProviderException(integrity.Message);
    }

    public async Task<string> TranscribeAsync(byte[] wavBytes, string language, EngineConfig config, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed != 0, this);
        await _requestGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var server = await EnsureServerAsync(cancellationToken).ConfigureAwait(false);
            using var form = new MultipartFormDataContent();
            var audio = new ByteArrayContent(wavBytes);
            audio.Headers.ContentType = new MediaTypeHeaderValue("audio/wav");
            form.Add(audio, "file", "speech.wav");
            form.Add(new StringContent("json", Encoding.UTF8), "response_format");
            var requestLanguage = ResolveLanguage(language);
            if (!string.IsNullOrWhiteSpace(requestLanguage)) form.Add(new StringContent(requestLanguage, Encoding.UTF8), "language");
            form.Add(new StringContent("0.0", Encoding.UTF8), "temperature");

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(100));
            string body;
            try
            {
                using var response = await _http.PostAsync($"http://127.0.0.1:{server.Port}/inference", form, timeout.Token).ConfigureAwait(false);
                body = await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode)
                {
                    throw new ProviderException($"本地识别服务返回 HTTP {(int)response.StatusCode}：{Shorten(body)}");
                }
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                throw new ProviderException("本地识别超时。可以先换更小的模型，或关闭占用 CPU 的其他程序。");
            }
            catch (HttpRequestException ex)
            {
                var limit = server.ResourceLimitReason;
                if (limit is not null)
                {
                    _startupFailure = limit;
                    throw new ProviderException(limit, null, ex);
                }
                throw new ProviderException("无法连接本地识别服务：" + ex.Message, null, ex);
            }

            try
            {
                using var doc = JsonDocument.Parse(body);
                if (!doc.RootElement.TryGetProperty("text", out var textElement))
                {
                    throw new ProviderException("本地识别服务没有返回 text 字段。");
                }

                return CleanWhisperText(textElement.GetString() ?? "");
            }
            catch (JsonException ex)
            {
                throw new ProviderException("本地识别服务返回了无法解析的数据。", null, ex);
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
            if (!LocalEngineLocator.IsWhisperRuntimeInstalled)
            {
                throw new ProviderException("还没有安装离线识别运行库。请到“离线组件”里下载。");
            }

            if (!File.Exists(_modelPath))
            {
                throw new ProviderException("没有找到离线识别模型文件。请到“离线组件”里重新安装。");
            }

            try
            {
                var integrity = await LocalModelIntegrity.ValidateAsync(_modelPath, cancellationToken).ConfigureAwait(false);
                if (!integrity.IsValid) throw new ProviderException(integrity.Message);
                long modelBytes = 0;
                try { modelBytes = new FileInfo(_modelPath).Length; } catch { }
                var requiredMemory = Math.Min(MemoryLimitBytes, Math.Max(1L << 30, modelBytes + (1L << 30)));
                LocalServerProcess.EnsureEnoughAvailableMemory(requiredMemory, "本地 Whisper 识别");

                var port = LocalServerProcess.GetFreeLoopbackPort();
                var threads = Math.Clamp(Environment.ProcessorCount / 2, 2, 8);
                // whisper.cpp crashes when argv contains a non-ASCII Windows path. Keep the
                // executable's Unicode path, but pass only the ASCII file name and set the
                // working directory to the model folder instead.
                var modelDirectory = Path.GetDirectoryName(Path.GetFullPath(_modelPath))!;
                var modelFileName = Path.GetFileName(_modelPath);
                var args = new[]
                {
                    "--model", modelFileName,
                    "--host", "127.0.0.1",
                    "--port", port.ToString(),
                    "--threads", threads.ToString(),
                    "--suppress-nst",
                    "--no-timestamps",
                    "--no-speech-thold", "0.6",
                };
                AppLog.Info($"starting local whisper server model={Path.GetFileName(_modelPath)} threads={threads}");
                _server = await LocalServerProcess.StartAsync(
                    "本地 Whisper 识别",
                    LocalEngineLocator.WhisperServerExe,
                    modelDirectory,
                    args,
                    port,
                    TimeSpan.FromSeconds(90),
                    MemoryLimitBytes,
                    cancellationToken).ConfigureAwait(false);
                return _server;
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

    private string ResolveLanguage(string language)
    {
        var englishOnly = Path.GetFileName(_modelPath).Contains(".en.", StringComparison.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(language) || language.Equals("auto", StringComparison.OrdinalIgnoreCase))
        {
            return englishOnly ? "en" : "auto";
        }

        var iso = Languages.Iso6391(language);
        return englishOnly ? "en" : iso;
    }

    private static string CleanWhisperText(string text)
    {
        var cleaned = text.Trim();
        cleaned = Regex.Replace(cleaned, @"\[(BLANK_AUDIO|SILENCE|silence|MUSIC|music|SOUND|sound|NOISE|noise|INAUDIBLE|inaudible)\]", "", RegexOptions.CultureInvariant).Trim();
        return cleaned;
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
