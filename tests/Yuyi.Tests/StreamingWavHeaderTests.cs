using NAudio.Wave;
using Yuyi.VoiceCore;

namespace Yuyi.Tests;

public sealed class StreamingWavHeaderTests
{
    [Fact]
    public void StreamingWav_RepairReplacesPlaceholderSizesAndAllowsReading()
    {
        var pcm = new byte[4800];
        var wav = new byte[44 + pcm.Length];
        "RIFF"u8.CopyTo(wav);
        wav[4] = wav[5] = wav[6] = wav[7] = 0xFF;
        "WAVEfmt "u8.CopyTo(wav.AsSpan(8));
        BitConverter.GetBytes(16u).CopyTo(wav, 16);
        BitConverter.GetBytes((ushort)1).CopyTo(wav, 20);
        BitConverter.GetBytes((ushort)1).CopyTo(wav, 22);
        BitConverter.GetBytes(24000u).CopyTo(wav, 24);
        BitConverter.GetBytes(48000u).CopyTo(wav, 28);
        BitConverter.GetBytes((ushort)2).CopyTo(wav, 32);
        BitConverter.GetBytes((ushort)16).CopyTo(wav, 34);
        "data"u8.CopyTo(wav.AsSpan(36));
        wav[40] = wav[41] = wav[42] = wav[43] = 0xFF;
        pcm.CopyTo(wav, 44);

        Assert.True(StreamingWavHeader.Repair(wav));
        Assert.Equal((uint)(wav.Length - 8), BitConverter.ToUInt32(wav, 4));
        Assert.Equal((uint)pcm.Length, BitConverter.ToUInt32(wav, 40));
        Assert.False(StreamingWavHeader.Repair(wav));

        using var reader = new WaveFileReader(new MemoryStream(wav));
        Assert.Equal(24000, reader.WaveFormat.SampleRate);
        Assert.Equal(16, reader.WaveFormat.BitsPerSample);
        Assert.Equal(0.1, reader.TotalTime.TotalSeconds, 3);
    }
}
