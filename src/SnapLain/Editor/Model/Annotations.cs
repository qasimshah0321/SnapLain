using System.Globalization;
using System.Text.Json.Serialization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace SnapLain.Editor.Model;

public sealed record RenderContext(BitmapSource BaseImage, double PixelsPerDip);

[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
[JsonDerivedType(typeof(ArrowAnnotation), "arrow")]
[JsonDerivedType(typeof(LineAnnotation), "line")]
[JsonDerivedType(typeof(RectangleAnnotation), "rectangle")]
[JsonDerivedType(typeof(EllipseAnnotation), "ellipse")]
[JsonDerivedType(typeof(HighlightAnnotation), "highlight")]
[JsonDerivedType(typeof(PixelateAnnotation), "pixelate")]
[JsonDerivedType(typeof(StepAnnotation), "step")]
[JsonDerivedType(typeof(TextAnnotation), "text")]
[JsonDerivedType(typeof(EraserAnnotation), "eraser")]
[JsonDerivedType(typeof(PenAnnotation), "pen")]
[JsonDerivedType(typeof(ImageAnnotation), "image")]
public abstract class Annotation
{
    /// <summary>Colour as 0xAARRGGBB.</summary>
    public uint ColorArgb { get; set; } = 0xFFE53935;
    public double StrokeWidth { get; set; } = 4;

    public abstract Rect GetBounds();
    public abstract void Offset(double dx, double dy);
    public abstract void Render(DrawingContext dc, RenderContext ctx);

    public virtual bool HitTest(Point p)
    {
        var bounds = GetBounds();
        bounds.Inflate(StrokeWidth / 2 + 4, StrokeWidth / 2 + 4);
        return bounds.Contains(p);
    }

    /// <summary>A copy for undo snapshots; types holding collections copy those too.</summary>
    public virtual Annotation Clone() => (Annotation)MemberwiseClone();

    public static Color ToColor(uint argb) =>
        Color.FromArgb((byte)(argb >> 24), (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb);

    public static uint ToArgb(Color c) => (uint)(c.A << 24 | c.R << 16 | c.G << 8 | c.B);

    protected Brush MakeBrush(byte? alpha = null)
    {
        var color = ToColor(ColorArgb);
        if (alpha is byte a)
            color.A = a;
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    protected Pen MakePen()
    {
        var pen = new Pen(MakeBrush(), StrokeWidth)
        {
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round,
            LineJoin = PenLineJoin.Round,
        };
        pen.Freeze();
        return pen;
    }
}

/// <summary>Annotations defined by two corner/end points.</summary>
public abstract class TwoPointAnnotation : Annotation
{
    public double X1 { get; set; }
    public double Y1 { get; set; }
    public double X2 { get; set; }
    public double Y2 { get; set; }

    [JsonIgnore]
    public Point Start { get => new(X1, Y1); set { X1 = value.X; Y1 = value.Y; } }

    [JsonIgnore]
    public Point End { get => new(X2, Y2); set { X2 = value.X; Y2 = value.Y; } }

    public override Rect GetBounds() => new(Start, End);

    public override void Offset(double dx, double dy)
    {
        X1 += dx; Y1 += dy; X2 += dx; Y2 += dy;
    }
}

[JsonConverter(typeof(JsonStringEnumConverter<LineDash>))]
public enum LineDash { Solid, Dashed, Dotted }

[JsonConverter(typeof(JsonStringEnumConverter<ArrowHead>))]
public enum ArrowHead { Filled, Open }

/// <summary>
/// A straight or curved line. The curve is a quadratic Bézier whose control point sits <see cref="Bend"/>
/// times the line's length to the side of its middle; 0 (what older projects hold) is straight.
/// </summary>
public class LineAnnotation : TwoPointAnnotation
{
    /// <summary>How far the middle bows out, as a fraction of the length; the sign picks the side.</summary>
    public double Bend { get; set; }
    public LineDash Dash { get; set; }

    public const double MaxBend = 1;

    [JsonIgnore]
    public bool IsCurved => Math.Abs(Bend) > 0.005;

    /// <summary>The Bézier control point (the middle for a straight line).</summary>
    [JsonIgnore]
    public Point Control
    {
        get
        {
            var v = End - Start;
            var mid = Start + v / 2;
            return mid + new Vector(-v.Y, v.X) * Bend;
        }
    }

    /// <summary>The point halfway along the curve, where its bend handle sits.</summary>
    [JsonIgnore]
    public Point Middle => PointAt(0.5);

    /// <summary>Sets the bend so the curve passes through <paramref name="p"/> at its middle.</summary>
    public void BendThrough(Point p)
    {
        var v = End - Start;
        double lengthSq = v.LengthSquared;
        if (lengthSq < 1)
            return;
        var mid = Start + v / 2;
        // Middle = mid + normal * Bend / 2, with the normal as long as the line.
        double bend = 2 * Vector.Multiply(p - mid, new Vector(-v.Y, v.X)) / lengthSq;
        Bend = Math.Abs(bend) < 0.02 ? 0 : Math.Clamp(bend, -MaxBend, MaxBend); // near straight snaps straight
    }

    public Point PointAt(double t)
    {
        var c = Control;
        double u = 1 - t;
        return new Point(u * u * Start.X + 2 * u * t * c.X + t * t * End.X, u * u * Start.Y + 2 * u * t * c.Y + t * t * End.Y);
    }

    protected IEnumerable<Point> Samples(int count = 32)
    {
        for (int i = 0; i <= count; i++)
            yield return PointAt((double)i / count);
    }

    public override Rect GetBounds()
    {
        if (!IsCurved)
            return base.GetBounds();
        var bounds = new Rect(Start, End);
        foreach (var p in Samples())
            bounds.Union(p);
        return bounds;
    }

    protected Pen MakeLinePen()
    {
        var pen = new Pen(MakeBrush(), StrokeWidth)
        {
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round,
            DashCap = PenLineCap.Round,
            LineJoin = PenLineJoin.Round,
            // In stroke widths; round caps grow each dash by one width, so the gaps allow for that.
            DashStyle = Dash switch
            {
                LineDash.Dashed => new DashStyle(new[] { 2.0, 2.5 }, 0),
                LineDash.Dotted => new DashStyle(new[] { 0.0, 2.0 }, 0),
                _ => DashStyles.Solid,
            },
        };
        pen.Freeze();
        return pen;
    }

    /// <summary>The line from <paramref name="from"/> to <paramref name="to"/>, curved through the control point.</summary>
    protected void DrawStroke(DrawingContext dc, Point from, Point to)
    {
        if (!IsCurved)
        {
            dc.DrawLine(MakeLinePen(), from, to);
            return;
        }
        var geometry = new StreamGeometry();
        using (var g = geometry.Open())
        {
            g.BeginFigure(from, isFilled: false, isClosed: false);
            g.QuadraticBezierTo(Control, to, isStroked: true, isSmoothJoin: true);
        }
        geometry.Freeze();
        dc.DrawGeometry(null, MakeLinePen(), geometry);
    }

    public override void Render(DrawingContext dc, RenderContext ctx) => DrawStroke(dc, Start, End);

    public override bool HitTest(Point p)
    {
        double reach = StrokeWidth / 2 + 5;
        if (!IsCurved)
            return DistanceToSegment(p, Start, End) <= reach;
        Point? previous = null;
        foreach (var point in Samples())
        {
            if (previous is Point a && DistanceToSegment(p, a, point) <= reach)
                return true;
            previous = point;
        }
        return false;
    }

    static double DistanceToSegment(Point p, Point a, Point b)
    {
        var ab = b - a;
        double lengthSq = ab.LengthSquared;
        if (lengthSq < 1e-6)
            return (p - a).Length;
        double t = Math.Clamp(Vector.Multiply(p - a, ab) / lengthSq, 0, 1);
        return (p - (a + t * ab)).Length;
    }
}

/// <summary>A line with a head at its end (or both ends), filled or open, sized by <see cref="HeadSize"/>.</summary>
public sealed class ArrowAnnotation : LineAnnotation
{
    public ArrowHead Head { get; set; }
    /// <summary>Head size relative to the standard one (which follows the stroke width).</summary>
    public double HeadSize { get; set; } = 1;
    public bool BothEnds { get; set; }

    public override void Render(DrawingContext dc, RenderContext ctx)
    {
        double length = (End - Start).Length;
        if (length < 1)
            return;
        double head = Math.Min(Math.Max(12, StrokeWidth * 3.5) * Math.Clamp(HeadSize, 0.3, 4), length * (BothEnds ? 0.45 : 0.9));

        // Each head points along the curve where it ends: from the control point towards the tip.
        var c = Control;
        var tipEnd = Direction(c, End, Start);
        var tipStart = Direction(c, Start, End);
        // Stop the shaft inside a filled head so the round cap doesn't poke through the tip; an open head
        // is drawn with lines and meets the shaft at its tip.
        double inset = Head == ArrowHead.Filled ? head - Math.Min(head * 0.5, StrokeWidth) : 0;
        DrawStroke(dc, BothEnds ? Start + tipStart * inset : Start, End - tipEnd * inset);

        DrawHead(dc, End, tipEnd, head);
        if (BothEnds)
            DrawHead(dc, Start, tipStart, head);
    }

    /// <summary>The unit direction arriving at <paramref name="tip"/> from <paramref name="from"/>.</summary>
    static Vector Direction(Point from, Point tip, Point fallback)
    {
        var v = tip - from;
        if (v.Length < 1e-3)
            v = tip - fallback;
        v.Normalize();
        return v;
    }

    void DrawHead(DrawingContext dc, Point tip, Vector v, double head)
    {
        var normal = new Vector(-v.Y, v.X) * head * 0.6;
        var headBase = tip - v * head;
        var geometry = new StreamGeometry();
        using (var g = geometry.Open())
        {
            bool filled = Head == ArrowHead.Filled;
            g.BeginFigure(headBase + normal, isFilled: filled, isClosed: filled);
            g.LineTo(tip, isStroked: true, isSmoothJoin: !filled);
            g.LineTo(headBase - normal, isStroked: true, isSmoothJoin: !filled);
        }
        geometry.Freeze();
        if (Head == ArrowHead.Filled)
            dc.DrawGeometry(MakeBrush(), null, geometry);
        else
            dc.DrawGeometry(null, MakePen(), geometry);
    }

    public override Rect GetBounds()
    {
        var bounds = base.GetBounds();
        // The heads reach past the line's ends on curves; a little room covers them.
        if (IsCurved)
            bounds.Inflate(StrokeWidth, StrokeWidth);
        return bounds;
    }
}

[JsonConverter(typeof(JsonStringEnumConverter<ShapeKind>))]
public enum ShapeKind { Rectangle, Rounded, Ellipse, Triangle, Diamond }

/// <summary>
/// The Rect tool's shape: outline in <see cref="Annotation.ColorArgb"/> at <see cref="Annotation.StrokeWidth"/>,
/// an optional fill, and an opacity for the whole shape. The defaults draw the plain outlined rectangle
/// older projects hold.
/// </summary>
public sealed class RectangleAnnotation : TwoPointAnnotation
{
    public ShapeKind Shape { get; set; }
    /// <summary>Fill colour as 0xAARRGGBB, or null for none.</summary>
    public uint? FillArgb { get; set; }
    public bool Outline { get; set; } = true;
    public double Opacity { get; set; } = 1;

    public override void Render(DrawingContext dc, RenderContext ctx)
    {
        Brush? fill = null;
        if (FillArgb is uint argb)
        {
            fill = new SolidColorBrush(ToColor(argb));
            fill.Freeze();
        }
        var pen = Outline || fill is null ? MakePen() : null;
        bool fade = Opacity < 1;
        if (fade)
            dc.PushOpacity(Math.Clamp(Opacity, 0, 1));
        dc.DrawGeometry(fill, pen, MakeGeometry(Shape, GetBounds()));
        if (fade)
            dc.Pop();
    }

    public static Geometry MakeGeometry(ShapeKind shape, Rect r)
    {
        Geometry geometry = shape switch
        {
            ShapeKind.Rounded => new RectangleGeometry(r, Corner(r), Corner(r)),
            ShapeKind.Ellipse => new EllipseGeometry(r),
            ShapeKind.Triangle => Polygon(new(r.X + r.Width / 2, r.Y), r.BottomRight, r.BottomLeft),
            ShapeKind.Diamond => Polygon(new(r.X + r.Width / 2, r.Y), new(r.Right, r.Y + r.Height / 2),
                new(r.X + r.Width / 2, r.Bottom), new(r.X, r.Y + r.Height / 2)),
            _ => new RectangleGeometry(r),
        };
        geometry.Freeze();
        return geometry;
    }

    static double Corner(Rect r) => Math.Min(Math.Min(r.Width, r.Height) * 0.2, 32);

    static Geometry Polygon(params Point[] points)
    {
        var geometry = new StreamGeometry();
        using (var g = geometry.Open())
        {
            g.BeginFigure(points[0], isFilled: true, isClosed: true);
            g.PolyLineTo(points[1..], isStroked: true, isSmoothJoin: true);
        }
        return geometry;
    }
}

public sealed class EllipseAnnotation : TwoPointAnnotation
{
    public override void Render(DrawingContext dc, RenderContext ctx)
    {
        var r = GetBounds();
        dc.DrawEllipse(null, MakePen(), new Point(r.X + r.Width / 2, r.Y + r.Height / 2), r.Width / 2, r.Height / 2);
    }
}

public sealed class HighlightAnnotation : TwoPointAnnotation
{
    public HighlightAnnotation() => ColorArgb = 0xFFFDD835;

    public override void Render(DrawingContext dc, RenderContext ctx) =>
        dc.DrawRectangle(MakeBrush(alpha: 0x70), null, GetBounds());
}

/// <summary>Obscures the base image under its rectangle by scaling it down and back up.</summary>
public sealed class PixelateAnnotation : TwoPointAnnotation
{
    public int BlockSize { get; set; } = 12;

    BitmapSource? _cache;
    (Int32Rect Rect, int Block, BitmapSource Source) _cacheKey;

    public override void Render(DrawingContext dc, RenderContext ctx)
    {
        var image = ctx.BaseImage;
        var r = GetBounds();
        int x1 = Math.Clamp((int)r.Left, 0, image.PixelWidth), y1 = Math.Clamp((int)r.Top, 0, image.PixelHeight);
        int x2 = Math.Clamp((int)Math.Ceiling(r.Right), 0, image.PixelWidth), y2 = Math.Clamp((int)Math.Ceiling(r.Bottom), 0, image.PixelHeight);
        var area = new Int32Rect(x1, y1, x2 - x1, y2 - y1);
        if (area.Width < 1 || area.Height < 1)
            return;

        var key = (area, BlockSize, image);
        if (_cache is null || _cacheKey != key)
        {
            var crop = new CroppedBitmap(image, area);
            double sx = Math.Max(1.0 / BlockSize, 1.0 / area.Width), sy = Math.Max(1.0 / BlockSize, 1.0 / area.Height);
            var small = new TransformedBitmap(crop, new ScaleTransform(sx, sy));
            small.Freeze();
            _cache = small;
            _cacheKey = key;
        }

        var group = new DrawingGroup();
        RenderOptions.SetBitmapScalingMode(group, BitmapScalingMode.NearestNeighbor);
        using (var g = group.Open())
            g.DrawImage(_cache, new Rect(area.X, area.Y, area.Width, area.Height));
        dc.DrawDrawing(group);
    }
}

/// <summary>Numbered marker for step-by-step instructions.</summary>
public sealed class StepAnnotation : Annotation
{
    public double X { get; set; }
    public double Y { get; set; }
    public int Number { get; set; } = 1;

    double Radius => 12 + StrokeWidth * 1.5;

    public override Rect GetBounds() => new(X - Radius, Y - Radius, Radius * 2, Radius * 2);

    public override void Offset(double dx, double dy)
    {
        X += dx; Y += dy;
    }

    public override void Render(DrawingContext dc, RenderContext ctx)
    {
        var center = new Point(X, Y);
        var outline = new Pen(Brushes.White, 2);
        outline.Freeze();
        dc.DrawEllipse(MakeBrush(), outline, center, Radius, Radius);

        var text = new FormattedText(Number.ToString(CultureInfo.InvariantCulture), CultureInfo.CurrentUICulture,
            FlowDirection.LeftToRight, new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal),
            Radius * 1.1, Brushes.White, ctx.PixelsPerDip);
        dc.DrawText(text, new Point(X - text.Width / 2, Y - text.Height / 2));
    }
}

public sealed class TextAnnotation : Annotation
{
    public double X { get; set; }
    public double Y { get; set; }
    public string Text { get; set; } = "";

    // Text style. Files saved before these existed leave them unset and keep their original look:
    // Segoe UI semibold, sized by the stroke width.

    /// <summary>Font size in image pixels; null to follow the stroke width.</summary>
    public double? Size { get; set; }

    /// <summary>Font family name; null for Segoe UI.</summary>
    public string? Font { get; set; }

    /// <summary>True bold, false regular; null for the original semibold.</summary>
    public bool? Bold { get; set; }

    public bool Italic { get; set; }

    public const string DefaultFont = "Segoe UI";

    [JsonIgnore]
    public double FontSize => Size ?? 14 + StrokeWidth * 2.5;

    [JsonIgnore]
    public string FontName => string.IsNullOrWhiteSpace(Font) ? DefaultFont : Font;

    [JsonIgnore]
    public bool IsBold => Bold != false;

    [JsonIgnore]
    public FontWeight Weight => Bold switch { true => FontWeights.Bold, false => FontWeights.Normal, null => FontWeights.SemiBold };

    [JsonIgnore]
    public Typeface Typeface => new(new FontFamily(FontName), Italic ? FontStyles.Italic : FontStyles.Normal, Weight, FontStretches.Normal);

    /// <summary>Whether the two look the same (colour, font, size, weight, slant), words aside.</summary>
    public bool SameStyle(TextAnnotation other) =>
        ColorArgb == other.ColorArgb && FontSize == other.FontSize && FontName == other.FontName && Weight == other.Weight && Italic == other.Italic;

    FormattedText Format(double pixelsPerDip) => new(Text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
        Typeface, FontSize, MakeBrush(), pixelsPerDip);

    public override Rect GetBounds()
    {
        var text = Format(1.0);
        return new Rect(X, Y, Math.Max(text.Width, 1), text.Height);
    }

    public override void Offset(double dx, double dy)
    {
        X += dx; Y += dy;
    }

    public override void Render(DrawingContext dc, RenderContext ctx)
    {
        var text = Format(ctx.PixelsPerDip);
        // A dark halo keeps text legible on any background.
        var halo = new Pen(new SolidColorBrush(Color.FromArgb(0xB0, 0, 0, 0)), Math.Max(2, FontSize / 8)) { LineJoin = PenLineJoin.Round };
        halo.Freeze();
        var origin = new Point(X, Y);
        dc.DrawGeometry(null, halo, text.BuildGeometry(origin));
        dc.DrawText(text, origin);
    }
}

/// <summary>
/// A freehand pen stroke in <see cref="Annotation.ColorArgb"/> at <see cref="Annotation.StrokeWidth"/>, drawn as a
/// smooth curve through the points the mouse passed.
/// </summary>
public sealed class PenAnnotation : Annotation
{
    public List<Point> Points { get; set; } = new();

    Geometry? _path;

    public void AddPoint(Point p)
    {
        Points.Add(p);
        _path = null;
    }

    /// <summary>
    /// The stroke: quadratic curves from midpoint to midpoint, with each recorded point as the control point,
    /// which smooths the corners of the mouse's path without leaving it.
    /// </summary>
    Geometry GetPath()
    {
        if (_path is not null)
            return _path;
        var path = new StreamGeometry();
        using (var g = path.Open())
        {
            g.BeginFigure(Points[0], isFilled: false, isClosed: false);
            if (Points.Count == 2)
                g.LineTo(Points[1], isStroked: true, isSmoothJoin: true);
            for (int i = 1; i < Points.Count - 1; i++)
            {
                var mid = new Point((Points[i].X + Points[i + 1].X) / 2, (Points[i].Y + Points[i + 1].Y) / 2);
                g.QuadraticBezierTo(Points[i], i == Points.Count - 2 ? Points[i + 1] : mid, isStroked: true, isSmoothJoin: true);
            }
        }
        path.Freeze();
        return _path = path;
    }

    public override Rect GetBounds()
    {
        if (Points.Count == 0)
            return Rect.Empty;
        var bounds = new Rect(Points[0], Points[0]);
        foreach (var p in Points)
            bounds.Union(p);
        return bounds;
    }

    public override void Offset(double dx, double dy)
    {
        for (int i = 0; i < Points.Count; i++)
            Points[i] = new Point(Points[i].X + dx, Points[i].Y + dy);
        _path = null;
    }

    public override void Render(DrawingContext dc, RenderContext ctx)
    {
        if (Points.Count == 0)
            return;
        if (Points.Count == 1)
        {
            // A click leaves a dot.
            dc.DrawEllipse(MakeBrush(), null, Points[0], StrokeWidth / 2, StrokeWidth / 2);
            return;
        }
        dc.DrawGeometry(null, MakePen(), GetPath());
    }

    public override bool HitTest(Point p)
    {
        double reach = StrokeWidth / 2 + 5;
        if (Points.Count == 1)
            return (p - Points[0]).Length <= reach;
        for (int i = 1; i < Points.Count; i++)
            if (DistanceToSegment(p, Points[i - 1], Points[i]) <= reach)
                return true;
        return false;
    }

    static double DistanceToSegment(Point p, Point a, Point b)
    {
        var ab = b - a;
        double lengthSq = ab.LengthSquared;
        if (lengthSq < 1e-6)
            return (p - a).Length;
        double t = Math.Clamp(Vector.Multiply(p - a, ab) / lengthSq, 0, 1);
        return (p - (a + t * ab)).Length;
    }

    public override Annotation Clone()
    {
        var copy = (PenAnnotation)MemberwiseClone();
        copy.Points = new List<Point>(Points);
        copy._path = null;
        return copy;
    }
}

/// <summary>
/// A picture pasted onto the capture (Ctrl+V), such as an area copied with Crop. It sits where its corners are and moves
/// like any other markup; the project keeps it as PNG.
/// </summary>
public sealed class ImageAnnotation : TwoPointAnnotation
{
    /// <summary>The picture as base64 PNG.</summary>
    public string Png { get; set; } = "";

    BitmapSource? _image;

    [JsonIgnore]
    public BitmapSource? Image => _image ??= Decode(Png);

    /// <summary>The picture at its own size, its top-left corner at <paramref name="at"/>.</summary>
    public static ImageAnnotation From(BitmapSource image, Point at)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        using var stream = new System.IO.MemoryStream();
        encoder.Save(stream);
        return new ImageAnnotation
        {
            Png = Convert.ToBase64String(stream.ToArray()),
            _image = image,
            Start = at,
            End = new Point(at.X + image.PixelWidth, at.Y + image.PixelHeight),
        };
    }

    public override void Render(DrawingContext dc, RenderContext ctx)
    {
        if (Image is BitmapSource image)
            dc.DrawImage(image, GetBounds());
    }

    public override bool HitTest(Point p) => GetBounds().Contains(p);

    static BitmapSource? Decode(string png)
    {
        if (png.Length == 0)
            return null;
        try
        {
            using var stream = new System.IO.MemoryStream(Convert.FromBase64String(png));
            var frame = BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad).Frames[0];
            frame.Freeze();
            return frame;
        }
        catch (Exception ex) when (ex is FormatException or NotSupportedException or System.IO.FileFormatException)
        {
            return null;
        }
    }
}

