using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading.Channels;
using Yuyi.Core.Logging;

namespace Yuyi.Core.Providers;

/// <summary>
/// Reads recognized text from Windows 11's built-in Live Captions.
/// A short PowerShell 5.1/UI Automation helper reads only the system CaptionsTextBlock; the
/// helper is verified to see the complete Windows 11 accessibility tree on this machine.
/// The reader never prints or logs caption text, and it never opens, closes or changes the
/// recognition settings of Windows Live Captions. While capturing it temporarily minimizes
/// the native window (like LiveCaptions Translator) and restores it when capture stops.
/// Live Captions itself captures all system playback audio.
/// </summary>
public sealed class WindowsLiveCaptionsReader : IAsyncDisposable
{
    private const string ScriptResource = "Yuyi.Core.Providers.ReadLiveCaptions.ps1";
    private Process? _process;
    private Task? _pump;
    private Channel<string>? _sentences;
    private string? _scriptPath;
    private bool _disposed;
    private IntPtr _hiddenWindow;
    private long _originalExStyle;
    private bool _windowHidden;
    private const int CompleteStabilityDelayMs = 650;
    private const int DuplicateWindowSeconds = 8;
    private readonly object _pumpGate = new();
    private readonly Queue<(string Text, DateTime At)> _recentComplete = new();
    private string? _pendingCompleteText;
    private string? _pendingCompleteNormalized;
    private int _pendingCompleteGeneration;

    public string? LastAttachDiagnostic { get; private set; }

    /// <summary>The current, not-yet-finished caption sentence from Windows Live Captions. Never logged.</summary>
    public event Action<string>? PartialChanged;

    public static string ExePath => Path.Combine(Environment.SystemDirectory, "LiveCaptions.exe");

