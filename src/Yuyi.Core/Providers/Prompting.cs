using System.Text.RegularExpressions;
using System.Text;
using Yuyi.Core.Models;
using Yuyi.Core.Settings;

namespace Yuyi.Core.Providers;

public static partial class Prompting
{
    public static string BuildSystemPrompt(TranslationPurpose purpose, string sourceLanguage, string targetLanguage)
    {
        var source = Languages.EnglishName(sourceLanguage);
        var target = Languages.EnglishName(targetLanguage);
        return purpose == TranslationPurpose.SpokenDialogue
            ? $"You are a real-time interpreter for an online game voice chat. Translate the user's utterance from {source} to {target}. Output only one natural, concise spoken {target} line suitable for being read aloud by text-to-speech. No quotes, no notes, no explanations. Preserve intent, gaming callouts, names and numbers."
            : $"You are a professional subtitle translator for video games. Translate the user's text from {source} to {target}. Return only the translation, with no quotes, notes, or explanations. Keep it concise and natural for on-screen subtitles. Preserve names, slang, and tone where appropriate.";
    }

    public static string Clean(string? raw)
    {
        var text = (raw ?? "").Replace("\r\n", "\n").Trim();
        text = ThinkBlockRegex().Replace(text, "").Trim();
        if (text.StartsWith("```", StringComparison.Ordinal))
        {
            var firstNewline = text.IndexOf('\n');
            if (firstNewline >= 0) text = text[(firstNewline + 1)..];
            if (text.EndsWith("```", StringComparison.Ordinal)) text = text[..^3];
            text = text.Trim();
        }

        foreach (var prefix in new[] { "Translation:", "Translated text:", "译文:", "翻译:", "翻译结果:" })
        {
            if (text.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                text = text[prefix.Length..].Trim();
                break;
            }
        }

        if (text.Length >= 2)
        {
            var first = text[0];
            var last = text[^1];
            if ((first == '"' && last == '"') || (first == '“' && last == '”') || (first == '「' && last == '」'))
            {
                text = text[1..^1].Trim();
            }
        }

        return text;
    }

    public static string AppendGlossary(string prompt, IReadOnlyList<GlossaryTerm>? glossary)
    {
        if (glossary is null || glossary.Count == 0) return prompt;
        var sb = new StringBuilder(prompt);
        sb.AppendLine();
        sb.AppendLine("Fixed terminology (manual correction). These are hard requirements: whenever the source term appears, the translation must use exactly the specified target term, even if a more literal translation would normally be used:");
        foreach (var term in glossary)
        {
            sb.Append("- ").Append(term.Source).Append(" => ").AppendLine(term.Target);
        }

        return sb.ToString();
    }

    [GeneratedRegex(@"(?is)<think>.*?</think>")]
    private static partial Regex ThinkBlockRegex();
}
