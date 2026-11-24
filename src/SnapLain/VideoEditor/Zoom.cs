using SnapLain.Capture.Recording;

namespace SnapLain.VideoEditor;

/// <summary>
/// A stretch of the video shown zoomed in on one spot: it eases in from the whole picture at
/// <see cref="Start"/>, holds, and eases back out by <see cref="End"/>. Positions are video pixels.
/// </summary>
public sealed class ZoomRange
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public TimeSpan Start { get; set; }
    public TimeSpan End { get; set; }

    /// <summary>The spot zoomed in on; the view is kept inside the picture, so near an edge it sits off-centre.</summary>
    public double CenterX { get; set; }
    public double CenterY { get; set; }

    /// <summary>How much bigger things look: 2 shows a quarter of the picture.</summary>
    public double Scale { get; set; } = 2;

    /// <summary>Made by Auto zoom from the recorded clicks, so running it again replaces it.</summary>
    public bool Auto { get; set; }

    public const double MinScale = 1.2, MaxScale = 4;
    public static readonly TimeSpan MinimumLength = TimeSpan.FromMilliseconds(500);
    public static readonly TimeSpan EaseTime = TimeSpan.FromMilliseconds(450);

    /// <summary>How far in the zoom is at <paramref name="time"/>: 0 the whole picture, 1 fully zoomed.</summary>
    public double AmountAt(TimeSpan time) => AmountAt(time, easeIn: true, easeOut: true);

    /// <param name="easeIn">False when another zoom ends where this one starts: it is fully in from the start
    /// (the view pans across instead).</param>
    /// <param name="easeOut">False when another zoom starts where this one ends.</param>
    public double AmountAt(TimeSpan time, bool easeIn, bool easeOut)
    {
        if (time < Start || time >= End)
            return 0;
        double ease = Ease.TotalSeconds;
        double fromEdge = Math.Min(easeIn ? (time - Start).TotalSeconds : double.MaxValue, easeOut ? (End - time).TotalSeconds : double.MaxValue);
        return Smooth(ease <= 0 ? 1 : Math.Clamp(fromEdge / ease, 0, 1));
    }

    /// <summary>How long it takes to zoom in or out, shorter for a short zoom.</summary>
    public TimeSpan Ease => TimeSpan.FromSeconds(Math.Min(EaseTime.TotalSeconds, (End - Start).TotalSeconds / 3));

    internal static double Smooth(double t) => t * t * (3 - 2 * t); // smooth start and stop

    /// <summary>Whether <paramref name="next"/> starts where this one ends, so the view pans between them.</summary>
    public bool Joins(ZoomRange next) => Math.Abs((next.Start - End).TotalMilliseconds) < 40;
}

/// <summary>The part of the picture on show: its top-left corner and how much it's enlarged.</summary>
public readonly record struct ZoomView(double X, double Y, double Scale)
{
    public static readonly ZoomView Whole = new(0, 0, 1);

    public bool IsWhole => Scale <= 1.0001;

    /// <summary>The view at <paramref name="time"/> in a <paramref name="width"/> × <paramref name="height"/> video.</summary>
    public static ZoomView At(IReadOnlyList<ZoomRange> zooms, TimeSpan time, double width, double height)
    {
        foreach (var zoom in zooms)
        {
            if (time < zoom.Start || time >= zoom.End)
                continue;
            var before = zooms.FirstOrDefault(z => z != zoom && z.Joins(zoom));
            bool joinsNext = zooms.Any(z => z != zoom && zoom.Joins(z));
            if (before is not null && time - zoom.Start < zoom.Ease)
            {
                // Straight on from the zoom before: pan and change closeness together, without zooming out between.
                double t = ZoomRange.Smooth((time - zoom.Start).TotalSeconds / Math.Max(1e-6, zoom.Ease.TotalSeconds));
                return Lerp(Full(before, width, height), Full(zoom, width, height), t, width, height);
            }
            double amount = zoom.AmountAt(time, easeIn: before is null, easeOut: !joinsNext);
            // Move from the middle of the picture towards the spot as the zoom comes in.
            return amount <= 0 ? Whole : Lerp((width / 2, height / 2, 1), Full(zoom, width, height), amount, width, height);
        }
        return Whole;
    }

    /// <summary>A zoom fully in: its centre (kept far enough from the edges) and closeness.</summary>
    static (double X, double Y, double Scale) Full(ZoomRange zoom, double width, double height)
    {
        double scale = Math.Clamp(zoom.Scale, 1, ZoomRange.MaxScale);
        double halfW = width / scale / 2, halfH = height / scale / 2;
        return (Math.Clamp(zoom.CenterX, halfW, width - halfW), Math.Clamp(zoom.CenterY, halfH, height - halfH), scale);
    }

    static ZoomView Lerp((double X, double Y, double Scale) from, (double X, double Y, double Scale) to, double t, double width, double height)
    {
        double scale = from.Scale + (to.Scale - from.Scale) * t;
        double viewW = width / scale, viewH = height / scale;
        double cx = from.X + (to.X - from.X) * t, cy = from.Y + (to.Y - from.Y) * t;
        return new ZoomView(Math.Clamp(cx - viewW / 2, 0, width - viewW), Math.Clamp(cy - viewH / 2, 0, height - viewH), scale);
    }

    /// <summary>
    /// Enlarges the view to fill a bottom-up frame, in place (smoothly, with bilinear sampling);
    /// <paramref name="scratch"/> is reused between frames.
    /// </summary>
    public unsafe void Apply(uint* frame, int width, int height, ref uint[] scratch)
    {
        if (IsWhole)
            return;
        if (scratch.Length < width * height)
            scratch = new uint[width * height];
        fixed (uint* copy = scratch)
        {
            Buffer.MemoryCopy(frame, copy, width * height * 4L, width * height * 4L);
            double step = 1 / Scale;
            var x0 = new int[width];
            var fx = new int[width];
            for (int x = 0; x < width; x++)
            {
                double u = Math.Clamp(X + (x + 0.5) * step - 0.5, 0, width - 1.001);
                x0[x] = (int)u;
                fx[x] = (int)((u - x0[x]) * 256);
            }
            for (int y = 0; y < height; y++)
            {
                // Rows counted from the top of the picture; the frame stores the bottom row first.
                double v = Math.Clamp(Y + (y + 0.5) * step - 0.5, 0, height - 1.001);
                int v0 = (int)v, fy = (int)((v - v0) * 256);
                uint* top = copy + (long)(height - 1 - v0) * width;
                uint* bottom = copy + (long)(height - 2 - v0 < 0 ? 0 : height - 2 - v0) * width;
                uint* output = frame + (long)(height - 1 - y) * width;
                for (int x = 0; x < width; x++)
                {
                    int a = x0[x], f = fx[x];
                    output[x] = Mix(Mix(top[a], top[a + 1], f), Mix(bottom[a], bottom[a + 1], f), fy);
                }
            }
        }
    }

    static uint Mix(uint a, uint b, int f)
    {
        uint rb = (a & 0xFF00FF) * (uint)(256 - f) + (b & 0xFF00FF) * (uint)f;
        uint g = (a & 0x00FF00) * (uint)(256 - f) + (b & 0x00FF00) * (uint)f;
        return 0xFF000000u | ((rb >> 8) & 0xFF00FF) | ((g >> 8) & 0x00FF00);
    }
}

