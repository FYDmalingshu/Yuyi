using System.Diagnostics;
using System.Runtime.InteropServices;
using Yuyi.Core.Logging;

namespace Yuyi.Core.Audio;

/// <summary>
/// Captures the render streams of one Windows process and all of its child processes with
/// ActivateAudioInterfaceAsync / PROCESS_LOOPBACK_MODE_INCLUDE_TARGET_PROCESS_TREE.
/// Audio from unrelated processes (for example a separate voice chat client) is not included.
/// </summary>
public sealed class ProcessLoopbackCapture : IDisposable
{
    private const uint StreamFlags = 0x00020000u | 0x00040000u | 0x80000000u | 0x08000000u;
    private readonly int _processId;
    private readonly ManualResetEvent _stopEvent = new(false);
    private readonly TaskCompletionSource _started = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private Thread? _thread;
    private int _disposed;

    public ProcessLoopbackCapture(int processId)
    {
        _processId = processId;
    }

    public event Action<byte[]>? DataAvailable;
    public event Action<Exception>? Faulted;

    public bool IsRunning => _thread is { IsAlive: true } && _started.Task.IsCompletedSuccessfully;

    public Task StartAsync()
    {
        ObjectDisposedException.ThrowIf(_disposed != 0, this);
        if (_thread is not null) throw new InvalidOperationException("Capture already started.");
        if (Environment.OSVersion.Version.Build < 20348)
        {
            throw new PlatformNotSupportedException("按进程采集需要 64 位 Windows 11（系统 build 20348 或更高版本）。");
        }

        try { _ = Process.GetProcessById(_processId); }
        catch (ArgumentException) { throw new InvalidOperationException("所选程序已经退出。"); }

        _thread = new Thread(CaptureThread)
        {
            IsBackground = true,
            Name = $"Yuyi loopback capture pid={_processId}",
        };
        _thread.SetApartmentState(ApartmentState.MTA);
        _thread.Start();
        return _started.Task;
    }

    public async Task StopAsync()
    {
        _stopEvent.Set();
        var thread = _thread;
        if (thread is not null)
        {
            await Task.Run(() => thread.Join(6000)).ConfigureAwait(false);
        }

        if (_started.Task.IsFaulted && !_started.Task.IsCanceled)
        {
            // Observe the fault; callers that awaited StartAsync already saw it.
            _ = _started.Task.Exception;
        }
    }

    private void CaptureThread()
    {
        var comInitialized = false;
        IAudioClient? client = null;
        IAudioCaptureClient? captureClient = null;
        var hrInit = NativeMethods.CoInitializeEx(IntPtr.Zero, 0x0);
        if (hrInit >= 0) comInitialized = true;
        else if (hrInit != unchecked((int)0x80010106)) // RPC_E_CHANGED_MODE: already initialized.
        {
            _started.TrySetException(new COMException("初始化 Windows 音频线程失败。", hrInit));
            return;
        }

        try
        {
            var handler = new ActivateCompletionHandler();
            client = Activate(handler);
            var format = WaveFormatEx.CreatePcm44100Stereo16();
            var hr = client.Initialize(0, StreamFlags, 0, 0, ref format, IntPtr.Zero);
            CheckHr(hr, "初始化进程音频采集");

            hr = client.GetBufferSize(out _);
            CheckHr(hr, "读取采集缓冲区");

            var iidCapture = typeof(IAudioCaptureClient).GUID;
            hr = client.GetService(ref iidCapture, out var captureObject);
            CheckHr(hr, "获取音频采集接口");
            captureClient = (IAudioCaptureClient)captureObject;

            using var audioEvent = new AutoResetEvent(false);
            hr = client.SetEventHandle(audioEvent.SafeWaitHandle.DangerousGetHandle());
            CheckHr(hr, "绑定音频事件");

            hr = client.Start();
            CheckHr(hr, "开始采集目标程序音频");
            _started.TrySetResult();

            while (!_stopEvent.WaitOne(10))
            {
                var signaled = WaitHandle.WaitAny(new WaitHandle[] { audioEvent, _stopEvent }, 1000);
                if (signaled == WaitHandle.WaitTimeout) continue;
                if (signaled == 1) break;
                DrainPackets(captureClient);
            }

            // Read anything the engine queued just before the stop request.
            try { DrainPackets(captureClient); } catch { }
            try { client.Stop(); } catch { }
        }
        catch (Exception ex)
        {
            if (!_stopEvent.WaitOne(0))
            {
                AppLog.Error("process loopback capture failed", ex);
                _started.TrySetException(ex);
                try { Faulted?.Invoke(ex); } catch { }
            }
        }
        finally
        {
            try { if (captureClient is not null) Marshal.FinalReleaseComObject(captureClient); } catch { }
            try { if (client is not null) Marshal.FinalReleaseComObject(client); } catch { }
            if (comInitialized) NativeMethods.CoUninitialize();
        }
    }

