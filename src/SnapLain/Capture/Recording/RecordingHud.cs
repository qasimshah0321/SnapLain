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
/// Small toolbar shown while recording: a blinking dot, the recorded time, Draw, Pause/Resume and Stop. It
/// never takes focus from the app being recorded, can be dragged aside, and is left out of the video. Draw
/// opens a row of pens and puts a <see cref="DrawingOverlay"/> over the area.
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
        _draw = new Button { Style = (Style)Application.Current.FindResource("IconButton"), Content = MakeIcon("ToolPen"), IsEnabled = false };
        _draw.Click += (_, _) => SetDrawing(!_drawingOn);
        row.Children.Add(_draw);
        row.Children.Add(_pause);
        row.Children.Add(stop);
        _drawTools = BuildDrawTools();
        var rows = new StackPanel();
        rows.Children.Add(row);
        rows.Children.Add(_drawTools);
        ShowDrawState();
        Content = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(0xF0, 0x1B, 0x1D, 0x2A)),
            BorderBrush = (Brush)Application.Current.FindResource("BorderBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(12, 4, 4, 4),
            Child = rows,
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
        Closed += (_, _) => _overlay?.Close();
    }

    // ---- drawing on the screen ----

    readonly Button _draw;
    readonly FrameworkElement _drawTools;
    readonly Dictionary<DrawTool, Button> _toolButtons = new();
    readonly Ellipse _swatch = new() { Width = 14, Height = 14, Stroke = Brushes.White, StrokeThickness = 1.5 };
    CheckBox? _keep;
    DrawingOverlay? _overlay;
    DrawTool _tool = DrawTool.Pen;
    int _colour;
    bool _drawingOn;

    /// <summary>Pens, colour, keep and clear: shown under the time while drawing is on.</summary>
    FrameworkElement BuildDrawTools()
    {
        var tools = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(-8, 2, 0, 2) };
        foreach (var (tool, icon, tip) in new[]
                 {
                     (DrawTool.Pen, "ToolPen", "Pen · Shift for a straight line"),
                     (DrawTool.Arrow, "ToolArrow", "Arrow"),
                     (DrawTool.Rectangle, "ToolRect", "Box"),
                     (DrawTool.Highlighter, "ToolHighlight", "Highlighter"),
                 })
        {
            var button = new Button { Style = (Style)Application.Current.FindResource("IconButton"), Content = MakeIcon(icon), ToolTip = tip };
            button.Click += (_, _) =>
            {
                _tool = tool;
                ShowDrawState();
            };
            _toolButtons[tool] = button;
            tools.Children.Add(button);
        }
        var colour = new Button { Style = (Style)Application.Current.FindResource("IconButton"), Content = _swatch, ToolTip = "Colour (click for the next one)" };
        colour.Click += (_, _) =>
        {
            _colour = (_colour + 1) % DrawingOverlay.Colours.Length;
            ShowDrawState();
        };
        tools.Children.Add(colour);
        _keep = new CheckBox
        {
            Content = new TextBlock { Text = "Keep", Foreground = Brushes.White, FontSize = 12 },
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(8, 0, 6, 0),
            ToolTip = "Keep drawings on screen until cleared, instead of fading after a few seconds",
            Cursor = Cursors.Hand,
        };
        _keep.Click += (_, _) => ShowDrawState();
        tools.Children.Add(_keep);
        var clear = new Button { Style = (Style)Application.Current.FindResource("GhostButton"), Content = "Clear", FontSize = 12, Padding = new Thickness(8, 3, 8, 3), ToolTip = "Remove all drawings" };
        clear.Click += (_, _) => _overlay?.Clear();
        tools.Children.Add(clear);
        return tools;
    }

    /// <summary>Drawing on or off: the overlay takes the mouse, or lets it through to the apps below.</summary>
    public void SetDrawing(bool on)
    {
        _drawingOn = on;
        if (on && _overlay is null)
        {
            _overlay = new DrawingOverlay(_area);
            _overlay.StopRequested += () => SetDrawing(false);
            _overlay.Show();
        }
        if (_overlay is not null)
            _overlay.Drawing = on;
        ShowDrawState();
        // Keep this toolbar above the drawing sheet, so it can still be used when it sits inside the area.
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd != IntPtr.Zero)
            SetWindowPos(hwnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
    }

    public bool IsDrawing => _drawingOn;

    void ShowDrawState()
    {
        var sky = (Brush)Application.Current.FindResource("SkyBrush");
        _draw.Background = _drawingOn ? new SolidColorBrush(Color.FromArgb(0x40, 0x38, 0xBD, 0xF8)) : Brushes.Transparent;
        _draw.ToolTip = _drawingOn ? "Stop drawing (or right-click the screen)" : "Draw on the screen";
        _drawTools.Visibility = _drawingOn ? Visibility.Visible : Visibility.Collapsed;
        foreach (var (tool, button) in _toolButtons)
        {
            button.Background = tool == _tool ? new SolidColorBrush(Color.FromArgb(0x40, 0x38, 0xBD, 0xF8)) : Brushes.Transparent;
            if (button.Content is Path icon)
                icon.Stroke = tool == _tool ? sky : Brushes.White;
        }
        _swatch.Fill = new SolidColorBrush(DrawingOverlay.Colours[_colour]);
        if (_overlay is not null)
        {
            _overlay.Tool = _tool;
            _overlay.Colour = DrawingOverlay.Colours[_colour];
            _overlay.Keep = _keep?.IsChecked == true;
        }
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
        _draw.IsEnabled = true;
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
        _draw.IsEnabled = false;
        SetDrawing(false);
        _overlay?.Close();
        _overlay = null;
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
