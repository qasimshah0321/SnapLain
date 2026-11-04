using System.IO.Compression;
using System.Text.Json;
using Avalonia.Media.Imaging;
using SnapLain.Editor.Model;

namespace SnapLain.IO;

/// <summary>
/// <c>.snaplain</c> project file: a ZIP holding <c>base.png</c> (the untouched capture) and
/// <c>document.json</c> (editable annotations). The same format as the Windows app's.
/// </summary>
public static class ProjectFile
{
    public const string Extension = ".snaplain";
    /// <summary>Same format, written by the Windows app before it was renamed from SnapIT.</summary>
    public const string LegacyExtension = ".snapit";
    /// <summary>Same format, written by the app before it was renamed from Pixora.</summary>
    public const string PixoraExtension = ".pixora";

    public static bool IsProject(string path) =>
        Path.GetExtension(path).ToLowerInvariant() is Extension or LegacyExtension or PixoraExtension;
    // Version 2 added eraser strokes; files without them are still written as version 1 for older SnapLain builds.
    const int FormatVersion = 2;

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

        using (var stream = zip.CreateEntry("base.png").Open())
            stream.Write(Images.ToPng(doc.BaseImage));

        using (var stream = zip.CreateEntry("document.json").Open())
            JsonSerializer.Serialize(stream, new Payload { Version = doc.Annotations.Any(a => a is EraserAnnotation) ? 2 : 1, NextStep = doc.NextStep, Annotations = doc.Annotations }, JsonOptions);
    }

    public static SnapDocument Load(string path)
    {
        using var zip = ZipFile.OpenRead(path);
        var imageEntry = zip.GetEntry("base.png") ?? throw new InvalidDataException("Missing base.png");
        var jsonEntry = zip.GetEntry("document.json") ?? throw new InvalidDataException("Missing document.json");

        Bitmap image;
        using (var stream = imageEntry.Open())
            image = Images.Load(stream);

        Payload payload;
        using (var stream = jsonEntry.Open())
            payload = JsonSerializer.Deserialize<Payload>(stream, JsonOptions) ?? new Payload();
        if (payload.Version > FormatVersion)
            throw new InvalidDataException($"File format version {payload.Version} is newer than this SnapLain supports.");

        var doc = new SnapDocument(image) { NextStep = payload.NextStep };
        doc.Annotations.AddRange(payload.Annotations);
        return doc;
    }

    /// <summary>Opens a .snaplain (or legacy .pixora or .snapit) project or a PNG, JPEG, GIF, BMP or WebP image.</summary>
    public static SnapDocument Open(string path)
    {
        if (IsProject(path))
            return Load(path);
        using var stream = File.OpenRead(path);
        return new SnapDocument(Images.Load(stream));
    }

    public static void Export(string path, Bitmap image) => Images.Save(image, path);
}
