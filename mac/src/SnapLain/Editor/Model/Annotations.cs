using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Media.Immutable;
using SnapLain.IO;

namespace SnapLain.Editor.Model;

public sealed record RenderContext(Bitmap BaseImage);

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

    public virtual bool HitTest(Point p) => GetBounds().Inflate(StrokeWidth / 2 + 4).Contains(p);

    /// <summary>A copy for undo snapshots; types holding collections copy those too.</summary>
    public virtual Annotation Clone() => (Annotation)MemberwiseClone();

    public static Color ToColor(uint argb) => Color.FromUInt32(argb);

    public static uint ToArgb(Color c) => c.ToUInt32();

    protected IImmutableBrush MakeBrush(byte? alpha = null)
    {
        var color = ToColor(ColorArgb);
        if (alpha is byte a)
            color = new Color(a, color.R, color.G, color.B);
        return new ImmutableSolidColorBrush(color);
    }

    protected IPen MakePen() =>
        new ImmutablePen(MakeBrush(), StrokeWidth, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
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

    // Normalized: unlike WPF's, Avalonia's Rect keeps a negative size when End is above or left of Start.
    public override Rect GetBounds() => new Rect(Start, End).Normalize();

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
        Vector ab = b - a;
        double lengthSq = ab.SquaredLength;
        if (lengthSq < 1e-6)
            return ((Vector)(p - a)).Length;
        double t = Math.Clamp(Vector.Dot(p - a, ab) / lengthSq, 0, 1);
        return ((Vector)(p - (a + ab * t))).Length;
    }
}

public sealed class ArrowAnnotation : LineAnnotation
{
    public override void Render(DrawingContext dc, RenderContext ctx)
    {
        Vector v = End - Start;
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
            g.BeginFigure(End, isFilled: true);
            g.LineTo(headBase + normal);
            g.LineTo(headBase - normal);
            g.EndFigure(isClosed: true);
        }
        dc.DrawGeometry(MakeBrush(), null, geometry);
    }
}

public sealed class RectangleAnnotation : TwoPointAnnotation
{
    public override void Render(DrawingContext dc, RenderContext ctx) => dc.DrawRectangle(null, MakePen(), GetBounds());
}

public sealed class EllipseAnnotation : TwoPointAnnotation
{
    public override void Render(DrawingContext dc, RenderContext ctx)
    {
        var r = GetBounds();
        dc.DrawEllipse(null, MakePen(), r.Center, r.Width / 2, r.Height / 2);
    }
}

public sealed class HighlightAnnotation : TwoPointAnnotation
{
    public HighlightAnnotation() => ColorArgb = 0xFFFDD835;

    public override void Render(DrawingContext dc, RenderContext ctx) =>
        dc.DrawRectangle(MakeBrush(alpha: 0x70), null, GetBounds());
}

/// <summary>Obscures the base image under its rectangle with blocks of its average colours.</summary>
public sealed class PixelateAnnotation : TwoPointAnnotation
{
    public int BlockSize { get; set; } = 12;

    // Not disposed when replaced: the renderer may still be drawing the previous one.
    Bitmap? _cache;
    (PixelRect Rect, int Block, Bitmap Source) _cacheKey;

    public override void Render(DrawingContext dc, RenderContext ctx)
    {
        var image = ctx.BaseImage;
        var r = GetBounds();
        int x1 = Math.Clamp((int)r.Left, 0, image.PixelSize.Width), y1 = Math.Clamp((int)r.Top, 0, image.PixelSize.Height);
        int x2 = Math.Clamp((int)Math.Ceiling(r.Right), 0, image.PixelSize.Width), y2 = Math.Clamp((int)Math.Ceiling(r.Bottom), 0, image.PixelSize.Height);
        var area = new PixelRect(x1, y1, x2 - x1, y2 - y1);
        if (area.Width < 1 || area.Height < 1)
            return;

        var key = (area, BlockSize, image);
        if (_cache is null || _cacheKey != key)
        {
            _cache = Images.Pixelate(image, area, Math.Max(1, BlockSize));
            _cacheKey = key;
        }
        dc.DrawImage(_cache, new Rect(area.X, area.Y, area.Width, area.Height));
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
        dc.DrawEllipse(MakeBrush(), new ImmutablePen(Brushes.White, 2), center, Radius, Radius);

        var text = new FormattedText(Number.ToString(CultureInfo.InvariantCulture), CultureInfo.CurrentUICulture,
            FlowDirection.LeftToRight, new Typeface(FontFamily.Default, FontStyle.Normal, FontWeight.Bold),
            Radius * 1.1, Brushes.White);
        dc.DrawText(text, new Point(X - text.Width / 2, Y - text.Height / 2));
    }
}

