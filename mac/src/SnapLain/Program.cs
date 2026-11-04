using Avalonia;
using Avalonia.Controls;

namespace SnapLain;

static class Program
{
    [STAThread]
    public static void Main(string[] args) =>
        // The app runs until Quit is chosen (closing the window leaves it in the menu bar).
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args, ShutdownMode.OnExplicitShutdown);

    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>().UsePlatformDetect().LogToTrace();
}
