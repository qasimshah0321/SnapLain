using System.Globalization;
using System.Text.Json.Serialization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Pixora.Editor.Model;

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

public class LineAnnotation : TwoPointAnnotation
{
    public override void Render(DrawingContext dc, RenderContext ctx) => dc.DrawLine(MakePen(), Start, End);

    public override bool HitTest(Point p) => DistanceToSegment(p, Start, End) <= StrokeWidth / 2 + 5;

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

public sealed class ArrowAnnotation : LineAnnotation
{
    public override void Render(DrawingContext dc, RenderContext ctx)
    {
        var v = End - Start;
        double length = v.Length;
        if (length < 1)
            return;
        v /= length;

        double head = Math.Min(Math.Max(12, StrokeWidth * 3.5), length);
        var normal = new Vector(-v.Y, v.X) * head * 0.6;
        var headBase = End - v * head;

        // Stop the shaft inside the head so the round cap doesn't poke through the tip.
        dc.DrawLine(MakePen(), Start, headBase + v * Math.Min(head * 0.5, StrokeWidth));

        var geometry = new StreamGeometry();
        using (var g = geometry.Open())
        {
            g.BeginFigure(End, isFilled: true, isClosed: true);
            g.LineTo(headBase + normal, isStroked: true, isSmoothJoin: false);
            g.LineTo(headBase - normal, isStroked: true, isSmoothJoin: false);
        }
        geometry.Freeze();
        dc.DrawGeometry(MakeBrush(), null, geometry);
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
