using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Pixora.Editor.Model;

public sealed record DocumentState(BitmapSource BaseImage, List<Annotation> Annotations, int NextStep);

/// <summary>A capture: the base raster plus vector annotations drawn over it, in pixel coordinates.</summary>
public sealed class SnapDocument
{
    public SnapDocument(BitmapSource baseImage)
    {
        BaseImage = Normalize(baseImage);
    }

    public BitmapSource BaseImage { get; private set; }
    public List<Annotation> Annotations { get; } = new();
    public int NextStep { get; set; } = 1;

    public int PixelWidth => BaseImage.PixelWidth;
    public int PixelHeight => BaseImage.PixelHeight;

    /// <param name="pendingEraser">An eraser stroke still being drawn, previewed as if it were the last annotation.</param>
    public void Render(DrawingContext dc, double pixelsPerDip, EraserAnnotation? pendingEraser = null)
    {
        var full = new Rect(0, 0, PixelWidth, PixelHeight);
        dc.DrawImage(BaseImage, full);
        var ctx = new RenderContext(BaseImage, pixelsPerDip);
        var layers = pendingEraser is null ? Annotations : Annotations.Append(pendingEraser);
        if (!layers.OfType<EraserAnnotation>().Any())
        {
            foreach (var annotation in layers)
                annotation.Render(dc, ctx);
            return;
        }

        // Each eraser clips everything drawn before it, so the markup is built up group by group.
        var markup = new DrawingGroup();
        var g = markup.Open();
        foreach (var annotation in layers)
        {
            if (annotation is not EraserAnnotation eraser)
            {
                annotation.Render(g, ctx);
                continue;
            }
            g.Close();
            var clipped = new DrawingGroup
            {
                ClipGeometry = Geometry.Combine(new RectangleGeometry(full), eraser.GetArea(), GeometryCombineMode.Exclude, null),
            };
            clipped.Children.Add(markup);
            markup = new DrawingGroup();
            markup.Children.Add(clipped);
            g = markup.Append();
        }
        g.Close();
        dc.DrawDrawing(markup);
    }

    /// <summary>Annotations the user sees as objects (eraser strokes excluded).</summary>
    public int ObjectCount => Annotations.Count(a => a is not EraserAnnotation);

    /// <summary>Renders the base image and every annotation into one bitmap at 1:1 pixels.</summary>
    public BitmapSource Flatten()
    {
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
            Render(dc, 1.0);
        var bitmap = new RenderTargetBitmap(PixelWidth, PixelHeight, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        bitmap.Freeze();
        return bitmap;
    }

    public void Crop(Int32Rect area)
    {
        var cropped = new CroppedBitmap(BaseImage, area);
        cropped.Freeze();
        BaseImage = cropped;
        foreach (var annotation in Annotations)
            annotation.Offset(-area.X, -area.Y);
    }

    /// <summary>
    /// Turns or mirrors the picture. The markup is merged into it first, so everything stays where it was drawn
    /// relative to the picture (text and arrows can't be turned on their own); undo brings the separate markup back.
    /// </summary>
    public void Transform(System.Windows.Media.Transform transform)
    {
        var turned = new TransformedBitmap(Flatten(), transform);
        turned.Freeze();
        ReplaceWithFlat(turned);
    }

    /// <summary>Scales the picture to <paramref name="width"/> × <paramref name="height"/> pixels, markup merged in.</summary>
    public void Resize(int width, int height)
    {
        var flat = Flatten();
        var visual = new DrawingVisual();
        RenderOptions.SetBitmapScalingMode(visual, BitmapScalingMode.HighQuality);
        using (var dc = visual.RenderOpen())
            dc.DrawImage(flat, new Rect(0, 0, width, height));
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        bitmap.Freeze();
        ReplaceWithFlat(bitmap);
    }

    void ReplaceWithFlat(BitmapSource image)
    {
        BaseImage = Normalize(image);
        Annotations.Clear();
    }

    public DocumentState Snapshot() => new(BaseImage, Annotations.Select(a => a.Clone()).ToList(), NextStep);

    public void Restore(DocumentState state)
    {
        BaseImage = state.BaseImage;
        Annotations.Clear();
        Annotations.AddRange(state.Annotations.Select(a => a.Clone()));
        NextStep = state.NextStep;
    }

    static BitmapSource Normalize(BitmapSource source)
    {
        // Indexed/greyscale formats (GIF, some TIFFs) don't composite well; work in BGRA.
        if (source.Format == PixelFormats.Bgra32 || source.Format == PixelFormats.Bgr32 || source.Format == PixelFormats.Pbgra32)
            return source;
        var converted = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
        converted.Freeze();
        return converted;
    }
}
