using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Security.Cryptography;
using System.Text;
using Yuyi.App.Modules.Voice;
using Yuyi.Core.Providers;
using Yuyi.Core.Settings;
using Yuyi.VoiceCore;

namespace Yuyi.App;

/// <summary>
/// Offers optional same-vendor credential reuse after an explicit save. Nothing is copied unless
/// the user ticks the target and clicks the confirm button in the dialog.
/// </summary>
public static class ApiKeySyncService
{
    public sealed class KeySlot
    {
        public string Id { get; init; } = "";
        public string Group { get; init; } = "";
        public string Label { get; init; } = "";
        public EngineConfig Config { get; init; } = null!;
        public bool HasAppId { get; init; }
        public string GetKey() => Config.ApiKey ?? "";
        public string GetAppId() => Config.AppId ?? "";
    }

    private static string ProviderGroup(string engineId) => engineId.ToLowerInvariant() switch
    {
        "deepseek-asr" or "deepseek-chat" or "deepseek-tts" => "deepseek",
        "openai-asr" or "openai-chat" or "openai-tts" => "openai",
        _ => engineId.ToLowerInvariant(),
    };

    private static string Host(string? endpoint)
    {
        try { return Uri.TryCreate(endpoint ?? "", UriKind.Absolute, out var uri) ? uri.GetLeftPart(UriPartial.Authority).ToLowerInvariant() : ""; }
        catch { return ""; }
    }

    private static IEnumerable<KeySlot> Slots()
    {
        var sub = AppServices.Settings.Subtitle;
        foreach (var kv in sub.SttConfigs)
        {
            if (kv.Value is null) continue;
            yield return new KeySlot
            {
                Id = "subtitle.stt." + kv.Key,
                Group = ProviderGroup(kv.Key),
                Label = "语译字幕 · " + EngineCatalog.GetStt(kv.Key).DisplayName,
                Config = kv.Value,
            };
        }
        foreach (var kv in sub.TranslationConfigs)
        {
            if (kv.Value is null) continue;
            var group = ProviderGroup(kv.Key);
            yield return new KeySlot
            {
                Id = "subtitle.translation." + kv.Key,
                Group = group,
                Label = "语译字幕 · " + EngineCatalog.GetTranslation(kv.Key).DisplayName,
                Config = kv.Value,
                HasAppId = group is "baidu" or "youdao",
            };
        }

        var voice = VoiceModuleServices.Settings;
        foreach (var kv in voice.SttConfigs)
        {
            if (kv.Value is null) continue;
            yield return new KeySlot
            {
                Id = "voice.stt." + kv.Key,
                Group = ProviderGroup(kv.Key),
                Label = "语音转译 · " + EngineCatalog.GetVoiceStt(kv.Key).DisplayName,
                Config = kv.Value,
            };
        }
        foreach (var kv in voice.TranslationConfigs)
        {
            if (kv.Value is null) continue;
            var group = ProviderGroup(kv.Key);
            yield return new KeySlot
            {
                Id = "voice.translation." + kv.Key,
                Group = group,
                Label = "语音转译 · " + EngineCatalog.GetTranslation(kv.Key).DisplayName,
                Config = kv.Value,
                HasAppId = group is "baidu" or "youdao",
            };
        }
        foreach (var kv in voice.TtsConfigs)
        {
            if (kv.Value is null || kv.Key.Equals("voicebox-tts", StringComparison.OrdinalIgnoreCase)) continue;
            yield return new KeySlot
            {
                Id = "voice.tts." + kv.Key,
                Group = ProviderGroup(kv.Key),
                Label = "语音转译 · " + TtsEngineCatalog.Get(kv.Key).DisplayName,
                Config = kv.Value,
            };
        }
    }

    private static bool SameProvider(KeySlot source, KeySlot target)
    {
        if (!string.Equals(source.Group, target.Group, StringComparison.OrdinalIgnoreCase)) return false;
        // "OpenAI 兼容" can point at different providers. Only offer reuse when both slots
        // point at the same scheme+host+port (paths differ per API, e.g. chat vs speech).
        if (source.Group == "openai")
        {
            var sourceHost = Host(source.Config.Endpoint);
            return sourceHost.Length > 0 && sourceHost == Host(target.Config.Endpoint);
        }
        return true;
    }

