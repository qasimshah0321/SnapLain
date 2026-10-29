using System.Windows;
using System.Windows.Interop;
using Pixora.Settings;
using static Pixora.Native.NativeMethods;

namespace Pixora;

public partial class App : Application
{
    static readonly TimeSpan SplashDuration = TimeSpan.FromSeconds(3);
    const string InstanceName = @"Local\Pixora.Instance";
    const string ShowSignalName = @"Local\Pixora.Show";

    Mutex? _instance;
    bool _ownsInstance;
    EventWaitHandle? _showSignal;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        // Started by Windows at sign-in: no splash and no window, just the tray icon.
        bool background = e.Args.Contains(StartupRegistration.BackgroundArgument);

        // One Pixora per sign-in (it lives in the tray): a second launch asks the running one to show itself.
        _instance = new Mutex(true, InstanceName, out _ownsInstance);
        if (!_ownsInstance)
        {
            if (!background && EventWaitHandle.TryOpenExisting(ShowSignalName, out var running))
            {
                AllowSetForegroundWindow(ASFW_ANY);
                running.Set();
                running.Dispose();
            }
            Shutdown();
            return;
        }
        _showSignal = new EventWaitHandle(false, EventResetMode.AutoReset, ShowSignalName);

        IO.CaptureLibrary.MigrateLegacyFolder();
        StartupRegistration.RefreshPath();

        // The app runs until Exit is chosen from the tray (ShutdownMode is OnExplicitShutdown).
        MainWindow main;
        if (background)
        {
            main = new MainWindow();
            new WindowInteropHelper(main).EnsureHandle(); // registers the shortcut and tray icon without showing it
            MainWindow = main;
        }
        else
        {
            // The main window is built while the splash is up, so it is ready the moment the card fades.
            var splash = new SplashWindow();
            var splashShown = splash.ShowForAsync(SplashDuration);
            main = new MainWindow();
            await splashShown;

            MainWindow = main;
            main.Show();
            main.Activate();
        }

        ThreadPool.RegisterWaitForSingleObject(_showSignal,
            (_, _) => Dispatcher.InvokeAsync(() => main.ShowFromTray()), null, Timeout.Infinite, executeOnlyOnce: false);
        SessionEnding += (_, _) => main.PrepareForSessionEnd();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _showSignal?.Dispose();
        if (_ownsInstance)
            _instance?.ReleaseMutex();
        _instance?.Dispose();
        base.OnExit(e);
    }
}
