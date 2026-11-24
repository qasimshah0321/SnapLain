using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using static SnapLain.Native.NativeMethods;

namespace SnapLain.Capture.Recording;

public enum DrawTool { Pen, Arrow, Rectangle, Highlighter }

/// <summary>
/// A see-through sheet over the recorded area to draw on while recording, so the drawings are in the video
/// (unlike the toolbar and outline, this window is recorded). While drawing is on it takes the mouse; when
/// off it lets clicks through to the apps below. Drawings fade a few seconds after they're made, unless
/// <see cref="Keep"/> is on. It never takes the keyboard from the app being recorded.
/// </summary>
public sealed class DrawingOverlay : Window
{
    public static readonly TimeSpan FadeDelay = TimeSpan.FromSeconds(3), FadeTime = TimeSpan.FromMilliseconds(600);

    public static readonly Color[] Colours =
    {
        Color.FromRgb(0xEF, 0x44, 0x44), Color.FromRgb(0xFA, 0xCC, 0x15), Color.FromRgb(0x22, 0xC5, 0x5E),
        Color.FromRgb(0x3B, 0x82, 0xF6), Color.FromRgb(0xFF, 0xFF, 0xFF),
    };

    // Nearly clear, but not quite: a fully clear window lets the mouse through. 1/255 doesn't show in the video.
    static readonly Brush Catcher = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0));

    readonly Int32Rect _area;
    readonly Canvas _canvas = new();
    IntPtr _hwnd;
    bool _drawing;
    Shape? _current;
    PathFigure? _figure;
    Point _start;

    public DrawingOverlay(Int32Rect area)
    {
        _area = area;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        Content = _canvas;
        _canvas.Background = Brushes.Transparent;
        _canvas.ClipToBounds = true;
        Cursor = Cursors.Pen;

        SourceInitialized += (_, _) =>
        {
            _hwnd = new WindowInteropHelper(this).Handle;
            SetStyle();
            SetWindowPos(_hwnd, HWND_TOPMOST, area.X, area.Y, area.Width, area.Height, SWP_NOACTIVATE | SWP_SHOWWINDOW);
        };
        MouseLeftButtonDown += (_, e) => Begin(e.GetPosition(_canvas));
        MouseMove += (_, e) => Extend(e.GetPosition(_canvas), Keyboard.Modifiers.HasFlag(ModifierKeys.Shift));
        MouseLeftButtonUp += (_, _) => Finish();
        LostMouseCapture += (_, _) => Finish();
        MouseRightButtonUp += (_, e) =>
        {
            e.Handled = true;
            StopRequested?.Invoke(); // right-click: back to using the apps
        };
    }

    public DrawTool Tool { get; set; } = DrawTool.Pen;
    public Color Colour { get; set; } = Colours[0];

    /// <summary>Drawings stay until cleared instead of fading.</summary>
    public bool Keep
    {
        get => _keep;
        set
        {
            if (_keep == value)
                return;
            _keep = value;
            foreach (var shape in _canvas.Children.OfType<Shape>().ToList())
                if (value)
                {
                    shape.BeginAnimation(OpacityProperty, null);
                    shape.Opacity = 1;
                }
                else if (shape != _current)
                    FadeOut(shape);
        }
    }

    bool _keep;

    /// <summary>Right-click asked to stop drawing.</summary>
    public event Action? StopRequested;

    /// <summary>Whether the mouse draws (true) or goes through to the apps below (false).</summary>
    public bool Drawing
    {
        get => _drawing;
        set
        {
            _drawing = value;
            Background = value ? Catcher : Brushes.Transparent;
            SetStyle();
            if (!value)
                Finish();
        }
    }

    public void Clear() => _canvas.Children.Clear();

    void SetStyle()
    {
        if (_hwnd == IntPtr.Zero)
            return;
        long style = GetWindowLongPtr(_hwnd, GWL_EXSTYLE).ToInt64() | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW;
        style = _drawing ? style & ~(long)WS_EX_TRANSPARENT : style | WS_EX_TRANSPARENT;
        SetWindowLongPtr(_hwnd, GWL_EXSTYLE, new IntPtr(style));
    }

    double Scale => PresentationSource.FromVisual(this)?.CompositionTarget?.TransformToDevice.M11 ?? 1;

    /// <summary>Line width in DIPs, growing a little with the area so it reads in a large video.</summary>
    double Width0 => Math.Clamp(Math.Max(_area.Width, _area.Height) / Scale / 300, 3, 8);

    void Begin(Point at)
    {
        if (!_drawing)
            return;
        _start = at;
        var brush = new SolidColorBrush(Tool == DrawTool.Highlighter ? Color.FromArgb(0x70, 0xFA, 0xE0, 0x15) : Colour);
        brush.Freeze();
        double width = Tool == DrawTool.Highlighter ? Width0 * 4.5 : Width0;
        if (Tool == DrawTool.Rectangle)
            _current = new Rectangle { Stroke = brush, StrokeThickness = width, RadiusX = width, RadiusY = width };
        else
        {
            _figure = new PathFigure { StartPoint = at, IsFilled = false };
            if (Tool is DrawTool.Pen or DrawTool.Highlighter)
                _figure.Segments.Add(new PolyLineSegment { Points = { at } });
            _current = new Path
            {
                Data = new PathGeometry { Figures = { _figure } },
                Stroke = brush,
                StrokeThickness = width,
                StrokeLineJoin = PenLineJoin.Round,
                StrokeStartLineCap = Tool == DrawTool.Highlighter ? PenLineCap.Flat : PenLineCap.Round,
                StrokeEndLineCap = Tool == DrawTool.Highlighter ? PenLineCap.Flat : PenLineCap.Round,
            };
        }
        // A thin dark edge keeps light colours visible on light pages.
        if (Tool != DrawTool.Highlighter)
            _current.Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 3, ShadowDepth = 0, Opacity = 0.55 };
        _canvas.Children.Add(_current);
        Extend(at, false);
        CaptureMouse();
    }

    void Extend(Point at, bool straight)
    {
        if (_current is null)
            return;
        switch (Tool)
        {
            case DrawTool.Rectangle:
                var rect = new Rect(_start, at);
                Canvas.SetLeft(_current, rect.X);
                Canvas.SetTop(_current, rect.Y);
                _current.Width = rect.Width;
                _current.Height = rect.Height;
                break;
            case DrawTool.Arrow:
                _figure!.Segments.Clear();
                _figure.Segments.Add(new PolyLineSegment { Points = ArrowPoints(_start, at) });
                break;
            default:
                var line = (PolyLineSegment)_figure!.Segments[0];
                if (straight)
                {
                    // Shift: a straight line from where the stroke began.
                    line.Points.Clear();
                    line.Points.Add(at);
                }
                else if (line.Points.Count == 0 || (line.Points[^1] - at).Length >= 1.5)
                    line.Points.Add(at);
                break;
        }
    }

    /// <summary>The shaft and then the two sides of the head, drawn as one stroke.</summary>
    PointCollection ArrowPoints(Point from, Point to)
    {
        var points = new PointCollection { to };
        var along = to - from;
        if (along.Length < 1)
            return points;
        along.Normalize();
        double head = Math.Min(Width0 * 5, (to - from).Length * 0.5);
        var side = new Vector(-along.Y, along.X);
        var back = to - along * head;
        points.Add(back + side * head * 0.6);
        points.Add(to);
        points.Add(back - side * head * 0.6);
        return points;
    }

    void Finish()
    {
        if (_current is null)
            return;
        var done = _current;
        _current = null;
        _figure = null;
        if (IsMouseCaptured)
            ReleaseMouseCapture();
        if (!_keep)
            FadeOut(done);
    }

    void FadeOut(Shape shape)
    {
        var fade = new DoubleAnimation(0, FadeTime) { BeginTime = FadeDelay };
        fade.Completed += (_, _) =>
        {
            if (!_keep)
                _canvas.Children.Remove(shape);
        };
        shape.BeginAnimation(OpacityProperty, fade);
    }
}
