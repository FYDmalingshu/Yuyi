using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace Yuyi.TestPlayer;

/// <summary>Test-only window that renders an English dialogue loop through the default output device.</summary>
internal static class Program
{
    [STAThread]
    private static void Main()
    {
        var app = new Application();
        var wavPath = Path.Combine(AppContext.BaseDirectory, "test-dialogue.wav");
        var title = "YUYI TEST GAME · 英语对白测试";
        var window = new Window
        {
            Title = title,
            Width = 560,
            Height = 300,
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
            Background = new SolidColorBrush(Color.FromRgb(24, 19, 46)),
        };
        var panel = new StackPanel { Margin = new Thickness(26) };
        panel.Children.Add(new TextBlock { Text = title, FontSize = 24, FontWeight = FontWeights.Bold, Foreground = Brushes.White });
        panel.Children.Add(new TextBlock
        {
            Text = "这是语译的本地音频测试窗口：每 8 秒循环播放一句英语游戏对白。\n字幕浮窗应只捕获这个进程的声音，而不是其他程序。",
            FontSize = 14,
            Foreground = new SolidColorBrush(Color.FromRgb(178, 188, 220)),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 14, 0, 0),
            LineHeight = 24,
        });
        window.Content = panel;

        WaveOutEvent? player = null;
        LoopWaveStream? loop = null;
        window.Loaded += (_, _) =>
        {
            try
            {
                loop = new LoopWaveStream(wavPath);
                player = new WaveOutEvent { DesiredLatency = 250 };
                player.Init(loop);
                player.Play();
            }
            catch (Exception ex)
            {
                panel.Children.Add(new TextBlock { Text = "Audio failed: " + ex.Message, Foreground = Brushes.Orange, Margin = new Thickness(0, 12, 0, 0), TextWrapping = TextWrapping.Wrap });
            }
        };
        window.Closed += (_, _) =>
        {
            try { player?.Stop(); } catch { }
            try { player?.Dispose(); } catch { }
            try { loop?.Dispose(); } catch { }
        };
        app.Run(window);
    }

    private sealed class LoopWaveStream : WaveStream
    {
        private readonly WaveFileReader _inner;

        public LoopWaveStream(string path) => _inner = new WaveFileReader(path);
        public override WaveFormat WaveFormat => _inner.WaveFormat;
        public override long Length => _inner.Length;
        public override long Position { get => _inner.Position; set => _inner.Position = value; }

        public override int Read(byte[] buffer, int offset, int count)
        {
            var total = 0;
            while (total < count)
            {
                var read = _inner.Read(buffer, offset + total, count - total);
                if (read == 0)
                {
                    if (_inner.Length == 0) break;
                    _inner.Position = 0;
                    continue;
                }

                total += read;
            }

            return total;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) _inner.Dispose();
            base.Dispose(disposing);
        }
    }
}
