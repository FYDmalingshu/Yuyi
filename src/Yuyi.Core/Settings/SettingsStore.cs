using System.Text.Encodings.Web;
using System.Text.Json;
using Yuyi.Core.Logging;

namespace Yuyi.Core.Settings;

public sealed class SettingsStore<T> where T : class, new()
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private readonly object _gate = new();

    public SettingsStore(string filePath) => FilePath = filePath;

    public string FilePath { get; }

    public T Load()
    {
        lock (_gate)
        {
            try
            {
                if (!File.Exists(FilePath)) return new T();
                var json = File.ReadAllText(FilePath);
                return JsonSerializer.Deserialize<T>(json, Options) ?? new T();
            }
            catch (Exception ex)
            {
                AppLog.Error("settings load failed; using defaults", ex);
                try
                {
                    var backup = FilePath + ".corrupt-" + DateTime.Now.ToString("yyyyMMdd-HHmmss");
                    File.Copy(FilePath, backup, true);
                }
                catch { }
                return new T();
            }
        }
    }

    public void Save(T value)
    {
        lock (_gate)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            var json = JsonSerializer.Serialize(value, Options);
            var temp = FilePath + ".tmp";
            File.WriteAllText(temp, json);
            File.Move(temp, FilePath, true);
        }
    }
}
