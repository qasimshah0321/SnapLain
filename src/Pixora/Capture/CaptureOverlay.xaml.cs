using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using Pixora.Settings;
using static Pixora.Native.NativeMethods;

namespace Pixora.Capture;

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

    /// <summary>
    /// In <paramref name="confirm"/> mode (recording) a finished selection isn't taken at once: it stays on screen
    /// with a bar to choose the sound and start, so the area can be checked, or dragged again, first.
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

        MicToggle.IsChecked = AppSettings.Current.RecordMicrophone;
        SoundToggle.IsChecked = AppSettings.Current.RecordSystemSound;
        CountdownToggle.IsChecked = AppSettings.Current.RecordCountdown;
        foreach (var toggle in new[] { MicToggle, SoundToggle, CountdownToggle })
        {
            toggle.Checked += (_, _) => OnOptionsChanged();
            toggle.Unchecked += (_, _) => OnOptionsChanged();
        }
        RecordButton.Click += (_, _) => Accept();
        CancelButton.Click += (_, _) => DialogResult = false;
        FullScreenButton.Click += (_, _) => SelectScreen(SelectionCenter());
        RecordBar.MouseLeftButtonDown += (_, e) => e.Handled = true; // clicks on the bar don't start a new selection
        _meterTimer.Tick += (_, _) => UpdateMeters();
        Closed += (_, _) => StopPreview();
        if (confirm)
            ShowOptions();

        SourceInitialized += (_, _) =>
        {
            var b = shot.VirtualBounds;
            SetWindowPos(new WindowInteropHelper(this).Handle, HWND_TOPMOST, b.X, b.Y, b.Width, b.Height, SWP_SHOWWINDOW);
        };
        Loaded += (_, _) =>
        {
            Activate();
            Focus();
            UpdateHover(Mouse.GetPosition(this));
        };
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
                DialogResult = false;
            else if (_confirm)
                OnRecordingKey(e.Key);
        };
        MouseLeftButtonDown += OnMouseDown;
        MouseMove += OnMouseMove;
        MouseLeftButtonUp += OnMouseUp;
        MouseRightButtonUp += (_, _) => DialogResult = false;
    }

    double Scale => ActualWidth > 0 ? _shot.Image.PixelWidth / ActualWidth : 1;

    /// <summary>Recording microphone choice (confirm mode).</summary>
    public bool RecordMicrophone => MicToggle.IsChecked == true;

    /// <summary>Recording system-sound choice (confirm mode).</summary>
    public bool RecordSystemSound => SoundToggle.IsChecked == true;

    /// <summary>Recording countdown choice (confirm mode).</summary>
    public bool RecordCountdown => CountdownToggle.IsChecked == true;

    // ---- recording bar (confirm mode) ----------------------------------------------------------

    readonly System.Windows.Threading.DispatcherTimer _meterTimer = new() { Interval = TimeSpan.FromMilliseconds(50) };
    Recording.AudioMixer? _preview;
    List<string> _previewProblems = new();
    double _micLevel, _soundLevel;

    /// <summary>Enter records; F picks the whole screen; M, S and C flip the options, as the tooltips say.</summary>
    void OnRecordingKey(Key key)
    {
        switch (key)
        {
            case Key.Enter: Accept(); break;
            case Key.F: SelectScreen(_pending ? SelectionCenter() : Mouse.GetPosition(this)); break;
            case Key.M: MicToggle.IsChecked = !MicToggle.IsChecked; break;
            case Key.S: SoundToggle.IsChecked = !SoundToggle.IsChecked; break;
            case Key.C: CountdownToggle.IsChecked = !CountdownToggle.IsChecked; break;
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
        HintText.Text = "Drag again to change the area  ·  Enter to record  ·  Esc to cancel";
        AreaText.Text = $"{area.Width} × {area.Height}";
        PlaceRecordBar();
        if (_preview is null)
            StartPreview();
        else
            ShowOptions();
    }

    void OnOptionsChanged()
    {
        ShowOptions();
        if (_pending)
            StartPreview();
    }

    /// <summary>Icons, labels and tooltips follow each option's state, and any problem opening a sound source.</summary>
    void ShowOptions()
    {
        ShowSource(MicToggle, MicIcon, MicLabel, MicMeterTrack, "IconMic", "IconMicOff", "Microphone", "microphone",
            "Microphone: your voice (M)");
        ShowSource(SoundToggle, SoundIcon, SoundLabel, SoundMeterTrack, "IconSpeaker", "IconSpeakerOff", "System sound", "system sound",
            "System sound: what the PC plays, e.g. a video or call (S)");
        CountdownLabel.Text = RecordCountdown ? "3 s countdown" : "No countdown";
    }

    void ShowSource(System.Windows.Controls.Primitives.ToggleButton toggle, System.Windows.Shapes.Path icon,
        System.Windows.Controls.TextBlock label, FrameworkElement meter, string onIcon, string offIcon, string name, string problemKey, string tip)
    {
        bool on = toggle.IsChecked == true;
        string? problem = on ? _previewProblems.FirstOrDefault(p => p.Contains(problemKey)) : null;
        icon.Data = (Geometry)FindResource(on && problem is null ? onIcon : offIcon);
        label.Text = !on ? $"{name} off" : problem is null ? name : problem.StartsWith("no ") ? $"No {problemKey}" : $"{name} blocked";
        meter.Visibility = on && problem is null ? Visibility.Visible : Visibility.Hidden;
        toggle.ToolTip = problem is null ? tip : $"{tip}\n{char.ToUpper(problem[0])}{problem[1..]}";
    }

    /// <summary>Opens the chosen sources just to show their levels while the user decides.</summary>
    void StartPreview()
    {
        StopPreview();
        _previewProblems = new List<string>();
        if (RecordMicrophone || RecordSystemSound)
        {
            _preview = new Recording.AudioMixer(RecordMicrophone, RecordSystemSound, _previewProblems);
            _preview.Start();
            _meterTimer.Start();
        }
        ShowOptions();
    }

    void StopPreview()
    {
        _meterTimer.Stop();
        _preview?.Dispose();
        _preview = null;
        _micLevel = _soundLevel = 0;
        MicMeter.Width = SoundMeter.Width = 0;
    }

    void UpdateMeters()
    {
        if (_preview is null)
            return;
        _preview.Discard();
        var (mic, sound) = _preview.TakeLevels();
        // Rise at once, fall gently, on a square-root scale so quiet speech still moves the bar.
        _micLevel = Math.Max(Math.Sqrt(mic ?? 0), _micLevel * 0.85);
        _soundLevel = Math.Max(Math.Sqrt(sound ?? 0), _soundLevel * 0.85);
        MicMeter.Width = MicMeterTrack.ActualWidth * Math.Min(1, _micLevel);
        SoundMeter.Width = SoundMeterTrack.ActualWidth * Math.Min(1, _soundLevel);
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

    void OnMouseMove(object sender, MouseEventArgs e)
    {
        var p = e.GetPosition(this);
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
        AppSettings.Current.RecordMicrophone = RecordMicrophone;
        AppSettings.Current.RecordSystemSound = RecordSystemSound;
        AppSettings.Current.RecordCountdown = RecordCountdown;
        StopPreview(); // free the devices for the recorder
        AppSettings.Current.Save();
        DialogResult = true;
    }

    /// <summary>Under the selection if there is room, else above it, else inside its bottom edge.</summary>
    void PlaceRecordBar()
    {
        RecordBar.Visibility = Visibility.Visible;
        RecordBar.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var bar = RecordBar.DesiredSize;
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
