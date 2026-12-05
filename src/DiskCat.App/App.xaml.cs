using System.Windows;
using DiskCat.Core.Security;
using DiskCat.Core.Storage;

namespace DiskCat.App;

public partial class App : Application
{
    private const string SingleInstanceMutexName = @"Local\DiskCat_SingleInstance_Mutex";

    private Mutex? _instanceMutex;
    private bool _ownsMutex;
    private AppDataStore? _store;

    public bool IsDarkTheme { get; private set; }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        _store = new AppDataStore();
        RegisterGlobalExceptionHandlers();

        bool isElevatedRestart = e.Args.Any(a => string.Equals(a, "--elevated-restart", StringComparison.OrdinalIgnoreCase));
        if (!TryAcquireSingleInstance(isElevatedRestart))
        {
            bool activated = Win32Native.TryActivateExistingInstanceWindow();
            if (!activated)
            {
                MessageBox.Show(
                    "DiskCat 喵盘管家已在运行中。\n为防止多实例并发修改隔离区清单，请直接切换到已打开的窗口。",
                    "DiskCat 喵盘管家",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
            }
            Shutdown();
            return;
        }

        // Restore persisted light/dark theme before MainWindow is constructed
        var settings = _store.LoadSettings();
        ApplyTheme(settings.IsDarkTheme);

        var mainWindow = new MainWindow();
        MainWindow = mainWindow;
        mainWindow.Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        ReleaseSingleInstanceMutex();
        base.OnExit(e);
    }

    private void RegisterGlobalExceptionHandlers()
    {
        DispatcherUnhandledException += (_, args) =>
        {
            _store?.AppendCrashLog("DispatcherUnhandledException", args.Exception);
            MessageBox.Show(
                $"发生未处理异常（应用已拦截以防崩溃，详情已写入 crash.log）：\n{args.Exception.Message}",
                "DiskCat 喵盘管家",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            args.Handled = true;
        };

        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            var ex = args.ExceptionObject as Exception ?? new Exception(args.ExceptionObject?.ToString() ?? "Unknown unhandled error");
            _store?.AppendCrashLog("AppDomain.UnhandledException", ex);
        };

        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            _store?.AppendCrashLog("TaskScheduler.UnobservedTaskException", args.Exception);
            args.SetObserved();
        };
    }

    private bool TryAcquireSingleInstance(bool waitForPreviousExit)
    {
        try
        {
            _instanceMutex = new Mutex(initiallyOwned: true, SingleInstanceMutexName, out bool createdNew);
            if (createdNew)
            {
                _ownsMutex = true;
                return true;
            }

            if (waitForPreviousExit)
            {
                try
                {
                    if (_instanceMutex.WaitOne(TimeSpan.FromSeconds(4)))
                    {
                        _ownsMutex = true;
                        return true;
                    }
                }
                catch (AbandonedMutexException)
                {
                    _ownsMutex = true;
                    return true;
                }
            }

            _instanceMutex.Dispose();
            _instanceMutex = null;
            return false;
        }
        catch
        {
            return true;
        }
    }

    public void ReleaseSingleInstanceMutex()
    {
        if (_instanceMutex is null) return;
        try
        {
            if (_ownsMutex)
                _instanceMutex.ReleaseMutex();
        }
        catch { }
        finally
        {
            _ownsMutex = false;
            _instanceMutex.Dispose();
            _instanceMutex = null;
        }
    }

    public void TryReacquireSingleInstanceMutex()
    {
        if (_instanceMutex is not null) return;
        TryAcquireSingleInstance(waitForPreviousExit: false);
    }

    public void ApplyTheme(bool dark)
    {
        IsDarkTheme = dark;
        var dicts = Resources.MergedDictionaries;
        if (dicts.Count > 0)
        {
            dicts[0] = new ResourceDictionary
            {
                Source = new Uri(dark ? "Themes/DarkTheme.xaml" : "Themes/LightTheme.xaml", UriKind.Relative)
            };
        }
    }
}
