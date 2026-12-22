using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace Yuyi.VoiceCore;

public sealed record AudioOutputChoice(string Id, string Name, bool IsLikelyVirtual)
{
    public string DisplayLabel => IsLikelyVirtual ? Name + "  ·  虚拟路由" : Name;

    public override string ToString() => DisplayLabel;
}

public sealed record MicrophoneChoice(int DeviceNumber, string Name)
{
    public override string ToString() => Name;
}

public static class AudioDeviceCatalog
{
    public static IReadOnlyList<AudioOutputChoice> GetOutputs()
    {
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            var devices = enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active);
            var result = new List<AudioOutputChoice>();
            foreach (var device in devices)
            {
                try { result.Add(new AudioOutputChoice(device.ID, device.FriendlyName, IsLikelyVirtualName(device.FriendlyName))); }
                finally { device.Dispose(); }
            }

            return result;
        }
        catch
        {
            return Array.Empty<AudioOutputChoice>();
        }
    }

    public static string GetDefaultOutputId()
    {
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            using var device = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
            return device.ID;
        }
        catch
        {
            return "";
        }
    }

    public static IReadOnlyList<MicrophoneChoice> GetMicrophones()
    {
        try
        {
            var count = WaveIn.DeviceCount;
            var result = new List<MicrophoneChoice>();
            for (var i = 0; i < count; i++)
            {
                try
                {
                    var caps = WaveIn.GetCapabilities(i);
                    result.Add(new MicrophoneChoice(i, caps.ProductName));
                }
                catch { }
            }

            return result;
        }
        catch
        {
            return Array.Empty<MicrophoneChoice>();
        }
    }

    public static bool IsLikelyVirtualName(string name)
    {
        var lower = (name ?? "").ToLowerInvariant();
        return lower.Contains("cable input") || lower.Contains("cable output") || lower.Contains("vb-audio") ||
               lower.Contains("voicemeeter") || lower.Contains("virtual audio cable") || lower.Contains("virtual cable") ||
               lower.Contains("voicemod") || lower.Contains("steam streaming") || lower.Contains("sonar");
    }
}
