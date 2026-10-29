using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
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

    public Int32Rect? Result { get; private set; }

    public CaptureOverlay(ScreenShot shot, List<WindowInfo> windows, string? hint = null)
    {
        InitializeComponent();
        _shot = shot;
        _windows = windows;
        Shot.Source = shot.Image;
        if (hint is not null)
            HintText.Text = hint;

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
        };
        MouseLeftButtonDown += OnMouseDown;
        MouseMove += OnMouseMove;
        MouseLeftButtonUp += OnMouseUp;
        MouseRightButtonUp += (_, _) => DialogResult = false;
    }

    double Scale => ActualWidth > 0 ? _shot.Image.PixelWidth / ActualWidth : 1;

    void OnMouseDown(object sender, MouseButtonEventArgs e)
    {
        _dragStart = e.GetPosition(this);
        _dragging = false;
        CaptureMouse();
    }

    void OnMouseMove(object sender, MouseEventArgs e)
    {
        var p = e.GetPosition(this);
        if (_dragStart is Point start && e.LeftButton == MouseButtonState.Pressed)
        {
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
        ReleaseMouseCapture();
        Result = _dragging ? _selection : _hoverWindow;
        _dragStart = null;
        _dragging = false;
        if (Result is { Width: > 0, Height: > 0 })
            DialogResult = true;
    }

    void UpdateHover(Point p)
    {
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
