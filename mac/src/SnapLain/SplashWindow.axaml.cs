using System.Reflection;
using Avalonia.Controls;

namespace SnapLain;

/// <summary>Branded start-up card shown for a fixed time while the main window gets ready (also SnapLain › About).</summary>
public partial class SplashWindow : Window
{
    static readonly TimeSpan FadeOut = TimeSpan.FromMilliseconds(300);

    public SplashWindow()
    {
        InitializeComponent();
        var version = Assembly.GetExecutingAssembly().GetName().Version;
        VersionText.Text = version is null ? "" : $"Version {version.Major}.{version.Minor}.{version.Build}";
        Opened += (_, _) => Opacity = 1; // fades in through the Opacity transition
    }

    public string Status
    {
        set => StatusText.Text = value;
    }

    /// <summary>Shows the card for <paramref name="duration"/> (fade-in included), then fades it out and closes it.</summary>
    public async Task ShowForAsync(TimeSpan duration)
    {
        Show();
        await Task.Delay(duration);
        Opacity = 0;
        await Task.Delay(FadeOut);
        Close();
    }
}
