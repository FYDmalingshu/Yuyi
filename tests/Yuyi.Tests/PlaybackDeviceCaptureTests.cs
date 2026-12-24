using System.Buffers.Binary;
using NAudio.Wave;
using Yuyi.Core.Audio;
using Yuyi.Core.Providers;
using Yuyi.Core.Settings;

namespace Yuyi.Tests;

public sealed class PlaybackDeviceCaptureTests
{
    [Fact]
    public void LoopbackResampler_Converts48kFloatStereoTo16kMono()
    {
        var format = WaveFormat.CreateIeeeFloatWaveFormat(48000, 2);
        var input = new float[480 * 2];
        Array.Fill(input, 0.5f);
        var bytes = new byte[input.Length * sizeof(float)];
        Buffer.BlockCopy(input, 0, bytes, 0, bytes.Length);

        var output = new LoopbackResampler(format).Process(bytes);

        Assert.InRange(output.Length, 158, 162);
        Assert.All(output, sample => Assert.InRange(sample, 0.49f, 0.51f));
    }

    [Fact]
    public void LoopbackResampler_Converts44kPcm16StereoTo16kMono()
    {
        var format = new WaveFormat(44100, 16, 2);
        var bytes = new byte[4410 * 4];
        for (var i = 0; i < 4410; i++)
        {
            BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(i * 4, 2), 16384);
            BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(i * 4 + 2, 2), 16384);
        }

        var output = new LoopbackResampler(format).Process(bytes);

        Assert.InRange(output.Length, 1598, 1602);
        Assert.All(output, sample => Assert.InRange(sample, 0.49f, 0.51f));
    }

    [Fact]
    public void SubtitleSettings_NormalizeKeepsPlaybackDeviceSource()
    {
        var settings = new AppSettings();
        settings.Subtitle.AudioSourceKind = "unknown";
        EngineCatalog.Normalize(settings);
        Assert.Equal(SubtitleCaptureModes.Window, settings.Subtitle.AudioSourceKind);

        settings.Subtitle.AudioSourceKind = SubtitleCaptureModes.PlaybackDevice;
        settings.Subtitle.CaptureOutputDeviceId = "test-device-id";
        settings.Subtitle.CaptureOutputDeviceName = "VoiceMeeter Input";
        EngineCatalog.Normalize(settings);
        Assert.Equal(SubtitleCaptureModes.PlaybackDevice, settings.Subtitle.AudioSourceKind);
        Assert.Equal("test-device-id", settings.Subtitle.CaptureOutputDeviceId);
        Assert.Equal("VoiceMeeter Input", settings.Subtitle.CaptureOutputDeviceName);
    }
}
