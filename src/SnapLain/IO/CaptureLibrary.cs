using System.Globalization;
using System.IO;
using System.Windows.Media.Imaging;
using SnapLain.Settings;

namespace SnapLain.IO;

/// <summary>A capture image or screen recording in the screenshot folder.</summary>
public sealed record CaptureEntry(string Path, DateTime TakenAt)
{
    public string Name => System.IO.Path.GetFileNameWithoutExtension(Path);
}

/// <summary>
/// The screenshot folder (Pictures\SnapLain Screenshots unless changed in Settings) where captures are kept automatically,
/// one PNG per capture (MP4 per recording) named by its capture time: <c>SnapLain_yyyy-MM-dd_HH-mm-ss.png</c>.
/// </summary>
public static class CaptureLibrary
{
    const string Prefix = "SnapLain_";
    const string LegacyPrefix = "SnapIT_"; // captures saved before the app was renamed
    const string PixoraPrefix = "Pixora_"; // captures saved before the rename to SnapLain
    const string TimeFormat = "yyyy-MM-dd_HH-mm-ss";
    static readonly string[] Extensions = { ".png", ".mp4", ".m4a" };

    static readonly string Pictures = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);

    public static string DefaultFolder { get; } = Path.Combine(Pictures, "SnapLain Screenshots");

    public static string Folder => AppSettings.Current.CaptureFolder is { Length: > 0 } custom ? custom : DefaultFolder;

    public static bool IsDefaultFolder => string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(Folder)),
        Path.TrimEndingDirectorySeparator(DefaultFolder), StringComparison.OrdinalIgnoreCase);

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

    /// <summary>
    /// Moves the screenshot folder of the app's previous names (Pixora, SnapIT) to the current one, once,
    /// so the capture history carries over. Does nothing if the new folder already exists.
    /// </summary>
    public static void MigrateLegacyFolder()
    {
        string? legacy = new[] { "Pixora Screenshots", "SnapIT Screenshots" }
            .Select(name => Path.Combine(Pictures, name)).FirstOrDefault(Directory.Exists);
        if (legacy is null || Directory.Exists(DefaultFolder))
            return;
        try
        {
            Directory.Move(legacy, DefaultFolder);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Left in place (e.g. open in Explorer); the old folder still holds the files.
        }
    }

    /// <summary>Raised after a capture is written or the folder changes, so views listing it can refresh.</summary>
    public static event Action? Changed;

    /// <summary>A free file name for a capture taken at <paramref name="takenAt"/>.</summary>
    public static string NewPath(DateTime takenAt, string extension = ".png")
    {
        string stem = Prefix + takenAt.ToString(TimeFormat, CultureInfo.InvariantCulture);
        string path = Path.Combine(Folder, stem + extension);
        for (int n = 2; File.Exists(path); n++)
            path = Path.Combine(Folder, $"{stem}_{n}{extension}");
        return path;
    }

    /// <summary>
    /// Deletes recordings left half-written (".SnapLain_….mp4.recording") when SnapLain was closed or crashed mid-recording;
    /// without their index they can't be played. Call only while nothing is recording.
    /// </summary>
    public static void DeleteUnfinishedRecordings()
    {
        if (!Directory.Exists(Folder))
            return;
        foreach (var file in new DirectoryInfo(Folder).EnumerateFiles(".*.recording"))
        {
            try
            {
                file.Delete();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // In use or protected: leave it.
            }
        }
    }

    public static bool IsVideo(string path) => path.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase);

    /// <summary>A sound-only recording (.m4a): played in the default app, copied as a file, not edited.</summary>
    public static bool IsAudio(string path) => path.EndsWith(".m4a", StringComparison.OrdinalIgnoreCase);

    /// <summary>For files added other than through <see cref="Save"/> (recordings), so views listing the folder refresh.</summary>
    public static void NotifyChanged() => Changed?.Invoke();

    public static void Save(string path, BitmapSource image)
    {
        Directory.CreateDirectory(Folder);
        ProjectFile.Export(path, image);
        Changed?.Invoke();
    }

    /// <summary>Captures and recordings in the screenshot folder (or <paramref name="folder"/>), newest first.</summary>
    public static List<CaptureEntry> List(int max, string? folder = null)
    {
        folder ??= Folder;
        if (!Directory.Exists(folder))
            return new List<CaptureEntry>();
        return CaptureFiles(new DirectoryInfo(folder))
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
        foreach (var file in CaptureFiles(new DirectoryInfo(from)).Where(f => ParseTime(f) is not null).ToList())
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

    static IEnumerable<FileInfo> CaptureFiles(DirectoryInfo folder) =>
        folder.EnumerateFiles().Where(f => Extensions.Contains(f.Extension, StringComparer.OrdinalIgnoreCase));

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
