using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace Yuyi.Core.Audio;

/// <summary>
/// Captures the audio sent to one Windows playback endpoint (WASAPI loopback).
/// Unlike process loopback, this sees audio before VoiceMeeter's own faders and mute,
/// and sees every application that renders to the selected endpoint.
/// </summary>
public sealed class PlaybackDeviceLoopbackCapture : IDisposable
{
    private readonly string _deviceId;
    private MMDevice? _device;
    private WasapiLoopbackCapture? _capture;
    private LoopbackResampler? _resampler;
    private bool _started;

    public PlaybackDeviceLoopbackCapture(string deviceId)
    {
        _deviceId = (deviceId ?? "").Trim();
        if (_deviceId.Length == 0) throw new ArgumentException("请选择要采集的播放设备。", nameof(deviceId));
    }

    public event Action<float[]>? DataAvailable;
    public event Action<Exception>? Faulted;

    public void Start()
    {
        if (_started) throw new InvalidOperationException("播放设备采集已经启动。");
        using var enumerator = new MMDeviceEnumerator();
        _device = enumerator.GetDevice(_deviceId);
        if (_device is null) throw new InvalidOperationException("找不到所选播放设备。请重新选择或刷新设备列表。");
        _capture = new WasapiLoopbackCapture(_device);
        _resampler = new LoopbackResampler(_capture.WaveFormat);
        _capture.DataAvailable += OnDataAvailable;
        _capture.RecordingStopped += OnRecordingStopped;
        _capture.StartRecording();
        _started = true;
    }

    public void Stop()
    {
        if (!_started) return;
        _started = false;
        try { _capture?.StopRecording(); } catch { }
        if (_capture is not null)
        {
            _capture.DataAvailable -= OnDataAvailable;
            _capture.RecordingStopped -= OnRecordingStopped;
        }
    }

    public void Dispose()
    {
        Stop();
        try { _capture?.Dispose(); } catch { }
        _capture = null;
        _resampler = null;
        try { _device?.Dispose(); } catch { }
        _device = null;
    }

    private void OnDataAvailable(object? sender, WaveInEventArgs e)
    {
        try
        {
            var resampler = _resampler;
            if (resampler is null || e.BytesRecorded <= 0) return;
            var samples = resampler.Process(e.Buffer.AsSpan(0, e.BytesRecorded));
            if (samples.Length > 0) DataAvailable?.Invoke(samples);
        }
        catch (Exception ex)
        {
            Faulted?.Invoke(ex);
        }
    }

    private void OnRecordingStopped(object? sender, StoppedEventArgs e)
    {
        if (e.Exception is not null) Faulted?.Invoke(e.Exception);
    }
}
