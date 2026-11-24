using System.IO;
using System.Text.Json;
using System.Windows;
using SnapLain.Native;

namespace SnapLain.Capture.Recording;

/// <summary>
/// Makes the mouse easy to follow in a recording: a soft circle behind the pointer and a ring that spreads
/// from each click, drawn into the frames under the pointer itself. Every click inside the area is also
/// noted (time and place in the video), whether or not it is drawn, so the video editor can zoom in on it.
/// Clicks are heard on the hook's thread; drawing happens on the recorder's.
/// </summary>
public sealed class CursorEffects : IDisposable
{
    /// <summary>How long a click's ring takes to spread and fade.</summary>
    public static readonly TimeSpan ClickTime = TimeSpan.FromMilliseconds(450);

    readonly Int32Rect _area;
    readonly int _width, _height;
    readonly double _scale;
    readonly bool _highlight, _clickRings;
    readonly Func<TimeSpan> _clock;
    readonly Func<bool> _paused;
    readonly MouseHook? _hook;
    readonly object _lock = new();
    readonly List<RecordedClick> _clicks = new();
    readonly float _radius; // the highlight's radius in video pixels

    /// <param name="area">The recorded screen area (physical pixels).</param>
    /// <param name="width">The video's width, which may be scaled down from the area's.</param>
    /// <param name="clock">Recorded time so far; clicks are stamped with it.</param>
    /// <param name="paused">True while recording is paused: clicks then aren't kept.</param>
    public CursorEffects(Int32Rect area, int width, int height, bool highlight, bool clickRings, Func<TimeSpan> clock, Func<bool> paused)
    {
        _area = area;
        _width = width;
        _height = height;
        _scale = width / (double)area.Width;
        _highlight = highlight;
        _clickRings = clickRings;
        _clock = clock;
        _paused = paused;
        double dpi = GetDpiForSystem() / 96.0;
        _radius = (float)Math.Max(10, 22 * (dpi <= 0 ? 1 : dpi) * _scale);
        _hook = new MouseHook(OnPressed);
    }

    /// <summary>The clicks so far, in recording order.</summary>
    public IReadOnlyList<RecordedClick> Clicks
    {
        get
        {
            lock (_lock)
                return _clicks.ToArray();
        }
    }

    void OnPressed(int x, int y, MouseHook.Button button)
    {
        if (_paused() || x < _area.X || y < _area.Y || x >= _area.X + _area.Width || y >= _area.Y + _area.Height)
            return;
        var click = new RecordedClick(_clock(), (x - _area.X) * _scale, (y - _area.Y) * _scale, button != MouseHook.Button.Left);
        lock (_lock)
            _clicks.Add(click);
    }

    /// <summary>
    /// Draws the highlight and click rings into a frame (bottom-up BGRA) before the pointer goes on top.
    /// <paramref name="pointer"/> is the pointer's hot spot in video pixels, null when it's hidden.
    /// </summary>
    public unsafe void DrawInto(IntPtr bottomUpPixels, (double X, double Y)? pointer, TimeSpan now)
    {
        uint* pixels = (uint*)bottomUpPixels;
        if (_highlight && pointer is { } at)
            Disc(pixels, at.X, at.Y, _radius, 0xFFE14D, 0.38f);
        if (!_clickRings)
            return;
        RecordedClick[] recent;
        lock (_lock)
        {
            int first = _clicks.Count;
            while (first > 0 && now - _clicks[first - 1].Time < ClickTime)
                first--;
            recent = _clicks.Skip(first).ToArray();
        }
        foreach (var click in recent)
        {
            double t = Math.Clamp((now - click.Time).TotalSeconds / ClickTime.TotalSeconds, 0, 1);
            if (t >= 1 || now < click.Time)
                continue;
            double eased = 1 - (1 - t) * (1 - t);
            float radius = (float)(_radius * (0.35 + 1.05 * eased));
            float opacity = (float)(0.9 * (1 - t));
            uint colour = click.Secondary ? 0x60A5FAu : 0xEF4444u; // blue for right/middle, red for left
            Ring(pixels, click.X, click.Y, radius, Math.Max(2f, _radius * 0.16f), colour, opacity);
            Disc(pixels, click.X, click.Y, radius * 0.9f, colour, opacity * 0.18f);
        }
    }

