using System.Windows;
using System.Windows.Controls;
using Yuyi.App.Modules.Voice;

namespace Yuyi.App.Modules.Voice.Views;

public enum VoiceWorkspacePage
{
    Ptt,
    Settings,
    Engines,
}

/// <summary>The built-in voice translation module. Its three pages share one VoiceWorkspace in the main window.</summary>
public partial class VoiceModuleWorkspace : UserControl
{
    private readonly VoiceWorkspace _workspace;
    private readonly PttPage _pttPage;
    private VoiceSettingsPage? _voicePage;
    private VoiceEnginesPage? _enginesPage;
    private object? _currentPage;
    private bool _shutDown;

    public VoiceModuleWorkspace()
    {
        InitializeComponent();
        _workspace = new VoiceWorkspace();
        _pttPage = new PttPage(_workspace);
        _currentPage = _pttPage;
        TabContent.Content = _pttPage;
    }

    public void ShowPage(VoiceWorkspacePage page)
    {
        if (_shutDown) return;
        object next = page switch
        {
            VoiceWorkspacePage.Settings => _voicePage ??= new VoiceSettingsPage(_workspace),
            VoiceWorkspacePage.Engines => _enginesPage ??= new VoiceEnginesPage(),
            _ => _pttPage,
        };
        if (ReferenceEquals(_currentPage, next)) return;
        _currentPage = next;
        TabContent.Content = next;
    }

    public void OnActivated()
    {
        if (_shutDown) return;
        _pttPage.SetActive(true);
        switch (_currentPage)
        {
            case VoiceSettingsPage voice:
                voice.OnActivated();
                break;
            case VoiceEnginesPage engines:
                engines.OnActivated();
                break;
        }
    }

    public void OnDeactivated()
    {
        if (_shutDown) return;
        // A user can opt into keeping push-to-talk active outside this module and while hidden to tray.
        if (VoiceModuleServices.Settings.BackgroundHotkey) return;
        _pttPage.SetActive(false);
    }

    public void Shutdown()
    {
        if (_shutDown) return;
        _shutDown = true;
        _pttPage.Shutdown();
        _voicePage?.Shutdown();
        _workspace.Dispose();
    }
}
