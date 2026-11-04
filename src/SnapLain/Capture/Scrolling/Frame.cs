using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace SnapLain.Capture.Scrolling;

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

    public static Frame FromBitmap(BitmapSource source)
    {
        var bgra = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
        int stride = bgra.PixelWidth * 4;
        var pixels = new byte[stride * bgra.PixelHeight];
        bgra.CopyPixels(pixels, stride, 0);
        return new Frame(bgra.PixelWidth, bgra.PixelHeight, pixels);
    }

    public BitmapSource ToBitmap()
    {
        var bitmap = BitmapSource.Create(Width, Height, 96, 96, PixelFormats.Bgra32, null, Bgra, Stride);
        bitmap.Freeze();
        return bitmap;
    }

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