    public static bool IsAvailable => OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22621) && File.Exists(ExePath);

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        if (_process is not null) throw new InvalidOperationException("Windows 实时字幕读取器已经在运行。");
        Directory.CreateDirectory(AppPaths.TempDirectory);
        _scriptPath = Path.Combine(AppPaths.TempDirectory, "livecaptions-" + Guid.NewGuid().ToString("N") + ".ps1");
        try
        {
            await using (var resource = typeof(WindowsLiveCaptionsReader).Assembly.GetManifestResourceStream(ScriptResource)
                ?? throw new InvalidOperationException("缺少 Windows 实时字幕读取脚本资源。"))
            await using (var file = File.Create(_scriptPath))
            {
                await resource.CopyToAsync(file, cancellationToken).ConfigureAwait(false);
            }

            var powershell = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
            if (!File.Exists(powershell)) throw new InvalidOperationException("找不到 Windows PowerShell，无法读取 Windows 实时字幕。");
            var psi = new ProcessStartInfo
            {
                FileName = powershell,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
            };
            foreach (var argument in new[] { "-NoProfile", "-NonInteractive", "-STA", "-ExecutionPolicy", "Bypass", "-File", _scriptPath })
                psi.ArgumentList.Add(argument);

            var process = new Process { StartInfo = psi };
            _process = process;
            _sentences = Channel.CreateUnbounded<string>(new UnboundedChannelOptions
            {
                SingleReader = true,
                SingleWriter = true,
                AllowSynchronousContinuations = false,
            });
            var ready = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            process.Start();
            _pump = PumpAsync(process, _sentences.Writer, ready);
            await ready.Task.WaitAsync(TimeSpan.FromSeconds(15), cancellationToken).ConfigureAwait(false);
            HideSystemWindow();
        }
        catch (OperationCanceledException)
        {
            await DisposeAsync().ConfigureAwait(false);
            throw;
        }
        catch (TimeoutException ex)
        {
            LastAttachDiagnostic = "辅助进程 15 秒内没有返回 READY。";
            await DisposeAsync().ConfigureAwait(false);
            AppLog.Warn("Windows Live Captions helper failed: " + LastAttachDiagnostic);
            throw new InvalidOperationException(MessageNoWindow + "（诊断：" + LastAttachDiagnostic + "）", ex);
        }
        catch (Exception ex)
        {
            LastAttachDiagnostic = ex.Message;
            await DisposeAsync().ConfigureAwait(false);
            AppLog.Warn("Windows Live Captions helper failed: " + LastAttachDiagnostic);
            throw new InvalidOperationException(MessageNoWindow + "（诊断：" + LastAttachDiagnostic + "）", ex);
        }
    }

    private const string MessageNoWindow =
        "没有找到正在运行的 Windows 实时字幕。请先按 Win+Ctrl+L 打开“实时字幕”，确认已下载对应语言的语音识别文件，并把实时字幕的源语言设为与语译一致（默认英语），然后再回来点“开始监听”。";

    private static string NormalizeForComparison(string? sentence)
    {
        if (string.IsNullOrWhiteSpace(sentence)) return "";
        var normalized = WindowsLiveCaptionsText.CollapseWhitespace(sentence);
        return normalized.Trim().Trim('"', '\'', '“', '”', '‘', '’', '「', '」').ToLowerInvariant();
    }

    private async Task PumpAsync(Process process, ChannelWriter<string> writer, TaskCompletionSource<bool> ready)
    {
        try
        {
            var errorTask = process.StandardError.ReadToEndAsync();
            string? lastSnapshot = null;
            var lastComplete = "";
            var lastPartial = "";
            var readyReceived = false;
            string? line;
            while ((line = await process.StandardOutput.ReadLineAsync().ConfigureAwait(false)) is not null)
            {
                if (!readyReceived)
                {
                    if (!string.Equals(line, "READY", StringComparison.Ordinal)) continue;
                    readyReceived = true;
                    ready.TrySetResult(true);
                    continue;
                }

                string snapshot;
                try { snapshot = Encoding.UTF8.GetString(Convert.FromBase64String(line)); }
                catch (FormatException ex)
                {
                    throw new InvalidOperationException("Windows 实时字幕辅助进程返回了无法识别的数据。", ex);
                }

                if (lastSnapshot is null)
                {
                    // The pre-existing caption text is the baseline: never translate old captions on start.
                    lastSnapshot = snapshot;
                    lastComplete = NormalizeForComparison(WindowsLiveCaptionsText.ExtractLatestCompleteSentence(snapshot));
                    lastPartial = NormalizeForComparison(WindowsLiveCaptionsText.ExtractCurrentPartial(snapshot));
                    ResetCompleteHistory(lastComplete);
                    continue;
                }

                if (string.Equals(snapshot, lastSnapshot, StringComparison.Ordinal)) continue;
                lastSnapshot = snapshot;
                var sentence = WindowsLiveCaptionsText.ExtractLatestCompleteSentence(snapshot);
                if (!string.IsNullOrWhiteSpace(sentence))
                {
                    var normalized = NormalizeForComparison(sentence);
                    if (normalized.Length > 0 && !string.Equals(normalized, lastComplete, StringComparison.Ordinal))
                    {
                        lastComplete = normalized;
                        lastPartial = "";
                        ConsiderCompleteCandidate(sentence, normalized, writer);
                        // Wait for a revision-free pause; if a new partial is already visible,
                        // the pending complete sentence owns the current display until it commits.
                        continue;
                    }
                }

                lock (_pumpGate)
                {
                    if (_pendingCompleteNormalized is not null) continue;
                }

                var partial = WindowsLiveCaptionsText.ExtractCurrentPartial(snapshot);
                if (string.IsNullOrWhiteSpace(partial))
                {
                    lastPartial = "";
                    continue;
                }

                var partialNormalized = NormalizeForComparison(partial);
                if (partialNormalized.Length == 0 ||
                    string.Equals(partialNormalized, lastPartial, StringComparison.Ordinal) ||
                    string.Equals(partialNormalized, lastComplete, StringComparison.Ordinal)) continue;
                lastPartial = partialNormalized;
                PartialChanged?.Invoke(partial.Trim());
            }

            var error = (await errorTask.ConfigureAwait(false)).Trim();
            if (!readyReceived)
            {
                ready.TrySetException(new InvalidOperationException("Windows 实时字幕辅助进程没有就绪。" + (error.Length > 0 ? " " + error : "")));
            }
            else
            {
                writer.TryComplete(new InvalidOperationException("Windows 实时字幕窗口已关闭或无法读取。请重新打开 Windows 实时字幕后再开始监听。"));
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            if (!ready.Task.IsCompleted) ready.TrySetException(ex);
            writer.TryComplete(ex);
        }
    }

    private void ResetCompleteHistory(string lastComplete)
    {
        lock (_pumpGate)
        {
            _recentComplete.Clear();
            _pendingCompleteText = null;
            _pendingCompleteNormalized = null;
            _pendingCompleteGeneration++;
            if (!string.IsNullOrEmpty(lastComplete)) _recentComplete.Enqueue((lastComplete, DateTime.UtcNow));
        }
    }

    private bool ConsiderCompleteCandidate(string sentence, string normalized, ChannelWriter<string> writer)
    {
        lock (_pumpGate)
        {
            var now = DateTime.UtcNow;
            if (_recentComplete.Any(x =>
                    (now - x.At).TotalSeconds <= DuplicateWindowSeconds &&
                    WindowsLiveCaptionsText.IsNearDuplicate(x.Text, normalized)))
                return false;

            if (string.Equals(_pendingCompleteNormalized, normalized, StringComparison.Ordinal)) return true;
            _pendingCompleteText = sentence.Trim();
            _pendingCompleteNormalized = normalized;
            var generation = ++_pendingCompleteGeneration;
            _ = CommitCompleteCandidateAfterDelayAsync(generation, writer);
            return true;
        }
    }

    private async Task CommitCompleteCandidateAfterDelayAsync(int generation, ChannelWriter<string> writer)
    {
        await Task.Delay(CompleteStabilityDelayMs).ConfigureAwait(false);
        string? emit = null;
        lock (_pumpGate)
        {
            if (generation != _pendingCompleteGeneration || _pendingCompleteNormalized is null) return;
            emit = _pendingCompleteText;
            _recentComplete.Enqueue((_pendingCompleteNormalized, DateTime.UtcNow));
            while (_recentComplete.Count > 5) _recentComplete.Dequeue();
            _pendingCompleteText = null;
            _pendingCompleteNormalized = null;
        }

        if (!string.IsNullOrWhiteSpace(emit)) writer.TryWrite(emit);
    }

    /// <summary>Yields newly completed sentences; PartialChanged carries the unfinished sentence for live typing.</summary>
    public async IAsyncEnumerable<string> ReadAsync([EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var channel = _sentences ?? throw new InvalidOperationException("Windows 实时字幕读取器尚未启动。");
        await foreach (var sentence in channel.Reader.ReadAllAsync(cancellationToken).ConfigureAwait(false))
        {
            yield return sentence;
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        RestoreSystemWindow();
        var process = _process;
        _process = null;
        if (process is not null)
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch { }
            try { await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(1)).ConfigureAwait(false); } catch { }
            try { process.Dispose(); } catch { }
        }

        try { _sentences?.Writer.TryComplete(); } catch { }
        _sentences = null;
        try { if (_scriptPath is not null && File.Exists(_scriptPath)) File.Delete(_scriptPath); } catch { }
        _scriptPath = null;
    }

    private void HideSystemWindow()
    {
        try
        {
            var hwnd = FindWindowW("LiveCaptionsDesktopWindow", null);
            if (hwnd == IntPtr.Zero || !IsWindowVisible(hwnd) || IsIconic(hwnd)) return;
            _originalExStyle = GetWindowLongPtrW(hwnd, -20).ToInt64();
            _hiddenWindow = hwnd;
            _windowHidden = true;
            // Same order as LiveCaptions Translator: minimize first, then add WS_EX_TOOLWINDOW
            // so the taskbar/Alt+Tab entry goes away (setting the style before minimizing can
            // leave a visible taskbar button that the user can accidentally close).
            // UI Automation can still read CaptionsTextBlock while the window is minimized.
            ShowWindow(hwnd, 6); // SW_MINIMIZE
            SetWindowLongPtrW(hwnd, -20, new IntPtr(_originalExStyle | 0x00000080L));
            SetWindowPos(hwnd, IntPtr.Zero, 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0004 | 0x0010 | 0x0020);
            AppLog.Info("Windows Live Captions window minimized while capturing");
        }
        catch (Exception ex)
        {
            _windowHidden = false;
            _hiddenWindow = IntPtr.Zero;
            AppLog.Warn("could not minimize the Windows Live Captions window: " + ex.Message);
        }
    }

    private void RestoreSystemWindow()
    {
        if (!_windowHidden) return;
        _windowHidden = false;
        var hwnd = _hiddenWindow;
        _hiddenWindow = IntPtr.Zero;
        try
        {
            if (hwnd == IntPtr.Zero || !IsWindow(hwnd)) return;
            SetWindowLongPtrW(hwnd, -20, new IntPtr(_originalExStyle));
            SetWindowPos(hwnd, IntPtr.Zero, 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0004 | 0x0010 | 0x0020);
            ShowWindow(hwnd, 9); // SW_RESTORE
            AppLog.Info("Windows Live Captions window restored");
        }
        catch (Exception ex)
        {
            AppLog.Warn("could not restore the Windows Live Captions window: " + ex.Message);
        }
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr FindWindowW(string? className, string? windowName);

    [DllImport("user32.dll")]
    private static extern bool IsWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hwnd, int command);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hwnd, IntPtr insertAfter, int x, int y, int cx, int cy, uint flags);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtrW(IntPtr hwnd, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern IntPtr SetWindowLongPtrW(IntPtr hwnd, int index, IntPtr value);
}

