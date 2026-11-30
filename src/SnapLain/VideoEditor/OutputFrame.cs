namespace SnapLain.VideoEditor;

/// <summary>An area of the video in video pixels, from its top-left corner.</summary>
public sealed record CropArea(int X, int Y, int Width, int Height);

/// <summary>
/// How an exported video is framed: the part of the picture kept (<see cref="Crop"/>, null for all of it) and the
/// height it's written at (<see cref="Height"/>, null to keep the size; a video is never made bigger).
/// Text, shapes and zooms are applied to the full picture first, so they stay where they were put.
/// </summary>
public sealed record OutputFrame(CropArea? Crop = null, int? Height = null)
{
    /// <summary>The export heights offered, largest first.</summary>
    public static readonly int[] Heights = { 1080, 720, 480 };

    /// <summary>The crop and size for a <paramref name="width"/> × <paramref name="height"/> video.</summary>
    /// <param name="even">Round sizes down to even numbers, as H.264 needs.</param>
    public static FrameLayout Resolve(OutputFrame? frame, int width, int height, bool even = true)
    {
        int x = 0, y = 0, w = width, h = height;
        if (frame?.Crop is { } crop)
        {
            x = Math.Clamp(crop.X, 0, width - 2);
            y = Math.Clamp(crop.Y, 0, height - 2);
            w = Math.Clamp(crop.Width, 2, width - x);
            h = Math.Clamp(crop.Height, 2, height - y);
        }
        if (even)
        {
            w &= ~1;
            h &= ~1;
        }
        int outW = w, outH = h;
        if (frame?.Height is int target && target < h)
        {
            outH = target;
            outW = Math.Max(2, (int)Math.Round((double)w * target / h));
            if (even)
                outW &= ~1;
        }
        return new FrameLayout(x, y, w, h, outW, outH);
    }

    /// <summary>
    /// Writes the layout's area of the bottom-up BGRX <paramref name="frame"/> into <paramref name="output"/> (also
    /// bottom-up), each output pixel the average of the source pixels it covers.
    /// </summary>
    public static unsafe void Shape(uint* frame, int width, int height, uint* output, int outW, int outH,
        (int From, int To)[] xs, (int From, int To)[] ys)
    {
        for (int oy = 0; oy < outH; oy++)
        {
            var (y0, y1) = ys[oy];
            uint* target = output + (long)(outH - 1 - oy) * outW;
            if (y1 - y0 == 1 && xs[^1].To - xs[0].From == outW)
            {
                // Same size, only cropped: a straight copy of the row.
                uint* source = frame + (long)(height - 1 - y0) * width + xs[0].From;
                Buffer.MemoryCopy(source, target, outW * 4L, outW * 4L);
                continue;
            }
            for (int ox = 0; ox < outW; ox++)
            {
                var (x0, x1) = xs[ox];
                uint r = 0, g = 0, b = 0, n = 0;
                for (int y = y0; y < y1; y++)
                {
                    uint* row = frame + (long)(height - 1 - y) * width;
                    for (int x = x0; x < x1; x++)
                    {
                        uint p = row[x];
                        r += p >> 16 & 0xFF;
                        g += p >> 8 & 0xFF;
                        b += p & 0xFF;
                        n++;
                    }
                }
                target[ox] = 0xFF000000u | (r / n) << 16 | (g / n) << 8 | (b / n);
            }
        }
    }
}

/// <summary>
/// A resolved <see cref="OutputFrame"/>: the source area (<see cref="X"/>, <see cref="Y"/>, <see cref="SourceWidth"/>,
/// <see cref="SourceHeight"/>, top-down) and the size written (<see cref="Width"/> × <see cref="Height"/>).
/// </summary>
public readonly record struct FrameLayout(int X, int Y, int SourceWidth, int SourceHeight, int Width, int Height)
{
    /// <summary>Whether it's the whole <paramref name="width"/> × <paramref name="height"/> picture at its own size.</summary>
    public bool IsWhole(int width, int height) => X == 0 && Y == 0 && Width == width && Height == height && SourceWidth == width && SourceHeight == height;

    /// <summary>The same area, made smaller if need be to at most <paramref name="maxWidth"/> wide.</summary>
    public FrameLayout FitWidth(int maxWidth) => Width <= maxWidth ? this
        : this with { Width = maxWidth, Height = Math.Max(1, (int)Math.Round((double)Height * maxWidth / Width)) };

    /// <summary>For each output column and row, the range of source columns or rows (top-down) it averages.</summary>
    public ((int From, int To)[] Xs, (int From, int To)[] Ys) Spans() => (Spans(X, SourceWidth, Width), Spans(Y, SourceHeight, Height));

    static (int From, int To)[] Spans(int offset, int source, int output)
    {
        var spans = new (int, int)[output];
        for (int i = 0; i < output; i++)
        {
            int from = (int)((long)i * source / output), to = (int)((long)(i + 1) * source / output);
            spans[i] = (offset + from, offset + Math.Max(from + 1, to));
        }
        return spans;
    }
}
