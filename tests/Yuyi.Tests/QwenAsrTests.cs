using Yuyi.Core.Providers;
using Yuyi.Core.Settings;

namespace Yuyi.Tests;

public sealed class QwenAsrTests
{
    [Fact]
    public void Catalog_ExposesExperimentalLocalQwenEngine()
    {
        var descriptor = EngineCatalog.GetStt("local-qwen3-asr");
        Assert.True(descriptor.IsLocal);
        Assert.True(descriptor.AvailableForVoice);
        Assert.Contains("GGUF", descriptor.DisplayName);
        Assert.Contains("Qwen3-ASR-GGUF", descriptor.RiskNote);
        Assert.Equal("", EngineCatalog.CreateDefault("local-qwen3-asr").RuntimePath);
        Assert.Contains(EngineCatalog.VoiceSttEngines, x => x.Id == "local-qwen3-asr");
    }

    [Fact]
    public void QwenProvider_IsSharedForSameRuntimeAndModelPath()
    {
        var root = Path.Combine(Path.GetTempPath(), "yuyi-qwen-shared-" + Guid.NewGuid().ToString("N"));
        var runtime = Path.Combine(root, "runtime");
        var model = Path.Combine(root, "model");
        var first = new EngineConfig { RuntimePath = runtime + Path.DirectorySeparatorChar, Model = model };
        var second = new EngineConfig { RuntimePath = runtime, Model = model + Path.DirectorySeparatorChar };

        var provider1 = EngineRegistry.CreateStt("local-qwen3-asr", first);
        var provider2 = EngineRegistry.CreateStt("local-qwen3-asr", second);

        Assert.Same(provider1, provider2);
    }

    [Fact]
    public void QwenDirectories_RequireRuntimePackageAndGgufFiles()
    {
        var root = Path.Combine(Path.GetTempPath(), "yuyi-qwen-test-" + Guid.NewGuid().ToString("N"));
        var runtime = Path.Combine(root, "runtime");
        var model = Path.Combine(root, "model");
        try
        {
            Directory.CreateDirectory(Path.Combine(runtime, "Lib", "site-packages", "qwen_asr_gguf"));
            File.WriteAllBytes(Path.Combine(runtime, "python.exe"), []);
            Directory.CreateDirectory(model);
            File.WriteAllBytes(Path.Combine(model, "qwen3_asr_encoder_frontend.int4.onnx"), []);
            File.WriteAllBytes(Path.Combine(model, "qwen3_asr_encoder_backend.int4.onnx"), []);
            File.WriteAllBytes(Path.Combine(model, "qwen3_asr_llm.q4_k.gguf"), []);

            Assert.True(LocalQwenAsrSttProvider.IsRuntimeDirectoryValid(runtime));
            Assert.True(LocalQwenAsrSttProvider.IsModelDirectoryValid(model));

            File.Delete(Path.Combine(model, "qwen3_asr_llm.q4_k.gguf"));
            Assert.False(LocalQwenAsrSttProvider.IsModelDirectoryValid(model));
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }
}
