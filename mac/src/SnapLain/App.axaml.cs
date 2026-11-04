using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using SnapLain.Settings;

namespace SnapLain;

public partial class App : Application
{
    static readonly TimeSpan SplashDuration = TimeSpan.FromSeconds(3);

    MainWindow? _main;

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public static IClassicDesktopStyleApplicationLifetime Desktop =>
        (IClassicDesktopStyleApplicationLifetime)Current!.ApplicationLifetime!;

    public override async void OnFrameworkInitializationCompleted()
    {
        base.OnFrameworkInitializationCompleted();
        if (ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop)
            return;

        // Started by the login item: no splash and no window, just the menu-bar icon.
        bool background = LoginItem.IsSignInStart(desktop.Args ?? Array.Empty<string>());
        IO.CaptureLibrary.MigrateLegacyFolder();
        LoginItem.RefreshPath();

        var main = _main = new MainWindow();
        desktop.MainWindow = main;

        // ⌘Q and Quit from the Dock go through the same path as Quit in the menu-bar menu,
        // so editors keep their captures and can ask about unsaved projects.
        desktop.ShutdownRequested += (_, e) =>
        {
            if (main.IsExiting)
                return;
            e.Cancel = true;
            main.ExitApplication();
        };
        // Clicking the Dock icon while every window is hidden brings the main window back.
        if (TryGetFeature(typeof(IActivatableLifetime)) is IActivatableLifetime activatable)
            activatable.Activated += (_, e) =>
            {
                if (e.Kind == ActivationKind.Reopen)
                    main.ShowFromTray();
            };

        if (background)
            return;

        await new SplashWindow().ShowForAsync(SplashDuration);
        main.Show();
        main.Activate();
    }

    void About_Click(object? sender, EventArgs e) => _ = new SplashWindow().ShowForAsync(SplashDuration);

    void Settings_Click(object? sender, EventArgs e) => _main?.ShowFromTray(settings: true);
}
