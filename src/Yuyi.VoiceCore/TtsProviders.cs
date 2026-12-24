using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Reflection;
using System.Speech.Synthesis;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;
using Yuyi.Core.Providers;
using Yuyi.Core.Settings;

namespace Yuyi.VoiceCore;

public sealed record SapiVoiceInfo(string Name, string Culture, string Gender, string EngineKind = "sapi");

public sealed class WindowsSapiTtsProvider : ITextToSpeechProvider
{
    public string Id => "windows-sapi";

    public IReadOnlyList<SapiVoiceInfo> GetInstalledVoices()
    {
        var voices = new List<SapiVoiceInfo>();
        ReadVoiceTokens(Registry.LocalMachine, @"SOFTWARE\Microsoft\Speech\Voices\Tokens", "sapi", voices);
        ReadVoiceTokens(Registry.LocalMachine, @"SOFTWARE\Microsoft\Speech_OneCore\Voices\Tokens", "onecore", voices);
        if (voices.Count == 0)
        {
            try
            {
                using var synthesizer = new SpeechSynthesizer();
                voices.AddRange(synthesizer.GetInstalledVoices()
                    .Where(v => v.Enabled)
                    .Select(v => new SapiVoiceInfo(v.VoiceInfo.Name, v.VoiceInfo.Culture.Name, v.VoiceInfo.Gender.ToString())));
            }
            catch { }
        }
        return voices.GroupBy(x => x.Name, StringComparer.OrdinalIgnoreCase).Select(g => g.First()).ToList();
    }

    private static void ReadVoiceTokens(RegistryKey root, string path, string engineKind, List<SapiVoiceInfo> voices)
    {
        try
        {
            using var tokens = root.OpenSubKey(path);
            if (tokens is null) return;
            foreach (var tokenName in tokens.GetSubKeyNames())
            {
                using var token = tokens.OpenSubKey(tokenName);
                using var attributes = token?.OpenSubKey("Attributes");
                if (attributes is null) continue;
                var name = (attributes.GetValue("Name") as string ?? "").Trim();
                if (name.Length == 0) continue;
                var language = (attributes.GetValue("Language") as string ?? "").Trim();
                var culture = "";
                if (int.TryParse(language, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var lcid))
                {
                    try { culture = CultureInfo.GetCultureInfo(lcid).Name; } catch { }
                }
                var gender = attributes.GetValue("Gender") as string ?? "";
                voices.Add(new SapiVoiceInfo(name, culture, gender, engineKind));
            }
        }
        catch { }
    }

    public async Task<TtsAudio> SynthesizeAsync(string text, EngineConfig config, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(text)) throw new ProviderException("没有可以朗读的文本。");
        var installedVoices = GetInstalledVoices();
        var requested = (config.Voice ?? "").Trim();
        var selectedVoice = installedVoices.FirstOrDefault(v => v.Name.Equals(requested, StringComparison.OrdinalIgnoreCase));
        if (selectedVoice is null && requested.Length == 0)
            selectedVoice = installedVoices.FirstOrDefault(v => v.Culture.StartsWith("en", StringComparison.OrdinalIgnoreCase))
                            ?? installedVoices.FirstOrDefault();
        var voiceName = selectedVoice?.Name ?? requested;
        var useOneCore = selectedVoice?.EngineKind.Equals("onecore", StringComparison.OrdinalIgnoreCase) == true;
        Directory.CreateDirectory(Yuyi.Core.AppPaths.TempDirectory);
        var id = Guid.NewGuid().ToString("N");
        var textFile = Path.Combine(Yuyi.Core.AppPaths.TempDirectory, $"sapi-{id}.txt");
        var scriptFile = Path.Combine(Yuyi.Core.AppPaths.TempDirectory, $"sapi-{id}.ps1");
        var outputFile = Path.Combine(Yuyi.Core.AppPaths.TempDirectory, $"sapi-{id}.wav");
        Process? process = null;
        try
        {
            await File.WriteAllTextAsync(textFile, text, new UTF8Encoding(false), cancellationToken).ConfigureAwait(false);
            await using (var embedded = Assembly.GetExecutingAssembly().GetManifestResourceStream("Yuyi.VoiceCore.Tools.SapiSynthesize.ps1")
                                      ?? throw new ProviderException("内置的 Windows 离线语音脚本缺失。"))
            await using (var file = File.Create(scriptFile))
            {
                await embedded.CopyToAsync(file, cancellationToken).ConfigureAwait(false);
            }

            var systemPowerShell = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "WindowsPowerShell", "v1.0", "powershell.exe");
            if (!File.Exists(systemPowerShell))
            {
                throw new ProviderException("找不到 Windows 自带的 PowerShell，无法启动离线语音。请改用在线音色。");
            }

