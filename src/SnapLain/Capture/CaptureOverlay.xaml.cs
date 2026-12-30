using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using SnapLain.Settings;
using static SnapLain.Native.NativeMethods;

namespace SnapLain.Capture;

/// <summary>
/// Full-desktop window showing a frozen screenshot. Selections are tracked in screenshot
/// pixels; the window is placed in physical pixels, so DIP⇄pixel is a single uniform scale.
/// </summary>
public partial class CaptureOverlay : Window
{
    const double DragThreshold = 4;

    readonly ScreenShot _shot;
    readonly List<WindowInfo> _windows;
    Point? _dragStart;
    bool _dragging;
    Int32Rect? _hoverWindow;
    Int32Rect _selection;
    readonly bool _confirm;
    bool _pending; // confirm mode: an area is chosen and waits for Record

    public Int32Rect? Result { get; private set; }

    /// <summary>The last area chosen (in this shot's pixels), picked again with R; null when there's none on screen.</summary>
    public Int32Rect? RepeatArea { get; init; }

    /// <summary>R picks the area chosen last time: taken at once, or shown with the bar when recording.</summary>
    bool OnRepeatKey(Key key)
    {
        if (key != Key.R || RepeatArea is not Int32Rect last || ClampToImage(last) is not { Width: > 1, Height: > 1 } area)
            return false;
        Result = area;
        if (_confirm)
            Choose(area);
        else
            DialogResult = true;
        return true;
    }

