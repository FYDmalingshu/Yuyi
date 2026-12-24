namespace Yuyi.Core.Providers;

public sealed record WhisperModelSpec(
    string FileName,
    string DisplayName,
    string Description,
    long SizeBytes,
    string Sha256,
    string DownloadUrl,
    string FallbackUrl,
    string PageUrl);

public sealed record LlamaModelSpec(
    string FileName,
    string DisplayName,
    string Description,
    long SizeBytes,
    string Sha256,
    string DownloadUrl,
    string FallbackUrl,
    string PageUrl);

public sealed record QwenAsrRuntimeSpec(
    string DisplayName,
    string Description,
    long SizeBytes,
    string Sha256,
    string DownloadUrl,
    string PageUrl);

public sealed record QwenAsrModelFileSpec(string FileName, long SizeBytes);

public sealed record QwenAsrModelSpec(
    string FolderName,
    string DisplayName,
    string Description,
    long SizeBytes,
    string Sha256,
    string DownloadUrl,
    string PageUrl,
    IReadOnlyList<QwenAsrModelFileSpec> Files);

/// <summary>
/// Pinned official projects and model files used by the optional downloader.
/// Model files are downloaded from the Hugging Face mirror first because the direct host is
/// frequently unreachable on mainland networks; the direct host is the fallback.
/// The SHA-256 values are the LFS object hashes advertised by the hosts.
/// </summary>
public static class OfflineEngineCatalog
{
    public const string WhisperRuntimeVersion = "whisper.cpp v1.9.1 (win-x64)";
    public const string WhisperRuntimeTag = "v1.9.1";
    public const string WhisperRuntimeUrl = "https://github.com/ggml-org/whisper.cpp/releases/download/v1.9.1/whisper-bin-x64.zip";
    public const string WhisperRuntimePageUrl = "https://github.com/ggml-org/whisper.cpp/releases/tag/v1.9.1";
    public const long WhisperRuntimeZipBytes = 7_982_101;
    public const string WhisperRuntimeSha256 = "7d8be46ecd31828e1eb7a2ecdd0d6b314feafd82163038ab6092594b0a063539";

    public const string LlamaRuntimeVersion = "llama.cpp b13559 (win-cpu-x64)";
    public const string LlamaRuntimeTag = "b13559";
    public const string LlamaRuntimeUrl = "https://github.com/ggml-org/llama.cpp/releases/download/b13559/llama-b13559-bin-win-cpu-x64.zip";
    public const string LlamaRuntimePageUrl = "https://github.com/ggml-org/llama.cpp/releases/tag/b13559";
    public const long LlamaRuntimeZipBytes = 27_737_702;
    public const string LlamaRuntimeSha256 = "12006875947be52fd210d0b764162e86838ad7624d6e837f9978f5da8a8c8344";

    public const string QwenAsrRuntimeVersion = "Qwen3-ASR-GGUF 运行环境（Python 3.10）";
    public const string QwenAsrRuntimeUrl = "https://github.com/FYDmalingshu/Yuyi/releases/download/v1.36.0/Yuyi-Qwen3-ASR-runtime-win-x64.zip";
    public const string QwenAsrRuntimePageUrl = "https://github.com/HaujetZhao/Qwen3-ASR-GGUF";
    public const long QwenAsrRuntimeZipBytes = 143_585_692;
    public const string QwenAsrRuntimeSha256 = "5d2d1e799f186135bb0aff376bd4ea3f799bdbbfeb9cd26fd08a0bcc8679b345";

    public static QwenAsrRuntimeSpec QwenAsrRuntime { get; } = new(
        QwenAsrRuntimeVersion,
        "包含 Python 3.10、qwen_asr_gguf、ONNX Runtime 和 llama.cpp 运行文件；安装后字幕和语音转译都可使用。",
        QwenAsrRuntimeZipBytes,
        QwenAsrRuntimeSha256,
        QwenAsrRuntimeUrl,
        QwenAsrRuntimePageUrl);