/// <summary>
/// A freehand eraser stroke. It draws nothing itself: the document clips it out of the markup drawn
/// before it, so arrows, shapes and text can be partly rubbed out while the screenshot stays intact.
/// </summary>
public sealed class EraserAnnotation : Annotation
{
    public List<Point> Points { get; set; } = new();

    Geometry? _area;

    /// <summary>Brush diameter in image pixels; the shared width setting is scaled up to eraser sizes.</summary>
    [JsonIgnore]
    public double Diameter => StrokeWidth * 4;

    public void AddPoint(Point p)
    {
        Points.Add(p);
        _area = null;
    }

    /// <summary>The area the stroke covers.</summary>
    public Geometry GetArea()
    {
        if (_area is not null)
            return _area;
        if (Points.Count == 1)
            _area = new EllipseGeometry(Points[0], Diameter / 2, Diameter / 2);
        else
        {
            var path = new StreamGeometry();
            using (var g = path.Open())
            {
                g.BeginFigure(Points[0], isFilled: false, isClosed: false);
                g.PolyLineTo(Points.Skip(1).ToList(), isStroked: true, isSmoothJoin: true);
            }
            var pen = new Pen(Brushes.Black, Diameter) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
            _area = path.GetWidenedPathGeometry(pen);
        }
        _area.Freeze();
        return _area;
    }

    public override Rect GetBounds()
    {
        if (Points.Count == 0)
            return Rect.Empty;
        var bounds = new Rect(Points[0], Points[0]);
        foreach (var p in Points)
            bounds.Union(p);
        bounds.Inflate(Diameter / 2, Diameter / 2);
        return bounds;
    }

    public override void Offset(double dx, double dy)
    {
        for (int i = 0; i < Points.Count; i++)
            Points[i] = new Point(Points[i].X + dx, Points[i].Y + dy);
        _area = null;
    }

    public override void Render(DrawingContext dc, RenderContext ctx) { } // applied by SnapDocument.Render

    public override bool HitTest(Point p) => false; // not selectable

    public override Annotation Clone()
    {
        var copy = (EraserAnnotation)MemberwiseClone();
        copy.Points = new List<Point>(Points);
        return copy;
    }
}
