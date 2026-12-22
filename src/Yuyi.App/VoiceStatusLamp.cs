namespace Yuyi.App;

public enum VoiceLampState
{
    Off,
    Ready,
    Capturing,
    Processing,
    Outputting,
}

/// <summary>Process-wide lamp state shared by the voice module and the subtitle overlay.</summary>
public static class VoiceStatusLamp
{
    private static readonly object Gate = new();
    public static VoiceLampState State { get; private set; } = VoiceLampState.Off;
    public static bool ColorBlindFriendly { get; private set; }
    public static string LastTranscript { get; private set; } = "";
    public static event Action<VoiceLampState>? StateChanged;
    public static event Action<string>? TranscriptChanged;

    public static void Set(VoiceLampState state)
    {
        lock (Gate)
        {
            if (State == state) return;
            State = state;
        }
        StateChanged?.Invoke(state);
    }

    public static void SetColorBlindFriendly(bool enabled)
    {
        lock (Gate)
        {
            if (ColorBlindFriendly == enabled) return;
            ColorBlindFriendly = enabled;
        }
        StateChanged?.Invoke(State);
    }

    public static void SetTranscript(string? transcript)
    {
        var value = (transcript ?? "").Trim();
        lock (Gate)
        {
            if (LastTranscript == value) return;
            LastTranscript = value;
        }
        TranscriptChanged?.Invoke(value);
    }
}
