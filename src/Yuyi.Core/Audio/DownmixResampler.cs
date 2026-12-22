using System.Buffers.Binary;

namespace Yuyi.Core.Audio;

/// <summary>Turns WASAPI process-loopback PCM (44.1 kHz stereo 16-bit) into 16 kHz mono floats.</summary>
public sealed class DownmixResampler
{
    private const double Ratio = 44100.0 / 16000.0;
    private readonly List<float> _input = new();
    private double _position;

    public float[] Process(ReadOnlySpan<byte> pcm44100Stereo16)
    {
        if (_input.Capacity < _input.Count + pcm44100Stereo16.Length / 2) _input.Capacity = _input.Count + pcm44100Stereo16.Length / 2;
        for (var i = 0; i + 3 < pcm44100Stereo16.Length; i += 4)
        {
            var left = BinaryPrimitives.ReadInt16LittleEndian(pcm44100Stereo16.Slice(i, 2));
            var right = BinaryPrimitives.ReadInt16LittleEndian(pcm44100Stereo16.Slice(i + 2, 2));
            _input.Add((left + right) * 0.5f / 32768f);
        }

        var count = _input.Count;
        var output = new List<float>((int)(count / Ratio) + 4);
        while (_position + 1 < count)
        {
            var index = (int)_position;
            var fraction = (float)(_position - index);
            var value = _input[index] * (1 - fraction) + _input[index + 1] * fraction;
            output.Add(value);
            _position += Ratio;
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
}
