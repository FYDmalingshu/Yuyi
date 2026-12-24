using System.Reflection;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using Yuyi.Core.Logging;

namespace Yuyi.Core.Audio;

public static class VadPresets
{
    public const string Loose = "loose";
    public const string Standard = "standard";
    public const string Strict = "strict";

    public static string Normalize(string? value)
    {
        var text = (value ?? "").Trim().ToLowerInvariant();
        return text is Loose or Standard or Strict ? text : Standard;
    }

    public static string DisplayName(string? value) => Normalize(value) switch
    {
        Loose => "宽松",
        Strict => "严格",
        _ => "标准",
    };

    public static double Threshold(string? value) => Normalize(value) switch
    {
        Loose => 0.35,
        Strict => 0.65,
        _ => 0.50,
    };

    public static int MinimumSpeechFrames(string? value) => 5;
}

/// <summary>
/// Runs the small Silero VAD model (ONNX, CPU) on a completed 16 kHz segment.
/// It is a speech/non-speech gate only; it does not choose a recognition engine.
/// The 64-sample context and LSTM state mirror the official Silero wrapper.
/// </summary>
public sealed class SileroVadGate : IDisposable
{
    private const int SampleRate = 16000;
    private const int WindowSamples = 512;
    private const int ContextSamples = 64;
    private const string ModelResource = "Yuyi.Core.Audio.silero_vad_16k_op15.onnx";
    private readonly InferenceSession _session;
    private readonly float _threshold;
    private readonly int _minimumRun;
    private bool _disposed;

    private SileroVadGate(InferenceSession session, float threshold, int minimumRun)
    {
        _session = session;
        _threshold = threshold;
        _minimumRun = minimumRun;
    }

    public static SileroVadGate? TryCreate(string? preset, out string? error)
    {
        error = null;
        try
        {
            var stream = typeof(SileroVadGate).Assembly.GetManifestResourceStream(ModelResource);
            if (stream is null)
            {
                error = "人声检测模型未嵌入程序，已跳过 VAD。";
                return null;
            }
            byte[] model;
            using (stream)
            {
                using var memory = new MemoryStream();
                stream.CopyTo(memory);
                model = memory.ToArray();
            }

            var options = new SessionOptions
            {
                IntraOpNumThreads = 1,
                InterOpNumThreads = 1,
                GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL,
            };
            var session = new InferenceSession(model, options);
            var mode = VadPresets.Normalize(preset);
            return new SileroVadGate(session, (float)VadPresets.Threshold(mode), VadPresets.MinimumSpeechFrames(mode));
        }
        catch (Exception ex)
        {
            error = "人声检测初始化失败，已跳过 VAD：" + ex.Message;
            AppLog.Warn("silero vad initialization failed: " + ex);
            return null;
        }
    }

    /// <summary>
    /// Returns true only when the segment contains a sustained speech run.
    /// Short music/sound-effect spikes are ignored by the minimum frame run.
    /// </summary>
    public bool ContainsSpeech(ReadOnlySpan<short> pcm16)
    {
        if (_disposed || pcm16.Length == 0) return false;
        var samples = pcm16;
        var frameCount = (samples.Length + WindowSamples - 1) / WindowSamples;
        var state = new float[2 * 128];
        var context = new float[ContextSamples];
        var inputBuffer = new float[ContextSamples + WindowSamples];
        var run = 0;
        for (var frame = 0; frame < frameCount; frame++)
        {
            Array.Copy(context, 0, inputBuffer, 0, ContextSamples);
            Array.Clear(inputBuffer, ContextSamples, WindowSamples);
            var offset = frame * WindowSamples;
            var count = Math.Min(WindowSamples, samples.Length - offset);
            for (var i = 0; i < count; i++)
            {
                inputBuffer[ContextSamples + i] = samples[offset + i] / 32768f;
            }

            var input = new DenseTensor<float>(inputBuffer, new[] { 1, ContextSamples + WindowSamples });
            var stateTensor = new DenseTensor<float>(state, new[] { 2, 1, 128 });
            var sr = new DenseTensor<long>(new long[] { SampleRate }, new[] { 1 });
            var inputs = new[]
            {
                NamedOnnxValue.CreateFromTensor("input", input),
                NamedOnnxValue.CreateFromTensor("state", stateTensor),
                NamedOnnxValue.CreateFromTensor("sr", sr),
            };

            float probability;
            using (var outputs = _session.Run(inputs))
            {
                probability = outputs[0].AsTensor<float>()[0, 0];
                var nextState = outputs[1].AsTensor<float>();
                var index = 0;
                foreach (var value in nextState)
                {
                    if (index >= state.Length) break;
                    state[index++] = value;
                }
            }

            Array.Copy(inputBuffer, ContextSamples + WindowSamples - ContextSamples, context, 0, ContextSamples);
            if (probability >= _threshold)
            {
                run++;
                if (run >= _minimumRun) return true;
            }
            else
            {
                run = 0;
            }
        }

        return false;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _session.Dispose();
    }
}
