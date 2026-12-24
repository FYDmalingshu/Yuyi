namespace Yuyi.Core.Pipeline;

/// <summary>
/// Suppresses a local ASR result that repeats the previous accepted result in full.
/// It is intentionally conservative: short utterances may be repeated naturally, so
/// only longer normalized text repeated inside a short window is treated as a loop.
/// </summary>
public sealed class TranscriptRepeatGuard
{
    private static readonly TimeSpan RepeatWindow = TimeSpan.FromSeconds(15);
    private const int MinimumNormalizedLength = 12;

    private string _lastNormalized = "";
    private DateTimeOffset _lastAcceptedAt;

    public void Reset()
    {
        _lastNormalized = "";
        _lastAcceptedAt = default;
    }

    public bool ShouldSuppress(string? text, DateTimeOffset acceptedAt)
    {
        var normalized = Normalize(text);
        if (normalized.Length == 0)
        {
            return false;
        }

        var isDuplicate = normalized.Length >= MinimumNormalizedLength &&
                          normalized.Length >= _lastNormalized.Length &&
                          _lastNormalized.Length > 0 &&
                          normalized == _lastNormalized &&
                          acceptedAt - _lastAcceptedAt <= RepeatWindow;
        if (isDuplicate)
        {
            return true;
        }

        _lastNormalized = normalized;
        _lastAcceptedAt = acceptedAt;
        return false;
    }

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