    private void DrainPackets(IAudioCaptureClient captureClient)
    {
        while (true)
        {
            var hr = captureClient.GetNextPacketSize(out var nextFrames);
            CheckHr(hr, "查询音频包");
            if (nextFrames == 0) break;

            hr = captureClient.GetBuffer(out var data, out var frames, out var flags, out _, out _);
            CheckHr(hr, "读取音频包");
            try
            {
                if (frames == 0) continue;
                var bytes = new byte[checked((int)(frames * 4))];
                if ((flags & 0x2) != 0) Array.Clear(bytes);
                else Marshal.Copy(data, bytes, 0, bytes.Length);
                try { DataAvailable?.Invoke(bytes); }
                catch (Exception ex)
                {
                    AppLog.Error("audio data handler failed", ex);
                    try { Faulted?.Invoke(ex); } catch { }
                }
            }
            finally
            {
                captureClient.ReleaseBuffer(frames);
            }
        }
    }

    private IAudioClient Activate(ActivateCompletionHandler handler)
    {
        var blobPtr = IntPtr.Zero;
        var propPtr = IntPtr.Zero;
        IActivateAudioInterfaceAsyncOperation? operation = null;
        try
        {
            var activation = new AudioClientActivationParams
            {
                ActivationType = 1, // AUDIOCLIENT_ACTIVATION_TYPE_PROCESS_LOOPBACK
                TargetProcessId = (uint)_processId,
                ProcessLoopbackMode = 0, // PROCESS_LOOPBACK_MODE_INCLUDE_TARGET_PROCESS_TREE
            };
            blobPtr = Marshal.AllocHGlobal(Marshal.SizeOf<AudioClientActivationParams>());
            Marshal.StructureToPtr(activation, blobPtr, false);
            var prop = new PropVariantBlob
            {
                VariantType = 65, // VT_BLOB
                BlobSize = (uint)Marshal.SizeOf<AudioClientActivationParams>(),
                BlobData = blobPtr,
            };
            propPtr = Marshal.AllocHGlobal(Marshal.SizeOf<PropVariantBlob>());
            Marshal.StructureToPtr(prop, propPtr, false);

            var iid = typeof(IAudioClient).GUID;
            var hr = NativeMethods.ActivateAudioInterfaceAsync(
                "VAD\\Process_Loopback",
                ref iid,
                propPtr,
                handler,
                out operation);
            CheckHr(hr, "激活进程音频采集");
            if (!handler.Completed.Wait(TimeSpan.FromSeconds(15)))
            {
                throw new TimeoutException("等待 Windows 音频服务响应超时。");
            }

            if (handler.ErrorCode < 0)
            {
                throw new COMException($"Windows 拒绝了这个进程的音频采集 (0x{handler.ErrorCode:X8})。", handler.ErrorCode);
            }

            if (handler.Result is not IAudioClient audioClient)
            {
                throw new InvalidOperationException("Windows 没有返回音频客户端接口。");
            }

            return audioClient;
        }
        finally
        {
            if (operation is not null)
            {
                try { Marshal.FinalReleaseComObject(operation); } catch { }
            }

            if (propPtr != IntPtr.Zero) Marshal.FreeHGlobal(propPtr);
            if (blobPtr != IntPtr.Zero) Marshal.FreeHGlobal(blobPtr);
            GC.KeepAlive(handler);
        }
    }

    private static void CheckHr(int hr, string what)
    {
        if (hr >= 0) return;
        var message = hr switch
        {
            unchecked((int)0x80070005) => "没有权限访问音频服务。",
            unchecked((int)0x8007001F) => "设备或音频会话发生错误。",
            unchecked((int)0x88890008) => "不支持这个音频格式。",
            unchecked((int)0x88890017) => "无法初始化音频客户端。",
            _ => "Windows 音频接口返回错误。",
        };
        throw new COMException($"{what}失败：{message} (0x{hr:X8})", hr);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _stopEvent.Set();
        try { _thread?.Join(2000); } catch { }
        _stopEvent.Dispose();
    }
}

[ComVisible(true)]
[ClassInterface(ClassInterfaceType.None)]
public sealed class ActivateCompletionHandler : IActivateAudioInterfaceCompletionHandler
{
    public ManualResetEventSlim Completed { get; } = new(false);
    public int ErrorCode { get; private set; } = unchecked((int)0x80004005);
    public object? Result { get; private set; }

