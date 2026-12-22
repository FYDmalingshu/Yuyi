namespace Yuyi.Core;

/// <summary>All mutable application data lives below one per-user directory.</summary>
public static class AppPaths
{
    public static string Root
    {
        get
        {
            var overridden = Environment.GetEnvironmentVariable("YUYI_HOME");
            if (!string.IsNullOrWhiteSpace(overridden))
            {
                return Path.GetFullPath(overridden);
            }

            // Optional portable mode: place an empty "portable.flag" next to Yuyi.exe.
            if (File.Exists(Path.Combine(AppContext.BaseDirectory, "portable.flag")))
            {
                return Path.Combine(AppContext.BaseDirectory, "userdata");
            }

            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Yuyi");
        }
    }

    public static string SettingsFile => Path.Combine(Root, "settings.json");
    public static string VoiceSettingsFile => Path.Combine(Root, "voice-settings.json");
    public static string LogsDirectory => Path.Combine(Root, "logs");
    public static string CacheDirectory => Path.Combine(Root, "cache");
    public static string ComponentsDirectory => Path.Combine(Root, "components");
    public static string ModelsDirectory => Path.Combine(Root, "models");
    public static string RuntimesDirectory => Path.Combine(Root, "runtimes");
    public static string TempDirectory => Path.Combine(Root, "temp");

    public static void EnsureCreated()
    {
        Directory.CreateDirectory(Root);
        Directory.CreateDirectory(LogsDirectory);
        Directory.CreateDirectory(CacheDirectory);
        Directory.CreateDirectory(TempDirectory);
    }
}
