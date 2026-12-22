using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using Yuyi.Core.Logging;

namespace Yuyi.Core.Providers;

internal sealed class LocalServerProcess : IDisposable
{
    private readonly ConcurrentQueue<string> _tail = new();
    private readonly string _displayName;
    private int _disposed;
    private nint _jobHandle;
    private volatile string? _resourceLimitReason;

    private LocalServerProcess(Process process, int port, string displayName)
    {
        Process = process;
        Port = port;
        _displayName = displayName;
    }

    public Process Process { get; }
    public int Port { get; }
    public string? ResourceLimitReason => _resourceLimitReason;

    public string Tail
    {
        get
        {
            var lines = _tail.ToArray();
            var text = string.Join("\n", lines);
            return text.Length <= 1200 ? text : text[^1200..];
        }
    }

    public static int GetFreeLoopbackPort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    public static long GetAvailablePhysicalMemoryBytes()
    {
        try
        {
            var status = new MemoryStatusEx { Length = (uint)Marshal.SizeOf<MemoryStatusEx>() };
            if (GlobalMemoryStatusEx(ref status)) return (long)Math.Min(status.AvailPhys, (ulong)long.MaxValue);
        }
        catch { }
        return -1;
    }

    public static void EnsureEnoughAvailableMemory(long requiredBytes, string displayName)
    {
        if (requiredBytes <= 0) return;
        var available = GetAvailablePhysicalMemoryBytes();
        if (available <= 0) return;
        if (available < requiredBytes)
        {
            static string Format(long bytes) => bytes >= 1L << 30 ? $"{bytes / (double)(1L << 30):0.0} GB" : $"{bytes / (double)(1L << 20):0} MB";
            throw new ProviderException($"可用内存不足，无法启动{displayName}（预计至少需要 {Format(requiredBytes)}，当前可用约 {Format(available)}）。请关闭占用内存的其他程序后再试；语译没有启动本地引擎。");
        }
    }

