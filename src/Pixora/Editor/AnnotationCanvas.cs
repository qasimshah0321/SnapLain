using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using Pixora.Editor.Model;

namespace Pixora.Editor;

public enum EditorTool { Select, Arrow, Line, Rectangle, Ellipse, Highlight, Pixelate, Step, Text, Eraser, Crop }

/// <summary>
/// Draws a <see cref="SnapDocument"/> at 1 DIP per image pixel and turns mouse input into
/// annotations. Zoom is applied from outside through LayoutTransform.
/// </summary>
public sealed class AnnotationCanvas : FrameworkElement
{
    static readonly Pen SelectionPen = MakeDashedPen(Color.FromRgb(0x2D, 0x9C, 0xDB));
    static readonly Pen CropPen = MakeDashedPen(Colors.White);
    static readonly Brush CropDim = Freeze(new SolidColorBrush(Color.FromArgb(0x99, 0, 0, 0)));
    static readonly Pen EraserRingOuter = MakePen(Color.FromArgb(0xB0, 0, 0, 0), 3);
    static readonly Pen EraserRingInner = MakePen(Colors.White, 1.2);

    SnapDocument? _document;
    Point _down, _last;
    TwoPointAnnotation? _creating;
    EraserAnnotation? _erasing;
    Point? _hover;
    bool _moving, _moved;
    Rect? _cropRect;

    public AnnotationCanvas()
    {
        Focusable = true;
        ClipToBounds = true;
        Cursor = Cursors.Cross;
    }

    /// <summary>Raised before the document is mutated, so the owner can take an undo snapshot.</summary>
    public event Action? BeforeChange;
    public event Action? Changed;
    public event Action<Int32Rect>? CropRequested;

    /// <summary>Asks the owner for text; returns null when cancelled.</summary>
    public Func<string?>? RequestText { get; set; }

    public SnapDocument? Document
    {
        get => _document;
        set { _document = value; Refresh(); }
    }

    public const uint DefaultColor = 0xFFE53935;

    public EditorTool Tool { get; set; } = EditorTool.Arrow;
    public uint CurrentColor { get; set; } = DefaultColor;
    public double CurrentWidth { get; set; } = 4;
    public Annotation? Selected { get; private set; }

    public void Refresh()
    {
        Selected = null;
        InvalidateMeasure();
        InvalidateVisual();
    }

    public void DeleteSelected()
    {
        if (_document is null || Selected is null)
            return;
        BeforeChange?.Invoke();
        _document.Annotations.Remove(Selected);
        Selected = null;
        NotifyChanged();
    }

    public void ApplyStyleToSelected()
    {
        if (Selected is null)
            return;
        BeforeChange?.Invoke();
        Selected.ColorArgb = CurrentColor;
        Selected.StrokeWidth = CurrentWidth;
        NotifyChanged();
    }

    protected override Size MeasureOverride(Size availableSize) =>
        _document is null ? new Size(0, 0) : new Size(_document.PixelWidth, _document.PixelHeight);

