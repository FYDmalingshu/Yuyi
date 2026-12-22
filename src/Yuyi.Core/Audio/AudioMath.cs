using System.Buffers.Binary;
using System.Text;

namespace Yuyi.Core.Audio;

public static class AudioMath
{
    public const int SampleRate = 16000;

    public static double RmsDb(ReadOnlySpan<float> samples)
    {
        if (samples.Length == 0) return -120;
        double sum = 0;
        foreach (var sample in samples) sum += sample * (double)sample;
        var rms = Math.Sqrt(sum / samples.Length);
        return 20 * Math.Log10(Math.Max(rms, 1e-6));
    }

    public static byte[] FloatToPcm16Bytes(ReadOnlySpan<float> samples)
    {
        var bytes = new byte[samples.Length * 2];
        for (var i = 0; i < samples.Length; i++)
        {
            var value = (short)Math.Clamp(samples[i] * 32767f, -32768f, 32767f);
            BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(i * 2, 2), value);
        }

        return bytes;
    }

    public static short[] FloatToNormalizedPcm16(ReadOnlySpan<float> samples, float targetPeak = 0.86f)
    {
        var peak = 0f;
        foreach (var sample in samples) peak = Math.Max(peak, Math.Abs(sample));
        var gain = peak > 0.00001f ? Math.Min(8f, targetPeak / peak) : 1f;
        var output = new short[samples.Length];
        for (var i = 0; i < samples.Length; i++)
        {
            output[i] = (short)Math.Clamp(samples[i] * gain * 32767f, -32768f, 32767f);
        }

        return output;
    }

    public static byte[] Pcm16ToBytes(ReadOnlySpan<short> samples)
    {
        var bytes = new byte[samples.Length * 2];
        for (var i = 0; i < samples.Length; i++)
        {
            BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(i * 2, 2), samples[i]);
        }

        return bytes;
    }

    public static short[] BytesToPcm16(ReadOnlySpan<byte> bytes)
    {
        var output = new short[bytes.Length / 2];
        for (var i = 0; i < output.Length; i++) output[i] = BinaryPrimitives.ReadInt16LittleEndian(bytes.Slice(i * 2, 2));
        return output;
    }

    public static double Pcm16RmsDb(ReadOnlySpan<short> samples)
    {
        if (samples.Length == 0) return -120;
        double sum = 0;
        foreach (var sample in samples)
        {
            var normalized = sample / 32768.0;
            sum += normalized * normalized;
        }

        return 20 * Math.Log10(Math.Max(Math.Sqrt(sum / samples.Length), 1e-6));
    }

    public static short[] NormalizePcm16(ReadOnlySpan<short> input, float targetPeak = 0.86f)
    {
        var peak = 0;
        foreach (var sample in input) peak = Math.Max(peak, Math.Abs((int)sample));
        if (peak == 0) return Array.Empty<short>();
        var gain = Math.Min(8f, targetPeak * 32767f / peak);
        var output = new short[input.Length];
        for (var i = 0; i < input.Length; i++) output[i] = (short)Math.Clamp(input[i] * gain, -32768f, 32767f);
        return output;
    }

    public static short[] TrimForPushToTalk(ReadOnlySpan<short> input, double thresholdDb = -44, int preMs = 140, int postMs = 220, int minMs = 220)
    {
        if (input.Length == 0) return Array.Empty<short>();
        var frame = SampleRate * 20 / 1000;
        var frames = input.Length / frame;
        if (frames == 0) return Array.Empty<short>();
        var first = -1;
        var last = -1;
        var quietRun = 0;
        for (var i = 0; i < frames; i++)
        {
            var db = Pcm16RmsDb(input.Slice(i * frame, frame));
            var active = db >= thresholdDb;
            if (active)
            {
                if (first < 0) first = i;
                last = i;
                quietRun = 0;
            }
            else if (first >= 0)
            {
                quietRun++;
            }
        }

        if (first < 0) return Array.Empty<short>();
        if ((last - first + 1) * 20 < minMs) return Array.Empty<short>();
        var start = Math.Max(0, first - preMs / 20);
        var end = Math.Min(frames, last + 1 + postMs / 20);
        var startSample = start * frame;
        var length = Math.Min(input.Length, end * frame) - startSample;
        if (length < SampleRate * minMs / 1000) return Array.Empty<short>();
        return NormalizePcm16(input.Slice(startSample, length));
    }

    public static byte[] BuildWav(ReadOnlySpan<byte> pcm16, int sampleRate = SampleRate, short channels = 1)
    {
        var stream = new MemoryStream(44 + pcm16.Length);
        using (var writer = new BinaryWriter(stream, Encoding.ASCII, leaveOpen: true))
        {
            writer.Write(Encoding.ASCII.GetBytes("RIFF"));
            writer.Write(36 + pcm16.Length);
            writer.Write(Encoding.ASCII.GetBytes("WAVE"));
            writer.Write(Encoding.ASCII.GetBytes("fmt "));
            writer.Write(16);
            writer.Write((short)1);
            writer.Write(channels);
            writer.Write(sampleRate);
            writer.Write(sampleRate * channels * 2);
            writer.Write((short)(channels * 2));
            writer.Write((short)16);
            writer.Write(Encoding.ASCII.GetBytes("data"));
            writer.Write(pcm16.Length);
            writer.Write(pcm16);
        }

        return stream.ToArray();
    }

    public static byte[] BuildWav(ReadOnlySpan<short> pcm16)
    {
        return BuildWav(Pcm16ToBytes(pcm16));
    }
}
