using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using Drawing = System.Drawing;
using Forms = System.Windows.Forms;
using Yuyi.App.Modules.Voice;
using Yuyi.App.Modules.Voice.Views;
using Yuyi.App.Views;
using Yuyi.Core.Logging;
using Yuyi.Core.Providers;

namespace Yuyi.App;

public partial class MainWindow : Window
{
    private SubtitlePage? _subtitlePage;
    private EngineSettingsPage? _sttPage;
    private EngineSettingsPage? _translationPage;
    private ComponentsPage? _componentsPage;
    private SettingsPage? _settingsPage;
    private LocalMemoryPage? _memoryPage;
    private VoiceModuleWorkspace? _voiceModule;
    private bool _startupScheduled;
    private bool _ready;
    private bool _allowClose;
    private bool _closing;
    private object? _currentPage;
    private Forms.NotifyIcon? _trayIcon;
    private Forms.ContextMenuStrip? _trayMenu;
    private Drawing.Icon? _trayDrawingIcon;
    private bool _exitRequested;
    private bool _hidingToTray;
    private bool _trayBalloonShown;

    public MainWindow()
    {
        InitializeComponent();
        AppServices.SettingsSaved += UpdateTrayHint;
        AppServices.MemoryReviewRequested += OnMemoryReviewRequested;
        UpdateTrayHint();
        NavScroll.IsEnabled = false;
        InitializeTrayIcon();
        if (Application.Current is not null)
        {
            Application.Current.SessionEnding += (_, _) => _exitRequested = true;
        }
        Loaded += MainWindow_Loaded;
    }

