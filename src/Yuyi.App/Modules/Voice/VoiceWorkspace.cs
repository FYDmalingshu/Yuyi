using Yuyi.Core.Providers;
using Yuyi.VoiceCore;

namespace Yuyi.App.Modules.Voice;

/// <summary>Objects shared by 语音转译模块 pages: one audio mixer, one microphone, and the last generated clip.</summary>
public sealed class VoiceWorkspace : IDisposable
{
    private static readonly TimeSpan OutputCacheLifetime = TimeSpan.FromSeconds(10);
    private IReadOnlyList<AudioOutputChoice>? _cachedOutputs;
    private string? _cachedDefaultOutputId;
    private DateTime _outputsCachedAtUtc = DateTime.MinValue;

    public AudioPlaybackService Playback { get; } = new();
    public MicrophoneRecorder Recorder { get; } = new();
    public TtsAudio? LastClip { get; private set; }
    public string LastClipSource { get; private set; } = "";
    public VoiceTurnResult? LastLiveResult { get; private set; }
    public event Action? LastClipChanged;

    public void InvalidateOutputCache()
    {
        _cachedOutputs = null;
        _cachedDefaultOutputId = null;
        _outputsCachedAtUtc = DateTime.MinValue;
    }

    private void EnsureOutputCache()
    {
        if (_cachedOutputs is not null && DateTime.UtcNow - _outputsCachedAtUtc < OutputCacheLifetime) return;
        _cachedOutputs = AudioDeviceCatalog.GetOutputs();
        _cachedDefaultOutputId = AudioDeviceCatalog.GetDefaultOutputId();
        _outputsCachedAtUtc = DateTime.UtcNow;
    }

    public void RememberClip(TtsAudio audio, string source, VoiceTurnResult? liveResult = null)
    {
        LastClip = audio;
        LastClipSource = source;
        if (liveResult is not null) LastLiveResult = liveResult;
        LastClipChanged?.Invoke();
    }

    public async Task PlayMonitorAsync(TtsAudio audio, CancellationToken cancellationToken)
    {
        await Playback.PlayAsync(audio, VoiceModuleServices.Settings.MonitorOutputDeviceId, VoiceModuleServices.Settings.PlaybackVolumePercent / 100.0, allowDefaultFallback: true, cancellationToken);
    }

    public async Task PlayLiveAsync(TtsAudio audio, CancellationToken cancellationToken)
    {
        await Playback.PlayAsync(audio, VoiceModuleServices.Settings.ActualOutputDeviceId, VoiceModuleServices.Settings.PlaybackVolumePercent / 100.0, allowDefaultFallback: false, cancellationToken);
    }

    public string GetMonitorDeviceName()
    {
        EnsureOutputCache();
        var outputs = _cachedOutputs!;
        var configured = VoiceModuleServices.Settings.MonitorOutputDeviceId;
        if (!string.IsNullOrWhiteSpace(configured))
        {
            var found = outputs.FirstOrDefault(x => x.Id == configured);
            if (found is not null) return found.Name + (found.IsLikelyVirtual ? "（虚拟路由）" : "");
        }

        var defaultId = _cachedDefaultOutputId ?? "";
        return outputs.FirstOrDefault(x => x.Id == defaultId)?.Name ?? "系统默认播放设备";
    }

    public AudioOutputChoice? GetActualOutputChoice()
    {
        EnsureOutputCache();
        var outputs = _cachedOutputs!;
        var configured = VoiceModuleServices.Settings.ActualOutputDeviceId;
        if (!string.IsNullOrWhiteSpace(configured))
        {
            var found = outputs.FirstOrDefault(x => x.Id == configured);
            if (found is not null) return found;
        }

        var defaultId = _cachedDefaultOutputId ?? "";
        return outputs.FirstOrDefault(x => x.Id == defaultId);
    }

    public string GetActualDeviceName()
    {
        return GetActualDeviceName(GetActualOutputChoice());
    }

    public string GetActualDeviceName(AudioOutputChoice? choice)
    {
        var configured = VoiceModuleServices.Settings.ActualOutputDeviceId;
        if (!string.IsNullOrWhiteSpace(configured) && choice?.Id != configured) return "所选喊话设备不可用，请重新选择";
        return choice?.Name ?? "系统默认播放设备";
    }

    public bool IsActualOutputLikelyVirtual() => GetActualOutputChoice()?.IsLikelyVirtual == true;

    public void Dispose()
    {
        Playback.Dispose();
        Recorder.Dispose();
    }
}
