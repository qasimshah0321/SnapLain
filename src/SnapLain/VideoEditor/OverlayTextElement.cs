using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace SnapLain.VideoEditor;

/// <summary>
/// Draws one <see cref="TextOverlay"/>. The editor shows it over the playing video and the export renders the
/// very same element into the frames, so the result looks exactly like the preview.
/// </summary>
public sealed class OverlayTextElement : FrameworkElement
{
    public OverlayTextElement(TextOverlay overlay)
    {
        Overlay = overlay;
        Refresh();
    }

    public TextOverlay Overlay { get; }

    /// <summary>Call after changing the overlay's text or style.</summary>
    public void Refresh()
    {
        InvalidateMeasure();
        InvalidateVisual();
    }

    double Pad => Overlay.Box ? Overlay.FontSize * 0.35 : Overlay.FontSize * 0.12;
    double PadY => Overlay.Box ? Overlay.FontSize * 0.18 : Overlay.FontSize * 0.12;

    FormattedText Format(double pixelsPerDip)
    {
        var color = ParseColor(Overlay.Color);
        var text = new FormattedText(Overlay.Text.Length > 0 ? Overlay.Text : " ", CultureInfo.CurrentUICulture,
            FlowDirection.LeftToRight,
            new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, Overlay.Bold ? FontWeights.Bold : FontWeights.Normal, FontStretches.Normal),
            Math.Max(1, Overlay.FontSize), new SolidColorBrush(color), pixelsPerDip);
        // Lines are centred on each other, like captions.
        text.MaxTextWidth = Math.Ceiling(text.WidthIncludingTrailingWhitespace) + 1;
        text.TextAlignment = TextAlignment.Center;
        return text;
    }

    double PixelsPerDip => PresentationSource.FromVisual(this) is null ? 1.0 : VisualTreeHelper.GetDpi(this).PixelsPerDip;

    /// <summary>In the editor: a blur shows a dashed edge (the blur itself is drawn by <see cref="BlurPreview"/>).</summary>
    public bool InEditor { get; init; }

    /// <summary>Room around a shape's points for its line, arrowhead and shadow.</summary>
    double ShapePad => Overlay.Kind is OverlayKind.Arrow ? Math.Max(16, Overlay.Thickness * 3.4) : Overlay.Thickness + 4;

    protected override Size MeasureOverride(Size availableSize)
    {
        if (Overlay.IsShape)
        {
            var bounds = Overlay.Bounds;
            return new Size(bounds.Width + ShapePad * 2, bounds.Height + ShapePad * 2);
        }
        var text = Format(PixelsPerDip);
        return new Size(text.MaxTextWidth + Pad * 2, text.Height + PadY * 2);
    }

    void RenderShape(DrawingContext dc)
    {
        var bounds = Overlay.Bounds;
        var offset = new Vector(ShapePad - bounds.X, ShapePad - bounds.Y);
        Point P1 = new Point(Overlay.X1, Overlay.Y1) + offset, P2 = new Point(Overlay.X2, Overlay.Y2) + offset;
        var box = new Rect(P1, P2);
        var color = ParseColor(Overlay.Color);
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        var shadow = new SolidColorBrush(Color.FromArgb(0x60, 0, 0, 0));
        shadow.Freeze();
        double t = Math.Max(1, Overlay.Thickness);
        switch (Overlay.Kind)
        {
            case OverlayKind.Arrow:
            {
                var along = P2 - P1;
                double length = along.Length;
                if (length < 1)
                    return;
                along /= length;
                var across = new Vector(-along.Y, along.X);
                double head = Math.Min(Math.Max(14, t * 3.2), length * 0.6), halfWidth = head * 0.55;
                var baseCenter = P2 - along * head;
                var arrow = new StreamGeometry();
                using (var g = arrow.Open())
                {
                    // The shaft stops inside the head so its square end doesn't poke out of the point.
                    g.BeginFigure(P1 + across * t / 2, true, true);
                    g.LineTo(baseCenter + along * (head * 0.3) + across * t / 2, false, false);
                    g.LineTo(baseCenter + across * halfWidth, false, false);
                    g.LineTo(P2, false, false);
                    g.LineTo(baseCenter - across * halfWidth, false, false);
                    g.LineTo(baseCenter + along * (head * 0.3) - across * t / 2, false, false);
                    g.LineTo(P1 - across * t / 2, false, false);
                }
                arrow.Freeze();
                dc.PushTransform(new TranslateTransform(1.5, 2));
                dc.DrawGeometry(shadow, null, arrow);
                dc.Pop();
                dc.DrawGeometry(brush, null, arrow);
                break;
            }
            case OverlayKind.Box:
            {
                var shadowPen = new Pen(shadow, t) { LineJoin = PenLineJoin.Round };
                var pen = new Pen(brush, t) { LineJoin = PenLineJoin.Round };
                double radius = Math.Min(t * 1.5, Math.Min(box.Width, box.Height) / 4);
                dc.DrawRoundedRectangle(null, shadowPen, Rect.Offset(box, 1.5, 2), radius, radius);
                dc.DrawRoundedRectangle(null, pen, box, radius, radius);
                break;
            }
            case OverlayKind.Highlight:
            {
                var fill = new SolidColorBrush(Color.FromArgb(0x5C, color.R, color.G, color.B));
                fill.Freeze();
                dc.DrawRoundedRectangle(fill, null, box, 3, 3);
                break;
            }
            case OverlayKind.Blur:
                // Takes clicks; in the editor its edge shows where the blur is.
                dc.DrawRectangle(Brushes.Transparent, InEditor ? new Pen(new SolidColorBrush(Color.FromArgb(0x90, 0xFF, 0xFF, 0xFF)), 1.5)
                    { DashStyle = new DashStyle(new double[] { 4, 3 }, 0) } : null, box);
                break;
        }
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (Overlay.IsShape)
        {
            RenderShape(dc);
            return;
        }
        var text = Format(PixelsPerDip);
        var origin = new Point(Pad, PadY);
        if (Overlay.Box)
        {
            var box = new SolidColorBrush(Color.FromArgb(0xA6, 0x10, 0x10, 0x16));
            box.Freeze();
            double radius = Overlay.FontSize * 0.25;
            dc.DrawRoundedRectangle(box, null, new Rect(RenderSize), radius, radius);
        }
        else
        {
            // An outline in the opposite tone keeps text readable on any picture.
            var color = ParseColor(Overlay.Color);
            bool dark = 0.299 * color.R + 0.587 * color.G + 0.114 * color.B < 110;
            var halo = new Pen(new SolidColorBrush(dark ? Color.FromArgb(0xD0, 255, 255, 255) : Color.FromArgb(0xC0, 0, 0, 0)),
                Math.Max(2, Overlay.FontSize / 7)) { LineJoin = PenLineJoin.Round };
            halo.Freeze();
            dc.DrawGeometry(null, halo, text.BuildGeometry(origin));
        }
        dc.DrawText(text, origin);
    }

    /// <summary>Where the element goes: text so the overlay's centre is at its centre, a shape so its points land in place.</summary>
    public Point TopLeft => Overlay.IsShape
        ? new(Overlay.Bounds.X - ShapePad, Overlay.Bounds.Y - ShapePad)
        : new(Overlay.CenterX - DesiredSize.Width / 2, Overlay.CenterY - DesiredSize.Height / 2);

    public static Color ParseColor(string value)
    {
        try
        {
            return (Color)ColorConverter.ConvertFromString(value);
        }
        catch (FormatException)
        {
            return Colors.White;
        }
    }

    /// <summary>
    /// Renders the overlay at one video pixel per unit, for the export: premultiplied BGRA, top row first,
    /// with where its top-left corner lands in the video.
    /// </summary>
    public static RenderedText Render(TextOverlay overlay)
    {
        var element = new OverlayTextElement(overlay);
        element.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        element.Arrange(new Rect(element.DesiredSize));
        int width = Math.Max(1, (int)Math.Ceiling(element.DesiredSize.Width));
        int height = Math.Max(1, (int)Math.Ceiling(element.DesiredSize.Height));
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(element);
        var pixels = new byte[width * height * 4];
        bitmap.CopyPixels(pixels, width * 4, 0);
        var at = element.TopLeft;
        return new RenderedText(overlay, (int)Math.Round(at.X), (int)Math.Round(at.Y), width, height, pixels);
    }
}