    public static IReadOnlyList<WhisperModelSpec> WhisperModels { get; } = new List<WhisperModelSpec>
    {
        new("ggml-base.en.bin", "Whisper Base · 英语入门", "体积最小，适合低配电脑；对白较轻时够用，复杂口音准确度一般。",
            147_964_211, "a03779c86df3323075f5e796cb2ce5029f00ec8869eee3fdfb897afe36c6d002",
            "https://hf-mirror.com/ggerganov/whisper.cpp/resolve/main/ggml-base.en.bin?download=true",
            "https://huggingface.co/ggerganov/whisper.cpp/resolve/main/ggml-base.en.bin",
            "https://huggingface.co/ggerganov/whisper.cpp/blob/main/ggml-base.en.bin"),
        new("ggml-small.en.bin", "Whisper Small · 英语推荐", "英语游戏对白的均衡选择：速度较快、识别质量不错，约 466 MB。",
            487_614_201, "c6138d6d58ecc8322097e0f987c32f1be8bb0a18532a3f88f734d1bbf9c41e5d",
            "https://hf-mirror.com/ggerganov/whisper.cpp/resolve/main/ggml-small.en.bin?download=true",
            "https://huggingface.co/ggerganov/whisper.cpp/resolve/main/ggml-small.en.bin",
            "https://huggingface.co/ggerganov/whisper.cpp/blob/main/ggml-small.en.bin"),
        new("ggml-large-v3-turbo-q5_0.bin", "Whisper Large v3 Turbo · 多语言（实验性）", "多语言 Whisper 模型，不属于语译的正式支持范围；中文等语言的识别效果、速度和兼容性取决于模型本身。约 574 MB。",
            574_041_195, "394221709cd5ad1f40c46e6031ca61bce88931e6e088c188294c6d5a55ffa7e2",
            "https://hf-mirror.com/ggerganov/whisper.cpp/resolve/main/ggml-large-v3-turbo-q5_0.bin?download=true",
            "https://huggingface.co/ggerganov/whisper.cpp/resolve/main/ggml-large-v3-turbo-q5_0.bin",
            "https://huggingface.co/ggerganov/whisper.cpp/blob/main/ggml-large-v3-turbo-q5_0.bin"),
    };

    public static IReadOnlyList<LlamaModelSpec> LlamaModels { get; } = new List<LlamaModelSpec>
    {
        new("Qwen3-1.7B-Q4_K_M.gguf", "Qwen3 1.7B · 轻量离线翻译", "约 1.03 GB；字幕英译中和语音转译模块中译英都可使用，CPU 也能运行。",
            1_107_409_472, "b139949c5bd74937ad8ed8c8cf3d9ffb1e99c866c823204dc42c0d91fa181897",
            "https://hf-mirror.com/unsloth/Qwen3-1.7B-GGUF/resolve/main/Qwen3-1.7B-Q4_K_M.gguf?download=true",
            "https://huggingface.co/unsloth/Qwen3-1.7B-GGUF/resolve/main/Qwen3-1.7B-Q4_K_M.gguf",
            "https://huggingface.co/unsloth/Qwen3-1.7B-GGUF"),
        new("Qwen3-4B-Q4_K_M.gguf", "Qwen3 4B · 高质量离线翻译", "约 2.33 GB；译文更自然，占用更多内存，建议 16 GB 以上内存。",
            2_497_281_312, "f6f851777709861056efcdad3af01da38b31223a3ba26e61a4f8bf3a2195813a",
            "https://hf-mirror.com/unsloth/Qwen3-4B-GGUF/resolve/main/Qwen3-4B-Q4_K_M.gguf?download=true",
            "https://huggingface.co/unsloth/Qwen3-4B-GGUF/resolve/main/Qwen3-4B-Q4_K_M.gguf",
            "https://huggingface.co/unsloth/Qwen3-4B-GGUF"),
    };