/// <summary>Extracts the most recent sentence that ends with punctuation from a rolling live-caption string.</summary>
public static class WindowsLiveCaptionsText
{
    public static string CollapseWhitespace(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        return string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }

    public static string? ExtractLatestCompleteSentence(string? transcript)
    {
        if (string.IsNullOrWhiteSpace(transcript)) return null;
        var text = CollapseWhitespace(transcript);
        var last = FindLastBoundary(text, text.Length - 1);
        if (last < 0) return null;
        var previous = FindLastBoundary(text, last - 1);
        var start = previous + 1;
        var end = last + 1;
        while (end < text.Length && IsTrailingCloser(text[end])) end++;
        var sentence = text[start..end].Trim();
        if (sentence.Length == 0 || !sentence.Any(char.IsLetterOrDigit)) return null;
        return sentence;
    }

    /// <summary>The unfinished tail after the last completed sentence, used for typing-style live captions.</summary>
    public static string? ExtractCurrentPartial(string? transcript)
    {
        if (string.IsNullOrWhiteSpace(transcript)) return null;
        var text = CollapseWhitespace(transcript);
        var last = FindLastBoundary(text, text.Length - 1);
        var start = last + 1;
        while (start < text.Length && IsTrailingCloser(text[start])) start++;
        var partial = text[start..].Trim();
        if (partial.Length == 0 || !partial.Any(char.IsLetterOrDigit)) return null;
        return partial;
    }

