using System.Windows;
using System.Threading;
using System.Windows.Threading;
using Yuyi.App.Modules.Voice;
using Yuyi.Core.Logging;
using Yuyi.Core.Providers;

namespace Yuyi.App;

public partial class App : Application
{
    private const string InstanceMutexName = @"Local\Yuyi.SingleInstance.v1";
    private const string ActivateEventName = @"Local\Yuyi.SingleInstance.Activate.v1";
    private Mutex? _instanceMutex;
    private EventWaitHandle? _activateEvent;
    private RegisteredWaitHandle? _activateWait;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (!TryAcquireSingleInstance())
        {
            Shutdown();
            return;
        }
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
            AppLog.Error("unhandled AppDomain exception", args.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            AppLog.Error("unobserved task exception", args.Exception);
            args.SetObserved();
        };

        try
        {
            AppServices.Initialize();
            VoiceModuleServices.Initialize();
            var window = new MainWindow();
            MainWindow = window;
            window.Show();
        }
        catch (Exception ex)
        {
            AppLog.Error("startup failed", ex);
            MessageBox.Show("语译启动失败：\n" + ex.Message, "语译", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    private static void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        AppLog.Error("unhandled UI exception", e.Exception);
        e.Handled = true;
        MessageBox.Show("操作发生错误：\n" + e.Exception.Message, "语译", MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    private bool TryAcquireSingleInstance()
    {
        try
        {
            var mutex = new Mutex(true, InstanceMutexName, out var createdNew);
            if (!createdNew)
            {
                mutex.Dispose();
                for (var i = 0; i < 5; i++)
                {
                    try
                    {
                        using var signal = EventWaitHandle.OpenExisting(ActivateEventName);
                        signal.Set();
                        break;
                    }
                    catch (WaitHandleCannotBeOpenedException)
                    {
                        Thread.Sleep(100);
                    }
                }

                return false;
            }

            _instanceMutex = mutex;
            _activateEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ActivateEventName);
            _activateWait = ThreadPool.RegisterWaitForSingleObject(
                _activateEvent,
                (_, _) => Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (MainWindow is MainWindow window)
                    {
                        AppLog.Info("second launch activated the existing window");
                        window.ShowFromTray();
                    }
                })),
                null,
                Timeout.Infinite,
                executeOnlyOnce: false);
            return true;
        }
        catch (Exception ex)
        {
            AppLog.Warn("single-instance protection unavailable: " + ex.Message);
            return true;
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try { _activateWait?.Unregister(null); } catch { }
        try { _activateEvent?.Dispose(); } catch { }
        _activateEvent = null;
        _activateWait = null;
        try
        {
            if (_instanceMutex is not null)
            {
                _instanceMutex.ReleaseMutex();
                _instanceMutex.Dispose();
            }
        }
        catch { }
        _instanceMutex = null;
        EngineRegistry.ShutdownLocalEngines();
        base.OnExit(e);
    }
}