    public static IReadOnlyList<QwenAsrModelSpec> QwenAsrModels { get; } = new List<QwenAsrModelSpec>
    {
        new("0.6B", "Qwen3-ASR 0.6B · 轻量语音识别",
            "约 572 MB；更小更快，适合低配机器。中文、英文等语音识别；实验性。",
            563_976_147, "3684b9cac9978a93c82ceeb93448bb5027c0b2beaf2e0affa35190ba20e545ff",
            "https://github.com/HaujetZhao/Qwen3-ASR-GGUF/releases/download/models/Qwen3-ASR-0.6B-gguf.zip",
            "https://github.com/HaujetZhao/Qwen3-ASR-GGUF/releases/tag/models",
            new[]
            {
                new QwenAsrModelFileSpec("qwen3_asr_encoder_frontend.int4.onnx", 20_343_991),
                new QwenAsrModelFileSpec("qwen3_asr_encoder_backend.int4.onnx", 94_750_816),
                new QwenAsrModelFileSpec("qwen3_asr_llm.q4_k.gguf", 484_215_360),
            }),
        new("1.7B", "Qwen3-ASR 1.7B · 高准确语音识别",
            "约 1.4 GB；识别更准，占用更多内存和磁盘。中文、英文等语音识别；实验性。",
            1_410_584_479, "080746b8235d55a2f6bfaf1a8bf21f2107c4a29045a48d95c79e454cd42f5bf0",
            "https://github.com/HaujetZhao/Qwen3-ASR-GGUF/releases/download/models/Qwen3-ASR-1.7B-gguf.zip",
            "https://github.com/HaujetZhao/Qwen3-ASR-GGUF/releases/tag/models",
            new[]
            {
                new QwenAsrModelFileSpec("qwen3_asr_encoder_frontend.int4.onnx", 20_876_699),
                new QwenAsrModelFileSpec("qwen3_asr_encoder_backend.int4.onnx", 164_740_452),
                new QwenAsrModelFileSpec("qwen3_asr_llm.q4_k.gguf", 1_282_434_624),
            }),
    };

    public static WhisperModelSpec? FindWhisper(string? fileName) =>
        WhisperModels.FirstOrDefault(x => x.FileName.Equals(fileName, StringComparison.OrdinalIgnoreCase));

    public static LlamaModelSpec? FindLlama(string? fileName) =>
        LlamaModels.FirstOrDefault(x => x.FileName.Equals(fileName, StringComparison.OrdinalIgnoreCase));

    public static QwenAsrModelSpec? FindQwenAsr(string? folderName) =>
        QwenAsrModels.FirstOrDefault(x => x.FolderName.Equals(folderName, StringComparison.OrdinalIgnoreCase));
}

public static class LocalEngineLocator
{
    public static string WhisperRuntimeDirectory => Path.Combine(OfflineEnginePaths.RuntimesDirectory, "whisper");
    public static string LlamaRuntimeDirectory => Path.Combine(OfflineEnginePaths.RuntimesDirectory, "llama");
    public static string WhisperModelsDirectory => Path.Combine(OfflineEnginePaths.ModelsDirectory, "whisper");
    public static string LlamaModelsDirectory => Path.Combine(OfflineEnginePaths.ModelsDirectory, "llm");
    public static string WhisperServerExe => Path.Combine(WhisperRuntimeDirectory, "whisper-server.exe");
    public static string LlamaServerExe => Path.Combine(LlamaRuntimeDirectory, "llama-server.exe");
    public static string QwenAsrRootDirectory => Path.Combine(OfflineEnginePaths.Root, "qwen3-asr");
    public static string QwenAsrRuntimeDirectory => Path.Combine(QwenAsrRootDirectory, "py310");
    public static string QwenAsrModelsDirectory => Path.Combine(QwenAsrRootDirectory, "models");

    public static bool IsWhisperRuntimeInstalled => File.Exists(WhisperServerExe) && File.Exists(Path.Combine(WhisperRuntimeDirectory, "whisper.dll"));

    public static bool IsLlamaRuntimeInstalled => File.Exists(LlamaServerExe);

    public static bool IsQwenAsrRuntimeInstalled => LocalQwenAsrSttProvider.IsRuntimeDirectoryValid(QwenAsrRuntimeDirectory);

    public static string QwenAsrModelDirectory(string folderName) => Path.Combine(QwenAsrModelsDirectory, folderName);

    public static bool IsQwenAsrModelInstalled(QwenAsrModelSpec spec)
    {
        var directory = QwenAsrModelDirectory(spec.FolderName);
        if (!LocalQwenAsrSttProvider.IsModelDirectoryValid(directory)) return false;
        try
        {
            return spec.Files.All(file =>
            {
                var info = new FileInfo(Path.Combine(directory, file.FileName));
                return info.Exists && info.Length == file.SizeBytes;
            });
        }
        catch { return false; }
    }

