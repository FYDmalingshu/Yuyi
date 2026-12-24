using System.Text.Encodings.Web;
using System.Text.Json;
using Yuyi.Core.Pipeline;

namespace Yuyi.Core.Memory;

public sealed class LanguageHistoryDocument
{
    public string Kind { get; set; } = "yuyi-language-history";
    public int Version { get; set; } = 1;
    public List<CaptionEntry> Entries { get; set; } = new();
}

/// <summary>
/// Keeps only the most recent listening session (window audio, Windows Live Captions and
/// microphone speech are combined) in one local file. The file is created lazily when the
/// first completed entry is stored.
/// </summary>
public static class LanguageHistoryStore
{
    public const int MaxEntries = 40;
    private const string DocumentKind = "yuyi-language-history";
    private static readonly object Gate = new();
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        PropertyNameCaseInsensitive = true,
    };
    private static List<CaptionEntry>? _cache;
    private static DateTime _cacheWriteTimeUtc;
    private static string _cachePath = "";
    private static bool _newSession;

    public static string FilePath => Path.Combine(AppPaths.Root, "language-data", "history", "last-session.json");

    /// <summary>Raised after the current session is replaced or a completed entry is added.</summary>
    public static event Action? Changed;

    public static IReadOnlyList<CaptionEntry> Load()
    {
        lock (Gate)
        {
            if (_newSession) return Clone(_cache ?? new List<CaptionEntry>());
            return Clone(LoadCore());
        }
    }

    /// <summary>Starts a fresh in-memory session while keeping the old file as fallback until new content arrives.</summary>
    public static void BeginNewSession()
    {
        lock (Gate)
        {
            _cache = new List<CaptionEntry>();
            _newSession = true;
            _cacheWriteTimeUtc = DateTime.MinValue;
            _cachePath = FilePath;
        }
        NotifyChanged();
    }

    /// <summary>Adds or updates one completed entry; the newest session replaces the old file on first write.</summary>
    public static void Upsert(CaptionEntry entry)
    {
        lock (Gate)
        {
            var entries = _newSession ? new List<CaptionEntry>() : LoadCore().ToList();
            entries.RemoveAll(x => x.Id == entry.Id);
            entries.Insert(0, entry with { SourceLabel = string.IsNullOrWhiteSpace(entry.SourceLabel) ? CaptionSources.Window : entry.SourceLabel });
            if (entries.Count > MaxEntries) entries.RemoveRange(MaxEntries, entries.Count - MaxEntries);
            SaveCore(entries);
            _cache = entries;
            _newSession = false;
        }
        NotifyChanged();
    }

    public static void Clear()
    {
        lock (Gate)
        {
            _cache = new List<CaptionEntry>();
            _cacheWriteTimeUtc = DateTime.MinValue;
            _cachePath = FilePath;
            _newSession = false;
            try { if (File.Exists(FilePath)) File.Delete(FilePath); } catch { }
        }
        NotifyChanged();
    }

    private static void NotifyChanged()
    {
        try { Changed?.Invoke(); } catch { }
    }

    private static List<CaptionEntry> LoadCore()
    {
        try
        {
            if (!File.Exists(FilePath))
            {
                _cache = new List<CaptionEntry>();
                _cacheWriteTimeUtc = DateTime.MinValue;
                _cachePath = FilePath;
                return _cache;
            }

            var writeTime = File.GetLastWriteTimeUtc(FilePath);
            if (_cache is not null && _cachePath == FilePath && _cacheWriteTimeUtc == writeTime) return _cache;
            var doc = JsonSerializer.Deserialize<LanguageHistoryDocument>(File.ReadAllText(FilePath), JsonOptions);
            var entries = (doc?.Entries ?? new List<CaptionEntry>())
                .Where(x => x is not null && !string.IsNullOrWhiteSpace(x.Original))
                .OrderByDescending(x => x.Timestamp)
                .Take(MaxEntries)
                .Select(x => x with
                {
                    SourceLabel = string.IsNullOrWhiteSpace(x.SourceLabel) ? CaptionSources.Window : x.SourceLabel,
                })
                .ToList();
            _cache = entries;
            _cacheWriteTimeUtc = writeTime;
            _cachePath = FilePath;
            return entries;
        }
        catch
        {
            return new List<CaptionEntry>();
        }
    }

    private static void SaveCore(List<CaptionEntry> entries)
    {
        if (entries.Count == 0) return;
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        var doc = new LanguageHistoryDocument
        {
            Kind = DocumentKind,
            Version = 1,
            Entries = entries,
        };
        var temp = FilePath + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(doc, JsonOptions));
        File.Move(temp, FilePath, overwrite: true);
        _cachePath = FilePath;
        try { _cacheWriteTimeUtc = File.GetLastWriteTimeUtc(FilePath); }
        catch { _cacheWriteTimeUtc = DateTime.UtcNow; }
    }

    private static IReadOnlyList<CaptionEntry> Clone(IEnumerable<CaptionEntry> entries) =>
        entries.Select(x => x with { }).ToList();
}