public sealed class TextAnnotation : Annotation
{
    public double X { get; set; }
    public double Y { get; set; }
    public string Text { get; set; } = "";

    double FontSize => 14 + StrokeWidth * 2.5;

    FormattedText Format() => new(Text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
        new Typeface(FontFamily.Default, FontStyle.Normal, FontWeight.SemiBold), FontSize, MakeBrush());

    public override Rect GetBounds()
    {
        var text = Format();
        return new Rect(X, Y, Math.Max(text.Width, 1), text.Height);
    }

    public override void Offset(double dx, double dy)
    {
        X += dx; Y += dy;
    }

    public override void Render(DrawingContext dc, RenderContext ctx)
    {
        var text = Format();
        var origin = new Point(X, Y);
        // A dark halo keeps text legible on any background.
        if (text.BuildGeometry(origin) is Geometry outline)
            dc.DrawGeometry(null, new ImmutablePen(new ImmutableSolidColorBrush(Color.FromArgb(0xB0, 0, 0, 0)),
                Math.Max(2, FontSize / 8), lineJoin: PenLineJoin.Round), outline);
        dc.DrawText(text, origin);
    }
}

/// <summary>
/// A freehand eraser stroke. It draws nothing itself: the document clips it out of the markup drawn
/// before it, so arrows, shapes and text can be partly rubbed out while the screenshot stays intact.
/// </summary>
public sealed class EraserAnnotation : Annotation
{
    [JsonConverter(typeof(PointListConverter))]
    public List<Point> Points { get; set; } = new();

    Geometry? _area;
    (Rect Full, Geometry Clip)? _clip;

    /// <summary>Brush diameter in image pixels; the shared width setting is scaled up to eraser sizes.</summary>
    [JsonIgnore]
    public double Diameter => StrokeWidth * 4;

    public void AddPoint(Point p)
    {
        Points.Add(p);
        _area = null;
        _clip = null;
    }

    /// <summary>The area the stroke covers.</summary>
    public Geometry GetArea()
    {
        if (_area is not null)
            return _area;
        if (Points.Count == 1)
            return _area = new EllipseGeometry(new Rect(Points[0].X - Diameter / 2, Points[0].Y - Diameter / 2, Diameter, Diameter));

        var path = new StreamGeometry();
        using (var g = path.Open())
        {
            g.BeginFigure(Points[0], isFilled: false);
            foreach (var p in Points.Skip(1))
                g.LineTo(p);
            g.EndFigure(isClosed: false);
        }
        var pen = new ImmutablePen(Brushes.Black, Diameter, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
        return _area = path.GetWidenedGeometry(pen);
    }

    /// <summary>Everything in <paramref name="full"/> except the stroke: the clip applied to earlier markup.</summary>
    public Geometry GetClip(Rect full)
    {
        if (_clip is { } cached && cached.Full == full)
            return cached.Clip;
        var clip = new CombinedGeometry(GeometryCombineMode.Exclude, new RectangleGeometry(full), GetArea());
        _clip = (full, clip);
        return clip;
    }

    public override Rect GetBounds()
    {
        if (Points.Count == 0)
            return default;
        var bounds = new Rect(Points[0], Points[0]);
        foreach (var p in Points)
            bounds = bounds.Union(new Rect(p, p));
        return bounds.Inflate(Diameter / 2);
    }

    public override void Offset(double dx, double dy)
    {
        for (int i = 0; i < Points.Count; i++)
            Points[i] = new Point(Points[i].X + dx, Points[i].Y + dy);
        _area = null;
        _clip = null;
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

/// <summary>
/// Writes eraser points as <c>{"x":…,"y":…}</c>, the shape the Windows app's points have, so .snaplain
/// files open on both systems.
/// </summary>
public sealed class PointListConverter : JsonConverter<List<Point>>
{
    public override List<Point> Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        var points = new List<Point>();
        if (reader.TokenType != JsonTokenType.StartArray)
            throw new JsonException("Expected an array of points.");
        while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
        {
            using var point = JsonDocument.ParseValue(ref reader);
            double x = 0, y = 0;
            foreach (var property in point.RootElement.EnumerateObject())
            {
                if (property.NameEquals("x") || property.NameEquals("X"))
                    x = property.Value.GetDouble();
                else if (property.NameEquals("y") || property.NameEquals("Y"))
                    y = property.Value.GetDouble();
            }
            points.Add(new Point(x, y));
        }
        return points;
    }

    public override void Write(Utf8JsonWriter writer, List<Point> value, JsonSerializerOptions options)
    {
        writer.WriteStartArray();
        foreach (var p in value)
        {
            writer.WriteStartObject();
            writer.WriteNumber("x", p.X);
            writer.WriteNumber("y", p.Y);
            writer.WriteEndObject();
        }
        writer.WriteEndArray();
    }
}
