using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

// Usage: dotnet run --project tools/BrandAssets -- <snapit.jpg> <output Assets folder>
//
// From the master logo it writes:
//   emblem.png   the aperture emblem alone, 512 px on clean white (splash; the wordmark is live text)
//   mark.png     the aperture emblem on a white rounded tile, 256 px (in-app brand mark)
//   snaplain.ico   the same tile at 16–256 px (exe, taskbar and title-bar icon)

const int BackgroundSum = 600;  // R+G+B at or above this starts blending toward white
const int WhiteSum = 705;       // at or above this a pixel is background (pure white)
const int ColumnGap = 24;       // empty columns separating the emblem from the wordmark

var source = Whiten(Load(args[0]));
string outDir = args[1];
Directory.CreateDirectory(outDir);

var content = ContentBounds(source, 0, source.PixelWidth);
var emblem = ContentBounds(source, content.X, EmblemRight(source, content));

var emblemImage = Crop(source, Square(Pad(emblem, 0.02, source), source));
SavePng(Scale(emblemImage, 512), Path.Combine(outDir, "emblem.png"));
SavePng(Tile(emblemImage, 256), Path.Combine(outDir, "mark.png"));
SaveIco(new[] { 16, 24, 32, 48, 64, 128, 256 }.Select(size => Tile(emblemImage, size)).ToList(), Path.Combine(outDir, "snaplain.ico"));

Console.WriteLine($"logo content {content}, emblem {emblem}, written to {outDir}");

static BitmapSource Load(string path)
{
    var frame = BitmapFrame.Create(new Uri(Path.GetFullPath(path)), BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.OnLoad);
    return Freeze(new FormatConvertedBitmap(frame, PixelFormats.Bgra32, null, 0));
}

// The master has an off-white, slightly graded background and JPEG noise. Push near-white to pure
// white (blending the transition) so the art sits cleanly on white cards and tiles.
static BitmapSource Whiten(BitmapSource image)
{
    var (pixels, stride) = Pixels(image);
    for (int i = 0; i < pixels.Length; i += 4)
    {
        int sum = pixels[i] + pixels[i + 1] + pixels[i + 2];
        double t = Math.Clamp((sum - BackgroundSum) / (double)(WhiteSum - BackgroundSum), 0, 1);
        for (int c = 0; c < 3; c++)
            pixels[i + c] = (byte)Math.Round(pixels[i + c] + (255 - pixels[i + c]) * t);
    }
    return Freeze(BitmapSource.Create(image.PixelWidth, image.PixelHeight, 96, 96, PixelFormats.Bgra32, null, pixels, stride));
}

static bool IsBackground(byte[] pixels, int p) => pixels[p] + pixels[p + 1] + pixels[p + 2] >= 3 * 254;

static Int32Rect ContentBounds(BitmapSource image, int fromX, int toX)
{
    var (pixels, stride) = Pixels(image);
    int minX = int.MaxValue, minY = int.MaxValue, maxX = -1, maxY = -1;
    for (int y = 0; y < image.PixelHeight; y++)
        for (int x = fromX; x < toX; x++)
        {
            if (IsBackground(pixels, y * stride + x * 4))
                continue;
            minX = Math.Min(minX, x); maxX = Math.Max(maxX, x);
            minY = Math.Min(minY, y); maxY = Math.Max(maxY, y);
        }
    return new Int32Rect(minX, minY, maxX - minX + 1, maxY - minY + 1);
}

/// <summary>First column after the emblem where a run of empty columns begins.</summary>
static int EmblemRight(BitmapSource image, Int32Rect content)
{
    var (pixels, stride) = Pixels(image);
    int empty = 0;
    for (int x = content.X; x < content.X + content.Width; x++)
    {
        bool blank = true;
        for (int y = content.Y; y < content.Y + content.Height && blank; y++)
            blank = IsBackground(pixels, y * stride + x * 4);
        empty = blank ? empty + 1 : 0;
        if (empty >= ColumnGap)
            return x - empty + 1;
    }
    throw new InvalidOperationException("No gap between emblem and wordmark found.");
}

