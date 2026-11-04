using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using static SnapLain.Native.NativeMethods;

namespace SnapLain.Capture.Recording;

/// <summary>
/// Small toolbar shown while recording: a blinking dot, the recorded time, Pause/Resume and Stop. It never
/// takes focus from the app being recorded, can be dragged aside, and is left out of the video.
/// </summary>
public sealed class RecordingHud : Window
{
    const int Gap = 8;

    readonly Int32Rect _area;
    readonly TextBlock _time = new() { Foreground = Brushes.White, FontSize = 13, MinWidth = 44, VerticalAlignment = VerticalAlignment.Center };
    readonly Ellipse _dot = new() { Width = 10, Height = 10, Fill = new SolidColorBrush(Color.FromRgb(0xEF, 0x44, 0x44)), VerticalAlignment = VerticalAlignment.Center };
    readonly Button _pause;
    readonly Path _pauseIcon;
    readonly Path _micIcon = MakeIcon("IconMic"), _soundIcon = MakeIcon("IconSpeaker"), _cameraIcon = MakeIcon("IconCamera");
    bool _paused;

    public RecordingHud(Int32Rect area, bool microphone = false, bool systemSound = false, bool camera = false)
    {
        _area = area;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.WidthAndHeight;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        FontFamily = (FontFamily)Application.Current.FindResource("UiFont");
        Typography.SetNumeralAlignment(_time, FontNumeralAlignment.Tabular);

        _pauseIcon = MakeIcon("IconPause");
        _pause = new Button { Style = (Style)Application.Current.FindResource("IconButton"), Content = _pauseIcon, ToolTip = "Pause", IsEnabled = false };
        _pause.Click += (_, _) => SetPaused(!_paused);
        var stop = _stop = new Button { Style = (Style)Application.Current.FindResource("IconButton"), ToolTip = "Stop and save" };
        var stopIcon = MakeIcon("IconStop");
        stopIcon.Fill = _dot.Fill;
        stopIcon.Stroke = _dot.Fill;
        stop.Content = stopIcon;
        stop.Click += (_, _) => RequestStop();

        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(_dot);
        row.Children.Add(new Border { Width = 8 });
        row.Children.Add(_time);
        foreach (var icon in new[] { _micIcon, _soundIcon, _cameraIcon })
        {
            icon.Width = icon.Height = 14;
            icon.Margin = new Thickness(6, 0, 0, 0);
            icon.Stroke = (Brush)Application.Current.FindResource("SkyBrush");
            row.Children.Add(icon);
        }
        _micIcon.ToolTip = "Recording the microphone";
        _soundIcon.ToolTip = "Recording system sound";
        _cameraIcon.ToolTip = "Recording the camera";
        ShowSources(microphone, systemSound, camera);
        row.Children.Add(new Border { Width = 1, Margin = new Thickness(8, 6, 4, 6), Background = (Brush)Application.Current.FindResource("BorderBrush") });
        row.Children.Add(_pause);
        row.Children.Add(stop);
        Content = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(0xF0, 0x1B, 0x1D, 0x2A)),
            BorderBrush = (Brush)Application.Current.FindResource("BorderBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(12, 4, 4, 4),
            Child = row,
            Cursor = Cursors.SizeAll,
            ToolTip = "Drag to move",
        };
        MouseLeftButtonDown += (_, e) =>
        {
            if (e.OriginalSource is not DependencyObject source || source.FindAncestor<Button>() is null)
                DragMove();
        };

        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            long style = GetWindowLongPtr(hwnd, GWL_EXSTYLE).ToInt64();
            SetWindowLongPtr(hwnd, GWL_EXSTYLE, new IntPtr(style | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW));
            SetWindowDisplayAffinity(hwnd, WDA_EXCLUDEFROMCAPTURE);
        };
        ContentRendered += (_, _) => PlaceOutsideArea();
    }

    public event Action? StopRequested;
    public event Action<bool>? PauseChanged;

    public bool StopPressed { get; private set; }

    readonly Button _stop;

    /// <summary>Same as pressing Stop: ends the countdown or the recording.</summary>
    public void RequestStop()
    {
        StopPressed = true;
        StopRequested?.Invoke();
    }

    /// <summary>Names the recording shortcut on the Stop button, so it's learnt while it's needed.</summary>
    public void SetShortcut(string? shortcut) => _stop.ToolTip = shortcut is null ? "Stop and save" : $"Stop and save ({shortcut})";

    /// <summary>Counts down before recording starts; false if Stop was pressed meanwhile.</summary>
    public async Task<bool> CountdownAsync(int seconds)
    {
        for (int i = seconds; i > 0 && !StopPressed; i--)
        {
            _time.Text = $"Starting in {i}…";
            await Task.Delay(1000);
        }
        if (StopPressed)
            return false;
        _pause.IsEnabled = true;
        _dot.BeginAnimation(OpacityProperty, Blink);
        Elapsed = TimeSpan.Zero;
        return true;
    }

    public TimeSpan Elapsed
    {
        set => _time.Text = value.TotalHours >= 1 ? value.ToString(@"h\:mm\:ss") : value.ToString(@"mm\:ss");
    }

    /// <summary>Which sound (and whether the camera) is being recorded, shown as small icons after the time.</summary>
    public void ShowSources(bool microphone, bool systemSound, bool camera)
    {
        _micIcon.Visibility = microphone ? Visibility.Visible : Visibility.Collapsed;
        _soundIcon.Visibility = systemSound ? Visibility.Visible : Visibility.Collapsed;
        _cameraIcon.Visibility = camera ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>The camera was closed or wouldn't start: the icon goes, sound stays as it was.</summary>
    public void HideCamera() => _cameraIcon.Visibility = Visibility.Collapsed;

    public void ShowSaving()
    {
        _pause.IsEnabled = false;
        _dot.BeginAnimation(OpacityProperty, null);
        _time.Text = "Saving…";
    }

    void SetPaused(bool paused)
    {
        _paused = paused;
        _pause.ToolTip = paused ? "Resume" : "Pause";
        _pauseIcon.Data = (Geometry)Application.Current.FindResource(paused ? "IconRecord" : "IconPause");
        _dot.BeginAnimation(OpacityProperty, paused ? null : Blink);
        _dot.Opacity = paused ? 0.35 : 1;
        PauseChanged?.Invoke(paused);
    }

    static readonly DoubleAnimation Blink = new(1, 0.25, TimeSpan.FromSeconds(0.8)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever };

    static Path MakeIcon(string key) => new()
    {
        Style = (Style)Application.Current.FindResource("Icon"),
        Data = (Geometry)Application.Current.FindResource(key),
        Width = 15,
        Height = 15,
    };

    /// <summary>Below the area if there is room, else above it, else inside its bottom edge.</summary>
    void PlaceOutsideArea()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (!GetWindowRect(hwnd, out var size))
            return;
        var screen = ScreenCapture.VirtualScreen;
        int x = Math.Clamp(_area.X + (_area.Width - size.Width) / 2, screen.X, screen.X + screen.Width - size.Width);
        int y = _area.Y + _area.Height + Gap;
        if (y + size.Height > screen.Y + screen.Height)
            y = _area.Y - size.Height - Gap;
        if (y < screen.Y)
            y = _area.Y + _area.Height - size.Height - Gap * 3;
        SetWindowPos(hwnd, HWND_TOPMOST, x, y, 0, 0, SWP_NOSIZE | SWP_NOACTIVATE | SWP_SHOWWINDOW);
    }
}

/// <summary>A thin red outline just outside the recorded area; click-through and left out of the video.</summary>
public sealed class RecordingFrame : Window
{
    const double Thickness = 2; // DIPs

    public RecordingFrame(Int32Rect area)
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        var border = new Border { BorderBrush = new SolidColorBrush(Color.FromRgb(0xEF, 0x44, 0x44)) };
        Content = border;

        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            long style = GetWindowLongPtr(hwnd, GWL_EXSTYLE).ToInt64();
            SetWindowLongPtr(hwnd, GWL_EXSTYLE, new IntPtr(style | WS_EX_TRANSPARENT | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW));
            SetWindowDisplayAffinity(hwnd, WDA_EXCLUDEFROMCAPTURE);

            double scale = PresentationSource.FromVisual(this)?.CompositionTarget?.TransformToDevice.M11 ?? 1;
            int t = (int)Math.Ceiling(Thickness * scale);
            border.BorderThickness = new Thickness(t / scale);
            SetWindowPos(hwnd, HWND_TOPMOST, area.X - t, area.Y - t, area.Width + 2 * t, area.Height + 2 * t, SWP_NOACTIVATE | SWP_SHOWWINDOW);
        };
    }
}
