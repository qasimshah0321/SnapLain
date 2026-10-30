using System.IO;
using System.Text.Json;

namespace Pixora.VideoEditor;

/// <summary>
/// The edits made to one recording: a trim and text shown over the video. The recording itself is never
/// changed; exporting writes a new video with the edits applied. Times are positions in the original recording.
/// </summary>
public sealed class VideoEdit
{
    public TimeSpan TrimStart { get; set; }

    /// <summary>Where the edited video ends; null for the end of the recording.</summary>
    public TimeSpan? TrimEnd { get; set; }

    public List<TextOverlay> Texts { get; set; } = new();

    public TimeSpan EndWithin(TimeSpan duration) => TrimEnd is TimeSpan end && end < duration ? end : duration;

    public bool IsEmpty(TimeSpan duration) => TrimStart <= TimeSpan.Zero && EndWithin(duration) >= duration && Texts.Count == 0;

    // ---- kept per recording in %AppData%\Pixora\VideoEdits, by file name (recording names are unique) ----

    static readonly string Folder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Pixora", "VideoEdits");

    static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    static string FileFor(string video) => Path.Combine(Folder, Path.GetFileName(video) + ".json");

    public static VideoEdit Load(string video)
    {
        try
        {
            string file = FileFor(video);
            if (File.Exists(file))
                return JsonSerializer.Deserialize<VideoEdit>(File.ReadAllText(file), Json) ?? new VideoEdit();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            // Unreadable: start over; the next save rewrites it.
        }
        return new VideoEdit();
    }

    /// <summary>Writes the edits; returns false if they couldn't be.</summary>
    public bool Save(string video)
    {
        try
        {
            Directory.CreateDirectory(Folder);
            File.WriteAllText(FileFor(video), ToJson());
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>A snapshot of the whole edit, for undo.</summary>
    public string ToJson() => JsonSerializer.Serialize(this, Json);

    public static VideoEdit FromJson(string json) => JsonSerializer.Deserialize<VideoEdit>(json, Json) ?? new VideoEdit();
}

/// <summary>Text shown over the video from <see cref="Start"/> until <see cref="End"/>. Sizes are video pixels.</summary>
public sealed class TextOverlay
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Text { get; set; } = "";

    /// <summary>The centre of the text, so it stays put when the text or its size changes.</summary>
    public double CenterX { get; set; }
    public double CenterY { get; set; }

    public double FontSize { get; set; } = 48;
    public string Color { get; set; } = "#FFFFFFFF";
    public bool Bold { get; set; } = true;

    /// <summary>On a dark rounded box; otherwise outlined so it stays readable on any picture.</summary>
    public bool Box { get; set; } = true;

    public TimeSpan Start { get; set; }
    public TimeSpan End { get; set; }

    /// <summary>Fades in and out instead of appearing and disappearing at once.</summary>
    public bool Fade { get; set; } = true;

    public static readonly TimeSpan FadeTime = TimeSpan.FromMilliseconds(250);
    public static readonly TimeSpan MinimumLength = TimeSpan.FromMilliseconds(200);

    /// <summary>How visible the text is at <paramref name="time"/>: 0 hidden, 1 fully shown.</summary>
    public double OpacityAt(TimeSpan time)
    {
        if (time < Start || time >= End)
            return 0;
        if (!Fade)
            return 1;
        double fade = Math.Min(FadeTime.TotalSeconds, (End - Start).TotalSeconds / 2);
        double fromEdge = Math.Min((time - Start).TotalSeconds, (End - time).TotalSeconds);
        return fade <= 0 ? 1 : Math.Clamp(fromEdge / fade, 0, 1);
    }
}