/// <summary>An overlay drawn into pixels, ready to blend onto frames on another thread.</summary>
public sealed record RenderedText(TextOverlay Overlay, int X, int Y, int Width, int Height, byte[] Pixels);

/// <summary>
/// The editor's view of a blur: the video under the area, blurred live (a <see cref="VisualBrush"/> of the player),
/// so what's hidden can be checked while placing it. The export blurs the frames themselves the same way.
/// </summary>
public sealed class BlurPreview : System.Windows.Controls.Border
{
    readonly System.Windows.Shapes.Rectangle _picture = new();

    public BlurPreview(TextOverlay overlay, Visual player)
    {
        Overlay = overlay;
        ClipToBounds = true;
        IsHitTestVisible = false;
        _picture.Fill = new VisualBrush(player) { ViewboxUnits = BrushMappingMode.Absolute, Stretch = Stretch.Fill };
        Child = new System.Windows.Controls.Canvas { Children = { _picture } };
        Refresh();
    }

    public TextOverlay Overlay { get; }

    /// <summary>Blur radius for an area: strong enough that text under it can't be read.</summary>
    public static double Radius(Rect area) => Math.Clamp(Math.Min(area.Width, area.Height) / 6, 8, 40);

    /// <summary>Call after the area moved or changed size.</summary>
    public void Refresh()
    {
        var area = Overlay.Bounds;
        double radius = Radius(area);
        Width = Math.Max(1, area.Width);
        Height = Math.Max(1, area.Height);
        System.Windows.Controls.Canvas.SetLeft(this, area.X);
        System.Windows.Controls.Canvas.SetTop(this, area.Y);
        // A margin of the picture around the area, so the blur's edges have picture to soften instead of going see-through.
        var around = Rect.Inflate(area, radius * 2, radius * 2);
        ((VisualBrush)_picture.Fill).Viewbox = around;
        _picture.Width = around.Width;
        _picture.Height = around.Height;
        System.Windows.Controls.Canvas.SetLeft(_picture, -radius * 2);
        System.Windows.Controls.Canvas.SetTop(_picture, -radius * 2);
        _picture.Effect = new System.Windows.Media.Effects.BlurEffect { Radius = radius * 1.9, KernelType = System.Windows.Media.Effects.KernelType.Gaussian };
    }
}
