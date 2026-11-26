using System.IO;
using System.Text.Json;

namespace SnapLain.VideoEditor;

/// <summary>
/// The edits made to one recording: a trim, cuts, zooms and text shown over the video. The recording itself is never
/// changed; exporting writes a new video with the edits applied. Times are positions in the original recording.
/// </summary>
public sealed class VideoEdit
{
    public TimeSpan TrimStart { get; set; }

    /// <summary>Where the edited video ends; null for the end of the recording.</summary>
    public TimeSpan? TrimEnd { get; set; }

    public List<TextOverlay> Texts { get; set; } = new();

    /// <summary>Sections taken out of the middle of the video; they may overlap each other and the trim.</summary>
    public List<CutRange> Cuts { get; set; } = new();

    /// <summary>Stretches shown zoomed in on a spot.</summary>
    public List<ZoomRange> Zooms { get; set; } = new();

    public TimeSpan EndWithin(TimeSpan duration) => TrimEnd is TimeSpan end && end < duration ? end : duration;

    public bool IsEmpty(TimeSpan duration) =>
        TrimStart <= TimeSpan.Zero && EndWithin(duration) >= duration && Texts.Count == 0 && Cuts.Count == 0 && Zooms.Count == 0;

    /// <summary>The parts of the recording the edited video keeps, in order: the trimmed range less the cuts.</summary>
    public List<(TimeSpan Start, TimeSpan End)> KeptParts(TimeSpan duration)
    {
        var parts = new List<(TimeSpan Start, TimeSpan End)>();
        var at = TrimStart;
        var end = EndWithin(duration);
        foreach (var cut in Cuts.Where(c => c.End > c.Start).OrderBy(c => c.Start))
        {
            if (cut.End <= at)
                continue;
            if (cut.Start >= end)
                break;
            if (cut.Start > at)
                parts.Add((at, cut.Start));
            at = cut.End;
        }
        if (end > at)
            parts.Add((at, end));
        return parts;
    }

    /// <summary>How long the edited video is.</summary>
    public TimeSpan KeptLength(TimeSpan duration) => KeptParts(duration).Aggregate(TimeSpan.Zero, (sum, p) => sum + (p.End - p.Start));

    /// <summary>Where playback carries on if <paramref name="time"/> is inside a cut (its end); null if it isn't.</summary>
    public TimeSpan? SkipCut(TimeSpan time)
    {
        TimeSpan? skipTo = null;
        // Overlapping cuts chain: keep jumping while the landing point is cut too.
        for (bool moved = true; moved;)
        {
            moved = false;
            foreach (var cut in Cuts)
            {
                var t = skipTo ?? time;
                if (t >= cut.Start && t < cut.End)
                {
                    skipTo = cut.End;
                    moved = true;
                }
            }
        }
        return skipTo;
    }

    // ---- kept per recording in %AppData%\SnapLain\VideoEdits, by file name (recording names are unique) ----

    internal static readonly string Folder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SnapLain", "VideoEdits");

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

/// <summary>A section cut out of the video, from <see cref="Start"/> to <see cref="End"/> in the recording.</summary>
public sealed class CutRange
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public TimeSpan Start { get; set; }
    public TimeSpan End { get; set; }

    public static readonly TimeSpan MinimumLength = TimeSpan.FromMilliseconds(100);
}

/// <summary>What an overlay is: text, or a shape drawn on the picture.</summary>
public enum OverlayKind { Text, Arrow, Box, Highlight, Blur }

/// <summary>
/// Text or a shape shown over the video from <see cref="Start"/> until <see cref="End"/>. Sizes are video pixels.
/// Text sits on the video as it's shown (it stays put while the picture zooms); shapes are drawn on the picture
/// (<see cref="X1"/>…<see cref="Y2"/>), so they zoom with what they point at, and blur hides that part of the picture.
/// </summary>
public sealed class TextOverlay
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public OverlayKind Kind { get; set; } = OverlayKind.Text;

    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsShape => Kind != OverlayKind.Text;

    /// <summary>A shape's two points: an arrow's tail and head, or a box's opposite corners.</summary>
    public double X1 { get; set; }
    public double Y1 { get; set; }
    public double X2 { get; set; }
    public double Y2 { get; set; }

    /// <summary>Line width of an arrow or a box's outline.</summary>
    public double Thickness { get; set; } = 6;

    /// <summary>The box a shape's points span (for an arrow, the line's bounds).</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public System.Windows.Rect Bounds => new(new System.Windows.Point(X1, Y1), new System.Windows.Point(X2, Y2));

    /// <summary>Moves a shape by the given amount, keeping it on the picture.</summary>
    public void MoveShape(double dx, double dy) { X1 += dx; X2 += dx; Y1 += dy; Y2 += dy; }

    /// <summary>A short name for the timeline and the side panel.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string Name => Kind switch
    {
        OverlayKind.Arrow => "Arrow",
        OverlayKind.Box => "Box",
        OverlayKind.Highlight => "Highlight",
        OverlayKind.Blur => "Blur",
        _ => string.IsNullOrWhiteSpace(Text) ? "(empty)" : Text.ReplaceLineEndings(" "),
    };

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

    /// <summary>Made by Captions from what's said, so making captions again replaces it.</summary>
    public bool Caption { get; set; }

    public static readonly TimeSpan FadeTime = TimeSpan.FromMilliseconds(250);
    public static readonly TimeSpan MinimumLength = TimeSpan.FromMilliseconds(200);

    /// <summary>How visible the text is at <paramref name="time"/>: 0 hidden, 1 fully shown.</summary>
    public double OpacityAt(TimeSpan time)
    {
        if (time < Start || time >= End)
            return 0;
        if (!Fade || Kind == OverlayKind.Blur) // a half-faded blur would half show what it hides
            return 1;
        double fade = Math.Min(FadeTime.TotalSeconds, (End - Start).TotalSeconds / 2);
        double fromEdge = Math.Min((time - Start).TotalSeconds, (End - time).TotalSeconds);
        return fade <= 0 ? 1 : Math.Clamp(fromEdge / fade, 0, 1);
    }
}
