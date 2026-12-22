using System.IO;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using Yuyi.Core.Providers;

namespace Yuyi.VoiceCore;

/// <summary>Plays one TTS clip at a time on a chosen render endpoint. Preview and live share this mixer logically.</summary>
public sealed class AudioPlaybackService : IDisposable
{
    private readonly object _gate = new();
    private Session? _current;
    private bool _disposed;

    public bool IsPlaying
    {
        get { lock (_gate) return _current is not null; }
    }

    public async Task PlayAsync(TtsAudio audio, string? deviceId, double volume, bool allowDefaultFallback, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        Session session;
        lock (_gate)
        {
            StopCurrentLocked();
            session = CreateSession(audio, deviceId, volume, allowDefaultFallback);
            session.Output.PlaybackStopped += (_, args) => Complete(session, args.Exception, CancellationToken.None);
            _current = session;
            try { session.Output.Play(); }
            catch (Exception ex)
            {
                _current = null;
                session.Dispose();
                throw new ProviderException("英文语音播放失败：" + ex.Message, null, ex);
            }
        }

        using var registration = cancellationToken.Register(() =>
        {
            try { session.Output.Stop(); } catch { }
            Complete(session, null, cancellationToken);
        });
        try
        {
            await session.Completion.Task.ConfigureAwait(false);
        }
        finally
        {
            lock (_gate)
            {
                if (ReferenceEquals(_current, session)) _current = null;
            }

            session.Dispose();
        }
    }

    public void Stop()
    {
        lock (_gate) StopCurrentLocked();
    }

    private void StopCurrentLocked()
    {
        var session = _current;
        _current = null;
        if (session is null) return;
        try { session.Output.Stop(); } catch { }
        Complete(session, null, new CancellationToken(true));
    }

    private static void Complete(Session session, Exception? exception, CancellationToken cancellationToken)
    {
        if (Interlocked.Exchange(ref session.Completed, 1) != 0) return;
        if (exception is not null) session.Completion.TrySetException(exception);
        else if (cancellationToken.IsCancellationRequested) session.Completion.TrySetCanceled(cancellationToken);
        else session.Completion.TrySetResult();
    }

    private static Session CreateSession(TtsAudio audio, string? deviceId, double volume, bool allowDefaultFallback)
    {
        if (audio.Data.Length < 44) throw new ProviderException("合成的语音没有有效音频数据。");
        MMDevice? device = null;
        MemoryStream? memory = null;
        WaveStream? reader = null;
        WasapiOut? output = null;
        try
        {
            StreamingWavHeader.Repair(audio.Data);
            using var enumerator = new MMDeviceEnumerator();
            if (string.IsNullOrWhiteSpace(deviceId))
            {
                device = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
            }
            else
            {
                try { device = enumerator.GetDevice(deviceId); }
                catch
                {
                    if (!allowDefaultFallback) throw new ProviderException("所选喊话输出设备当前不可用。请回到“音色与设备”重新选择。");
                    device = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
                }
            }

            memory = new MemoryStream(audio.Data, writable: false);
            reader = CreateReader(audio.Data, memory);
            output = new WasapiOut(device, AudioClientShareMode.Shared, false, 100);
            try { output.Volume = (float)Math.Clamp(volume, 0.0, 1.0); } catch { }
            output.Init(reader);
            return new Session { Output = output, Reader = reader, Stream = memory, Device = device };
        }
        catch (Exception ex) when (ex is not ProviderException)
        {
            try { output?.Dispose(); } catch { }
            try { reader?.Dispose(); } catch { }
            try { memory?.Dispose(); } catch { }
            try { device?.Dispose(); } catch { }
            throw new ProviderException("无法在所选播放设备上播放英文语音：" + ex.Message, null, ex);
        }
    }

    private static WaveStream CreateReader(byte[] data, MemoryStream memory)
    {
        memory.Position = 0;
        if (data.Length >= 12 && data[0] == (byte)'R' && data[1] == (byte)'I' && data[2] == (byte)'F' && data[3] == (byte)'F')
        {
            return new WaveFileReader(memory);
        }

        try
        {
            memory.Position = 0;
            return new Mp3FileReader(memory);
        }
        catch
        {
            memory.Position = 0;
            return new WaveFileReader(memory);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stop();
    }

    private sealed class Session : IDisposable
    {
        public WasapiOut Output { get; init; } = null!;
        public WaveStream Reader { get; init; } = null!;
        public MemoryStream Stream { get; init; } = null!;
        public MMDevice Device { get; init; } = null!;
        public TaskCompletionSource Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int Completed;
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            try { Output.Dispose(); } catch { }
            try { Reader.Dispose(); } catch { }
            try { Stream.Dispose(); } catch { }
            try { Device.Dispose(); } catch { }
        }
    }
}
