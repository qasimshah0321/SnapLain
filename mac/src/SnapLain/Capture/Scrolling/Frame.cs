using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using SnapLain.IO;

namespace SnapLain.Capture.Scrolling;

// Scrolling capture is not wired up on macOS yet (it needs a region picker and synthetic scroll events);
// Frame and Stitcher are carried over unchanged in behaviour for it.

/// <summary>A captured frame as top-down 32-bit BGRA pixels, with a lazily built luminance plane.</summary>
public sealed class Frame
{
    byte[]? _gray;

    public Frame(int width, int height, byte[] bgra)
    {
        Width = width;
        Height = height;
        Bgra = bgra;
    }

    public int Width { get; }
    public int Height { get; }
    public byte[] Bgra { get; }
    public int Stride => Width * 4;

    /// <summary>One byte of luminance per pixel; all frame matching runs on this plane.</summary>
    public byte[] Gray => _gray ??= BuildGray();

    public static Frame FromBitmap(Bitmap source)
    {
        // Redraw into a BGRA target so the pixel layout is known whatever format the source decoded to.
        var size = source.PixelSize;
        using var bgra = new RenderTargetBitmap(size, new Vector(96, 96));
        using (var dc = bgra.CreateDrawingContext())
            dc.DrawImage(source, new Rect(0, 0, size.Width, size.Height));
        int stride = size.Width * 4;
        var pixels = new byte[stride * size.Height];
        var handle = GCHandle.Alloc(pixels, GCHandleType.Pinned);
        try
        {
            bgra.CopyPixels(new PixelRect(size), handle.AddrOfPinnedObject(), pixels.Length, stride);
        }
        finally
        {
            handle.Free();
        }
        return new Frame(size.Width, size.Height, pixels);
    }

    public Bitmap ToBitmap() => Images.FromPixels(Bgra, Width, Height, PixelFormat.Bgra8888, AlphaFormat.Premul);

    public bool PixelsEqual(Frame other) =>
        Width == other.Width && Height == other.Height && Bgra.AsSpan().SequenceEqual(other.Bgra);

    byte[] BuildGray()
    {
        var gray = new byte[Width * Height];
        for (int i = 0, p = 0; i < gray.Length; i++, p += 4)
            gray[i] = (byte)((Bgra[p] * 29 + Bgra[p + 1] * 150 + Bgra[p + 2] * 77) >> 8);
        return gray;
    }
}
