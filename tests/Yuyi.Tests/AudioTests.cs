using System.Buffers.Binary;
using System.Text;
using Yuyi.Core.Audio;

namespace Yuyi.Tests;

public sealed class AudioTests
{
    private const int Rate = 16000;

    private static float[] Tone(double seconds, double frequency = 440, double amplitude = 0.22)
    {
        var count = (int)(seconds * Rate);
        var samples = new float[count];
        for (var i = 0; i < count; i++) samples[i] = (float)(Math.Sin(2 * Math.PI * frequency * i / Rate) * amplitude);
        return samples;
    }

    private static float[] Silence(double seconds) => new float[(int)(seconds * Rate)];

    private static float[] Mix(float[] first, float[] second)
    {
        var length = Math.Min(first.Length, second.Length);
        var mixed = new float[length];
        for (var i = 0; i < length; i++) mixed[i] = first[i] + second[i];
        return mixed;
    }

    private static short[] Pcm(params float[][] parts) => AudioMath.FloatToNormalizedPcm16(parts.SelectMany(x => x).ToArray());

    [Fact]
    public void BuildWav_WritesValidPcmHeader()
    {
        var wav = AudioMath.BuildWav(new short[] { 1, 2, 3 });
        Assert.Equal("RIFF", Encoding.ASCII.GetString(wav, 0, 4));
        Assert.Equal(36 + 6, BinaryPrimitives.ReadInt32LittleEndian(wav.AsSpan(4, 4)));
        Assert.Equal("WAVE", Encoding.ASCII.GetString(wav, 8, 4));
        Assert.Equal(1, BinaryPrimitives.ReadInt16LittleEndian(wav.AsSpan(20, 2)));
        Assert.Equal(1, BinaryPrimitives.ReadInt16LittleEndian(wav.AsSpan(22, 2)));
        Assert.Equal(16000, BinaryPrimitives.ReadInt32LittleEndian(wav.AsSpan(24, 4)));
        Assert.Equal(16, BinaryPrimitives.ReadInt16LittleEndian(wav.AsSpan(34, 2)));
        Assert.Equal(6, BinaryPrimitives.ReadInt32LittleEndian(wav.AsSpan(40, 4)));
    }

    [Fact]
    public void Resampler_Converts44100StereoTo16kMonoWithCorrectLength()
    {
        var resampler = new DownmixResampler();
        var bytes = new byte[44100 * 4];
        for (var i = 0; i < 44100; i++)
        {
            var value = (short)(Math.Sin(2 * Math.PI * 440 * i / 44100.0) * 8000);
            BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(i * 4, 2), value);
            BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(i * 4 + 2, 2), value);
        }

        var output = resampler.Process(bytes);
        Assert.InRange(output.Length, 15994, 16006);
        Assert.True(AudioMath.RmsDb(output) > -35);
        var tail = resampler.Process(new byte[44100 * 4 / 2]);
        Assert.True(tail.Length > 7000);
    }

    [Fact]
    public void TrimForPushToTalk_RemovesLeadingAndTrailingSilence()
    {
        var pcm = Pcm(Silence(0.35), Tone(0.55), Silence(0.45));
        var trimmed = AudioMath.TrimForPushToTalk(pcm);
        var seconds = trimmed.Length / (double)Rate;
        Assert.InRange(seconds, 0.68, 1.02);
        Assert.True(AudioMath.Pcm16RmsDb(trimmed) > -28);
        Assert.Empty(AudioMath.TrimForPushToTalk(Pcm(Silence(1.2))));
        Assert.Empty(AudioMath.TrimForPushToTalk(Pcm(Silence(0.3), Tone(0.08), Silence(0.3))));
    }

    [Fact]
    public void Segmenter_EmitsOneUtteranceAndIgnoresSurroundingSilence()
    {
        var segmenter = new SpeechSegmenter(Rate, sensitivity: 55, endSilenceMs: 300, maxSegmentSeconds: 12);
        var segments = new List<short[]>();
        segmenter.SegmentCompleted += pcm => segments.Add(pcm);
        var all = Silence(0.6).Concat(Tone(0.6)).Concat(Silence(1.0)).ToArray();
        segmenter.Feed(all);
        segmenter.Flush();
        var segment = Assert.Single(segments);
        Assert.InRange(segment.Length / (double)Rate, 0.75, 1.15);
        Assert.True(AudioMath.Pcm16RmsDb(segment) > -25);
        Assert.Equal(1, segmenter.SegmentsEmitted);
    }

    [Fact]
    public void Segmenter_SplitsVeryLongSpeechAtMaxLength()
    {
        var segmenter = new SpeechSegmenter(Rate, sensitivity: 55, endSilenceMs: 300, maxSegmentSeconds: 1);
        var segments = new List<short[]>();
        segmenter.SegmentCompleted += pcm => segments.Add(pcm);
        segmenter.Feed(Tone(2.5));
        segmenter.Feed(Silence(0.6));
        segmenter.Flush();
        Assert.True(segments.Count >= 2, $"Expected multiple segments, got {segments.Count}");
        Assert.All(segments, s => Assert.InRange(s.Length, Rate / 5, Rate + 32));
    }

    [Fact]
    public void Segmenter_DoesNotEmitForSteadyLowLevelNoise()
    {
        var rng = new Random(7);
        var noise = new float[Rate * 3];
        for (var i = 0; i < noise.Length; i++) noise[i] = ((float)rng.NextDouble() * 2 - 1) * 0.0015f; // ~ -61 dBFS
        var segmenter = new SpeechSegmenter(Rate, 40, 400, 12);
        var segments = new List<short[]>();
        segmenter.SegmentCompleted += pcm => segments.Add(pcm);
        segmenter.Feed(noise);
        segmenter.Flush();
        Assert.Empty(segments);
    }

    [Fact]
    public void Segmenter_BreaksAtPausesOverContinuousBackgroundMusic()
    {
        const double musicAmplitude = 0.14; // about -20 dBFS: above the old "threshold - 4" silence floor
        const double speechAmplitude = 0.35;
        float[] Music(double seconds) => Tone(seconds, frequency: 220, amplitude: musicAmplitude);
        float[] Speech(double seconds) => Mix(Tone(seconds, frequency: 440, amplitude: speechAmplitude), Music(seconds));

        var all = Music(0.7)
            .Concat(Speech(0.7)).Concat(Music(0.7))
            .Concat(Speech(0.7)).Concat(Music(1.0)).ToArray();
        var segmenter = new SpeechSegmenter(Rate, sensitivity: 55, endSilenceMs: 300, maxSegmentSeconds: 10);
        var segments = new List<short[]>();
        segmenter.SegmentCompleted += pcm => segments.Add(pcm);
        segmenter.Feed(all);
        segmenter.Flush();

        Assert.Equal(2, segments.Count);
        Assert.All(segments, s => Assert.InRange(s.Length / (double)Rate, 0.65, 1.3));
    }

    [Fact]
    public void Segmenter_IgnoresContinuousLoudMusicWithoutSpeech()
    {
        var segmenter = new SpeechSegmenter(Rate, sensitivity: 55, endSilenceMs: 300, maxSegmentSeconds: 10);
        var segments = new List<short[]>();
        segmenter.SegmentCompleted += pcm => segments.Add(pcm);
        segmenter.Feed(Tone(3.0, frequency: 220, amplitude: 0.14));
        segmenter.Feed(Tone(3.0, frequency: 330, amplitude: 0.12));
        segmenter.Flush();
        Assert.Empty(segments);
    }
}
