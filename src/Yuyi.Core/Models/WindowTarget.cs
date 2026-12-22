using System.Diagnostics;
using System.Text;

namespace Yuyi.Core.Models;

public sealed record WindowTarget(
    int ProcessId,
    nint Handle,
    string Title,
    string ProcessName,
    string ExecutablePath,
    bool IsMinimized = false,
    bool IsWindowlessProcess = false)
{
    public string DisplayLabel
    {
        get
        {
            if (IsWindowlessProcess) return $"{ProcessName} · PID {ProcessId}（后台/无窗口进程）";
            var title = string.IsNullOrWhiteSpace(Title) ? "无标题窗口" : Shorten(Title, 58);
            var suffix = IsMinimized ? " · 已最小化" : "";
            return $"{ProcessName} · {title}{suffix}";
        }
    }

    public override string ToString() => DisplayLabel;

    private static string Shorten(string value, int max)
    {
        var oneLine = value.Replace("\r", " ").Replace("\n", " ").Trim();
        return oneLine.Length <= max ? oneLine : oneLine[..(max - 1)] + "…";
    }
}

public static class WindowEnumerator
{
    private static readonly HashSet<string> SystemProcessNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "System", "Idle", "Registry", "Memory Compression", "Secure System", "smss", "csrss", "wininit",
        "services", "lsass", "winlogon", "fontdrvhost", "dwm", "sihost", "taskhostw", "ctfmon", "dllhost",
        "conhost", "svchost", "RuntimeBroker", "ApplicationFrameHost", "StartMenuExperienceHost",
        "SearchHost", "SearchIndexer", "MsMpEng", "NisSrv", "SecurityHealthService", "SecurityHealthSystray",
        "WmiPrvSE", "WUDFHost", "LsaIso", "MemCompression", "backgroundTaskHost", "CompPkgSrv", "smartscreen",
    };

    /// <summary>
    /// Enumerates top-level windows, including minimized and untitled ones. The optional
    /// background-process pass is a fallback for windows that cannot be discovered via EnumWindows
    /// (for example some UWP / launcher setups or hidden fullscreen windows).
    /// </summary>
    public static IReadOnlyList<WindowTarget> Enumerate(bool includeBackgroundProcesses = false)
    {
        var result = new List<WindowTarget>();
        var ownPid = Environment.ProcessId;
        var namesByPid = new Dictionary<int, string?>();
        Native.EnumWindows((hwnd, _) =>
        {
            try
            {
                if (!Native.IsWindowVisible(hwnd)) return true;
                Native.GetWindowThreadProcessId(hwnd, out var pid);
                if (pid == 0 || pid == ownPid) return true;
                var processId = (int)pid;
                if (!namesByPid.TryGetValue(processId, out var name))
                {
                    try { name = Process.GetProcessById(processId).ProcessName; }
                    catch { name = null; }
                    namesByPid[processId] = name;
                }
                if (string.IsNullOrWhiteSpace(name)) return true;
                if (name.Equals("ApplicationFrameHost", StringComparison.OrdinalIgnoreCase)) return true;
                var length = Native.GetWindowTextLengthW(hwnd);
                var title = string.Empty;
                if (length > 0)
                {
                    var sb = new StringBuilder(length + 1);
                    Native.GetWindowTextW(hwnd, sb, sb.Capacity);
                    title = sb.ToString().Trim();
                }
                var minimized = Native.IsIconic(hwnd);
                result.Add(new WindowTarget(processId, hwnd, title, name, "", minimized, false));
            }
            catch
            {
                // A window can disappear at any moment; skip it.
            }

            return true;
        }, 0);

        var selected = result
            .GroupBy(x => x.ProcessId)
            .Select(g => g.OrderByDescending(x => string.IsNullOrWhiteSpace(x.Title) ? 0 : 1)
                .ThenByDescending(x => x.Title.Length)
                .ThenBy(x => x.IsMinimized ? 1 : 0)
                .First())
            .ToList();

        if (includeBackgroundProcesses)
        {
            var existing = selected.Select(x => x.ProcessId).ToHashSet();
            var sessionId = -1;
            try { sessionId = Process.GetCurrentProcess().SessionId; } catch { }
            foreach (var process in Process.GetProcesses())
            {
                try
                {
                    var pid = process.Id;
                    var name = process.ProcessName;
                    if (pid == ownPid || existing.Contains(pid) || string.IsNullOrWhiteSpace(name)) continue;
                    if (sessionId >= 0 && process.SessionId != sessionId) continue;
                    if (SystemProcessNames.Contains(name)) continue;
                    selected.Add(new WindowTarget(pid, 0, "", name, "", false, true));
                    existing.Add(pid);
                }
                catch
                {
                    // Protected or already exited process; ignore.
                }
                finally
                {
                    process.Dispose();
                }
            }
        }

        return selected
            .OrderBy(x => x.IsWindowlessProcess ? 1 : 0)
            .ThenBy(x => x.ProcessName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(x => x.ProcessId)
            .ToList();
    }
}

internal static class Native
{
    internal delegate bool EnumWindowsProc(nint hWnd, nint lParam);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    internal static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, nint lParam);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    internal static extern bool IsWindowVisible(nint hWnd);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    internal static extern bool IsIconic(nint hWnd);

    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    internal static extern int GetWindowText(nint hWnd, StringBuilder text, int count);

    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "GetWindowTextW", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    internal static extern int GetWindowTextW(nint hWnd, StringBuilder text, int count);

    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    internal static extern int GetWindowTextLengthW(nint hWnd);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    internal static extern uint GetWindowThreadProcessId(nint hWnd, out uint processId);
}