    protected override void OnRender(DrawingContext dc)
    {
        if (_document is null)
            return;
        double ppd = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        _document.Render(dc, ppd, _erasing);
        _creating?.Render(dc, new RenderContext(_document.BaseImage, ppd));

        if (Tool == EditorTool.Eraser && _hover is Point brush)
        {
            double radius = CurrentWidth * 2; // EraserAnnotation.Diameter / 2
            dc.DrawEllipse(null, EraserRingOuter, brush, radius, radius);
            dc.DrawEllipse(null, EraserRingInner, brush, radius, radius);
        }

        if (Selected is not null)
        {
            var bounds = Selected.GetBounds();
            bounds.Inflate(4, 4);
            dc.DrawRectangle(null, SelectionPen, bounds);
        }

        if (_cropRect is Rect crop)
        {
            var full = new Rect(0, 0, _document.PixelWidth, _document.PixelHeight);
            dc.DrawGeometry(CropDim, null, new CombinedGeometry(GeometryCombineMode.Exclude,
                new RectangleGeometry(full), new RectangleGeometry(crop)));
            dc.DrawRectangle(null, CropPen, crop);
        }
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        if (_document is null)
            return;
        Focus();
        _down = _last = Clamp(e.GetPosition(this));
        e.Handled = true;

        switch (Tool)
        {
            case EditorTool.Select:
                Selected = HitTopmost(_down);
                _moving = Selected is not null;
                _moved = false;
                CaptureMouse();
                InvalidateVisual();
                break;

            case EditorTool.Step:
                BeforeChange?.Invoke();
                Add(new StepAnnotation { X = _down.X, Y = _down.Y, Number = _document.NextStep++ });
                break;

            case EditorTool.Text:
                if (RequestText?.Invoke() is { Length: > 0 } text)
                {
                    BeforeChange?.Invoke();
                    Add(new TextAnnotation { X = _down.X, Y = _down.Y, Text = text });
                }
                break;

            case EditorTool.Crop:
                _cropRect = new Rect(_down, _down);
                CaptureMouse();
                break;

            case EditorTool.Eraser:
                Selected = null;
                _erasing = new EraserAnnotation { StrokeWidth = CurrentWidth };
                _erasing.AddPoint(_down);
                CaptureMouse();
                InvalidateVisual();
                break;

            default:
                _creating = CreateShape(Tool);
                // The highlighter keeps its own yellow until the user picks a colour other than the default.
                if (_creating is not HighlightAnnotation || CurrentColor != DefaultColor)
                    _creating.ColorArgb = CurrentColor;
                _creating.StrokeWidth = CurrentWidth;
                _creating.Start = _creating.End = _down;
                CaptureMouse();
                break;
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (Tool == EditorTool.Eraser)
        {
            _hover = e.GetPosition(this);
            InvalidateVisual();
        }
        if (!IsMouseCaptured)
            return;
        var p = Clamp(e.GetPosition(this));

        if (_moving && Selected is not null)
        {
            if (!_moved)
            {
                BeforeChange?.Invoke();
                _moved = true;
            }
            Selected.Offset(p.X - _last.X, p.Y - _last.Y);
            _last = p;
        }
        else if (_creating is not null)
        {
            bool snap = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
            _creating.End = snap ? Snap(_creating, _down, p) : p;
        }
        else if (_cropRect is not null)
        {
            _cropRect = new Rect(_down, p);
        }
        else if (_erasing is not null && (p - _erasing.Points[^1]).Length >= 1.5)
        {
            _erasing.AddPoint(p);
        }
        InvalidateVisual();
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        _hover = null;
        InvalidateVisual();
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (!IsMouseCaptured)
            return;
        ReleaseMouseCapture();

        if (_moving)
        {
            _moving = false;
            if (_moved)
                NotifyChanged();
        }
        else if (_creating is not null)
        {
            var shape = _creating;
            _creating = null;
            var b = shape.GetBounds();
            if (b.Width + b.Height > 4)
            {
                BeforeChange?.Invoke();
                Add(shape);
            }
            InvalidateVisual();
        }
        else if (_erasing is not null)
        {
            var stroke = _erasing;
            _erasing = null;
            // A stroke over bare screenshot erases nothing; don't keep it or add an undo step for it.
            var area = stroke.GetBounds();
            if (_document!.Annotations.Any(a => a is not EraserAnnotation && a.GetBounds().IntersectsWith(area)))
            {
                BeforeChange?.Invoke();
                _document.Annotations.Add(stroke);
                NotifyChanged();
            }
            else
                InvalidateVisual();
        }
        else if (_cropRect is Rect crop)
        {
            _cropRect = null;
            var area = new Int32Rect((int)crop.X, (int)crop.Y, (int)crop.Width, (int)crop.Height);
            if (area.Width > 4 && area.Height > 4)
                CropRequested?.Invoke(area);
            InvalidateVisual();
        }
    }

    void Add(Annotation annotation)
    {
        if (annotation is not TwoPointAnnotation)
        {
            annotation.ColorArgb = CurrentColor;
            annotation.StrokeWidth = CurrentWidth;
        }
        _document!.Annotations.Add(annotation);
        Selected = annotation;
        NotifyChanged();
    }

    void NotifyChanged()
    {
        InvalidateVisual();
        Changed?.Invoke();
    }

    Annotation? HitTopmost(Point p)
    {
        for (int i = _document!.Annotations.Count - 1; i >= 0; i--)
            if (_document.Annotations[i].HitTest(p))
                return _document.Annotations[i];
        return null;
    }

    Point Clamp(Point p) => new(
        Math.Clamp(p.X, 0, _document?.PixelWidth ?? 0),
        Math.Clamp(p.Y, 0, _document?.PixelHeight ?? 0));

    static TwoPointAnnotation CreateShape(EditorTool tool) => tool switch
    {
        EditorTool.Arrow => new ArrowAnnotation(),
        EditorTool.Line => new LineAnnotation(),
        EditorTool.Rectangle => new RectangleAnnotation(),
        EditorTool.Ellipse => new EllipseAnnotation(),
        EditorTool.Highlight => new HighlightAnnotation(),
        EditorTool.Pixelate => new PixelateAnnotation(),
        _ => throw new ArgumentOutOfRangeException(nameof(tool)),
    };

    /// <summary>Shift-drag: lines snap to 45° steps, boxes become squares.</summary>
    static Point Snap(TwoPointAnnotation shape, Point start, Point p)
    {
        var v = p - start;
        if (shape is LineAnnotation)
        {
            double angle = Math.Round(Math.Atan2(v.Y, v.X) / (Math.PI / 4)) * (Math.PI / 4);
            return start + new Vector(Math.Cos(angle), Math.Sin(angle)) * v.Length;
        }
        double side = Math.Max(Math.Abs(v.X), Math.Abs(v.Y));
        return start + new Vector(Math.Sign(v.X) * side, Math.Sign(v.Y) * side);
    }

    static Pen MakePen(Color color, double thickness)
    {
        var pen = new Pen(new SolidColorBrush(color), thickness);
        pen.Freeze();
        return pen;
    }

    static Pen MakeDashedPen(Color color)
    {
        var pen = new Pen(new SolidColorBrush(color), 1.5) { DashStyle = DashStyles.Dash };
        pen.Freeze();
        return pen;
    }

    static Brush Freeze(Brush brush)
    {
        brush.Freeze();
        return brush;
    }
}
