using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Yuyi.Core.Memory;

public sealed class TranslationMemoryEntry
{
    public string Source { get; set; } = "";
    public string Translation { get; set; } = "";
    public string SourceLanguage { get; set; } = "";
    public string TargetLanguage { get; set; } = "";
}

public sealed class TranslationMemoryDocument
{
    public string Kind { get; set; } = "yuyi-translation-memory";
    public int Version { get; set; } = 1;
    public List<TranslationMemoryEntry> Entries { get; set; } = new();
}

/// <summary>
/// User-confirmed whole-sentence translations. Only exact normalized source matches are reused;
/// this is a local phrase memory, not model training and not ASR correction.
/// </summary>
public static class TranslationMemoryStore
{
    private static readonly object Gate = new();
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        PropertyNameCaseInsensitive = true,
    };
    private static readonly Regex Whitespace = new(@"\s+", RegexOptions.Compiled);

    public static string FilePath => Path.Combine(AppPaths.Root, "translation-memory.json");

    public static string NormalizeSource(string? source)
    {
        var text = Whitespace.Replace((source ?? "").Trim().ToLowerInvariant(), " ");
        return text.TrimEnd(' ', '.', ',', '?', '!', ';', ':', '。', '，', '？', '！', '；', '：', '…', '”', '’');
    }

    public static IReadOnlyList<TranslationMemoryEntry> Load()
    {
        lock (Gate)
        {
            try
            {
                if (!File.Exists(FilePath)) return Array.Empty<TranslationMemoryEntry>();
                var doc = JsonSerializer.Deserialize<TranslationMemoryDocument>(File.ReadAllText(FilePath), JsonOptions);
                return doc?.Entries is { } entries
                    ? entries.Where(x => x is not null && !string.IsNullOrWhiteSpace(x.Source) && !string.IsNullOrWhiteSpace(x.Translation)).ToList()
                    : Array.Empty<TranslationMemoryEntry>();
            }
            catch { return Array.Empty<TranslationMemoryEntry>(); }
        }
    }

    public static void Save(IEnumerable<TranslationMemoryEntry> entries)
    {
        lock (Gate)
        {
            Directory.CreateDirectory(AppPaths.Root);
            var doc = new TranslationMemoryDocument
            {
                Entries = entries.Where(x => !string.IsNullOrWhiteSpace(x.Source) && !string.IsNullOrWhiteSpace(x.Translation))
                    .Select(x => new TranslationMemoryEntry
                    {
                        Source = x.Source.Trim(),
                        Translation = x.Translation.Trim(),
                        SourceLanguage = x.SourceLanguage,
                        TargetLanguage = x.TargetLanguage,
                    }).ToList(),
            };
            var temp = FilePath + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(doc, JsonOptions));
            File.Move(temp, FilePath, overwrite: true);
        }
    }

    public static bool TryLookup(string source, string sourceLanguage, string targetLanguage, out string translation)
    {
        translation = "";
        var normalized = NormalizeSource(source);
        if (normalized.Length == 0) return false;
        foreach (var entry in Load())
        {
            if (!string.Equals(NormalizeSource(entry.Source), normalized, StringComparison.Ordinal)) continue;
            if (!string.Equals(entry.SourceLanguage ?? "", sourceLanguage ?? "", StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(entry.TargetLanguage ?? "", targetLanguage ?? "", StringComparison.OrdinalIgnoreCase)) continue;
            translation = entry.Translation;
            return true;
        }

        return false;
    }

    public static string ExportJson(IEnumerable<TranslationMemoryEntry> entries)
    {
        var doc = new TranslationMemoryDocument
        {
            Entries = entries.Select(x => new TranslationMemoryEntry
            {
                Source = x.Source.Trim(),
                Translation = x.Translation.Trim(),
                SourceLanguage = x.SourceLanguage,
                TargetLanguage = x.TargetLanguage,
            }).ToList(),
        };
        return JsonSerializer.Serialize(doc, JsonOptions);
    }

    public static List<TranslationMemoryEntry> ParseJson(string json)
    {
        if (string.IsNullOrWhiteSpace(json)) throw new InvalidDataException("文件是空的。");
        TranslationMemoryDocument? doc;
        try { doc = JsonSerializer.Deserialize<TranslationMemoryDocument>(json, JsonOptions); }
        catch (JsonException ex) { throw new InvalidDataException("不是有效的翻译记忆 JSON 文件。", ex); }
        if (doc is null) throw new InvalidDataException("不是有效的翻译记忆文件。");
        if (doc.Kind != "yuyi-translation-memory" || doc.Version != 1)
            throw new InvalidDataException("不是语译支持的翻译记忆格式。");
        var entries = doc.Entries ?? new();
        if (entries.Count > 5000) throw new InvalidDataException("翻译记忆条目过多，已拒绝导入。");
        var valid = new List<TranslationMemoryEntry>();
        foreach (var entry in entries)
        {
            if (entry is null) continue;
            var source = (entry.Source ?? "").Trim();
            var translation = (entry.Translation ?? "").Trim();
            if (source.Length == 0 || translation.Length == 0 || source.Length > 2000 || translation.Length > 2000) continue;
            var srcLang = (entry.SourceLanguage ?? "").Trim().ToLowerInvariant();
            var tgtLang = (entry.TargetLanguage ?? "").Trim().ToLowerInvariant();
            if (srcLang.Length == 0 || tgtLang.Length == 0) continue;
            valid.Add(new TranslationMemoryEntry
            {
                Source = source,
                Translation = translation,
                SourceLanguage = srcLang,
                TargetLanguage = tgtLang,
            });
        }
        return valid;
    }
}
