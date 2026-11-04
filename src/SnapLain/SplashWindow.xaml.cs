using System.Reflection;
using System.Windows;
using System.Windows.Media.Animation;

namespace SnapLain;

/// <summary>Branded start-up card shown for a fixed time while the main window gets ready.</summary>
public partial class SplashWindow : Window
{
    static readonly Duration FadeIn = TimeSpan.FromMilliseconds(250);
    static readonly Duration FadeOut = TimeSpan.FromMilliseconds(300);

    public SplashWindow()
    {
        InitializeComponent();
        var version = Assembly.GetExecutingAssembly().GetName().Version;
        VersionText.Text = version is null ? "" : $"Version {version.Major}.{version.Minor}.{version.Build}";

        Loaded += (_, _) =>
        {
            BeginAnimation(OpacityProperty, new DoubleAnimation(1, FadeIn));
            var sweep = new DoubleAnimation(-Shimmer.Width, Track.ActualWidth, TimeSpan.FromSeconds(1.2))
            {
                RepeatBehavior = RepeatBehavior.Forever,
                EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut },
            };
            ShimmerOffset.BeginAnimation(System.Windows.Media.TranslateTransform.XProperty, sweep);
        };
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
        var done = new TaskCompletionSource();
        var fade = new DoubleAnimation(0, FadeOut);
        fade.Completed += (_, _) => done.SetResult();
        BeginAnimation(OpacityProperty, fade);
        await done.Task;
        Close();
    }
}
