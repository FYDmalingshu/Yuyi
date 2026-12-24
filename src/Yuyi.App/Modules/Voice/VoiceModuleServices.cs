using Yuyi.Core;
using Yuyi.Core.Settings;
using Yuyi.VoiceCore;

namespace Yuyi.App.Modules.Voice;

public static class VoiceModuleServices
{
    public static VoiceSettings Settings { get; private set; } = new();

    public static SettingsStore<VoiceSettings> Store { get; private set; } = null!;

    public static event Action? SettingsSaved;

    public static void Initialize()
    {
        if (Store is not null) return;
        AppPaths.EnsureCreated();
        Store = new SettingsStore<VoiceSettings>(AppPaths.VoiceSettingsFile);
        Settings = Store.Load();
        TtsEngineCatalog.Normalize(Settings);
        VoiceStatusLamp.SetColorBlindFriendly(Settings.VoiceLampColorBlindFriendly);
    }

    public static void Save()
    {
        TtsEngineCatalog.Normalize(Settings);
        VoiceStatusLamp.SetColorBlindFriendly(Settings.VoiceLampColorBlindFriendly);
        Store.Save(Settings);
        SettingsSaved?.Invoke();
    }
}
