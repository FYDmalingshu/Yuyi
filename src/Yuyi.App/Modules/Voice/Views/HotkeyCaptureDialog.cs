using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Yuyi.VoiceCore;

namespace Yuyi.App.Modules.Voice.Views;

/// <summary>Captures one key or a modifier + key combo. Esc cancels; no external conflict probing.</summary>
public sealed class HotkeyCaptureDialog : Window
{
    private readonly TextBlock _preview;
    public string? Result { get; private set; }

    private HotkeyCaptureDialog(string current)
    {
        Title = "更改按住说话热键";
        Width = 470;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        Background = new SolidColorBrush(Color.FromRgb(15, 23, 38));
        var primary = new SolidColorBrush(Color.FromRgb(236, 243, 252));
        var secondary = new SolidColorBrush(Color.FromRgb(150, 172, 199));
        var accent = new SolidColorBrush(Color.FromRgb(93, 205, 255));

        var panel = new StackPanel { Margin = new Thickness(24, 21, 24, 21) };
        panel.Children.Add(new TextBlock
        {
            Text = "请按下新的按住说话热键",
            FontSize = 20,
            FontWeight = FontWeights.Bold,
            Foreground = primary,
        });
        panel.Children.Add(new TextBlock
        {
            Text = "支持单个按键或组合键：先按住 Ctrl / Shift / Alt，再按一个主键，例如 Ctrl+Shift+V。按 Esc 取消。",
            Margin = new Thickness(0, 8, 0, 0),
            FontSize = 12,
            Foreground = secondary,
            TextWrapping = TextWrapping.Wrap,
            LineHeight = 20,
        });
        _preview = new TextBlock
        {
            Text = "当前：" + PttKeys.DisplayName(current),
            Margin = new Thickness(0, 18, 0, 0),
            FontSize = 21,
            FontWeight = FontWeights.SemiBold,
            Foreground = accent,
            TextWrapping = TextWrapping.Wrap,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        panel.Children.Add(_preview);
        panel.Children.Add(new TextBlock
        {
            Text = "热键仍会被游戏接收；没有做冲突检测。",
            Margin = new Thickness(0, 12, 0, 0),
            FontSize = 11,
            Foreground = secondary,
            TextWrapping = TextWrapping.Wrap,
        });
        Content = panel;
        PreviewKeyDown += OnPreviewKeyDown;
        Loaded += (_, _) => Focus();
    }

    public static string? Capture(Window? owner, string current)
    {
        var dialog = new HotkeyCaptureDialog(current) { Owner = owner };
        dialog.ShowDialog();
        return dialog.Result;
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        e.Handled = true;
        if (e.Key == Key.Escape)
        {
            DialogResult = false;
            Close();
            return;
        }

        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (IsPureModifier(key))
        {
            _preview.Text = "继续按住修饰键，再按一个主键…";
            return;
        }

        var token = KeyToken(key);
        if (token is null)
        {
            _preview.Text = "这个键不支持，请换一个键。";
            return;
        }

        var parts = new List<string>();
        var modifiers = Keyboard.Modifiers;
        if (modifiers.HasFlag(ModifierKeys.Control)) parts.Add("Ctrl");
        if (modifiers.HasFlag(ModifierKeys.Shift)) parts.Add("Shift");
        if (modifiers.HasFlag(ModifierKeys.Alt)) parts.Add("Alt");
        if (modifiers.HasFlag(ModifierKeys.Windows)) parts.Add("Win");
        parts.Add(token);
        if (!PttKeys.TryNormalize(string.Join("+", parts), out var normalized))
        {
            _preview.Text = "这个组合不支持：只能由 Ctrl / Shift / Alt / Win 加一个主键组成。";
            return;
        }
        Result = normalized;
        DialogResult = true;
        Close();
    }

    private static bool IsPureModifier(Key key) => key is Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift
        or Key.LeftAlt or Key.RightAlt or Key.LWin or Key.RWin or Key.System;

    private static string? KeyToken(Key key)
    {
        if (key is >= Key.A and <= Key.Z) return key.ToString();
        if (key is >= Key.D0 and <= Key.D9) return ((char)('0' + (key - Key.D0))).ToString();
        if (key is >= Key.NumPad0 and <= Key.NumPad9) return "NumPad" + (key - Key.NumPad0);
        if (key is >= Key.F1 and <= Key.F24) return "F" + (key - Key.F1 + 1);
        return key switch
        {
            Key.Tab => "Tab",
            Key.Enter or Key.Return => "Enter",
            Key.Space => "Space",
            Key.Back => "Backspace",
            Key.Insert => "Insert",
            Key.Delete => "Delete",
            Key.Home => "Home",
            Key.End => "End",
            Key.PageUp => "PageUp",
            Key.PageDown => "PageDown",
            Key.Up => "Up",
            Key.Down => "Down",
            Key.Left => "Left",
            Key.Right => "Right",
            Key.Pause => "Pause",
            Key.Scroll => "ScrollLock",
            Key.Snapshot => "PrintScreen",
            Key.CapsLock => "CapsLock",
            Key.NumLock => "NumLock",
            Key.Multiply => "Multiply",
            Key.Add => "Add",
            Key.Separator => "Separator",
            Key.Subtract => "Subtract",
            Key.Decimal => "Decimal",
            Key.Divide => "Divide",
            Key.OemSemicolon => "OemSemicolon",
            Key.OemPlus => "OemPlus",
            Key.OemComma => "OemComma",
            Key.OemMinus => "OemMinus",
            Key.OemPeriod => "OemPeriod",
            Key.OemQuestion => "OemQuestion",
            Key.OemTilde => "OemTilde",
            Key.OemOpenBrackets => "OemOpenBrackets",
            Key.OemPipe => "OemPipe",
            Key.OemCloseBrackets => "OemCloseBrackets",
            Key.OemQuotes => "OemQuotes",
            Key.OemBackslash => "OemBackslash",
            _ => null,
        };
    }
}
