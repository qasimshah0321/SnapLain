using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using SnapLain.IO;

namespace SnapLain.Editor.Model;

public sealed record DocumentState(Bitmap BaseImage, List<Annotation> Annotations, int NextStep);

/// <summary>A capture: the base raster plus vector annotations drawn over it, in pixel coordinates.</summary>
public sealed class SnapDocument
{
    /// <param name="baseImage">A 96-dpi bitmap, as <see cref="Images.Load"/> returns.</param>
    public SnapDocument(Bitmap baseImage)
    {
        BaseImage = baseImage;
    }

    public Bitmap BaseImage { get; private set; }
    public List<Annotation> Annotations { get; } = new();
    public int NextStep { get; set; } = 1;

    public int PixelWidth => BaseImage.PixelSize.Width;
    public int PixelHeight => BaseImage.PixelSize.Height;

    /// <param name="pendingEraser">An eraser stroke still being drawn, previewed as if it were the last annotation.</param>
    public void Render(DrawingContext dc, EraserAnnotation? pendingEraser = null)
    {
        var full = new Rect(0, 0, PixelWidth, PixelHeight);
        dc.DrawImage(BaseImage, full);
        var ctx = new RenderContext(BaseImage);
        var layers = (pendingEraser is null ? Annotations : Annotations.Append(pendingEraser)).ToList();

        // Each eraser clips everything drawn before it, so markup is drawn inside the clips of the erasers after it.
        for (int i = 0; i < layers.Count; i++)
        {
            if (layers[i] is EraserAnnotation)
                continue;
            var clips = new Stack<DrawingContext.PushedState>();
            for (int j = i + 1; j < layers.Count; j++)
                if (layers[j] is EraserAnnotation eraser)
                    clips.Push(dc.PushGeometryClip(eraser.GetClip(full)));
            layers[i].Render(dc, ctx);
            while (clips.Count > 0)
                clips.Pop().Dispose();
        }
    }

    /// <summary>Annotations the user sees as objects (eraser strokes excluded).</summary>
    public int ObjectCount => Annotations.Count(a => a is not EraserAnnotation);

    /// <summary>Renders the base image and every annotation into one bitmap at 1:1 pixels.</summary>
    public Bitmap Flatten()
    {
        var bitmap = new RenderTargetBitmap(new PixelSize(PixelWidth, PixelHeight), new Vector(96, 96));
        using (var dc = bitmap.CreateDrawingContext())
            Render(dc);
        return bitmap;
    }

    public void Crop(PixelRect area)
    {
        BaseImage = Images.Crop(BaseImage, area);
        foreach (var annotation in Annotations)
            annotation.Offset(-area.X, -area.Y);
    }

    public DocumentState Snapshot() => new(BaseImage, Annotations.Select(a => a.Clone()).ToList(), NextStep);

    public void Restore(DocumentState state)
    {
        BaseImage = state.BaseImage;
        Annotations.Clear();
        Annotations.AddRange(state.Annotations.Select(a => a.Clone()));
        NextStep = state.NextStep;
    }
}