/// <summary>Zooms placed on a recording's clicks, so each click is seen up close.</summary>
public static class AutoZoom
{
    static readonly TimeSpan Before = TimeSpan.FromMilliseconds(700), After = TimeSpan.FromSeconds(1.6);
    static readonly TimeSpan JoinGap = TimeSpan.FromSeconds(2.2);

    /// <summary>
    /// One zoom per run of clicks close together in time and place: from a moment before the first click to
    /// a while after the last, on their middle, as close as still shows all of them.
    /// </summary>
    public static List<ZoomRange> FromClicks(ClickLog log, int width, int height, TimeSpan duration, double scale = 2)
    {
        // Positions were noted in the recorded video's pixels; the video opened may report a slightly different size.
        double sx = width / (double)Math.Max(1, log.Width), sy = height / (double)Math.Max(1, log.Height);
        var zooms = new List<ZoomRange>();
        var firstClicks = new List<TimeSpan>();
        var lastClicks = new List<TimeSpan>();
        var group = new List<RecordedClick>();
        foreach (var click in log.Clicks.OrderBy(c => c.Time))
        {
            if (group.Count > 0)
            {
                double mx = group.Average(c => c.X), my = group.Average(c => c.Y);
                bool far = Math.Abs(click.X - mx) > log.Width * 0.3 || Math.Abs(click.Y - my) > log.Height * 0.3;
                if (click.Time - group[^1].Time > JoinGap || far)
                    Close();
            }
            group.Add(click);
        }
        if (group.Count > 0)
            Close();

        // Neighbours that would overlap meet instead, and the view pans from one to the next: the pan starts
        // soon enough to settle just before the next click, but not before the last click of the first.
        for (int i = 1; i < zooms.Count; i++)
            if (zooms[i].Start < zooms[i - 1].End)
            {
                var meet = firstClicks[i] - ZoomRange.EaseTime - TimeSpan.FromMilliseconds(80);
                var earliest = lastClicks[i - 1] + TimeSpan.FromMilliseconds(250);
                if (meet < earliest)
                    meet = TimeSpan.FromTicks((earliest.Ticks + firstClicks[i].Ticks) / 2);
                zooms[i - 1].End = meet;
                zooms[i].Start = meet;
            }
        zooms.RemoveAll(z => z.End - z.Start < ZoomRange.MinimumLength);
        return zooms;

        void Close()
        {
            zooms.Add(Make(group));
            firstClicks.Add(group[0].Time);
            lastClicks.Add(group[^1].Time);
            group.Clear();
        }

        ZoomRange Make(List<RecordedClick> clicks)
        {
            double minX = clicks.Min(c => c.X) * sx, maxX = clicks.Max(c => c.X) * sx;
            double minY = clicks.Min(c => c.Y) * sy, maxY = clicks.Max(c => c.Y) * sy;
            // Close enough to see, but every click in the run (with a margin) stays in view.
            double fit = Math.Min(width / (maxX - minX + width * 0.25), height / (maxY - minY + height * 0.25));
            var start = clicks[0].Time - Before;
            var end = clicks[^1].Time + After;
            return new ZoomRange
            {
                Start = start < TimeSpan.Zero ? TimeSpan.Zero : start,
                End = end > duration ? duration : end,
                CenterX = (minX + maxX) / 2,
                CenterY = (minY + maxY) / 2,
                Scale = Math.Round(Math.Clamp(Math.Min(scale, fit), ZoomRange.MinScale, ZoomRange.MaxScale), 2),
                Auto = true,
            };
        }
    }
}