    public static async Task<LocalServerProcess> StartAsync(
        string displayName,
        string exePath,
        string workingDirectory,
        IEnumerable<string> arguments,
        int port,
        TimeSpan startupTimeout,
        long memoryLimitBytes,
        CancellationToken cancellationToken)
    {
        if (!File.Exists(exePath)) throw new ProviderException($"{displayName} 的运行文件不存在：{exePath}");
        var psi = new ProcessStartInfo
        {
            FileName = exePath,
            WorkingDirectory = workingDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = false,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var argument in arguments) psi.ArgumentList.Add(argument);
        var process = new Process { StartInfo = psi, EnableRaisingEvents = true };
        var server = new LocalServerProcess(process, port, displayName);
        try
        {
            if (!process.Start()) throw new ProviderException($"{displayName} 无法启动。");
            server.AttachMemoryGuard(memoryLimitBytes);
            server.BeginPump(process.StandardOutput);
            server.BeginPump(process.StandardError);

            var deadline = DateTime.UtcNow + startupTimeout;
            while (DateTime.UtcNow < deadline)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (process.HasExited)
                {
                    var limitNote = string.IsNullOrWhiteSpace(server.ResourceLimitReason) ? "" : "\n" + server.ResourceLimitReason;
                    throw new ProviderException($"{displayName} 启动失败（退出码 {process.ExitCode}）。{server.Tail}{limitNote}");
                }

                try
                {
                    using var client = new TcpClient();
                    using var shortTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                    shortTimeout.CancelAfter(300);
                    await client.ConnectAsync(IPAddress.Loopback, port, shortTimeout.Token).ConfigureAwait(false);
                    return server;
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    // Port not open yet.
                }
                catch (SocketException)
                {
                    // Port not open yet.
                }

                await Task.Delay(180, cancellationToken).ConfigureAwait(false);
            }

            var timeoutNote = string.IsNullOrWhiteSpace(server.ResourceLimitReason) ? "" : "\n" + server.ResourceLimitReason;
            throw new ProviderException($"{displayName} 启动超时（{startupTimeout.TotalSeconds:0} 秒）。{server.Tail}{timeoutNote}");
        }
        catch
        {
            server.Dispose();
            throw;
        }
    }

    private void AttachMemoryGuard(long memoryLimitBytes)
    {
        if (memoryLimitBytes <= 0) return;
        try
        {
            var job = CreateJobObject(IntPtr.Zero, null);
            if (job != IntPtr.Zero)
            {
                var info = new JobObjectExtendedLimitInformation();
                info.BasicLimitInformation.LimitFlags =
                    JobObjectLimitProcessMemory | JobObjectLimitJobMemory | JobObjectLimitKillOnClose | JobObjectLimitDieOnUnhandledException;
                info.ProcessMemoryLimit = (UIntPtr)memoryLimitBytes;
                info.JobMemoryLimit = (UIntPtr)memoryLimitBytes;
                var size = (uint)Marshal.SizeOf<JobObjectExtendedLimitInformation>();
                if (SetInformationJobObject(job, JobObjectExtendedLimitInformationClass, ref info, size) &&
                    AssignProcessToJobObject(job, Process.Handle))
                {
                    _jobHandle = job;
                }
                else
                {
                    CloseHandle(job);
                }
            }
        }
        catch (Exception ex)
        {
            AppLog.Warn($"could not attach local server job memory limit: {ex.GetType().Name}");
        }

        // The Job Object enforces committed memory. This monitor is a second line of defence
        // for runaway virtual-address reservations and also works if assigning the job failed.
        var virtualLimitBytes = memoryLimitBytes > long.MaxValue / 3 ? long.MaxValue : memoryLimitBytes * 3;
        _ = Task.Run(async () =>
        {
            while (Volatile.Read(ref _disposed) == 0)
            {
                await Task.Delay(250).ConfigureAwait(false);
                if (Volatile.Read(ref _disposed) != 0) return;
                try
                {
                    Process.Refresh();
                    if (Process.HasExited) return;
                    var committed = Process.PrivateMemorySize64;
                    var reserved = Process.VirtualMemorySize64;
                    if (committed > memoryLimitBytes || reserved > virtualLimitBytes)
                    {
                        var limitGb = Math.Round(memoryLimitBytes / (double)(1L << 30), 1);
                        _resourceLimitReason = $"本地引擎内存占用超过安全上限（约 {limitGb} GB），已自动终止，避免拖垮系统。请检查模型文件是否完整，或改用较小的模型。";
                        AppLog.Warn($"local server exceeded memory guard: {_displayName} committed={committed} reserved={reserved}");
                        TerminateOwnedProcess();
                        return;
                    }
                }
                catch
                {
                    return;
                }
            }
        });
    }

    private void TerminateOwnedProcess()
    {
        var job = _jobHandle;
        if (job != IntPtr.Zero)
        {
            try { TerminateJobObject(job, 1); } catch { }
        }

        try
        {
            if (!Process.HasExited) Process.Kill(entireProcessTree: true);
        }
        catch { }
    }

    private void BeginPump(StreamReader reader)
    {
        _ = Task.Run(async () =>
        {
            try
            {
                while (true)
                {
                    var line = await reader.ReadLineAsync().ConfigureAwait(false);
                    if (line is null) break;
                    if (string.IsNullOrWhiteSpace(line)) continue;
                    _tail.Enqueue(line.Length > 400 ? line[..400] : line);
                    while (_tail.Count > 24) _tail.TryDequeue(out _);
                }
            }
            catch
            {
                // Process ended.
            }
        });
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        var job = _jobHandle;
        _jobHandle = IntPtr.Zero;
        try
        {
            if (job != IntPtr.Zero)
            {
                try { TerminateJobObject(job, 1); } catch { }
                try { if (!Process.HasExited) Process.WaitForExit(2500); } catch { }
            }
            else if (!Process.HasExited)
            {
                Process.Kill(entireProcessTree: true);
                if (!Process.WaitForExit(2500)) { /* best effort */ }
            }
        }
        catch { }
        finally
        {
            if (job != IntPtr.Zero) { try { CloseHandle(job); } catch { } }
            try { Process.Dispose(); } catch { }
        }
    }

    private const uint JobObjectLimitProcessMemory = 0x00000100;
    private const uint JobObjectLimitJobMemory = 0x00000200;
    private const uint JobObjectLimitDieOnUnhandledException = 0x00000400;
    private const uint JobObjectLimitKillOnClose = 0x00002000;
    private const int JobObjectExtendedLimitInformationClass = 9;

    [StructLayout(LayoutKind.Sequential)]
    private struct JobObjectBasicLimitInformation
    {
        public long PerProcessUserTimeLimit;
        public long PerJobUserTimeLimit;
        public uint LimitFlags;
        public UIntPtr MinimumWorkingSetSize;
        public UIntPtr MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public UIntPtr Affinity;
        public uint PriorityClass;
        public uint SchedulingClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IoCounters
    {
        public ulong ReadOperationCount;
        public ulong WriteOperationCount;
        public ulong OtherOperationCount;
        public ulong ReadTransferCount;
        public ulong WriteTransferCount;
        public ulong OtherTransferCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JobObjectExtendedLimitInformation
    {
        public JobObjectBasicLimitInformation BasicLimitInformation;
        public IoCounters IoInfo;
        public UIntPtr ProcessMemoryLimit;
        public UIntPtr JobMemoryLimit;
        public UIntPtr PeakProcessMemoryUsed;
        public UIntPtr PeakJobMemoryUsed;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatusEx
    {
        public uint Length;
        public uint MemoryLoad;
        public ulong TotalPhys;
        public ulong AvailPhys;
        public ulong TotalPageFile;
        public ulong AvailPageFile;
        public ulong TotalVirtual;
        public ulong AvailVirtual;
        public ulong AvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateJobObject(IntPtr lpJobAttributes, string? lpName);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetInformationJobObject(IntPtr hJob, int infoClass, ref JobObjectExtendedLimitInformation info, uint infoLength);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AssignProcessToJobObject(IntPtr hJob, IntPtr hProcess);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool TerminateJobObject(IntPtr hJob, uint uExitCode);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr hObject);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx lpBuffer);
}
