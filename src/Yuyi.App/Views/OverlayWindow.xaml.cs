using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Interop;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Yuyi.Core.Pipeline;
using Yuyi.Core.Settings;

namespace Yuyi.App.Views;

/// <summary>A click-through, non-activating caption layer that can sit above borderless games.</summary>
public partial class OverlayWindow : Window
{
    private double _targetBackgroundOpacity = 0.84;
    private double _bottomOffset = 96;
    private bool _showOriginal = true;
    private bool _initialized;
    private OverlaySettings? _settings;
    private bool _dragging;
    private Point _dragStartScreen;
    private double _dragStartLeft;
    private double _dragStartTop;
    private Brush _originalBrush = new SolidColorBrush(Color.FromRgb(0xBD, 0xD5, 0xF5));
    private Brush _translatedBrush = Brushes.White;
    private Brush _currentTranslatedBrush = Brushes.HotPink;
    private Brush _voiceTranscriptBrush = new SolidColorBrush(Color.FromRgb(0xBD, 0xD5, 0xF5));
    private Color _backgroundColor = Color.FromRgb(10, 16, 29);
    private bool _locked = true;
    private readonly List<CaptionEntry> _currentLines = new();
    private string? _waitingMessage;
    private readonly DispatcherTimer _revealTimer = new() { Interval = TimeSpan.FromMilliseconds(32) };
    private Guid _revealEntryId;
    private string _revealFullText = "";
    private int _revealCount;
    private int _revealStep = 1;
    private string? _fittedOriginalSource;
    private string _fittedOriginal = "";
    private double _fittedOriginalWidth = -1;

    public OverlayWindow()
    {
        InitializeComponent();
        _revealTimer.Tick += (_, _) => AdvanceReveal();
        SizeChanged += (_, _) => Reposition();
        Loaded += (_, _) => { _initialized = true; Reposition(); };
        VoiceStatusLamp.StateChanged += OnVoiceLampStateChanged;
        VoiceStatusLamp.TranscriptChanged += OnVoiceTranscriptChanged;
        Closed += (_, _) =>
        {
            VoiceStatusLamp.StateChanged -= OnVoiceLampStateChanged;
            VoiceStatusLamp.TranscriptChanged -= OnVoiceTranscriptChanged;
        };
    }

    public void ApplySettings(OverlaySettings settings)
    {
        _settings = settings;
        _showOriginal = settings.ShowOriginal;
        _targetBackgroundOpacity = settings.BackgroundOpacity;
        _bottomOffset = settings.BottomOffset;
        _originalBrush = new SolidColorBrush(ParseOverlayColor(settings.OriginalColor, Color.FromRgb(0xBD, 0xD5, 0xF5)));
        var translatedBase = ParseOverlayColor(settings.TranslatedColor, Colors.White);
        _translatedBrush = new SolidColorBrush(translatedBase);
        var currentColor = string.IsNullOrWhiteSpace(settings.CurrentTranslatedColor)
            ? OverlayVisualRules.DeriveCurrentTranslationColor(translatedBase)
            : ParseOverlayColor(settings.CurrentTranslatedColor, translatedBase);
        _currentTranslatedBrush = new SolidColorBrush(currentColor);
        _backgroundColor = ParseOverlayColor(settings.BackgroundColor, Color.FromRgb(10, 16, 29));
        _voiceTranscriptBrush = new SolidColorBrush(ParseOverlayColor(settings.VoiceTranscriptColor, Color.FromRgb(0xBD, 0xD5, 0xF5)));
        _locked = settings.Locked;
        DragHandle.Visibility = _locked ? Visibility.Collapsed : Visibility.Visible;
        UpdateClickThroughStyle();
        Width = settings.Width;
        OriginalText.Foreground = _originalBrush;
        OriginalText.FontSize = Math.Max(12, settings.OriginalFontSize);
        OriginalText.LineHeight = Math.Ceiling(Math.Max(12, settings.OriginalFontSize) * 1.42);
        _fittedOriginalSource = null;
        TranslatedText.FontSize = settings.FontSize;
        TranslatedText.Foreground = _translatedBrush;
        TranslatedText.FontWeight = FontWeights.Bold;
        TranslatedText.LineHeight = settings.FontSize * 1.42;
        Panel.Width = Math.Max(420, Width);
        VoiceTranscriptText.FontSize = Math.Max(10, settings.VoiceTranscriptFontSize);
        VoiceTranscriptText.Foreground = _voiceTranscriptBrush;
        VoiceTranscriptText.MaxWidth = Math.Max(80, Width - 80);
        UpdateVoiceTranscriptText(VoiceStatusLamp.LastTranscript);
        OriginalText.Visibility = _showOriginal ? Visibility.Visible : Visibility.Collapsed;
        var alpha = (byte)Math.Clamp((int)Math.Round(settings.BackgroundOpacity * 255), 0, 255);
        Panel.Background = new SolidColorBrush(Color.FromArgb(alpha, _backgroundColor.R, _backgroundColor.G, _backgroundColor.B));
        Panel.BorderThickness = settings.BackgroundOpacity <= 0.001 ? new Thickness(0) : new Thickness(1);
        var maxLines = Math.Max(1, settings.RecentLines) + 1;
        if (_currentLines.Count > maxLines)
            _currentLines.RemoveRange(0, _currentLines.Count - maxLines);
        if (_currentLines.Count > 0) RenderCurrentLines();
        else if (_waitingMessage is not null) RenderWaiting();
        else if (_initialized && !_dragging) Reposition();
        UpdateVoiceLampVisual(VoiceStatusLamp.State);
    }

