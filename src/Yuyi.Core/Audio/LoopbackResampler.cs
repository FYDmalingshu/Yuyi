using System.Buffers.Binary;
using NAudio.Wave;

namespace Yuyi.Core.Audio;

/// <summary>
/// Converts a WASAPI playback-device mix format (often 48 kHz stereo float, but could be
/// PCM 16/24/32-bit) into the pipeline's 16 kHz mono float samples.
/// </summary>
public sealed class LoopbackResampler
{
    private const int TargetRate = 16000;
    private readonly int _channels;
    private readonly int _bytesPerSample;
    private readonly int _frameBytes;
    private readonly double _ratio;
    private readonly SampleKind _kind;
    private readonly List<float> _input = new();
    private double _position;

    private enum SampleKind { Int16, Int24, Int32, Float32 }

    public LoopbackResampler(WaveFormat format)
    {
        if (format.Channels <= 0) throw new InvalidOperationException("音频设备的声道数无效。");
        if (format.SampleRate <= 0) throw new InvalidOperationException("音频设备的采样率无效。");
        _channels = format.Channels;
        var bits = format.BitsPerSample;
        var isFloat = IsFloatFormat(format);
        _kind = (isFloat, bits) switch
        {
            (true, 32) => SampleKind.Float32,
            (false, 16) => SampleKind.Int16,
            (false, 24) => SampleKind.Int24,
            (false, 32) => SampleKind.Int32,
            _ => throw new InvalidOperationException($"不支持的播放设备音频格式：{format.SampleRate} Hz / {format.Channels} 声道 / {bits} 位 / {format.Encoding}。"),
        };
        _bytesPerSample = bits / 8;
        _frameBytes = _bytesPerSample * _channels;
        _ratio = (double)format.SampleRate / TargetRate;
    }

    public float[] Process(ReadOnlySpan<byte> data)
    {
        if (data.Length < _frameBytes) return Array.Empty<float>();
        for (var offset = 0; offset + _frameBytes <= data.Length; offset += _frameBytes)
        {
            var sum = 0f;
            for (var channel = 0; channel < _channels; channel++)
            {
                var sample = data.Slice(offset + channel * _bytesPerSample, _bytesPerSample);
                sum += ReadSample(sample);
            }
            _input.Add(sum / _channels);
        }

        var count = _input.Count;
        var output = new List<float>((int)(count / _ratio) + 4);
        while (_position + 1 < count)
        {
            var index = (int)_position;
            var fraction = (float)(_position - index);
            var value = _input[index] * (1 - fraction) + _input[index + 1] * fraction;
            output.Add(value);
            _position += _ratio;
        }

        var consumed = (int)_position;
        if (consumed > 0)
        {
            _input.RemoveRange(0, consumed);
            _position -= consumed;
        }
        return output.ToArray();
    }

    public void Reset()
    {
        _input.Clear();
        _position = 0;
    }

    private float ReadSample(ReadOnlySpan<byte> sample) =>
        _kind switch
        {
            SampleKind.Int16 => BinaryPrimitives.ReadInt16LittleEndian(sample) / 32768f,
            SampleKind.Int24 => ReadInt24(sample) / 8388608f,
            SampleKind.Int32 => BinaryPrimitives.ReadInt32LittleEndian(sample) / 2147483648f,
            SampleKind.Float32 => BitConverter.Int32BitsToSingle(BinaryPrimitives.ReadInt32LittleEndian(sample)),
            _ => 0f,
        };

    private static int ReadInt24(ReadOnlySpan<byte> sample)
    {
        var value = sample[0] | (sample[1] << 8) | (sample[2] << 16);
        return (value & 0x800000) != 0 ? value | unchecked((int)0xFF000000) : value;
    }

    private static bool IsFloatFormat(WaveFormat format)
    {
        if (format.Encoding == WaveFormatEncoding.IeeeFloat) return true;
        if (format is WaveFormatExtensible extensible)
        {
            var floatSubFormat = new Guid("00000003-0000-0010-8000-00aa00389b71");
            var pcmSubFormat = new Guid("00000001-0000-0010-8000-00aa00389b71");
            if (extensible.SubFormat == floatSubFormat) return true;
            if (extensible.SubFormat == pcmSubFormat) return false;
        }
        return false;
    }
}
