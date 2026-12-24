using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using Yuyi.Core.Settings;

namespace Yuyi.Core.Memory;

public static class RememberedTypes
{
    public const string Correction = "correction";
    public const string Memory = "memory";
    public const string Term = "term";

    public static string Normalize(string? type) => (type ?? "").Trim().ToLowerInvariant() switch
    {
        Correction => Correction,
        Term => Term,
        _ => Memory,
    };
}

public sealed class TranslationMemoryEntry
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Type { get; set; } = RememberedTypes.Memory;
    public string Source { get; set; } = "";
    public string Translation { get; set; } = "";
    public string SourceLanguage { get; set; } = "";
    public string TargetLanguage { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.Now;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.Now;
}

public sealed class TranslationMemoryDocument
{
    public string Kind { get; set; } = "yuyi-remembered";
    public int Version { get; set; } = 1;
    public List<TranslationMemoryEntry> Entries { get; set; } = new();
}

public sealed record MemoryConflict(
    string Source,
    string SourceLanguage,
    string TargetLanguage,
    IReadOnlyList<TranslationMemoryEntry> Entries)
{
    public string Message => $"《{Source}》有冲突翻译内容";
}

/// <summary>
/// User-curated local translation knowledge: manual sentence corrections, remembered
/// sentences and fixed terms. Corrections and sentence memories can be used before the
/// translation engine; terms are only a guidance list for LLM translation.
/// </summary>
public static class TranslationMemoryStore
{
    private const string DocumentKind = "yuyi-remembered";
    private static readonly object Gate = new();
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        PropertyNameCaseInsensitive = true,
    };
    private static readonly Regex Whitespace = new(@"\s+", RegexOptions.Compiled);
    private static List<TranslationMemoryEntry>? _cache;
    private static DateTime _cacheWriteTimeUtc;
    private static string _cachePath = "";

    public static string FilePath => Path.Combine(AppPaths.Root, "language-data", "memory", "remembered.json");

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
                if (!File.Exists(FilePath))
                {
                    _cache = new List<TranslationMemoryEntry>();
                    _cacheWriteTimeUtc = DateTime.MinValue;
                    _cachePath = FilePath;
                    return Array.Empty<TranslationMemoryEntry>();
                }

                var writeTime = File.GetLastWriteTimeUtc(FilePath);
                if (_cache is not null && _cachePath == FilePath && _cacheWriteTimeUtc == writeTime)
                    return CloneEntries(_cache);

                var doc = JsonSerializer.Deserialize<TranslationMemoryDocument>(File.ReadAllText(FilePath), JsonOptions);
                var loaded = NormalizeEntries(doc?.Entries);
                _cache = loaded;
                _cacheWriteTimeUtc = writeTime;
                _cachePath = FilePath;
                return CloneEntries(loaded);
            }
            catch
            {
                return Array.Empty<TranslationMemoryEntry>();
            }
        }
    }

    public static void Save(IEnumerable<TranslationMemoryEntry> entries)
    {
        lock (Gate)
        {
            var normalized = NormalizeEntries(entries);
            // Lazy creation: do not create language-data files until the user actually stores something.
            if (normalized.Count == 0)
            {
                try { if (File.Exists(FilePath)) File.Delete(FilePath); } catch { }
                _cache = new List<TranslationMemoryEntry>();
                _cacheWriteTimeUtc = DateTime.MinValue;
                _cachePath = FilePath;
                return;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            var doc = new TranslationMemoryDocument
            {
                Kind = DocumentKind,
                Version = 1,
                Entries = normalized,
            };
            var temp = FilePath + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(doc, JsonOptions));
            File.Move(temp, FilePath, overwrite: true);
            _cache = CloneEntries(normalized);
            _cachePath = FilePath;
            try { _cacheWriteTimeUtc = File.GetLastWriteTimeUtc(FilePath); }
            catch { _cacheWriteTimeUtc = DateTime.UtcNow; }
        }
    }

    /// <summary>
    /// Exact-sentence lookup before the translation engine. Manual corrections have priority,
    /// then remembered whole sentences. Terms are never used as whole-sentence replacements.
    /// </summary>
    public static bool TryLookup(string source, string sourceLanguage, string targetLanguage, out string translation)
        => TryLookup(source, sourceLanguage, targetLanguage, out translation, out _);

    public static bool TryLookup(string source, string sourceLanguage, string targetLanguage, out string translation, out string matchedType)
    {
        translation = "";
        matchedType = "";
        var normalized = NormalizeSource(source);
        if (normalized.Length == 0) return false;
        var entries = Load();
        foreach (var wantedType in new[] { RememberedTypes.Correction, RememberedTypes.Memory })
        {
            foreach (var entry in entries)
            {
                if (!string.Equals(RememberedTypes.Normalize(entry.Type), wantedType, StringComparison.Ordinal)) continue;
                if (!string.Equals(NormalizeSource(entry.Source), normalized, StringComparison.Ordinal)) continue;
                if (!string.Equals(entry.SourceLanguage ?? "", sourceLanguage ?? "", StringComparison.OrdinalIgnoreCase) ||
                    !string.Equals(entry.TargetLanguage ?? "", targetLanguage ?? "", StringComparison.OrdinalIgnoreCase)) continue;
                translation = entry.Translation;
                matchedType = wantedType;
                return true;
            }
        }
        return false;
    }

    public static IReadOnlyList<GlossaryTerm> GetGlossary(string sourceLanguage, string targetLanguage) =>
        Load()
            .Where(x => string.Equals(RememberedTypes.Normalize(x.Type), RememberedTypes.Term, StringComparison.Ordinal) &&
                        string.Equals(x.SourceLanguage, sourceLanguage, StringComparison.OrdinalIgnoreCase) &&
                        string.Equals(x.TargetLanguage, targetLanguage, StringComparison.OrdinalIgnoreCase))
            .Select(x => new GlossaryTerm { Source = x.Source, Target = x.Translation })
            .ToList();

    public static void SetGlossary(IEnumerable<GlossaryTerm> terms, string sourceLanguage, string targetLanguage)
    {
        var entries = Load().ToList();
        entries.RemoveAll(x => string.Equals(RememberedTypes.Normalize(x.Type), RememberedTypes.Term, StringComparison.Ordinal) &&
                               string.Equals(x.SourceLanguage, sourceLanguage, StringComparison.OrdinalIgnoreCase) &&
                               string.Equals(x.TargetLanguage, targetLanguage, StringComparison.OrdinalIgnoreCase));
        var now = DateTimeOffset.Now;
        foreach (var term in terms)
        {
            var source = (term.Source ?? "").Trim();
            var target = (term.Target ?? "").Trim();
            if (source.Length == 0 || target.Length == 0) continue;
            entries.Add(new TranslationMemoryEntry
            {
                Type = RememberedTypes.Term,
                Source = source,
                Translation = target,
                SourceLanguage = sourceLanguage,
                TargetLanguage = targetLanguage,
                CreatedAt = now,
                UpdatedAt = now,
            });
        }
        Save(entries);
    }

    /// <summary>Detects the same source appearing with different targets across any remembered types.</summary>
    public static IReadOnlyList<MemoryConflict> FindConflicts()
    {
        var groups = new Dictionary<string, List<TranslationMemoryEntry>>(StringComparer.Ordinal);
        foreach (var entry in Load())
        {
            var key = $"{NormalizeSource(entry.Source)}\u001f{entry.SourceLanguage.ToLowerInvariant()}\u001f{entry.TargetLanguage.ToLowerInvariant()}";
            if (!groups.TryGetValue(key, out var list)) groups[key] = list = new List<TranslationMemoryEntry>();
            list.Add(entry);
        }

        var result = new List<MemoryConflict>();
        foreach (var group in groups.Values)
        {
            var distinctTargets = group.Select(x => x.Translation.Trim()).Distinct(StringComparer.Ordinal).ToList();
            if (distinctTargets.Count <= 1) continue;
            var first = group[0];
            result.Add(new MemoryConflict(first.Source, first.SourceLanguage, first.TargetLanguage, group.ToList()));
        }
        return result;
    }

    public static string ExportJson(IEnumerable<TranslationMemoryEntry> entries)
    {
        var doc = new TranslationMemoryDocument
        {
            Kind = DocumentKind,
            Version = 1,
            Entries = NormalizeEntries(entries),
        };
        return JsonSerializer.Serialize(doc, JsonOptions);
    }

    public static List<TranslationMemoryEntry> ParseJson(string json)
    {
        if (string.IsNullOrWhiteSpace(json)) throw new InvalidDataException("文件是空的。");
        TranslationMemoryDocument? doc;
        try { doc = JsonSerializer.Deserialize<TranslationMemoryDocument>(json, JsonOptions); }
        catch (JsonException ex) { throw new InvalidDataException("不是有效的本地记忆 JSON 文件。", ex); }
        if (doc is null) throw new InvalidDataException("不是有效的本地记忆文件。");
        if ((doc.Kind != DocumentKind && doc.Kind != "yuyi-translation-memory") || doc.Version != 1)
            throw new InvalidDataException("不是语译支持的本地记忆格式。");
        var entries = doc.Entries ?? new();
        if (entries.Count > 5000) throw new InvalidDataException("本地记忆条目过多，已拒绝导入。");
        var valid = new List<TranslationMemoryEntry>();
        foreach (var entry in NormalizeEntries(entries))
        {
            if (entry.Source.Length > 2000 || entry.Translation.Length > 2000) continue;
            valid.Add(entry);
        }
        return valid;
    }

    private static List<TranslationMemoryEntry> NormalizeEntries(IEnumerable<TranslationMemoryEntry>? entries)
    {
        var result = new List<TranslationMemoryEntry>();
        if (entries is null) return result;
        var now = DateTimeOffset.Now;
        foreach (var entry in entries)
        {
            if (entry is null) continue;
            var source = (entry.Source ?? "").Trim();
            var translation = (entry.Translation ?? "").Trim();
            var sourceLanguage = (entry.SourceLanguage ?? "").Trim().ToLowerInvariant();
            var targetLanguage = (entry.TargetLanguage ?? "").Trim().ToLowerInvariant();
            if (source.Length == 0 || translation.Length == 0 || sourceLanguage.Length == 0 || targetLanguage.Length == 0) continue;
            result.Add(new TranslationMemoryEntry
            {
                Id = string.IsNullOrWhiteSpace(entry.Id) ? Guid.NewGuid().ToString("N") : entry.Id,
                Type = RememberedTypes.Normalize(entry.Type),
                Source = source,
                Translation = translation,
                SourceLanguage = sourceLanguage,
                TargetLanguage = targetLanguage,
                CreatedAt = entry.CreatedAt == default ? now : entry.CreatedAt,
                UpdatedAt = entry.UpdatedAt == default ? now : entry.UpdatedAt,
            });
        }
        return result;
    }

    private static List<TranslationMemoryEntry> CloneEntries(IEnumerable<TranslationMemoryEntry> entries) =>
        entries.Select(x => new TranslationMemoryEntry
        {
            Id = x.Id,
            Type = x.Type,
            Source = x.Source,
            Translation = x.Translation,
            SourceLanguage = x.SourceLanguage,
            TargetLanguage = x.TargetLanguage,
            CreatedAt = x.CreatedAt,
            UpdatedAt = x.UpdatedAt,
        }).ToList();
}