    /// <summary>Detects near-identical revisions of the same rolling caption (punctuation/word endings may differ).</summary>
    public static bool IsNearDuplicate(string? a, string? b)
    {
        var x = CompactForDuplicate(a);
        var y = CompactForDuplicate(b);
        if (x.Length == 0 || y.Length == 0) return x.Length == y.Length;
        if (string.Equals(x, y, StringComparison.Ordinal)) return true;
        if (x.Length < 4 || y.Length < 4) return false;
        var shorter = Math.Min(x.Length, y.Length);
        var longer = Math.Max(x.Length, y.Length);
        if ((x.Contains(y, StringComparison.Ordinal) || y.Contains(x, StringComparison.Ordinal)) && shorter >= longer * 0.7) return true;
        return LongestCommonSubsequenceLength(x, y) >= longer * 0.9;
    }

    private static string CompactForDuplicate(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return "";
        var sb = new StringBuilder();
        foreach (var c in CollapseWhitespace(value))
        {
            if (char.IsLetterOrDigit(c)) sb.Append(char.ToLowerInvariant(c));
        }

        return sb.ToString();
    }

    private static int LongestCommonSubsequenceLength(string a, string b)
    {
        var previous = new int[b.Length + 1];
        var current = new int[b.Length + 1];
        foreach (var ca in a)
        {
            for (var j = 1; j <= b.Length; j++)
            {
                current[j] = ca == b[j - 1]
                    ? previous[j - 1] + 1
                    : Math.Max(previous[j], current[j - 1]);
            }
            (previous, current) = (current, previous);
            Array.Clear(current);
        }

        return previous[b.Length];
    }

    private static int FindLastBoundary(string text, int from)
    {
        for (var i = Math.Min(from, text.Length - 1); i >= 0; i--)
        {
            if (IsBoundary(text, i)) return i;
        }

        return -1;
    }

    private static bool IsBoundary(string text, int index)
    {
        var c = text[index];
        if (!IsTerminator(c)) return false;
        if (c is '。' or '！' or '？' or '…') return true;
        // ASCII sentence punctuation must be followed by whitespace/closing mark/end,
        // so version numbers such as "2.0" do not split.
        var next = index + 1;
        while (next < text.Length && IsTrailingCloser(text[next])) next++;
        return next >= text.Length || char.IsWhiteSpace(text[next]);
    }

    private static bool IsTerminator(char c) => c is '.' or '!' or '?' or '…' or '。' or '！' or '？';

    private static bool IsTrailingCloser(char c) => c is '"' or '\'' or '”' or '’' or ')' or ']' or '}' or '》' or '」' or '』';
}