    /// <summary>
    /// In <paramref name="confirm"/> mode (recording) a finished selection isn't taken at once: it stays on screen
    /// with a bar to start, so the area can be checked, or dragged again, first.
    /// </summary>
    public CaptureOverlay(ScreenShot shot, List<WindowInfo> windows, string? hint = null, bool confirm = false)
    {
        InitializeComponent();
        _shot = shot;
        _windows = windows;
        _confirm = confirm;
        Shot.Source = shot.Image;
        if (hint is not null)
            HintText.Text = hint;

        RecordButton.Click += (_, _) => Accept();
        CancelButton.Click += (_, _) => DialogResult = false;
        FullScreenButton.Click += (_, _) => SelectScreen(SelectionCenter());
        RecordBar.MouseLeftButtonDown += (_, e) => e.Handled = true; // clicks on the bar don't start a new selection
        if (confirm)
            ShowSoundStatus();

        SourceInitialized += (_, _) =>
        {
            var b = shot.VirtualBounds;
            SetWindowPos(new WindowInteropHelper(this).Handle, HWND_TOPMOST, b.X, b.Y, b.Width, b.Height, SWP_SHOWWINDOW);
        };
        _loupeBrush = new ImageBrush(shot.Image) { ViewboxUnits = BrushMappingMode.Absolute, Stretch = Stretch.Fill };
        RenderOptions.SetBitmapScalingMode(_loupeBrush, BitmapScalingMode.NearestNeighbor);
        LoupeView.Fill = _loupeBrush;
        Loaded += (_, _) =>
        {
            Activate();
            Focus();
            if (RepeatArea is not null && !HintText.Text.Contains("R:"))
                HintText.Text = HintText.Text.Replace("  ·  Esc", "  ·  R: same area as last time  ·  Esc");
            var at = Mouse.GetPosition(this);
            UpdateHover(at);
            UpdateLoupe(at);
        };
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
                DialogResult = false;
            else if (OnRepeatKey(e.Key))
                e.Handled = true;
            else if (OnMagnifierKey(e.Key))
                e.Handled = true;
            else if (_confirm)
                OnRecordingKey(e.Key);
        };
        MouseLeftButtonDown += OnMouseDown;
        MouseMove += OnMouseMove;
        MouseLeftButtonUp += OnMouseUp;
        MouseRightButtonUp += (_, _) => DialogResult = false;
    }

    double Scale => ActualWidth > 0 ? _shot.Image.PixelWidth / ActualWidth : 1;

    /// <summary>Recording microphone choice, from Settings.</summary>
    public bool RecordMicrophone => AppSettings.Current.RecordMicrophone;

    /// <summary>Recording system-sound choice, from Settings.</summary>
    public bool RecordSystemSound => AppSettings.Current.RecordSystemSound;

    /// <summary>Recording countdown choice, from Settings.</summary>
    public bool RecordCountdown => AppSettings.Current.RecordCountdown;

    /// <summary>Recording camera choice, from Settings.</summary>
    public bool RecordCamera => AppSettings.Current.RecordCamera;

    // ---- recording bar (confirm mode) ----------------------------------------------------------

    /// <summary>Enter records; F picks the whole screen.</summary>
    void OnRecordingKey(Key key)
    {
        switch (key)
        {
            case Key.Enter: Accept(); break;
            case Key.F: SelectScreen(_pending ? SelectionCenter() : Mouse.GetPosition(this)); break;
        }
    }
    Point SelectionCenter()
    {
        double s = Scale;
        return new Point((_selection.X + _selection.Width / 2.0) / s, (_selection.Y + _selection.Height / 2.0) / s);
    }

    /// <summary>Selects the whole monitor under <paramref name="at"/> (window coordinates) and shows the bar.</summary>
    void SelectScreen(Point at)
    {
        double s = Scale;
        var origin = _shot.VirtualBounds;
        var screen = System.Windows.Forms.Screen.FromPoint(new System.Drawing.Point(
            (int)(at.X * s) + origin.X, (int)(at.Y * s) + origin.Y)).Bounds;
        Result = ClampToImage(new Int32Rect(screen.X - origin.X, screen.Y - origin.Y, screen.Width, screen.Height));
        Choose(Result.Value);
    }

    /// <summary>Shows <paramref name="area"/> as chosen, with the bar to confirm it.</summary>
    void Choose(Int32Rect area)
    {
        ShowSelection(area);
        _pending = true;
        UpdateLoupe(default); // hidden while the chosen area waits for Record
        HintText.Text = "Drag again to change the area  ·  Enter to record  ·  Esc to cancel";
        AreaText.Text = $"{area.Width} × {area.Height}";
        PlaceRecordBar();
    }

    /// <summary>Shows which sound will be recorded; it's chosen in Settings, so the bar only reports it.</summary>
    void ShowSoundStatus()
    {
        MicIcon.Data = (Geometry)FindResource(RecordMicrophone ? "IconMic" : "IconMicOff");
        SoundIcon.Data = (Geometry)FindResource(RecordSystemSound ? "IconSpeaker" : "IconSpeakerOff");
        MicIcon.Stroke = (Brush)FindResource(RecordMicrophone ? "TextBrush" : "FaintBrush");
        SoundIcon.Stroke = (Brush)FindResource(RecordSystemSound ? "TextBrush" : "FaintBrush");
        CameraIcon.Data = (Geometry)FindResource(RecordCamera ? "IconCamera" : "IconCameraOff");
        CameraIcon.Stroke = (Brush)FindResource(RecordCamera ? "TextBrush" : "FaintBrush");
        SoundStatus.ToolTip = $"Microphone {(RecordMicrophone ? "on" : "off")}  ·  System sound {(RecordSystemSound ? "on" : "off")}  ·  Camera {(RecordCamera ? "on" : "off")}\nChange in SnapLain › Settings › Screen recording";
    }

    void OnMouseDown(object sender, MouseButtonEventArgs e)
    {
        _dragStart = e.GetPosition(this);
        _dragging = false;
        if (_pending)
        {
            // Starting over: the bar goes until the new selection is done.
            _pending = false;
            RecordBar.Visibility = Visibility.Collapsed;
        }
        CaptureMouse();
    }

    // ---- magnifier ---------------------------------------------------------------------------

    const int LoupePixels = 15;      // pixels across the magnifier (odd, so one sits in the middle)
    readonly ImageBrush _loupeBrush;
    Color _loupeColor;

    /// <summary>Arrow keys move the pointer one screen pixel (ten with Shift); C copies the colour under it; M hides the magnifier.</summary>
    bool OnMagnifierKey(Key key)
    {
        int dx = key == Key.Left ? -1 : key == Key.Right ? 1 : 0, dy = key == Key.Up ? -1 : key == Key.Down ? 1 : 0;
        if (dx != 0 || dy != 0)
        {
            int step = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? 10 : 1;
            if (GetCursorPos(out var at))
                SetCursorPos(at.X + dx * step, at.Y + dy * step); // the move arrives as a mouse move, which updates everything
            return true;
        }
        if (key == Key.M)
        {
            AppSettings.Current.ShowMagnifier = !AppSettings.Current.ShowMagnifier;
            AppSettings.Current.Save();
            UpdateLoupe(Mouse.GetPosition(this));
            return true;
        }
        if (key == Key.C && Loupe.Visibility == Visibility.Visible)
        {
            string hex = $"#{_loupeColor.R:X2}{_loupeColor.G:X2}{_loupeColor.B:X2}";
            try
            {
                Clipboard.SetText(hex);
                HintText.Text = $"Copied {hex}  ·  Esc to cancel";
            }
            catch (System.Runtime.InteropServices.COMException)
            {
                HintText.Text = "Couldn't copy the colour: try again";
            }
            return true;
        }
        return false;
    }

    /// <summary>The crosshair through <paramref name="p"/> and the magnifier beside it, showing the pixels and colour there.</summary>
    void UpdateLoupe(Point p)
    {
        bool show = AppSettings.Current.ShowMagnifier && !_pending && ActualWidth > 0;
        var visibility = show ? Visibility.Visible : Visibility.Collapsed;
        Loupe.Visibility = CrossH.Visibility = CrossV.Visibility = visibility;
        if (!show)
            return;

        var image = _shot.Image;
        int x = Math.Clamp((int)(p.X * Scale), 0, image.PixelWidth - 1), y = Math.Clamp((int)(p.Y * Scale), 0, image.PixelHeight - 1);
        double unit = 96 / image.DpiX; // the brush's viewbox is in the image's DIPs
        _loupeBrush.Viewbox = new Rect((x - LoupePixels / 2) * unit, (y - LoupePixels / 2) * unit, LoupePixels * unit, LoupePixels * unit);

        var pixel = new byte[4];
        image.CopyPixels(new Int32Rect(x, y, 1, 1), pixel, 4, 0);
        _loupeColor = Color.FromRgb(pixel[2], pixel[1], pixel[0]);
        LoupeSwatch.Background = new SolidColorBrush(_loupeColor);
        LoupeColor.Text = $"#{_loupeColor.R:X2}{_loupeColor.G:X2}{_loupeColor.B:X2}   {_loupeColor.R}, {_loupeColor.G}, {_loupeColor.B}";
        var origin = _shot.VirtualBounds;
        LoupePos.Text = _dragging ? $"{_selection.Width} × {_selection.Height} px" : $"x {x + origin.X}   y {y + origin.Y}";

        // The lines sit on the pixel's centre, in this window's DIPs.
        double cx = (x + 0.5) / Scale, cy = (y + 0.5) / Scale;
        CrossH.Margin = new Thickness(0, cy, 0, 0);
        CrossV.Margin = new Thickness(cx, 0, 0, 0);

        // Below-right of the pointer, flipped to the other side near the screen's edges.
        var size = SizeOf(Loupe);
        const double gap = 22;
        double left = p.X + gap + size.Width > ActualWidth ? p.X - gap - size.Width : p.X + gap;
        double top = p.Y + gap + size.Height > ActualHeight ? p.Y - gap - size.Height : p.Y + gap;
        Loupe.Margin = new Thickness(Math.Max(0, left), Math.Max(0, top), 0, 0);
    }

    /// <summary>The element's own size. Its margin, which holds where it was last put, counts in DesiredSize, so that's cleared first.</summary>
    static Size SizeOf(FrameworkElement element)
    {
        element.Margin = default;
        element.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        return element.DesiredSize;
    }

    void OnMouseMove(object sender, MouseEventArgs e)
    {
        var p = e.GetPosition(this);
        UpdateLoupe(p);
        if (_dragStart is Point start)
        {
            // A press is in progress: only the drag changes the selection, never the window under the pointer.
            if (e.LeftButton != MouseButtonState.Pressed)
                return;
            if ((p - start).Length > DragThreshold)
                _dragging = true;
            if (_dragging)
                ShowSelection(ToPixels(start, p));
        }
        else
        {
            UpdateHover(p);
        }
    }

    void OnMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (_dragStart is null)
            return; // the press was on the bar, not the screen
        // Read the selection before releasing capture: the release raises a mouse move, which would otherwise
        // replace the dragged area with the window under the pointer.
        Result = _dragging ? _selection : _hoverWindow;
        _dragStart = null;
        _dragging = false;
        ReleaseMouseCapture();
        if (Result is not Int32Rect { Width: > 0, Height: > 0 } result)
            return;
        if (!_confirm)
        {
            DialogResult = true;
            return;
        }
        Choose(result);
    }

    void Accept()
    {
        if (!_pending)
            return;
        DialogResult = true;
    }

    /// <summary>Under the selection if there is room, else above it, else inside its bottom edge.</summary>
    void PlaceRecordBar()
    {
        RecordBar.Visibility = Visibility.Visible;
        var bar = SizeOf(RecordBar);
        double s = Scale;
        var dip = new Rect(_selection.X / s, _selection.Y / s, _selection.Width / s, _selection.Height / s);
        const double gap = 10;
        double x = Math.Clamp(dip.X + (dip.Width - bar.Width) / 2, 0, Math.Max(0, ActualWidth - bar.Width));
        double y = dip.Bottom + gap;
        if (y + bar.Height > ActualHeight)
            y = dip.Y - bar.Height - gap;
        if (y < 0)
            y = dip.Bottom - bar.Height - gap;
        RecordBar.Margin = new Thickness(x, y, 0, 0);
    }

    void UpdateHover(Point p)
    {
        if (_pending)
            return; // the chosen area stays put until the user drags again

        int x = (int)(p.X * Scale), y = (int)(p.Y * Scale);
        var origin = _shot.VirtualBounds;
        _hoverWindow = null;
        foreach (var w in _windows)
        {
            var r = new Int32Rect(w.Bounds.X - origin.X, w.Bounds.Y - origin.Y, w.Bounds.Width, w.Bounds.Height);
            if (x >= r.X && x < r.X + r.Width && y >= r.Y && y < r.Y + r.Height)
            {
                _hoverWindow = ClampToImage(r);
                break;
            }
        }
        if (_hoverWindow is Int32Rect hover)
            ShowSelection(hover);
    }

    Int32Rect ToPixels(Point a, Point b)
    {
        double s = Scale;
        int x1 = (int)Math.Round(Math.Min(a.X, b.X) * s), y1 = (int)Math.Round(Math.Min(a.Y, b.Y) * s);
        int x2 = (int)Math.Round(Math.Max(a.X, b.X) * s), y2 = (int)Math.Round(Math.Max(a.Y, b.Y) * s);
        return ClampToImage(new Int32Rect(x1, y1, x2 - x1, y2 - y1));
    }

    Int32Rect ClampToImage(Int32Rect r)
    {
        int w = _shot.Image.PixelWidth, h = _shot.Image.PixelHeight;
        int x1 = Math.Clamp(r.X, 0, w), y1 = Math.Clamp(r.Y, 0, h);
        int x2 = Math.Clamp(r.X + r.Width, 0, w), y2 = Math.Clamp(r.Y + r.Height, 0, h);
        return new Int32Rect(x1, y1, x2 - x1, y2 - y1);
    }

    void ShowSelection(Int32Rect r)
    {
        _selection = r;
        double s = Scale;
        var dip = new Rect(r.X / s, r.Y / s, r.Width / s, r.Height / s);

        SelectionBox.Margin = new Thickness(dip.X, dip.Y, 0, 0);
        SelectionBox.Width = dip.Width;
        SelectionBox.Height = dip.Height;
        SelectionBox.Visibility = Visibility.Visible;

        Dim.Data = new CombinedGeometry(GeometryCombineMode.Exclude,
            new RectangleGeometry(new Rect(0, 0, ActualWidth, ActualHeight)), new RectangleGeometry(dip));

        SizeText.Text = $"{r.Width} × {r.Height}";
        SizeTag.Margin = new Thickness(dip.X, Math.Max(0, dip.Y - 24), 0, 0);
        SizeTag.Visibility = Visibility.Visible;
    }
}