            var psi = new ProcessStartInfo
            {
                FileName = systemPowerShell,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                WindowStyle = ProcessWindowStyle.Hidden,
            };
            psi.ArgumentList.Add("-NoProfile");
            psi.ArgumentList.Add("-NonInteractive");
            psi.ArgumentList.Add("-STA");
            psi.ArgumentList.Add("-ExecutionPolicy");
            psi.ArgumentList.Add("Bypass");
            psi.ArgumentList.Add("-File");
            psi.ArgumentList.Add(scriptFile);
            psi.ArgumentList.Add("-TextFile");
            psi.ArgumentList.Add(textFile);
            psi.ArgumentList.Add("-OutputFile");
            psi.ArgumentList.Add(outputFile);
            if (!string.IsNullOrWhiteSpace(voiceName))
            {
                psi.ArgumentList.Add("-Voice");
                psi.ArgumentList.Add(voiceName);
            }
            if (useOneCore) psi.ArgumentList.Add("-OneCore");

            process = Process.Start(psi) ?? throw new ProviderException("Windows 离线语音进程无法启动。");
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(35));
            try
            {
                await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch { }
                if (cancellationToken.IsCancellationRequested) throw;
                throw new ProviderException("Windows 离线语音合成超时。可以换用在线音色或稍后重试。");
            }

            var stderr = await process.StandardError.ReadToEndAsync().ConfigureAwait(false);
            if (process.ExitCode != 0 || !File.Exists(outputFile))
            {
                var detail = (stderr ?? "").Replace("\r", " ").Replace("\n", " ").Trim();
                var voice = string.IsNullOrWhiteSpace(voiceName) ? "系统默认" : voiceName;
                if (detail.Contains("SelectVoice", StringComparison.OrdinalIgnoreCase) ||
                    detail.Contains("安全设置", StringComparison.OrdinalIgnoreCase) ||
                    detail.Contains("security settings", StringComparison.OrdinalIgnoreCase) ||
                    detail.Contains("未安装语音", StringComparison.OrdinalIgnoreCase) ||
                    detail.Contains("not installed", StringComparison.OrdinalIgnoreCase))
                {
                    throw new ProviderException($"Windows 离线音色“{voice}”当前不可用：系统语音服务没有向语音转译模块提供这个音色。请换一个 Windows 音色，或到“音色与设备”改用 DeepSeek / OpenAI 兼容的在线音色。");
                }

                throw new ProviderException($"Windows 离线语音合成失败（音色：{voice}）。请换一个 Windows 音色，或改用在线音色。");
            }

            var data = await File.ReadAllBytesAsync(outputFile, cancellationToken).ConfigureAwait(false);
            if (data.Length < 100) throw new ProviderException("Windows 离线语音没有返回音频。请尝试其他 Windows 音色。");
            return new TtsAudio(data, "audio/wav");
        }
        finally
        {
            try { process?.Dispose(); } catch { }
            try { File.Delete(textFile); } catch { }
            try { File.Delete(scriptFile); } catch { }
            try { File.Delete(outputFile); } catch { }
        }
    }
}

internal static class TtsHttp
{
    private static readonly HttpClient Direct = Create(null);
    private static readonly ConcurrentDictionary<string, HttpClient> Proxied = new(StringComparer.OrdinalIgnoreCase);

    private static HttpClient Create(string? proxy)
    {
        var handler = new HttpClientHandler();
        if (!string.IsNullOrWhiteSpace(proxy))
        {
            handler.Proxy = new WebProxy(new Uri(proxy));
            handler.UseProxy = true;
        }

        return new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
    }

    private static HttpClient Client(EngineConfig config)
    {
        if (string.IsNullOrWhiteSpace(config.ProxyUrl)) return Direct;
        try { return Proxied.GetOrAdd(config.ProxyUrl.Trim(), x => Create(x)); }
        catch (Exception ex) { throw new ProviderException("代理地址格式无效。", null, ex); }
    }

    public static async Task<byte[]> PostJsonAsync(string providerName, EngineConfig config, object payload, bool bearer, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(config.Endpoint)) throw new ProviderException("还没有填写接口地址。");
        using var request = new HttpRequestMessage(HttpMethod.Post, config.Endpoint.Trim())
        {
            Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json"),
        };
        if (bearer && !string.IsNullOrWhiteSpace(config.ApiKey)) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", config.ApiKey.Trim());
        request.Headers.UserAgent.ParseAdd("Yuyi/1.2 (Windows)");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(70));
        try
        {
            using var response = await Client(config).SendAsync(request, HttpCompletionOption.ResponseContentRead, timeout.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                var body = await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
                var detail = "";
                try
                {
                    using var doc = JsonDocument.Parse(body);
                    foreach (var key in new[] { "error", "message", "msg", "detail" })
                    {
                        if (doc.RootElement.TryGetProperty(key, out var value))
                        {
                            detail = value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : value.GetRawText();
                            break;
                        }
                    }
                }
                catch { detail = body; }
                detail = (detail ?? "").Replace("\r", " ").Replace("\n", " ").Trim();
                if (detail.Length > 360) detail = detail[..360] + "…";
                var hint = (int)response.StatusCode == 401 ? " 请检查 API Key 是否正确。" : "";
                throw new ProviderException($"{providerName} 返回 HTTP {(int)response.StatusCode}：{detail}{hint}");
            }

            var data = await response.Content.ReadAsByteArrayAsync(timeout.Token).ConfigureAwait(false);
            if (data.Length < 100) throw new ProviderException($"{providerName} 返回的音频为空或过短。");
            return data;
        }
        catch (ProviderException) { throw; }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new ProviderException($"{providerName} 请求超时，请检查网络后重试。");
        }
        catch (HttpRequestException ex)
        {
            throw new ProviderException($"{providerName} 连接失败：{ex.Message}", null, ex);
        }
    }
}