static Int32Rect Pad(Int32Rect r, double fraction, BitmapSource image)
{
    int p = (int)Math.Round(Math.Max(r.Width, r.Height) * fraction);
    int x = Math.Max(0, r.X - p), y = Math.Max(0, r.Y - p);
    return new Int32Rect(x, y, Math.Min(image.PixelWidth, r.X + r.Width + p) - x, Math.Min(image.PixelHeight, r.Y + r.Height + p) - y);
}

static Int32Rect Square(Int32Rect r, BitmapSource image)
{
    int side = Math.Max(r.Width, r.Height);
    int x = Math.Clamp(r.X - (side - r.Width) / 2, 0, image.PixelWidth - side);
    int y = Math.Clamp(r.Y - (side - r.Height) / 2, 0, image.PixelHeight - side);
    return new Int32Rect(x, y, side, side);
}

static BitmapSource Crop(BitmapSource image, Int32Rect r) => Freeze(new CroppedBitmap(image, r));

static BitmapSource Scale(BitmapSource image, int size)
{
    var visual = new DrawingVisual();
    RenderOptions.SetBitmapScalingMode(visual, BitmapScalingMode.Fant);
    using (var dc = visual.RenderOpen())
        dc.DrawImage(image, new Rect(0, 0, size, size));
    var bitmap = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
    bitmap.Render(visual);
    return Freeze(bitmap);
}

/// <summary>The emblem centred on a white rounded square, rendered directly at the target size.</summary>
static BitmapSource Tile(BitmapSource emblem, int size)
{
    var visual = new DrawingVisual();
    RenderOptions.SetBitmapScalingMode(visual, BitmapScalingMode.Fant);
    using (var dc = visual.RenderOpen())
    {
        double radius = size * 0.22;
        dc.DrawRoundedRectangle(Brushes.White, null, new Rect(0, 0, size, size), radius, radius);
        double inset = size <= 24 ? size * 0.06 : size * 0.12; // small sizes need every pixel
        dc.DrawImage(emblem, new Rect(inset, inset, size - 2 * inset, size - 2 * inset));
    }
    var bitmap = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
    bitmap.Render(visual);
    return Freeze(bitmap);
}

static void SavePng(BitmapSource image, string path)
{
    var encoder = new PngBitmapEncoder();
    encoder.Frames.Add(BitmapFrame.Create(image));
    using var file = File.Create(path);
    encoder.Save(file);
}

/// <summary>ICO with PNG-compressed entries (supported since Windows Vista).</summary>
static void SaveIco(List<BitmapSource> images, string path)
{
    var pngs = images.Select(image =>
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }).ToList();

    using var writer = new BinaryWriter(File.Create(path));
    writer.Write((ushort)0);            // reserved
    writer.Write((ushort)1);            // type: icon
    writer.Write((ushort)images.Count);
    int offset = 6 + 16 * images.Count;
    for (int i = 0; i < images.Count; i++)
    {
        int size = images[i].PixelWidth;
        writer.Write((byte)(size >= 256 ? 0 : size)); // 0 means 256
        writer.Write((byte)(size >= 256 ? 0 : size));
        writer.Write((byte)0);           // palette colours
        writer.Write((byte)0);           // reserved
        writer.Write((ushort)1);         // colour planes
        writer.Write((ushort)32);        // bits per pixel
        writer.Write(pngs[i].Length);
        writer.Write(offset);
        offset += pngs[i].Length;
    }
    foreach (var png in pngs)
        writer.Write(png);
}

static (byte[] Pixels, int Stride) Pixels(BitmapSource image)
{
    int stride = image.PixelWidth * 4;
    var pixels = new byte[stride * image.PixelHeight];
    image.CopyPixels(pixels, stride, 0);
    return (pixels, stride);
}

static BitmapSource Freeze(BitmapSource image)
{
    image.Freeze();
    return image;
}
