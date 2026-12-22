using System.IO;
using NAudio.Wave;
using Yuyi.Core.Audio;
using Yuyi.Core.Providers;

namespace Yuyi.VoiceCore;

/// <summary>Records 16 kHz mono PCM16 from a selected Windows input device for push-to-talk.</summary>
public sealed class MicrophoneRecorder : IDisposable
{
    private readonly object _gate = new();
    private readonly ManualResetEventSlim _stopped = new(false);
    private WaveInEvent? _waveIn;
    private MemoryStream? _buffer;
    private Exception? _captureError;
    private double _levelDb = -120;
    private int _bytesSinceLevel;
    private bool _disposed;

    public bool IsRecording
    {
        get { lock (_gate) return _waveIn is not null; }
    }

    public double GetLevelDb()
    {
        lock (_gate) return _levelDb;
    }

    public void Start(int deviceNumber)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        lock (_gate)
        {
            if (_waveIn is not null) throw new InvalidOperationException("已经在录音。");
            _stopped.Reset();
            _captureError = null;
            _levelDb = -120;
            _bytesSinceLevel = 0;
            _buffer = new MemoryStream();
            var wave = new WaveInEvent
            {
                DeviceNumber = deviceNumber,
                WaveFormat = new WaveFormat(16000, 16, 1),
                BufferMilliseconds = 40,
                NumberOfBuffers = 4,
            };
            wave.DataAvailable += OnDataAvailable;
            wave.RecordingStopped += OnRecordingStopped;
            _waveIn = wave;
            try { wave.StartRecording(); }
            catch (Exception ex)
            {
                _waveIn = null;
                try { wave.Dispose(); } catch { }
                try { _buffer.Dispose(); } catch { }
                _buffer = null;
                throw new ProviderException("无法打开所选麦克风：" + ex.Message + " 请检查设备和系统隐私权限。", null, ex);
            }
        }
    }

    public byte[] Stop()
    {
        WaveInEvent? wave;
        lock (_gate) wave = _waveIn;
        if (wave is null) return Array.Empty<byte>();
        try { wave.StopRecording(); } catch { }
        _stopped.Wait(2500);
        byte[] pcm;
        Exception? error;
        lock (_gate)
        {
            pcm = _buffer?.ToArray() ?? Array.Empty<byte>();
            error = _captureError;
            _waveIn = null;
            _buffer = null;
            _levelDb = -120;
        }

        try { wave.DataAvailable -= OnDataAvailable; } catch { }
        try { wave.RecordingStopped -= OnRecordingStopped; } catch { }
        try { wave.Dispose(); } catch { }
        if (error is not null && pcm.Length == 0) throw new ProviderException("麦克风录音中断：" + error.Message, null, error);
        return pcm;
    }

    private void OnDataAvailable(object? sender, WaveInEventArgs e)
    {
        lock (_gate)
        {
            if (_buffer is null) return;
            _buffer.Write(e.Buffer, 0, e.BytesRecorded);
            _bytesSinceLevel += e.BytesRecorded;
            if (_bytesSinceLevel >= 3200)
            {
                _bytesSinceLevel = 0;
                var frames = Math.Min(1600, e.BytesRecorded / 2);
                if (frames > 0)
                {
                    var samples = new short[frames];
                    for (var i = 0; i < frames; i++)
                    {
                        var offset = i * 2;
                        samples[i] = (short)(e.Buffer[offset] | (e.Buffer[offset + 1] << 8));
                    }

                    _levelDb = AudioMath.Pcm16RmsDb(samples);
                }
            }
        }
    }

    private void OnRecordingStopped(object? sender, StoppedEventArgs e)
    {
        lock (_gate) _captureError = e.Exception;
        _stopped.Set();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { Stop(); } catch { }
        _stopped.Dispose();
    }
}
