using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Rendering;
using SnapLain.Editor.Model;

namespace SnapLain.Editor;

public enum EditorTool { Select, Arrow, Line, Rectangle, Ellipse, Highlight, Pixelate, Step, Text, Eraser, Crop }

/// <summary>
/// Draws a <see cref="SnapDocument"/> at 1 DIP per image pixel and turns pointer input into
/// annotations. Zoom is applied from outside by a LayoutTransformControl.
/// </summary>
public sealed class AnnotationCanvas : Control, ICustomHitTest
{
    static readonly ImmutableDashStyle Dashed = new(new double[] { 2, 2 }, 0);
    static readonly IPen SelectionPen = new ImmutablePen(new ImmutableSolidColorBrush(Color.FromRgb(0x2D, 0x9C, 0xDB)), 1.5, Dashed);
    static readonly IPen CropPen = new ImmutablePen(Brushes.White, 1.5, Dashed);
    static readonly IBrush CropDim = new ImmutableSolidColorBrush(Color.FromArgb(0x99, 0, 0, 0));
    static readonly IPen EraserRingOuter = new ImmutablePen(new ImmutableSolidColorBrush(Color.FromArgb(0xB0, 0, 0, 0)), 3);
    static readonly IPen EraserRingInner = new ImmutablePen(Brushes.White, 1.2);

    SnapDocument? _document;
    Point _down, _last;
    TwoPointAnnotation? _creating;
    EraserAnnotation? _erasing;
    Point? _hover;
    bool _moving, _moved, _dragging;
    Rect? _cropRect;

    public AnnotationCanvas()
    {
        Focusable = true;
        ClipToBounds = true;
        Cursor = new Cursor(StandardCursorType.Cross);
    }

    /// <summary>Raised before the document is mutated, so the owner can take an undo snapshot.</summary>
    public event Action? BeforeChange;
    public event Action? Changed;
    public event Action<PixelRect>? CropRequested;

    /// <summary>Asks the owner for text; completes with null when cancelled.</summary>
    public Func<Task<string?>>? RequestText { get; set; }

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

    // The whole image takes input, not only the pixels drawn.
    public bool HitTest(Point point) => new Rect(Bounds.Size).Contains(point);

    protected override Size MeasureOverride(Size availableSize) =>
        _document is null ? default : new Size(_document.PixelWidth, _document.PixelHeight);

    public override void Render(DrawingContext dc)
    {
        if (_document is null)
            return;
        _document.Render(dc, _erasing);
        _creating?.Render(dc, new RenderContext(_document.BaseImage));

        if (Tool == EditorTool.Eraser && _hover is Point brush)
        {
            double radius = CurrentWidth * 2; // EraserAnnotation.Diameter / 2
            dc.DrawEllipse(null, EraserRingOuter, brush, radius, radius);
            dc.DrawEllipse(null, EraserRingInner, brush, radius, radius);
        }

        if (Selected is not null)
            dc.DrawRectangle(null, SelectionPen, Selected.GetBounds().Inflate(4));

        if (_cropRect is Rect crop)
        {
            var full = new Rect(0, 0, _document.PixelWidth, _document.PixelHeight);
            dc.DrawGeometry(CropDim, null, new CombinedGeometry(GeometryCombineMode.Exclude,
                new RectangleGeometry(full), new RectangleGeometry(crop)));
            dc.DrawRectangle(null, CropPen, crop);
        }
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (_document is null || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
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
                Capture(e);
                InvalidateVisual();
                break;

            case EditorTool.Step:
                BeforeChange?.Invoke();
                Add(new StepAnnotation { X = _down.X, Y = _down.Y, Number = _document.NextStep++ });
                break;

            case EditorTool.Text:
                _ = AddTextAsync(_down);
                break;

            case EditorTool.Crop:
                _cropRect = new Rect(_down, _down);
                Capture(e);
                break;

            case EditorTool.Eraser:
                Selected = null;
                _erasing = new EraserAnnotation { StrokeWidth = CurrentWidth };
                _erasing.AddPoint(_down);
                Capture(e);
                InvalidateVisual();
                break;

            default:
                _creating = CreateShape(Tool);
                // The highlighter keeps its own yellow until the user picks a colour other than the default.
                if (_creating is not HighlightAnnotation || CurrentColor != DefaultColor)
                    _creating.ColorArgb = CurrentColor;
                _creating.StrokeWidth = CurrentWidth;
                _creating.Start = _creating.End = _down;
                Capture(e);
                break;
        }
    }

    async Task AddTextAsync(Point at)
    {
        if (RequestText is null || await RequestText() is not { Length: > 0 } text)
            return;
        BeforeChange?.Invoke();
        Add(new TextAnnotation { X = at.X, Y = at.Y, Text = text });
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (Tool == EditorTool.Eraser)
        {
            _hover = e.GetPosition(this);
            InvalidateVisual();
        }
        if (!_dragging)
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
            bool snap = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
            _creating.End = snap ? Snap(_creating, _down, p) : p;
        }
        else if (_cropRect is not null)
        {
            _cropRect = new Rect(_down, p).Normalize();
        }
        else if (_erasing is not null && ((Vector)(p - _erasing.Points[^1])).Length >= 1.5)
        {
            _erasing.AddPoint(p);
        }
        InvalidateVisual();
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        _hover = null;
        InvalidateVisual();
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (!_dragging)
            return;
        _dragging = false;
        e.Pointer.Capture(null);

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
            if (_document!.Annotations.Any(a => a is not EraserAnnotation && a.GetBounds().Intersects(area)))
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
            var area = new PixelRect((int)crop.X, (int)crop.Y, (int)crop.Width, (int)crop.Height);
            if (area.Width > 4 && area.Height > 4)
                CropRequested?.Invoke(area);
            InvalidateVisual();
        }
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        _dragging = false;
    }

    void Capture(PointerPressedEventArgs e)
    {
        _dragging = true;
        e.Pointer.Capture(this);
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
        Vector v = p - start;
        if (shape is LineAnnotation)
        {
            double angle = Math.Round(Math.Atan2(v.Y, v.X) / (Math.PI / 4)) * (Math.PI / 4);
            return start + new Vector(Math.Cos(angle), Math.Sin(angle)) * v.Length;
        }
        double side = Math.Max(Math.Abs(v.X), Math.Abs(v.Y));
        return start + new Vector(Math.Sign(v.X) * side, Math.Sign(v.Y) * side);
    }
}
