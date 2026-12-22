namespace Yuyi.Core.Providers;

/// <summary>
/// Resolves the offline model/runtime directory. The default lives next to the portable
/// program folder (deleting that folder also removes the engines); the user may choose a
/// custom directory, which must then be cleaned up separately.
/// </summary>
public static class OfflineEnginePaths
{
    private static string _targetRoot = ComputeDefaultRoot();

    public static string DefaultRoot => ComputeDefaultRoot();
    public static string TargetRoot => _targetRoot;
    public static bool UsingLegacy { get; private set; }
    public static string Root => UsingLegacy ? AppPaths.Root : _targetRoot;

    public static string ModelsDirectory => Path.Combine(Root, "models");
    public static string RuntimesDirectory => Path.Combine(Root, "runtimes");
    public static string ComponentsDirectory => Path.Combine(Root, "components");

    public static bool IsCustom => !PathsEqual(_targetRoot, DefaultRoot);
    public static bool TargetInsideProgramDirectory => IsInsideProgramDirectory(_targetRoot);

    public static void Configure(string? configured)
    {
        var text = (configured ?? "").Trim();
        if (text.Length == 0)
        {
            _targetRoot = DefaultRoot;
            return;
        }

        try
        {
            var full = Path.GetFullPath(text);
            var root = Path.GetPathRoot(full);
            if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root) || File.Exists(full))
            {
                _targetRoot = DefaultRoot;
                return;
            }

            _targetRoot = full;
        }
        catch { _targetRoot = DefaultRoot; }
    }

    public static void SetLegacyFallback(bool active) => UsingLegacy = active;

    public static void EnsureCreated()
    {
        Directory.CreateDirectory(Root);
        Directory.CreateDirectory(ModelsDirectory);
        Directory.CreateDirectory(RuntimesDirectory);
        Directory.CreateDirectory(ComponentsDirectory);
    }

    public static bool IsInsideProgramDirectory(string path)
    {
        try
        {
            var program = Path.GetFullPath(AppContext.BaseDirectory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                + Path.DirectorySeparatorChar;
            var candidate = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                + Path.DirectorySeparatorChar;
            return candidate.StartsWith(program, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    public static bool PathsEqual(string? a, string? b)
    {
        try
        {
            return string.Equals(
                Path.GetFullPath(a ?? "").TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                Path.GetFullPath(b ?? "").TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    private static string ComputeDefaultRoot()
    {
        var home = Environment.GetEnvironmentVariable("YUYI_HOME");
        if (!string.IsNullOrWhiteSpace(home))
        {
            return Path.Combine(Path.GetFullPath(home), "engines");
        }

        if (File.Exists(Path.Combine(AppContext.BaseDirectory, "portable.flag")))
        {
            return Path.Combine(AppContext.BaseDirectory, "engines");
        }

        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Yuyi", "engines");
    }
}
