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

    protected override Size MeasureOverride(Size availableSize)
    {
        var text = Format(PixelsPerDip);
        return new Size(text.MaxTextWidth + Pad * 2, text.Height + PadY * 2);
    }

    protected override void OnRender(DrawingContext dc)
    {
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

    /// <summary>Where the element goes so the overlay's centre is at its centre.</summary>
    public Point TopLeft => new(Overlay.CenterX - DesiredSize.Width / 2, Overlay.CenterY - DesiredSize.Height / 2);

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
