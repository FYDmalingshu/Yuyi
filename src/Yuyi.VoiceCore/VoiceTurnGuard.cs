using Yuyi.Core.Pipeline;

namespace Yuyi.VoiceCore;

/// <summary>
/// Suppresses two voice-module failure modes: a local ASR result looping the same
/// transcript, and the microphone picking up the English TTS that was just played.
/// It is deliberately conservative so short intentional repeats remain possible.
/// </summary>
public sealed class VoiceTurnGuard
{
    private static readonly TimeSpan EchoWindow = TimeSpan.FromSeconds(5);
    private const int MinimumEchoLength = 8;

    private readonly TranscriptRepeatGuard _repeatGuard = new();
    private string _lastTranslation = "";
    private DateTimeOffset _lastPlaybackFinished = default;

    public bool ShouldSuppress(string? transcript, string engineId, DateTimeOffset now)
    {
        if (string.IsNullOrWhiteSpace(transcript)) return false;

        var normalized = Normalize(transcript);
        if (normalized.Length >= MinimumEchoLength &&
            _lastTranslation.Length > 0 &&
            normalized == _lastTranslation &&
            now - _lastPlaybackFinished <= EchoWindow)
        {
            return true;
        }

        var localEngine = engineId.Equals("local-qwen3-asr", StringComparison.OrdinalIgnoreCase) ||
                          engineId.Equals("local-whisper", StringComparison.OrdinalIgnoreCase);
        return localEngine && _repeatGuard.ShouldSuppress(transcript, now);
    }

    public void Record(string? translation) => _lastTranslation = Normalize(translation);

    public void MarkPlaybackFinished(DateTimeOffset now) => _lastPlaybackFinished = now;

    private static string Normalize(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        var builder = new System.Text.StringBuilder(text.Length);
        foreach (var ch in text)
        {
            if (char.IsLetterOrDigit(ch)) builder.Append(char.ToLowerInvariant(ch));
        }
        return builder.ToString();
    }
}

public sealed class VoiceTurnSuppressedException : Exception
{
    public VoiceTurnSuppressedException(string transcript)
        : base("检测到重复或回声语音，已忽略。如果确实需要重复，请稍后再按一次。")
    {
        Transcript = transcript;
    }

    public string Transcript { get; }
}
