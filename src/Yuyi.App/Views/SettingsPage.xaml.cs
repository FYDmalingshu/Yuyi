using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using Yuyi.Core;
using Yuyi.Core.Providers;

namespace Yuyi.App.Views;

public partial class SettingsPage : UserControl
{
    private bool _loading;

    public SettingsPage()
    {
        InitializeComponent();
        RefreshView();
    }

    public void OnActivated()
    {
        if (!_loading) RefreshView();
    }

    private void RefreshView()
    {
        _loading = true;
        try
        {
            var settings = AppServices.Settings;
            CloseToTrayCheck.IsChecked = settings.CloseWindowToTray;
            MinimizeToTrayCheck.IsChecked = settings.MinimizeWindowToTray;
            DataDirectoryText.Text = AppPaths.Root;
            EnginesDirectoryText.Text = OfflineEnginePaths.Root + (OfflineEnginePaths.UsingLegacy ? "（临时使用旧版 userdata，尚未迁移）" : "");
            var version = typeof(SettingsPage).Assembly.GetName().Version;
            VersionText.Text = "语译 " + (version is null ? "版本未知" : version.ToString(3));
        }
        finally { _loading = false; }
    }

    private void TrayCheck_Click(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        var settings = AppServices.Settings;
        settings.CloseWindowToTray = CloseToTrayCheck.IsChecked == true;
        settings.MinimizeWindowToTray = MinimizeToTrayCheck.IsChecked == true;
        AppServices.Save();
    }

    private void OpenDataDirectory_Click(object sender, RoutedEventArgs e) => OpenDirectory(AppPaths.Root);

    private void OpenLogsDirectory_Click(object sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(AppPaths.LogsDirectory);
        OpenDirectory(AppPaths.LogsDirectory);
    }

    private void OpenReadme_Click(object sender, RoutedEventArgs e)
    {
        var readme = Path.Combine(AppContext.BaseDirectory, "README.md");
        if (!File.Exists(readme))
        {
            MessageBox.Show("没有在程序目录里找到 README.md。", "使用说明", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        try { Process.Start(new ProcessStartInfo(readme) { UseShellExecute = true }); }
        catch (Exception ex)
        {
            MessageBox.Show("无法打开使用说明：" + ex.Message, "使用说明", MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }

    private static void OpenDirectory(string path)
    {
        try
        {
            Directory.CreateDirectory(path);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            MessageBox.Show("无法打开目录：" + ex.Message, "打开目录", MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }
}