    private static string Fingerprint(KeySlot source)
    {
        var material = source.Id + "\n" + source.GetKey().Trim() + "\n" + source.GetAppId().Trim();
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(material))).ToLowerInvariant();
    }

    /// <summary>
    /// Shows a prompt only when the source credential changed since the previous saved value.
    /// Existing non-empty, differing credentials are respected; only empty slots are offered.
    /// A source/key pair is never offered twice after its first prompt, even across restarts.
    /// </summary>
    public static bool PromptIfNeeded(Window? owner, string sourceSlotId, string? previousKey = null, string? previousAppId = null)
    {
        // Voice settings are otherwise loaded on first visit to the voice module. We may be
        // syncing from the subtitle page before that, so ensure the store exists first.
        if (VoiceModuleServices.Store is null) VoiceModuleServices.Initialize();
        var slots = Slots().ToList();
        var source = slots.FirstOrDefault(x => x.Id == sourceSlotId);
        var sourceKey = source?.GetKey().Trim() ?? "";
        if (source is null || sourceKey.Length == 0) return false;
        if (previousKey is not null && string.Equals(previousKey.Trim(), sourceKey, StringComparison.Ordinal) &&
            (!source.HasAppId || previousAppId is null || string.Equals(previousAppId.Trim(), source.GetAppId().Trim(), StringComparison.Ordinal)))
            return false;
        var targets = slots.Where(x => x.Id != source.Id && SameProvider(source, x))
            .Where(x =>
            {
                var targetKey = x.GetKey().Trim();
                if (targetKey.Length > 0 && !string.Equals(targetKey, sourceKey, StringComparison.Ordinal)) return false;
                if (source.HasAppId)
                {
                    var targetAppId = x.GetAppId().Trim();
                    if (targetAppId.Length > 0 && !string.Equals(targetAppId, source.GetAppId().Trim(), StringComparison.Ordinal)) return false;
                }
                return targetKey.Length == 0 ||
                       (source.HasAppId && x.GetAppId().Trim().Length == 0);
            })
            .ToList();
        if (targets.Count == 0) return false;
        var fingerprint = Fingerprint(source);
        if (AppServices.Settings.ApiKeySyncPrompted.Contains(fingerprint, StringComparer.Ordinal)) return false;

        var dialog = new ApiKeySyncDialog(source, targets) { Owner = owner };
        var accepted = dialog.ShowDialog() == true;
        // Remember that this source/key pair was offered. "暂不同步" must not come back after restart.
        AppServices.Settings.ApiKeySyncPrompted.Add(fingerprint);
        if (AppServices.Settings.ApiKeySyncPrompted.Count > 200)
            AppServices.Settings.ApiKeySyncPrompted = AppServices.Settings.ApiKeySyncPrompted.TakeLast(200).ToList();
        AppServices.Save();
        if (!accepted) return false;

        var changed = false;
        foreach (var target in dialog.SelectedTargets)
        {
            if (!string.Equals(target.GetKey().Trim(), sourceKey, StringComparison.Ordinal))
            {
                target.Config.ApiKey = sourceKey;
                changed = true;
            }
            if (source.HasAppId && !string.Equals(target.GetAppId().Trim(), source.GetAppId().Trim(), StringComparison.Ordinal))
            {
                target.Config.AppId = source.GetAppId().Trim();
                changed = true;
            }
        }
        if (!changed) return false;
        AppServices.Save();
        VoiceModuleServices.Save();
        return true;
    }

    private sealed class ApiKeySyncDialog : Window
    {
        private readonly List<CheckBox> _boxes = new();
        public List<KeySlot> SelectedTargets { get; } = new();

        public ApiKeySyncDialog(KeySlot source, List<KeySlot> targets)
        {
            Title = "同步 API 凭据（可选）";
            Width = 540;
            SizeToContent = SizeToContent.Height;
            ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ShowInTaskbar = false;
            Background = new SolidColorBrush(Color.FromRgb(15, 23, 38));
            var primary = new SolidColorBrush(Color.FromRgb(236, 243, 252));
            var secondary = new SolidColorBrush(Color.FromRgb(150, 172, 199));
            var panel = new StackPanel { Margin = new Thickness(24, 21, 24, 21) };
            panel.Children.Add(new TextBlock
            {
                Text = "要把这个 API 凭据同步到其他位置吗？",
                FontSize = 20,
                FontWeight = FontWeights.Bold,
                Foreground = primary,
                TextWrapping = TextWrapping.Wrap,
            });
            panel.Children.Add(new TextBlock
            {
                Text = $"来源：{source.Label}。只复制同一厂商的凭据，不改接口地址、模型名或其他设置。默认全部不勾选；已有不同凭据的位置会在勾选后覆盖。",
                Margin = new Thickness(0, 8, 0, 0),
                FontSize = 12,
                Foreground = secondary,
                TextWrapping = TextWrapping.Wrap,
                LineHeight = 20,
            });
            foreach (var target in targets)
            {
                var state = string.IsNullOrWhiteSpace(target.GetKey()) ? "目前未填写" : "已有不同的凭据（将覆盖）";
                var extra = source.HasAppId ? " · APP ID 一起同步" : "";
                var box = new CheckBox
                {
                    Content = new TextBlock
                    {
                        Text = $"{target.Label}（{state}{extra}）",
                        TextWrapping = TextWrapping.Wrap,
                        Foreground = primary,
                        FontSize = 12,
                    },
                    Margin = new Thickness(0, 12, 0, 0),
                    Tag = target,
                };
                _boxes.Add(box);
                panel.Children.Add(box);
            }
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 20, 0, 0) };
            var cancel = new Button { Content = "暂不同步", Padding = new Thickness(14, 6, 14, 6), Margin = new Thickness(0, 0, 8, 0), IsCancel = true };
            var confirm = new Button { Content = "同步所选", Padding = new Thickness(14, 6, 14, 6), IsDefault = true };
            confirm.Click += (_, _) =>
            {
                SelectedTargets.Clear();
                foreach (var box in _boxes)
                    if (box.IsChecked == true && box.Tag is KeySlot target) SelectedTargets.Add(target);
                DialogResult = SelectedTargets.Count > 0;
                Close();
            };
            buttons.Children.Add(cancel);
            buttons.Children.Add(confirm);
            panel.Children.Add(buttons);
            Content = panel;
        }
    }
}
