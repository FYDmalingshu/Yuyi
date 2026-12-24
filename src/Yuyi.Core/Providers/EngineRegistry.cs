using System.Collections.Concurrent;
using Yuyi.Core.Settings;

namespace Yuyi.Core.Providers;

public static class EngineRegistry
{
    private static readonly Dictionary<string, ITranslationProvider> TranslationProviders = new(StringComparer.OrdinalIgnoreCase)
    {
        ["deepseek-chat"] = new OpenAiCompatibleTranslationProvider("deepseek-chat", isDeepSeek: true),
        ["openai-chat"] = new OpenAiCompatibleTranslationProvider("openai-chat"),
        ["google-cloud"] = new GoogleCloudTranslationProvider(),
        ["google-free"] = new GoogleFreeTranslationProvider(),
        ["google-backup"] = new GoogleBackupFreeTranslationProvider(),
        ["baidu"] = new BaiduTranslationProvider(),
        ["youdao"] = new YoudaoTranslationProvider(),
        ["ollama-chat"] = new OpenAiCompatibleTranslationProvider("ollama-chat"),
        ["openrouter-chat"] = new OpenAiCompatibleTranslationProvider("openrouter-chat"),
        ["deepl"] = new DeepLTranslationProvider(),
        ["libretranslate"] = new LibreTranslateProvider(),
        ["mtranserver"] = new MTranServerTranslationProvider(),
        ["custom-http"] = new CustomHttpTranslationProvider(),
    };

    private static readonly Dictionary<string, ITranscriptionProvider> SttProviders = new(StringComparer.OrdinalIgnoreCase)
    {
        ["deepseek-asr"] = new DeepSeekAsrProvider(),
        ["openai-asr"] = new OpenAiCompatibleAsrProvider(),
    };

    private static readonly ConcurrentDictionary<string, LocalWhisperSttProvider> LocalWhisperProviders = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<string, LocalQwenAsrSttProvider> LocalQwenAsrProviders = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<string, LocalLlamaTranslationProvider> LocalLlamaProviders = new(StringComparer.OrdinalIgnoreCase);

    public static ITranslationProvider CreateTranslation(string engineId, EngineConfig config)
    {
        if (TranslationProviders.TryGetValue(engineId, out var provider)) return provider;
        if (engineId.Equals("local-llm", StringComparison.OrdinalIgnoreCase))
        {
            if (!LocalEngineLocator.IsLlamaRuntimeInstalled)
            {
                throw new ProviderException("还没有安装离线翻译运行库。请到“离线组件”里下载 Qwen 离线翻译引擎。");
            }

            var modelPath = LocalEngineLocator.ResolveLlamaModel(config.Model);
            if (modelPath is null)
            {
                throw new ProviderException("没有检测到离线翻译模型。请到“离线组件”里下载一个 Qwen 模型。");
            }

            return LocalLlamaProviders.GetOrAdd(modelPath, path => new LocalLlamaTranslationProvider(path));
        }

        throw new ProviderException(engineId.StartsWith("local-", StringComparison.OrdinalIgnoreCase)
            ? "这个离线翻译引擎尚未安装。请到“离线组件”里安装后再启用。"
            : $"不支持的翻译引擎：{engineId}");
    }

    public static ITranscriptionProvider CreateStt(string engineId, EngineConfig config)
    {
        if (SttProviders.TryGetValue(engineId, out var provider)) return provider;
        if (engineId.Equals("windows-livecaptions", StringComparison.OrdinalIgnoreCase))
        {
            throw new ProviderException("Windows 实时字幕采集的是系统播放声音，只能作为“实时字幕”的识别来源，不能用于语音转译模块的麦克风短句。");
        }

        if (engineId.Equals("local-whisper", StringComparison.OrdinalIgnoreCase))
        {
            if (!LocalEngineLocator.IsWhisperRuntimeInstalled)
            {
                throw new ProviderException("还没有安装离线识别运行库。请到“离线组件”里下载 Whisper 离线识别引擎。");
            }

            var modelPath = LocalEngineLocator.ResolveWhisperModel(config.Model);
            if (modelPath is null)
            {
                throw new ProviderException("没有检测到离线识别模型。请到“离线组件”里下载一个 Whisper 模型。");
            }

            return LocalWhisperProviders.GetOrAdd(modelPath, path => new LocalWhisperSttProvider(path));
        }

        if (engineId.Equals("local-qwen3-asr", StringComparison.OrdinalIgnoreCase))
        {
            if (string.IsNullOrWhiteSpace(config.RuntimePath) || string.IsNullOrWhiteSpace(config.Model))
            {
                throw new ProviderException("还没有配置 Qwen3-ASR 运行时和模型文件夹。请到“识别引擎”页填写运行时目录和模型文件夹后再保存。");
            }
            var runtimePath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(config.RuntimePath.Trim()));
            var modelPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(config.Model.Trim()));
            return LocalQwenAsrProviders.GetOrAdd(runtimePath + "|" + modelPath, _ => new LocalQwenAsrSttProvider(runtimePath, modelPath));
        }

        throw new ProviderException(engineId.StartsWith("local-", StringComparison.OrdinalIgnoreCase)
            ? "这个离线识别引擎尚未安装。请到“离线组件”里安装后再启用。"
            : $"不支持的识别引擎：{engineId}");
    }

    public static IReadOnlyCollection<string> OnlineTranslationIds => TranslationProviders.Keys;

    /// <summary>Called only for a new explicit listening/PTT session, never inside automatic retries.</summary>
    public static void ResetLocalFailures()
    {
        foreach (var provider in LocalWhisperProviders.Values) provider.ResetFailure();
        foreach (var provider in LocalQwenAsrProviders.Values) provider.ResetFailure();
        foreach (var provider in LocalLlamaProviders.Values) provider.ResetFailure();
    }

    public static void ShutdownLocalEngines()
    {
        foreach (var provider in LocalWhisperProviders.Values) provider.Dispose();
        foreach (var provider in LocalQwenAsrProviders.Values) provider.Dispose();
        foreach (var provider in LocalLlamaProviders.Values) provider.Dispose();
        LocalWhisperProviders.Clear();
        LocalQwenAsrProviders.Clear();
        LocalLlamaProviders.Clear();
    }
}
