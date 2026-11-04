using System.Globalization;
using Avalonia.Media.Imaging;
using SnapLain.Settings;

namespace SnapLain.IO;

/// <summary>A capture image in the screenshot folder.</summary>
public sealed record CaptureEntry(string Path, DateTime TakenAt)
{
    public string Name => System.IO.Path.GetFileNameWithoutExtension(Path);
}

/// <summary>
/// The screenshot folder (~/Pictures/SnapLain Screenshots unless changed in Settings) where captures are kept automatically,
/// one PNG per capture named by its capture time: <c>SnapLain_yyyy-MM-dd_HH-mm-ss.png</c>.
/// </summary>
public static class CaptureLibrary
{
    const string Prefix = "SnapLain_";
    const string LegacyPrefix = "SnapIT_"; // captures copied over from an older Windows install
    const string PixoraPrefix = "Pixora_"; // captures saved before the rename to SnapLain
    const string TimeFormat = "yyyy-MM-dd_HH-mm-ss";

    static readonly string Pictures = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);

    public static string DefaultFolder { get; } = Path.Combine(Pictures, "SnapLain Screenshots");

    public static string Folder => AppSettings.Current.CaptureFolder is { Length: > 0 } custom ? custom : DefaultFolder;

    public static bool IsDefaultFolder => string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(Folder)),
        Path.TrimEndingDirectorySeparator(DefaultFolder), StringComparison.Ordinal);

    /// <summary>
    /// Moves the screenshot folder of the app's previous name (Pixora) to the current one, once,
    /// so the capture history carries over. Does nothing if the new folder already exists.
    /// </summary>
    public static void MigrateLegacyFolder()
    {
        string legacy = Path.Combine(Pictures, "Pixora Screenshots");
        if (!Directory.Exists(legacy) || Directory.Exists(DefaultFolder))
            return;
        try
        {
            Directory.Move(legacy, DefaultFolder);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Left in place (e.g. open in Finder); the old folder still holds the files.
        }
    }

    /// <summary>
    /// Keeps new captures in <paramref name="folder"/> (null restores the default). Captures already saved
    /// stay where they are. Throws if the folder can't be created or written to.
    /// </summary>
    public static void SetFolder(string? folder)
    {
        string target = folder is null ? DefaultFolder : Path.GetFullPath(folder);
        Directory.CreateDirectory(target);
        string probe = Path.Combine(target, $".snaplain-write-test-{Environment.ProcessId}");
        File.WriteAllBytes(probe, Array.Empty<byte>());
        File.Delete(probe);

        AppSettings.Current.CaptureFolder = folder is null ? null : target;
        AppSettings.Current.Save();
        Changed?.Invoke();
    }

    /// <summary>Raised after a capture is written or the folder changes, so views listing it can refresh.</summary>
    public static event Action? Changed;

    /// <summary>A free file name for a capture taken at <paramref name="takenAt"/>.</summary>
    public static string NewPath(DateTime takenAt)
    {
        string stem = Prefix + takenAt.ToString(TimeFormat, CultureInfo.InvariantCulture);
        string path = Path.Combine(Folder, stem + ".png");
        for (int n = 2; File.Exists(path); n++)
            path = Path.Combine(Folder, $"{stem}_{n}.png");
        return path;
    }

    public static void Save(string path, Bitmap image)
    {
        Directory.CreateDirectory(Folder);
        ProjectFile.Export(path, image);
        Changed?.Invoke();
    }

    /// <summary>Captures in the screenshot folder (or <paramref name="folder"/>), newest first.</summary>
    public static List<CaptureEntry> List(int max, string? folder = null)
    {
        folder ??= Folder;
        if (!Directory.Exists(folder))
            return new List<CaptureEntry>();
        return new DirectoryInfo(folder).EnumerateFiles("*.png")
            .Select(f => new CaptureEntry(f.FullName, ParseTime(f) ?? f.LastWriteTime))
            .OrderByDescending(e => e.TakenAt)
            .Take(max)
            .ToList();
    }

    /// <summary>
    /// Moves the captures SnapLain named (SnapLain_/Pixora_/SnapIT_ files) from one folder to another, leaving any other
    /// files alone and never overwriting. Returns how many moved and how many couldn't be.
    /// </summary>
    public static (int Moved, int Failed) MoveCaptures(string from, string to)
    {
        int moved = 0, failed = 0;
        foreach (var file in new DirectoryInfo(from).EnumerateFiles("*.png").Where(f => ParseTime(f) is not null).ToList())
        {
            try
            {
                file.MoveTo(Path.Combine(to, file.Name), overwrite: false);
                moved++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                failed++;
            }
        }
        Changed?.Invoke();
        return (moved, failed);
    }

    static DateTime? ParseTime(FileInfo file)
    {
        string name = Path.GetFileNameWithoutExtension(file.Name);
        string? prefix = name.StartsWith(Prefix, StringComparison.Ordinal) ? Prefix
            : name.StartsWith(LegacyPrefix, StringComparison.Ordinal) ? LegacyPrefix
            : name.StartsWith(PixoraPrefix, StringComparison.Ordinal) ? PixoraPrefix
            : null;
        if (prefix is null || name.Length < prefix.Length + TimeFormat.Length)
            return null;
        return DateTime.TryParseExact(name.AsSpan(prefix.Length, TimeFormat.Length), TimeFormat,
            CultureInfo.InvariantCulture, DateTimeStyles.None, out var time) ? time : null;
    }
}
