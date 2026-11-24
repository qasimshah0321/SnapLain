using System.Runtime.InteropServices.WindowsRuntime;
using System.Text;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;

namespace SnapLain.Capture;

/// <summary>
/// Reads the text in a picture with the OCR engine built into Windows. It runs on the PC, offline, in the
/// languages installed in Windows Settings › Time &amp; language (each language's optional OCR feature).
/// </summary>
public static class TextRecognition
{
    /// <summary>Pictures at most this tall (a line or a few) are a small selection, read at several sizes.</summary>
    const int SmallHeight = 100;

    /// <summary>
    /// The sizes a small selection is read at. The engine misreads or misses small text at one size and reads it
    /// at another, never at the same size for every picture, so the reading most sizes agree on is kept.
    /// </summary>
    static readonly double[] SmallScales = [2, 3, 4, 6, 8, 10];

    /// <summary>Thrown when Windows has no OCR language to read with.</summary>
    public sealed class NoLanguageException : Exception
    {
        public NoLanguageException() : base(
            "Windows has no text-recognition language installed. Add one in Windows Settings › Time & language › Language & region " +
            "(choose a language › Language options › Optical character recognition).")
        { }
    }

    /// <summary>
    /// The text in <paramref name="image"/>, one line per line read, top to bottom; empty if there is none.
    /// Tall pictures (scrolling captures) are read in strips cut between lines of text.
    /// </summary>
    public static async Task<string> RecognizeAsync(BitmapSource image)
    {
        var engine = OcrEngine.TryCreateFromUserProfileLanguages()
            ?? OcrEngine.TryCreateFromLanguage(new Windows.Globalization.Language("en-US"))
            ?? throw new NoLanguageException();

        var pixels = ToBgra(image, out int width, out int height);
        int max = (int)OcrEngine.MaxImageDimension;

        if (height <= SmallHeight && width * 2 <= max)
            return await RecognizeSmallAsync(engine, image, max);

        // Screen text is small, and reads much better enlarged (the picture is read in strips, so its height doesn't
        // matter); very wide pictures are shrunk to what the engine takes.
        double scale = width * 2 <= max ? 2 : width > max ? (double)max / width : 1;
        int stripHeight = Math.Max(64, (int)(max / scale));

        var text = new StringBuilder();
        for (int top = 0; top < height;)
        {
            int bottom = top + stripHeight >= height ? height : QuietRowNear(pixels, width, top + stripHeight, top + stripHeight / 2);
            using var strip = MakeBitmap(image, top, bottom - top, scale);
            var result = await engine.RecognizeAsync(strip);
            foreach (var line in result.Lines)
                text.AppendLine(line.Text);
            top = bottom;
        }
        return text.ToString().TrimEnd();
    }

    /// <summary>
    /// Reads a small selection (a word, a label, a line or two) at each of <see cref="SmallScales"/> and keeps the
    /// reading most of them agree on, the longer one on a tie. Each pass takes milliseconds at this size.
    /// </summary>
    static async Task<string> RecognizeSmallAsync(OcrEngine engine, BitmapSource image, int max)
    {
        var readings = new List<string>();
        foreach (double scale in SmallScales.Where(s => image.PixelWidth * s <= max && image.PixelHeight * s <= max))
        {
            using var bitmap = MakeBitmap(image, 0, image.PixelHeight, scale);
            var result = await engine.RecognizeAsync(bitmap);
            string text = string.Join(Environment.NewLine, result.Lines.Select(l => l.Text)).Trim();
            if (text.Length > 0)
                readings.Add(text);
        }
        return readings.GroupBy(t => t)
            .OrderByDescending(g => g.Count()).ThenByDescending(g => g.Key.Length)
            .Select(g => g.Key).FirstOrDefault() ?? "";
    }

    static byte[] ToBgra(BitmapSource image, out int width, out int height)
    {
        var bgra = new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0);
        width = bgra.PixelWidth;
        height = bgra.PixelHeight;
        var pixels = new byte[width * height * 4];
        bgra.CopyPixels(pixels, width * 4, 0);
        return pixels;
    }

    /// <summary>
    /// A row at or above <paramref name="y"/> (but not above <paramref name="lowest"/>) whose pixels are all nearly the
    /// same colour, so a strip ends between lines of text rather than through one.
    /// </summary>
    static int QuietRowNear(byte[] pixels, int width, int y, int lowest)
    {
        int best = y, bestSpread = int.MaxValue;
        for (int row = y; row > lowest; row--)
        {
            int spread = RowSpread(pixels, width, row);
            if (spread < 12)
                return row;
            if (spread < bestSpread)
                (best, bestSpread) = (row, spread);
        }
        return best;
    }

    static int RowSpread(byte[] pixels, int width, int row)
    {
        int min = 255 * 3, max = 0, start = row * width * 4;
        for (int x = 0; x < width; x += 2)
        {
            int i = start + x * 4, sum = pixels[i] + pixels[i + 1] + pixels[i + 2];
            min = Math.Min(min, sum);
            max = Math.Max(max, sum);
        }
        return max - min;
    }

    static SoftwareBitmap MakeBitmap(BitmapSource image, int top, int height, double scale)
    {
        BitmapSource part = new CroppedBitmap(image, new System.Windows.Int32Rect(0, top, image.PixelWidth, height));
        if (scale != 1)
            part = new TransformedBitmap(part, new ScaleTransform(scale, scale));
        var bgra = new FormatConvertedBitmap(part, PixelFormats.Bgra32, null, 0);
        int w = bgra.PixelWidth, h = bgra.PixelHeight;
        var pixels = new byte[w * h * 4];
        bgra.CopyPixels(pixels, w * 4, 0);
        return SoftwareBitmap.CreateCopyFromBuffer(pixels.AsBuffer(), BitmapPixelFormat.Bgra8, w, h, BitmapAlphaMode.Premultiplied);
    }
}
