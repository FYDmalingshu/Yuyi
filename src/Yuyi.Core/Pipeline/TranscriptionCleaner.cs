using System.Text.RegularExpressions;

namespace Yuyi.Core.Pipeline;

/// <summary>
/// Removes common Whisper non-speech artifacts: music-only symbols, bracketed sound
/// annotations, well-known hallucination sentences, and long repeated loops. It is
/// deliberately conservative and leaves ordinary short speech alone.
/// </summary>
public static class TranscriptionCleaner
{
    private const string MusicSymbols = "♪♫♬♩♭♯🎵🎶";
    private static readonly Regex BracketedNoise = new(
        @"[\[\(]\s*(?:music|music playing|silence|blank[_\s-]*audio|applause|noise|inaudible)\s*[\]\)]",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex WordTokens = new(@"[\p{L}\p{N}']+", RegexOptions.Compiled);
    private static readonly HashSet<string> ShortWhisperArtifacts = new(StringComparer.OrdinalIgnoreCase)
    {
        "you", "the", "a", "an", "and", "to", "of", "in", "on", "is", "it",
        "we", "he", "she", "they", "that", "this",
        "oh", "ah", "uh", "um", "hmm", "mm", "mhm",
    };
    private static readonly HashSet<string> HallucinationLines = new(StringComparer.OrdinalIgnoreCase)
    {
        "thankyouforwatching",
        "thanksforwatching",
        "thankyouforwatchingthisvideo",
        "thanksforwatchingthisvideo",
        "pleasesubscribe",
        "subscribetomychannel",
        "likeandsubscribe",
        "subtitlesbytheamaraorgcommunity",
        "subtitlesbyamaraorg",
        "transcribedbyamaraorg",
        "amaraorg",
        "谢谢观看",
        "感谢观看",
        "感谢收看",
        "谢谢收看",
        "请订阅",
        "点赞订阅",
        "订阅频道",
        "字幕由amaraorg提供",
    };

    public static string Clean(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        var cleaned = text.Trim();
        cleaned = BracketedNoise.Replace(cleaned, " ");
        cleaned = RemoveMusicSymbols(cleaned);
        cleaned = Regex.Replace(cleaned, @"\s+", " ").Trim();
        if (cleaned.Length == 0) return "";
        if (!cleaned.Any(char.IsLetterOrDigit)) return "";

        var normalized = Normalize(cleaned);
        if (HallucinationLines.Contains(normalized)) return "";
        if (IsRepeatedLoop(cleaned)) return "";
        return cleaned;
    }

    /// <summary>
    /// Whisper can turn a very short click/UI/SFX sound into a confident single filler word.
    /// The shared VAD stops most non-speech segments; this is a second, deliberately narrow
    /// guard for the remaining short-single-word cases. It never applies to longer speech.
    /// </summary>
    public static bool IsLikelyWhisperShortArtifact(string? text, double durationSeconds)
    {
        if (durationSeconds <= 0 || durationSeconds > 0.8) return false;
        var cleaned = Clean(text);
        if (cleaned.Length == 0) return false;
        return ShortWhisperArtifacts.Contains(Normalize(cleaned));
    }

    private static string RemoveMusicSymbols(string text)
    {
        var builder = new System.Text.StringBuilder(text.Length);
        foreach (var ch in text)
        {
            if (MusicSymbols.Contains(ch)) continue;
            builder.Append(ch);
        }
        return builder.ToString();
    }

    private static string Normalize(string text) =>
        new(text.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());

    private static bool IsRepeatedLoop(string text)
    {
        var tokens = WordTokens.Matches(text).Select(x => x.Value.ToLowerInvariant()).ToList();
        if (tokens.Count < 6) return false;
        for (var block = 1; block <= 4 && block * 4 <= tokens.Count; block++)
        {
            var repeated = true;
            for (var i = block; i < tokens.Count; i++)
            {
                if (tokens[i] != tokens[i % block])
                {
                    repeated = false;
                    break;
                }
            }
            if (repeated && tokens.Count / block >= 4) return true;
        }
        return false;
    }
}
