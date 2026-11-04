using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using SkiaSharp;

namespace SnapLain.IO;

/// <summary>Bitmap helpers. SnapLain works in image pixels, so every bitmap it edits is kept at 96 dpi (1 DIP = 1 pixel).</summary>
public static class Images
{
    static readonly Vector Dpi96 = new(96, 96);

    /// <summary>
    /// Decodes an image into memory (the stream can be closed afterwards) at 96 dpi. macOS screenshots record
    /// 144 dpi; Avalonia 11 ignores that and decodes at 96, and the check keeps SnapLain in pixels if a decoder ever honours it.
    /// </summary>
    public static Bitmap Load(Stream stream)
    {
        var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        buffer.Position = 0;
        var decoded = new Bitmap(buffer);
        return decoded.Dpi == Dpi96 ? decoded : Crop(decoded, new PixelRect(decoded.PixelSize));
    }

    /// <summary>A copy of <paramref name="area"/> (in pixels) at 96 dpi.</summary>
    public static Bitmap Crop(Bitmap source, PixelRect area)
    {
        var (pixels, format) = ReadPixels(source, area);
        return FromPixels(pixels, area.Width, area.Height, format, source.AlphaFormat ?? AlphaFormat.Premul);
    }

    /// <summary>
    /// <paramref name="area"/> of <paramref name="source"/> in blocks of <paramref name="block"/> pixels, each
    /// filled with its average colour. Built from the pixels so the edges stay hard whatever the renderer's
    /// scaling mode.
    /// </summary>
    public static Bitmap Pixelate(Bitmap source, PixelRect area, int block)
    {
        var (pixels, format) = ReadPixels(source, area);
        int bytesPerPixel = format.BitsPerPixel / 8, stride = area.Width * bytesPerPixel;
        Span<long> sum = stackalloc long[bytesPerPixel];
        for (int by = 0; by < area.Height; by += block)
        for (int bx = 0; bx < area.Width; bx += block)
        {
            int w = Math.Min(block, area.Width - bx), h = Math.Min(block, area.Height - by);
            sum.Clear();
            for (int y = by; y < by + h; y++)
                for (int x = bx; x < bx + w; x++)
                    for (int c = 0; c < bytesPerPixel; c++)
                        sum[c] += pixels[y * stride + x * bytesPerPixel + c];
            int count = w * h;
            for (int y = by; y < by + h; y++)
                for (int x = bx; x < bx + w; x++)
                    for (int c = 0; c < bytesPerPixel; c++)
                        pixels[y * stride + x * bytesPerPixel + c] = (byte)(sum[c] / count);
        }
        return FromPixels(pixels, area.Width, area.Height, format, source.AlphaFormat ?? AlphaFormat.Premul);
    }

    /// <summary>The pixels of <paramref name="area"/>, tightly packed, in the bitmap's own format.</summary>
    static (byte[] Pixels, PixelFormat Format) ReadPixels(Bitmap source, PixelRect area)
    {
        var format = source.Format ?? PixelFormat.Bgra8888;
        int bytesPerPixel = format.BitsPerPixel / 8;
        int fullStride = source.PixelSize.Width * bytesPerPixel;
        var full = new byte[fullStride * source.PixelSize.Height];
        var handle = GCHandle.Alloc(full, GCHandleType.Pinned);
        try
        {
            source.CopyPixels(new PixelRect(source.PixelSize), handle.AddrOfPinnedObject(), full.Length, fullStride);
        }
        finally
        {
            handle.Free();
        }

        int stride = area.Width * bytesPerPixel;
        var pixels = new byte[stride * area.Height];
        for (int y = 0; y < area.Height; y++)
            Buffer.BlockCopy(full, (area.Y + y) * fullStride + area.X * bytesPerPixel, pixels, y * stride, stride);
        return (pixels, format);
    }

    public static Bitmap FromPixels(byte[] pixels, int width, int height, PixelFormat format, AlphaFormat alpha)
    {
        var handle = GCHandle.Alloc(pixels, GCHandleType.Pinned);
        try
        {
            return new Bitmap(format, alpha, handle.AddrOfPinnedObject(), new PixelSize(width, height), Dpi96, width * (format.BitsPerPixel / 8));
        }
        finally
        {
            handle.Free();
        }
    }

    public static byte[] ToPng(Bitmap image)
    {
        var png = new MemoryStream();
        image.Save(png);
        return png.ToArray();
    }

    /// <summary>Writes PNG, or JPEG for .jpg/.jpeg (on white, since JPEG has no transparency).</summary>
    public static void Save(Bitmap image, string path)
    {
        string extension = Path.GetExtension(path).ToLowerInvariant();
        if (extension is not (".jpg" or ".jpeg"))
        {
            File.WriteAllBytes(path, ToPng(image));
            return;
        }
        using var decoded = SKBitmap.Decode(ToPng(image));
        using var surface = SKSurface.Create(new SKImageInfo(decoded.Width, decoded.Height));
        surface.Canvas.Clear(SKColors.White);
        surface.Canvas.DrawBitmap(decoded, 0, 0);
        using var snapshot = surface.Snapshot();
        using var jpeg = snapshot.Encode(SKEncodedImageFormat.Jpeg, 92);
        using var file = File.Create(path);
        jpeg.SaveTo(file);
    }

    /// <summary>Width and height from a PNG header, without decoding the image; null for other files.</summary>
    public static (int Width, int Height)? PngSize(string path)
    {
        Span<byte> header = stackalloc byte[24];
        using var file = File.OpenRead(path);
        if (file.Read(header) < 24 || header[1] != 'P' || header[2] != 'N' || header[3] != 'G')
            return null;
        return (System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(header[16..]),
                System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(header[20..]));
    }
}