    private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        if (_startupScheduled) return;
        _startupScheduled = true;
        Loaded -= MainWindow_Loaded;
        // Let WPF paint the window and the loading panel before constructing the first page.
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        try
        {
            _ready = true;
            NavigateInitial();
            if (VoiceModuleServices.Settings.BackgroundHotkey)
            {
                // The voice page is not necessarily visible at launch, but an opted-in background
                // hotkey must still work from the tray or any other page.
                GetOrCreateVoiceModule().OnActivated();
            }
            NavScroll.IsEnabled = true;
            StartupPlaceholder.Visibility = Visibility.Collapsed;
            if (OfflineEnginePaths.UsingLegacy)
            {
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                var openComponents = MessageBox.Show(
                    "检测到旧版 userdata 中的离线引擎尚未迁移。\n\n" +
                    "语译不会自动移动大文件，当前会继续使用旧目录中的引擎。\n" +
                    "是否现在打开“离线组件”页查看并迁移？",
                    "离线引擎迁移",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Question);
                if (openComponents == MessageBoxResult.Yes) ComponentsNav.IsChecked = true;
            }
        }
        catch (Exception ex)
        {
            AppLog.Error("initial page load failed", ex);
            StartupPlaceholderText.Text = "界面加载失败：" + ex.Message;
        }
    }

    private VoiceModuleWorkspace GetOrCreateVoiceModule()
    {
        if (_voiceModule is not null) return _voiceModule;
        VoiceModuleServices.Initialize();
        _voiceModule = new VoiceModuleWorkspace();
        return _voiceModule;
    }

    private void InitializeTrayIcon()
    {
        try
        {
            var icon = Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath!)
                ?? throw new InvalidOperationException("无法读取程序图标。");
            var menu = new Forms.ContextMenuStrip();
            var showItem = new Forms.ToolStripMenuItem("显示语译");
            showItem.Click += (_, _) => Dispatcher.BeginInvoke(new Action(ShowFromTray));
            var exitItem = new Forms.ToolStripMenuItem("退出语译");
            exitItem.Click += (_, _) => Dispatcher.BeginInvoke(new Action(RequestExit));
            menu.Items.Add(showItem);
            menu.Items.Add(new Forms.ToolStripSeparator());
            menu.Items.Add(exitItem);
            var tray = new Forms.NotifyIcon
            {
                Icon = icon,
                Text = "语译 · 字幕与语音转译",
                ContextMenuStrip = menu,
                Visible = true,
            };
            tray.DoubleClick += (_, _) => Dispatcher.BeginInvoke(new Action(ShowFromTray));
            _trayDrawingIcon = icon;
            _trayMenu = menu;
            _trayIcon = tray;
        }
        catch (Exception ex)
        {
            AppLog.Error("tray icon initialization failed", ex);
        }
    }

    public void ShowFromTray()
    {
        if (_exitRequested) return;
        _hidingToTray = false;
        ShowInTaskbar = true;
        Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
    }

    private void HideToTray()
    {
        if (_trayIcon is null || _exitRequested || _hidingToTray || !IsVisible) return;
        _hidingToTray = true;
        try
        {
            ShowInTaskbar = false;
            WindowState = WindowState.Normal;
            Hide();
            if (!_trayBalloonShown)
            {
                _trayBalloonShown = true;
                _trayIcon.ShowBalloonTip(2200, "语译仍在后台运行", "字幕监听和浮窗会继续。双击托盘图标恢复窗口，右键可退出。", Forms.ToolTipIcon.Info);
            }

            AppLog.Info("main window hidden to tray");
        }
        catch (Exception ex)
        {
            AppLog.Error("hiding to tray failed", ex);
        }
        finally
        {
            _hidingToTray = false;
        }
    }

    private void RequestExit()
    {
        if (_exitRequested) return;
        _exitRequested = true;
        _hidingToTray = false;
        Close();
    }

    private void DisposeTrayIcon()
    {
        var tray = _trayIcon;
        _trayIcon = null;
        if (tray is not null)
        {
            try { tray.Visible = false; tray.Dispose(); } catch { }
        }
        _trayMenu?.Dispose();
        _trayMenu = null;
        _trayDrawingIcon?.Dispose();
        _trayDrawingIcon = null;
    }

    protected override void OnStateChanged(EventArgs e)
    {
        base.OnStateChanged(e);
        if (WindowState == WindowState.Minimized && _trayIcon is not null && !_exitRequested && !_hidingToTray &&
            AppServices.Settings.MinimizeWindowToTray)
        {
            Dispatcher.BeginInvoke(new Action(HideToTray));
        }
    }

    private void NavigateInitial()
    {
        // Subtitle settings may remember that its module is disabled. The navigation stays visible;
        // the user can still open the subtitle page and re-enable it there at any time.
        if (!AppServices.Settings.SubtitleEnabled) VoiceNav.IsChecked = true;
        else SubtitleNav.IsChecked = true;
    }

    private void Nav_Checked(object sender, RoutedEventArgs e)
    {
        if (!_ready) return;
        var tag = (sender as FrameworkElement)?.Tag as string;
        object page = tag switch
        {
            "stt" => _sttPage ??= new EngineSettingsPage(EnginePageKind.SpeechRecognition),
            "translation" => _translationPage ??= new EngineSettingsPage(EnginePageKind.Translation),
            "voice" or "voice-settings" or "voice-engines" => GetOrCreateVoiceModule(),
            "components" => _componentsPage ??= new ComponentsPage(),
            "settings" => _settingsPage ??= new SettingsPage(),
            "memory" => _memoryPage ??= new LocalMemoryPage(),
            _ => _subtitlePage ??= new SubtitlePage(),
        };
        if (page is VoiceModuleWorkspace workspace)
            workspace.ShowPage(tag switch
            {
                "voice-settings" => VoiceWorkspacePage.Settings,
                "voice-engines" => VoiceWorkspacePage.Engines,
                _ => VoiceWorkspacePage.Ptt,
            });
        if (ReferenceEquals(_currentPage, page))
        {
            if (page is VoiceModuleWorkspace) _voiceModule?.OnActivated();
            return;
        }

        if (ReferenceEquals(_currentPage, _voiceModule)) _voiceModule?.OnDeactivated();
        _currentPage = page;
        PageHost.Content = page;
        if (page is VoiceModuleWorkspace)
        {
            _voiceModule?.OnActivated();
            return;
        }

        switch (page)
        {
            case SubtitlePage subtitle:
                subtitle.OnActivated();
                break;
            case EngineSettingsPage engine:
                engine.OnActivated();
                break;
            case ComponentsPage components:
                components.OnActivated();
                break;
            case SettingsPage settings:
                settings.OnActivated();
                break;
            case LocalMemoryPage memory:
                memory.OnActivated();
                break;
        }
    }

    private void OnMemoryReviewRequested()
    {
        if (!_ready) return;
        Dispatcher.BeginInvoke(new Action(() =>
        {
            LocalMemoryNav.IsChecked = true;
            _memoryPage?.OnActivated();
        }));
    }

    private void MainWindow_PreviewDragOver(object sender, DragEventArgs e)
    {
        e.Effects = _ready && e.Data.GetDataPresent(DataFormats.FileDrop)
            ? DragDropEffects.Copy
            : DragDropEffects.None;
        e.Handled = true;
    }

    private async void MainWindow_PreviewDrop(object sender, DragEventArgs e)
    {
        if (!_ready || e.Data.GetData(DataFormats.FileDrop) is not string[] files || files.Length == 0) return;
        e.Handled = true;
        if (files.Length > 1)
        {
            MessageBox.Show("一次请拖入一个文件：模型 .bin / .gguf，或运行库 .zip。请逐个拖入。", "导入离线组件",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        ComponentsNav.IsChecked = true;
        if (_componentsPage is not null) await _componentsPage.HandleDroppedFilesAsync(files);
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        try
        {
            var handle = new WindowInteropHelper(this).Handle;
            var dark = 1;
            DwmSetWindowAttribute(handle, 20, ref dark, sizeof(int));
        }
        catch { }
    }

    protected override async void OnClosing(CancelEventArgs e)
    {
        if (_allowClose)
        {
            base.OnClosing(e);
            return;
        }

        if (AppServices.Settings.CloseWindowToTray && _trayIcon is not null && !_exitRequested)
        {
            e.Cancel = true;
            HideToTray();
            return;
        }

        e.Cancel = true;
        if (_closing) return;
        _closing = true;
        // Let the current native close request unwind before any later Close() call.
        await Task.Yield();
        try
        {
            _voiceModule?.Shutdown();
            if (_subtitlePage is not null) await _subtitlePage.ShutdownAsync();
        }
        catch (Exception ex)
        {
            AppLog.Error("shutdown failed", ex);
        }
        finally
        {
            _allowClose = true;
            DisposeTrayIcon();
            _ = Dispatcher.BeginInvoke(new Action(Close));
        }
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    private void UpdateTrayHint()
    {
        var close = AppServices.Settings.CloseWindowToTray;
        var minimize = AppServices.Settings.MinimizeWindowToTray;
        TrayHintText.Text = (close, minimize) switch
        {
            (true, true) => "关闭或最小化窗口会缩到托盘继续运行；右键托盘图标可退出。",
            (true, false) => "关闭窗口会缩到托盘继续运行；最小化只到任务栏。右键托盘图标可退出。",
            (false, true) => "关闭窗口会退出语译；最小化会缩到托盘继续运行。",
            _ => "关闭窗口会退出语译；最小化只到任务栏。可在“设置”里改为缩到托盘。",
        };
    }
}
