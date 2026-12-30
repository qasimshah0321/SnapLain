using System.IO;
using System.IO.Compression;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SnapLain.Editor.Model;

namespace SnapLain.IO;

/// <summary>
/// <c>.snaplain</c> project file: a ZIP holding <c>base.png</c> (the untouched capture) and
/// <c>document.json</c> (editable annotations).
/// </summary>
public static class ProjectFile
{
    public const string Extension = ".snaplain";
    /// <summary>Same format, written by the app before it was renamed from SnapIT.</summary>
    public const string LegacyExtension = ".snapit";
    /// <summary>Same format, written by the app before it was renamed from Pixora.</summary>
    public const string PixoraExtension = ".pixora";

    public static bool IsProject(string path) =>
        Path.GetExtension(path).ToLowerInvariant() is Extension or LegacyExtension or PixoraExtension;
    // Version 2 added eraser strokes, version 3 pasted pictures; files without them are still written as the older
    // version, so older SnapLain builds open them.
    const int FormatVersion = 3;

    // Far beyond any real capture; they stop a crafted file from using up the memory.
    const long LargestEntry = 512L << 20, MostPixels = 300_000_000;

    static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    sealed class Payload
    {
        public int Version { get; set; } = FormatVersion;
        public int NextStep { get; set; } = 1;
        public List<Annotation> Annotations { get; set; } = new();
    }

    public static void Save(string path, SnapDocument doc)
    {
        using var file = File.Create(path);
        using var zip = new ZipArchive(file, ZipArchiveMode.Create);

        // The PNG encoder seeks while writing; ZIP entry streams can't, so encode into memory first.
        var png = new MemoryStream();
        Encode(new PngBitmapEncoder(), doc.BaseImage, png);
        using (var stream = zip.CreateEntry("base.png").Open())
            png.WriteTo(stream);

        using (var stream = zip.CreateEntry("document.json").Open())
            JsonSerializer.Serialize(stream, new Payload { Version = doc.Annotations.Any(a => a is ImageAnnotation) ? 3 : doc.Annotations.Any(a => a is EraserAnnotation) ? 2 : 1, NextStep = doc.NextStep, Annotations = doc.Annotations }, JsonOptions);
    }

    public static SnapDocument Load(string path)
    {
        using var zip = ZipFile.OpenRead(path);
        var imageEntry = zip.GetEntry("base.png") ?? throw new InvalidDataException("Missing base.png");
        var jsonEntry = zip.GetEntry("document.json") ?? throw new InvalidDataException("Missing document.json");

        BitmapSource image;
        using (var stream = imageEntry.Open())
            image = LoadBitmap(stream);

        if (jsonEntry.Length > LargestEntry)
            throw new InvalidDataException("The markup is too big.");
        Payload payload;
        using (var stream = jsonEntry.Open())
            payload = JsonSerializer.Deserialize<Payload>(stream, JsonOptions) ?? new Payload();
        if (payload.Version > FormatVersion)
            throw new InvalidDataException($"File format version {payload.Version} is newer than this SnapLain supports.");

        var doc = new SnapDocument(image) { NextStep = payload.NextStep };
        if (payload.Annotations is null || payload.Annotations.Contains(null!))
            throw new InvalidDataException("The markup is damaged.");
        doc.Annotations.AddRange(payload.Annotations);
        // Draw it once here, so markup that can't be drawn is reported instead of closing SnapLain later.
        using (var dc = new DrawingVisual().RenderOpen())
            doc.Render(dc, 1.0);
        return doc;
    }

    /// <summary>Opens a .snaplain (or legacy .pixora or .snapit) project or any WIC-readable image.</summary>
    /// <remarks>A damaged or hostile file throws InvalidDataException, whatever is wrong inside it.</remarks>
    public static SnapDocument Open(string path)
    {
        try
        {
            return OpenCore(path);
        }
        catch (Exception ex) when (ex is not (IOException or InvalidDataException or NotSupportedException or JsonException or UnauthorizedAccessException))
        {
            throw new InvalidDataException("The file is damaged, or too big to open.", ex);
        }
    }

    static SnapDocument OpenCore(string path)
    {
        if (IsProject(path))
            return Load(path);
        using var stream = File.OpenRead(path);
        return new SnapDocument(LoadBitmap(stream));
    }

    public static void Export(string path, BitmapSource image)
    {
        if (Path.GetExtension(path).Equals(".pdf", StringComparison.OrdinalIgnoreCase))
        {
            PdfExport.Save(path, image);
            return;
        }
        BitmapEncoder encoder = Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".jpg" or ".jpeg" => new JpegBitmapEncoder { QualityLevel = 92 },
            ".bmp" => new BmpBitmapEncoder(),
            _ => new PngBitmapEncoder(),
        };
        // JPEG and BMP have no alpha channel.
        if (encoder is not PngBitmapEncoder)
            image = new FormatConvertedBitmap(image, PixelFormats.Bgr32, null, 0);
        using var stream = File.Create(path);
        Encode(encoder, image, stream);
    }

    static void Encode(BitmapEncoder encoder, BitmapSource image, Stream stream)
    {
        encoder.Frames.Add(BitmapFrame.Create(image));
        encoder.Save(stream);
    }

    static BitmapSource LoadBitmap(Stream stream)
    {
        // Copy first: ZIP entry streams aren't seekable, and OnLoad lets the file close immediately.
        var buffer = new MemoryStream();
        var chunk = new byte[81920];
        for (int read; (read = stream.Read(chunk)) > 0;)
        {
            if (buffer.Length + read > LargestEntry)
                throw new InvalidDataException("The picture is too big.");
            buffer.Write(chunk, 0, read);
        }
        buffer.Position = 0;
        // The size is in the header: check it before the pixels are unpacked, as a tiny file can claim a huge picture.
        var header = BitmapDecoder.Create(buffer, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None).Frames[0];
        if ((long)header.PixelWidth * header.PixelHeight > MostPixels)
            throw new InvalidDataException("The picture is too big.");
        buffer.Position = 0;
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.StreamSource = buffer;
        image.EndInit();
        image.Freeze();
        return image;
    }
}