    public static IReadOnlyList<string> GetInstalledWhisperModels()
    {
        if (!Directory.Exists(WhisperModelsDirectory)) return Array.Empty<string>();
        try
        {
            return Directory.EnumerateFiles(WhisperModelsDirectory, "*.bin")
                .OrderBy(x => x, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
        catch { return Array.Empty<string>(); }
    }

    public static IReadOnlyList<string> GetInstalledLlamaModels()
    {
        if (!Directory.Exists(LlamaModelsDirectory)) return Array.Empty<string>();
        try
        {
            return Directory.EnumerateFiles(LlamaModelsDirectory, "*.gguf")
                .OrderBy(x => x, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
        catch { return Array.Empty<string>(); }
    }

    public static IReadOnlyList<string> GetInstalledQwenAsrModels()
    {
        if (!Directory.Exists(QwenAsrModelsDirectory)) return Array.Empty<string>();
        try
        {
            return Directory.EnumerateDirectories(QwenAsrModelsDirectory)
                .Where(LocalQwenAsrSttProvider.IsModelDirectoryValid)
                .OrderBy(x => x, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
        catch { return Array.Empty<string>(); }
    }

    public static string? ResolveWhisperModel(string? configured)
    {
        var path = ResolveConfiguredModel(configured, WhisperModelsDirectory, "*.bin");
        if (path is not null) return path;
        var installed = GetInstalledWhisperModels();
        foreach (var preferred in new[] { "ggml-small.en.bin", "ggml-base.en.bin", "ggml-large-v3-turbo-q5_0.bin" })
        {
            var match = installed.FirstOrDefault(x => Path.GetFileName(x).Equals(preferred, StringComparison.OrdinalIgnoreCase));
            if (match is not null) return match;
        }

        return installed.FirstOrDefault();
    }

    public static string? ResolveLlamaModel(string? configured)
    {
        var path = ResolveConfiguredModel(configured, LlamaModelsDirectory, "*.gguf");
        if (path is not null) return path;
        var installed = GetInstalledLlamaModels();
        foreach (var preferred in new[] { "Qwen3-1.7B-Q4_K_M.gguf", "Qwen3-4B-Q4_K_M.gguf" })
        {
            var match = installed.FirstOrDefault(x => Path.GetFileName(x).Equals(preferred, StringComparison.OrdinalIgnoreCase));
            if (match is not null) return match;
        }

        return installed.FirstOrDefault();
    }

    public static string? ResolveQwenAsrModel(string? configured)
    {
        var value = (configured ?? "").Trim().Trim('"');
        if (value.Length > 0)
        {
            try
            {
                if (Path.IsPathRooted(value) && LocalQwenAsrSttProvider.IsModelDirectoryValid(value))
                    return Path.GetFullPath(value);
                var exact = Path.Combine(QwenAsrModelsDirectory, value);
                if (LocalQwenAsrSttProvider.IsModelDirectoryValid(exact)) return exact;
                var byName = Path.Combine(QwenAsrModelsDirectory, Path.GetFileName(value));
                if (LocalQwenAsrSttProvider.IsModelDirectoryValid(byName)) return byName;
            }
            catch { }
        }

        foreach (var preferred in new[] { "1.7B", "0.6B" })
        {
            var match = OfflineEngineCatalog.QwenAsrModels
                .FirstOrDefault(x => x.FolderName.Equals(preferred, StringComparison.OrdinalIgnoreCase));
            if (match is not null && IsQwenAsrModelInstalled(match))
                return QwenAsrModelDirectory(match.FolderName);
        }

        return GetInstalledQwenAsrModels().FirstOrDefault();
    }

    private static string? ResolveConfiguredModel(string? configured, string directory, string pattern)
    {
        var value = (configured ?? "").Trim().Trim('"');
        if (value.Length == 0) return null;
        try
        {
            if (Path.IsPathRooted(value) && File.Exists(value)) return Path.GetFullPath(value);
            var local = Path.Combine(directory, Path.GetFileName(value));
            return File.Exists(local) ? local : null;
        }
        catch { return null; }
    }

    public static bool LocalWhisperReady(string? configured) => IsWhisperRuntimeInstalled && ResolveWhisperModel(configured) is not null;
    public static bool LocalLlamaReady(string? configured) => IsLlamaRuntimeInstalled && ResolveLlamaModel(configured) is not null;
    public static bool LocalQwenAsrReady(string? configured) => IsQwenAsrRuntimeInstalled && ResolveQwenAsrModel(configured) is not null;

    /// <summary>Whisper English-only models use the ".en." naming marker (Base.en, Small.en).</summary>
    public static bool IsEnglishOnlyWhisperModel(string? fileName) =>
        !string.IsNullOrWhiteSpace(fileName) &&
        Path.GetFileName(fileName).Contains(".en.", StringComparison.OrdinalIgnoreCase);
}