    private void OnVoiceLampStateChanged(VoiceLampState state)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(new Action(() => UpdateVoiceLampVisual(state)));
            return;
        }
        UpdateVoiceLampVisual(state);
    }

    private void OnVoiceTranscriptChanged(string transcript)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(new Action(() => UpdateVoiceTranscriptText(transcript)));
            return;
        }
        UpdateVoiceTranscriptText(transcript);
    }

    private void UpdateVoiceTranscriptText(string transcript)
    {
        if (VoiceTranscriptText is null) return;
        VoiceTranscriptText.Text = string.IsNullOrWhiteSpace(transcript) ? "等待说话…" : transcript;
    }

    private void UpdateVoiceLampVisual(VoiceLampState state)
    {
        if (VoiceLamp is null) return;
        var colorBlind = VoiceStatusLamp.ColorBlindFriendly;
        var ready = colorBlind ? Color.FromRgb(0x38, 0xBD, 0xF8) : Color.FromRgb(0x22, 0xC5, 0x5E);
        var capturing = colorBlind ? Color.FromRgb(0xFD, 0xE0, 0x47) : Color.FromRgb(0xFA, 0xCC, 0x15);
        var output = colorBlind ? Colors.White : Color.FromRgb(0xEF, 0x44, 0x44);
        var off = Color.FromRgb(0x6B, 0x72, 0x80);
        VoiceLamp.Fill = state switch
        {
            VoiceLampState.Ready => new SolidColorBrush(ready),
            VoiceLampState.Capturing => SplitLamp(ready, capturing),
            VoiceLampState.Processing => SplitLamp(capturing, output),
            VoiceLampState.Outputting => new SolidColorBrush(output),
            _ => new SolidColorBrush(off),
        };
        VoiceLamp.ToolTip = state switch
        {
            VoiceLampState.Ready => "语音转译：待机，等待按住热键",
            VoiceLampState.Capturing => "语音转译：正在采集麦克风输入",
            VoiceLampState.Processing => "语音转译：正在识别、翻译和合成（等待译文）",
            VoiceLampState.Outputting => "语音转译：正在输出英文语音",
            _ => "语音转译：未开启（或当前不在语音转译模块）",
        };
    }

    private static Brush SplitLamp(Color left, Color right)
    {
        var brush = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0.5),
            EndPoint = new Point(1, 0.5),
        };
        brush.GradientStops.Add(new GradientStop(left, 0));
        brush.GradientStops.Add(new GradientStop(left, 0.5));
        brush.GradientStops.Add(new GradientStop(right, 0.5));
        brush.GradientStops.Add(new GradientStop(right, 1));
        return brush;
    }

    /// <summary>Previous translations and the current translation form one continuous, uniformly styled paragraph.</summary>
    public void ShowCaptions(IReadOnlyList<CaptionEntry> linesChronological)
    {
        _currentLines.Clear();
        _currentLines.AddRange(linesChronological);
        RenderCurrentLines();
    }

    private void RenderCurrentLines()
    {
        if (_currentLines.Count == 0) return;
        _waitingMessage = null;
        var current = _currentLines[^1];
        Panel.Opacity = 1;
        OriginalText.Text = FitOriginalToTwoLines(current.Original);
        OriginalText.Visibility = _showOriginal ? Visibility.Visible : Visibility.Collapsed;
        var translating = current.Stage == CaptionStage.Translating;
        string displayedTranslation;
        if (translating)
        {
            _revealTimer.Stop();
            displayedTranslation = current.TranslationDisplay;
        }
        else
        {
            displayedTranslation = PrepareReveal(current);
        }

        var previous = BuildPreviousParagraph(_currentLines.Count - 1);
        var separator = previous.Length > 0 && displayedTranslation.Length > 0
            ? ParagraphSeparator(previous[^1], displayedTranslation[0])
            : "";
        TranslatedText.Inlines.Clear();
        if (previous.Length > 0)
            TranslatedText.Inlines.Add(new Run(previous + separator) { Foreground = _translatedBrush });
        if (displayedTranslation.Length > 0)
            TranslatedText.Inlines.Add(new Run(displayedTranslation) { Foreground = _currentTranslatedBrush });
        ErrorText.Text = current.Stage == CaptionStage.Failed ? "字幕翻译没有成功，详情见语译主窗口。" : "";
        if (!IsVisible) Show();
        UpdateLayout();
        if (!_dragging) Reposition();
    }

    private string BuildPreviousParagraph(int previousCount)
    {
        var builder = new StringBuilder();
        for (var i = 0; i < previousCount && i < _currentLines.Count - 1; i++)
        {
            if (_currentLines[i].Stage == CaptionStage.Failed) continue;
            var text = _currentLines[i].TranslationDisplay.Trim();
            if (text.Length == 0) continue;
            if (builder.Length > 0) builder.Append(ParagraphSeparator(builder[^1], text[0]));
            builder.Append(text);
        }

        return builder.ToString();
    }

    private static string ParagraphSeparator(char previousLast, char nextFirst)
    {
        if (previousLast is '。' or '！' or '？' or '；' or '：' or '…' or '—')
            return IsCjk(nextFirst) ? "" : " ";
        if (previousLast is '.' or '!' or '?' or ';' or ':' or ',' or '，' or '、')
            return " ";
        if (previousLast is '”' or '’' or '」' or '』' or '）' or ')' or '"' or '\'')
            return " ";
        return IsCjk(previousLast) || IsCjk(nextFirst) ? "。" : ". ";
    }

    private static bool IsCjk(char c) =>
        (c >= '\u2E80' && c <= '\u9FFF') || (c >= '\uF900' && c <= '\uFAFF') || (c >= '\uFF00' && c <= '\uFFEF');

    /// <summary>
    /// The original gets at most two lines. Once it grows beyond that, drop old leading
    /// words so the newest part of the sentence stays visible.
    /// </summary>
    private string FitOriginalToTwoLines(string? original)
    {
        var text = (original ?? "").Trim();
        if (text.Length == 0) return "";
        var width = Math.Max(80, Width - 62);
        if (_fittedOriginalSource == text && Math.Abs(_fittedOriginalWidth - width) < 0.1) return _fittedOriginal;
        _fittedOriginalSource = text;
        _fittedOriginalWidth = width;
        if (OriginalFitsTwoLines(text, width))
        {
            _fittedOriginal = text;
            return text;
        }

        for (var i = 1; i < text.Length; i++)
        {
            if (!char.IsWhiteSpace(text[i - 1])) continue;
            var candidate = text[i..].TrimStart();
            if (!OriginalFitsTwoLines(candidate, width)) continue;
            _fittedOriginal = candidate;
            return candidate;
        }

        for (var i = 1; i < text.Length; i++)
        {
            var candidate = text[i..];
            if (!OriginalFitsTwoLines(candidate, width)) continue;
            _fittedOriginal = candidate;
            return candidate;
        }

        _fittedOriginal = text[^1..];
        return _fittedOriginal;
    }

    private bool OriginalFitsTwoLines(string text, double width)
    {
        if (text.Length == 0) return true;
        try
        {
            var typeface = new Typeface(OriginalText.FontFamily, OriginalText.FontStyle, OriginalText.FontWeight, OriginalText.FontStretch);
            var formatted = new FormattedText(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, typeface,
                OriginalText.FontSize, Brushes.Black, VisualTreeHelper.GetDpi(this).PixelsPerDip)
            {
                MaxTextWidth = Math.Max(80, width),
                LineHeight = OriginalText.LineHeight,
            };
            return formatted.Height <= OriginalText.LineHeight * 2 + 1.0;
        }
        catch
        {
            return true;
        }
    }

    private string PrepareReveal(CaptionEntry current)
    {
        if (current.Stage != CaptionStage.Completed)
        {
            _revealTimer.Stop();
            return current.TranslationDisplay;
        }

        var full = current.Translation ?? "";
        if (_revealEntryId != current.Id)
        {
            _revealEntryId = current.Id;
            _revealFullText = full;
            _revealCount = 0;
            _revealStep = Math.Max(1, (int)Math.Ceiling(full.Length / 60.0));
            if (full.Length > 0) _revealTimer.Start();
        }
        else if (!string.Equals(_revealFullText, full, StringComparison.Ordinal))
        {
            _revealFullText = full;
            _revealCount = Math.Min(_revealCount, full.Length);
        }

        _revealCount = Math.Clamp(_revealCount, 0, _revealFullText.Length);
        if (_revealCount >= _revealFullText.Length) _revealTimer.Stop();
        return _revealFullText[.._revealCount];
    }

    private void AdvanceReveal()
    {
        if (_currentLines.Count == 0)
        {
            _revealTimer.Stop();
            return;
        }

        var current = _currentLines[^1];
        if (current.Stage != CaptionStage.Completed || current.Id != _revealEntryId)
        {
            _revealTimer.Stop();
            return;
        }

        if (_revealCount >= _revealFullText.Length)
        {
            _revealTimer.Stop();
            return;
        }

        _revealCount = Math.Min(_revealFullText.Length, _revealCount + Math.Max(1, _revealStep));
        RenderCurrentLines();
        if (_revealCount >= _revealFullText.Length) _revealTimer.Stop();
    }

    /// <summary>The overlay stays visible while listening; this fills the empty state between captions.</summary>
    public void ShowWaiting(string message)
    {
        _currentLines.Clear();
        _revealTimer.Stop();
        _revealEntryId = Guid.Empty;
        _revealFullText = "";
        _revealCount = 0;
        _waitingMessage = message;
        RenderWaiting();
    }

    private void RenderWaiting()
    {
        if (_waitingMessage is null) return;
        Panel.Opacity = 1;
        OriginalText.Text = "";
        OriginalText.Visibility = Visibility.Collapsed;
        TranslatedText.Inlines.Clear();
        TranslatedText.Inlines.Add(new Run(_waitingMessage)
        {
            FontSize = _settings?.FontSize ?? 32,
            Foreground = _currentTranslatedBrush,
            FontWeight = FontWeights.Normal,
        });
        ErrorText.Text = "";
        if (!IsVisible) Show();
        UpdateLayout();
        if (!_dragging) Reposition();
    }

    public void ClearAndHide()
    {
        _currentLines.Clear();
        _revealTimer.Stop();
        _revealEntryId = Guid.Empty;
        _revealFullText = "";
        _revealCount = 0;
        _waitingMessage = null;
        TranslatedText.Inlines.Clear();
        Hide();
    }

    private void Reposition()
    {
        if (!_initialized || _dragging) return;
        if (_settings?.CustomLeft is double customLeft && _settings.CustomTop is double customTop)
        {
            var screenLeft = SystemParameters.VirtualScreenLeft;
            var screenTop = SystemParameters.VirtualScreenTop;
            var screenWidth = SystemParameters.VirtualScreenWidth;
            var screenHeight = SystemParameters.VirtualScreenHeight;
            var minLeft = screenLeft - Math.Max(0, ActualWidth - 120);
            var maxLeft = Math.Max(minLeft, screenLeft + screenWidth - 120);
            var minTop = screenTop;
            var maxTop = Math.Max(minTop, screenTop + screenHeight - Math.Min(60, ActualHeight));
            Left = Math.Clamp(customLeft, minLeft, maxLeft);
            Top = Math.Clamp(customTop, minTop, maxTop);
            return;
        }

        var workArea = SystemParameters.WorkArea;
        var desiredWidth = Math.Min(Math.Max(Width, 420), Math.Max(420, workArea.Width - 36));
        if (Math.Abs(Width - desiredWidth) > 0.5) Width = desiredWidth;
        Left = workArea.Left + (workArea.Width - ActualWidth) / 2;
        Top = workArea.Bottom - ActualHeight - _bottomOffset;
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var handle = new WindowInteropHelper(this).Handle;
        var style = GetWindowLongPtr(handle, -20).ToInt64();
        style |= 0x00080000L | 0x08000000L | 0x00000080L; // LAYERED | NOACTIVATE | TOOLWINDOW
        SetWindowLongPtr(handle, -20, new IntPtr(style));
        UpdateClickThroughStyle();
    }

    private void UpdateClickThroughStyle()
    {
        var handle = new WindowInteropHelper(this).Handle;
        if (handle == IntPtr.Zero) return;
        var style = GetWindowLongPtr(handle, -20).ToInt64();
        if (_locked)
        {
            // WS_EX_TRANSPARENT gives real cross-process click-through. WM_NCHITTEST=HTTRANSPARENT is not enough.
            style |= 0x00000020L;
        }
        else
        {
            style &= ~0x00000020L;
        }

        SetWindowLongPtr(handle, -20, new IntPtr(style));
    }

    private void Panel_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (!IsVisible || _locked) return;
        _dragStartScreen = PointToScreen(e.GetPosition(this));
        _dragStartLeft = Left;
        _dragStartTop = Top;
        _dragging = true;
        Panel.Opacity = 1;
        Panel.CaptureMouse();
        e.Handled = true;
    }

    private void Panel_MouseMove(object sender, MouseEventArgs e)
    {
        if (!_dragging) return;
        if (e.LeftButton != MouseButtonState.Pressed)
        {
            EndDrag(persist: true);
            return;
        }

        var current = PointToScreen(e.GetPosition(this));
        var dpi = VisualTreeHelper.GetDpi(this);
        Left = _dragStartLeft + (current.X - _dragStartScreen.X) / dpi.DpiScaleX;
        Top = _dragStartTop + (current.Y - _dragStartScreen.Y) / dpi.DpiScaleY;
        e.Handled = true;
    }

    private void Panel_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        EndDrag(persist: true);
        e.Handled = true;
    }

    private void Panel_LostMouseCapture(object sender, MouseEventArgs e)
    {
        EndDrag(persist: true);
    }

    private void EndDrag(bool persist)
    {
        if (!_dragging) return;
        _dragging = false;
        if (Panel.IsMouseCaptured) Panel.ReleaseMouseCapture();
        if (persist && _settings is not null)
        {
            _settings.CustomLeft = Left;
            _settings.CustomTop = Top;
            AppServices.Save();
        }
    }

    private static Color ParseOverlayColor(string? text, Color fallback)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(text) && ColorConverter.ConvertFromString(text.Trim()) is Color color) return color;
        }
        catch
        {
            // Invalid colors fall back to the readable default.
        }

        return fallback;
    }

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr dwNewLong);
}