    // ---- anti-aliased shapes in a bottom-up BGRA frame ----

    unsafe void Disc(uint* pixels, double cx, double cy, float radius, uint rgb, float opacity) =>
        Shape(pixels, cx, cy, radius + 1, rgb, opacity, d => Math.Clamp(radius - d + 0.5f, 0, 1));

    unsafe void Ring(uint* pixels, double cx, double cy, float radius, float thickness, uint rgb, float opacity) =>
        Shape(pixels, cx, cy, radius + thickness, rgb, opacity, d => Math.Clamp(thickness / 2 - Math.Abs(d - radius) + 0.5f, 0, 1));

    unsafe void Shape(uint* pixels, double cx, double cy, float reach, uint rgb, float opacity, Func<float, float> coverage)
    {
        int x0 = Math.Max(0, (int)Math.Floor(cx - reach)), x1 = Math.Min(_width - 1, (int)Math.Ceiling(cx + reach));
        int y0 = Math.Max(0, (int)Math.Floor(cy - reach)), y1 = Math.Min(_height - 1, (int)Math.Ceiling(cy + reach));
        float r = (rgb >> 16) & 0xFF, g = (rgb >> 8) & 0xFF, b = rgb & 0xFF;
        for (int y = y0; y <= y1; y++)
        {
            uint* row = pixels + (long)(_height - 1 - y) * _width;
            float dy = (float)(y + 0.5 - cy);
            for (int x = x0; x <= x1; x++)
            {
                float dx = (float)(x + 0.5 - cx);
                float a = coverage(MathF.Sqrt(dx * dx + dy * dy)) * opacity;
                if (a <= 0)
                    continue;
                uint p = row[x];
                float pb = p & 0xFF, pg = (p >> 8) & 0xFF, pr = (p >> 16) & 0xFF;
                row[x] = 0xFF000000u
                    | (uint)(pr + (r - pr) * a + 0.5f) << 16
                    | (uint)(pg + (g - pg) * a + 0.5f) << 8
                    | (uint)(pb + (b - pb) * a + 0.5f);
            }
        }
    }

    public void Dispose() => _hook?.Dispose();

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern uint GetDpiForSystem();

    // ---- kept beside the video's edits, for zooming in on clicks ----

    static readonly JsonSerializerOptions Json = new() { WriteIndented = false };

    static string FileFor(string video) => Path.Combine(VideoEditor.VideoEdit.Folder, Path.GetFileName(video) + ".clicks.json");

    /// <summary>Saves the clicks of a finished recording; quietly does nothing if it can't.</summary>
    public static void Save(string video, int width, int height, IReadOnlyList<RecordedClick> clicks)
    {
        if (clicks.Count == 0)
            return;
        try
        {
            Directory.CreateDirectory(VideoEditor.VideoEdit.Folder);
            File.WriteAllText(FileFor(video), JsonSerializer.Serialize(new ClickLog(width, height, clicks.ToList()), Json));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    /// <summary>The clicks noted while <paramref name="video"/> was recorded, or null if none were.</summary>
    public static ClickLog? Load(string video)
    {
        try
        {
            string file = FileFor(video);
            return File.Exists(file) ? JsonSerializer.Deserialize<ClickLog>(File.ReadAllText(file), Json) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }
}

/// <summary>A click in a recording: when (recorded time) and where (video pixels).</summary>
public sealed record RecordedClick(TimeSpan Time, double X, double Y, bool Secondary);

/// <summary>The clicks of one recording and the video size their positions are in.</summary>
public sealed record ClickLog(int Width, int Height, List<RecordedClick> Clicks);