public sealed class DeepSeekTtsProvider : ITextToSpeechProvider
{
    public string Id => "deepseek-tts";

    public async Task<TtsAudio> SynthesizeAsync(string text, EngineConfig config, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(config.ApiKey)) throw new ProviderException("还没有填写 DeepSeek API Key。");
        var voice = string.IsNullOrWhiteSpace(config.Voice) ? "tide" : config.Voice.Trim();
        var payload = new Dictionary<string, object?>
        {
            ["text"] = text,
            ["voice_id"] = voice,
            ["format"] = "wav",
        };
        var data = await TtsHttp.PostJsonAsync("DeepSeek 语音合成", config, payload, bearer: true, cancellationToken).ConfigureAwait(false);
        return new TtsAudio(data, "audio/wav");
    }
}

public sealed class OpenAiCompatibleTtsProvider : ITextToSpeechProvider
{
    public string Id => "openai-tts";

    public async Task<TtsAudio> SynthesizeAsync(string text, EngineConfig config, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(config.Model)) throw new ProviderException("还没有填写语音合成模型名称。");
        if (string.IsNullOrWhiteSpace(config.Voice)) throw new ProviderException("还没有填写音色名称。");
        var payload = new Dictionary<string, object?>
        {
            ["model"] = config.Model.Trim(),
            ["input"] = text,
            ["voice"] = config.Voice.Trim(),
            ["response_format"] = "wav",
        };
        var data = await TtsHttp.PostJsonAsync("OpenAI 兼容语音合成", config, payload, bearer: true, cancellationToken).ConfigureAwait(false);
        return new TtsAudio(data, "audio/wav");
    }
}

public sealed class VoiceboxTtsProvider : ITextToSpeechProvider
{
    public string Id => "voicebox-tts";

    public async Task<TtsAudio> SynthesizeAsync(string text, EngineConfig config, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(config.Endpoint)) throw new ProviderException("还没有填写本地 TTS 服务地址。");
        if (string.IsNullOrWhiteSpace(config.Voice))
            throw new ProviderException("还没有选择 Voicebox 音色。请先启动 Voicebox，点“刷新音色”后选择；也可以直接填写声音配置名。");
        var payload = new Dictionary<string, object?>
        {
            ["model"] = string.IsNullOrWhiteSpace(config.Model) ? "tts-1" : config.Model.Trim(),
            ["input"] = text,
            ["voice"] = config.Voice.Trim(),
            ["response_format"] = "wav",
            ["speed"] = Math.Clamp(config.Speed <= 0 ? 1.0 : config.Speed, 0.25, 4.0),
        };
        try
        {
            var data = await TtsHttp.PostJsonAsync("本地 TTS（Voicebox）", config, payload, bearer: false, cancellationToken).ConfigureAwait(false);
            return new TtsAudio(data, "audio/wav");
        }
        catch (ProviderException ex) when (ex.InnerException is HttpRequestException)
        {
            throw new ProviderException("连接不上本地 TTS 服务（Voicebox）。请先启动 Voicebox，确认它的本地接口已就绪，再重试。", null, ex);
        }
    }
}

public static class TtsEngineRegistry
{
    private static readonly WindowsSapiTtsProvider Sapi = new();
    private static readonly DeepSeekTtsProvider DeepSeek = new();
    private static readonly OpenAiCompatibleTtsProvider OpenAi = new();
    private static readonly VoiceboxTtsProvider Voicebox = new();

    public static ITextToSpeechProvider Create(string id) => id.ToLowerInvariant() switch
    {
        "windows-sapi" => Sapi,
        "deepseek-tts" => DeepSeek,
        "openai-tts" => OpenAi,
        "voicebox-tts" => Voicebox,
        _ => throw new ProviderException($"不支持的语音合成引擎：{id}"),
    };

    public static IReadOnlyList<SapiVoiceInfo> GetSapiVoices() => Sapi.GetInstalledVoices();

    public static IReadOnlyList<string> GetVoiceSuggestions(string ttsEngineId, EngineConfig config)
    {
        if (ttsEngineId == "windows-sapi") return GetSapiVoices().Select(x => x.Name).ToList();
        if (ttsEngineId == "deepseek-tts") return new[] { "stella", "tide" };
        if (ttsEngineId == "voicebox-tts") return Array.Empty<string>();
        return new[] { "alloy", "ash", "ballad", "coral", "echo", "fable", "onyx", "nova", "sage", "shimmer", "verse" };
    }
}