    public int ActivateCompleted(IActivateAudioInterfaceAsyncOperation activateOperation)
    {
        try
        {
            var hr = activateOperation.GetActivateResult(out var activationResult, out var activatedInterface);
            ErrorCode = hr < 0 ? hr : activationResult;
            if (ErrorCode >= 0) Result = activatedInterface;
        }
        catch (Exception ex)
        {
            ErrorCode = ex.HResult;
        }
        finally
        {
            Completed.Set();
        }

        return 0;
    }
}

public static class NativeMethods
{
    [DllImport("ole32.dll")]
    public static extern int CoInitializeEx(IntPtr reserved, uint coInit);

    [DllImport("ole32.dll")]
    public static extern void CoUninitialize();

    [DllImport("Mmdevapi.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    public static extern int ActivateAudioInterfaceAsync(
        [MarshalAs(UnmanagedType.LPWStr)] string deviceInterfacePath,
        ref Guid riid,
        IntPtr activationParams,
        IActivateAudioInterfaceCompletionHandler completionHandler,
        out IActivateAudioInterfaceAsyncOperation activationOperation);
}

[StructLayout(LayoutKind.Sequential, Pack = 1)]
internal struct WaveFormatEx
{
    public ushort FormatTag;
    public ushort Channels;
    public uint SamplesPerSec;
    public uint AvgBytesPerSec;
    public ushort BlockAlign;
    public ushort BitsPerSample;
    public ushort ExtraSize;

    public static WaveFormatEx CreatePcm44100Stereo16() => new()
    {
        FormatTag = 1,
        Channels = 2,
        SamplesPerSec = 44100,
        AvgBytesPerSec = 44100 * 4,
        BlockAlign = 4,
        BitsPerSample = 16,
        ExtraSize = 0,
    };
}

[StructLayout(LayoutKind.Sequential)]
internal struct AudioClientActivationParams
{
    public int ActivationType;
    public uint TargetProcessId;
    public int ProcessLoopbackMode;
}

[StructLayout(LayoutKind.Sequential)]
internal struct PropVariantBlob
{
    public ushort VariantType;
    public ushort Reserved1;
    public ushort Reserved2;
    public ushort Reserved3;
    public uint BlobSize;
    public IntPtr BlobData;
}

[ComImport]
[Guid("41D949AB-9862-444A-80F6-C261334DA5EB")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IActivateAudioInterfaceCompletionHandler
{
    [PreserveSig]
    int ActivateCompleted(IActivateAudioInterfaceAsyncOperation activateOperation);
}

[ComImport]
[Guid("72A22D78-CDE4-431D-B8CC-843A71199B6D")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IActivateAudioInterfaceAsyncOperation
{
    [PreserveSig]
    int GetActivateResult(out int activationResult, [MarshalAs(UnmanagedType.IUnknown)] out object? activatedInterface);
}

[ComImport]
[Guid("1CB9AD4C-DBFA-4C32-B178-C2F568A703B2")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IAudioClient
{
    [PreserveSig]
    int Initialize(int shareMode, uint streamFlags, long bufferDuration, long periodicity, ref WaveFormatEx format, IntPtr audioSessionGuid);

    [PreserveSig]
    int GetBufferSize(out uint bufferFrames);

    [PreserveSig]
    int GetStreamLatency(out long latency);

    [PreserveSig]
    int GetCurrentPadding(out uint paddingFrames);

    [PreserveSig]
    int IsFormatSupported(int shareMode, ref WaveFormatEx format, IntPtr closestMatch);

    [PreserveSig]
    int GetMixFormat(out IntPtr deviceFormat);

    [PreserveSig]
    int GetDevicePeriod(out long defaultDevicePeriod, out long minimumDevicePeriod);

    [PreserveSig]
    int Start();

    [PreserveSig]
    int Stop();

    [PreserveSig]
    int Reset();

    [PreserveSig]
    int SetEventHandle(IntPtr eventHandle);

    [PreserveSig]
    int GetService(ref Guid interfaceId, [MarshalAs(UnmanagedType.IUnknown)] out object service);
}

[ComImport]
[Guid("C8ADBD64-E71E-48A0-A4DE-185C395CD317")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IAudioCaptureClient
{
    [PreserveSig]
    int GetBuffer(out IntPtr data, out uint framesToRead, out uint flags, out ulong devicePosition, out ulong qpcPosition);

    [PreserveSig]
    int ReleaseBuffer(uint framesRead);

    [PreserveSig]
    int GetNextPacketSize(out uint framesInNextPacket);
}
