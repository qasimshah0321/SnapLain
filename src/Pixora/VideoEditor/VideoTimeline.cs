using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace Pixora.VideoEditor;

/// <summary>
/// The editor's timeline: a time ruler, the video track with trim handles, and one lane per text showing when
/// it is on screen. Click or drag to move the playhead; drag the yellow handles to trim; drag a text's bar to
/// move it in time, or its ends to change when it appears and disappears.
/// </summary>
public sealed class VideoTimeline : FrameworkElement
{
    const double Side = 14, RulerHeight = 20, TrackTop = 22, TrackHeight = 34, LanesTop = TrackTop + TrackHeight + 8;
    const double LaneHeight = 24, LaneGap = 4, Grip = 7, Snap = 6;

    static readonly Brush TrimBrush = Frozen(new SolidColorBrush(Color.FromRgb(0xFF, 0xC9, 0x4D)));
    static readonly Brush KeptBrush = Frozen(new SolidColorBrush(Color.FromArgb(0x55, 0x3B, 0x82, 0xF6)));
    static readonly Brush CutBrush = Frozen(new SolidColorBrush(Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF)));
    static readonly Brush TextBarBrush = Frozen(new SolidColorBrush(Color.FromRgb(0x7C, 0x5C, 0xF6)));
    static readonly Brush TextBarDimBrush = Frozen(new SolidColorBrush(Color.FromArgb(0x70, 0x7C, 0x5C, 0xF6)));

    enum Drag { None, Scrub, TrimStart, TrimEnd, Move, ResizeStart, ResizeEnd }

    Drag _drag;
    TextOverlay? _dragText;
    TimeSpan _grabOffset, _grabLength;
    Point _pressedAt;
    bool _moved;

    public VideoEdit Edit { get; set; } = new();
    public TimeSpan Duration { get; set; }

    TimeSpan _position;
    public TimeSpan Position
    {
        get => _position;
        set { _position = value; InvalidateVisual(); }
    }

    TextOverlay? _selected;
    public TextOverlay? Selected
    {
        get => _selected;
        set { _selected = value; InvalidateVisual(); }
    }

    /// <summary>The playhead was moved to this time.</summary>
    public event Action<TimeSpan>? Seek;

    /// <summary>A change is about to be made (with a key that groups one drag), so it can be undone.</summary>
    public event Action<string>? EditStarting;

    /// <summary>The trim or a text's times changed.</summary>
    public event Action? Edited;

    public event Action<TextOverlay?>? SelectionChanged;

    public void Refresh()
    {
        InvalidateMeasure();
        InvalidateVisual();
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        double width = double.IsInfinity(availableSize.Width) ? 600 : availableSize.Width;
        return new Size(width, LanesTop + Math.Max(1, Edit.Texts.Count) * (LaneHeight + LaneGap) + 2);
    }

    // ---- time ⇄ x ----------------------------------------------------------------------------

    double Usable => Math.Max(1, ActualWidth - Side * 2);

    double X(TimeSpan time) => Side + (Duration.Ticks > 0 ? time.Ticks / (double)Duration.Ticks : 0) * Usable;

    TimeSpan TimeAt(double x) =>
        Duration.Ticks > 0 ? TimeSpan.FromTicks((long)(Math.Clamp((x - Side) / Usable, 0, 1) * Duration.Ticks)) : TimeSpan.Zero;

    TimeSpan TrimEnd => Edit.EndWithin(Duration);

    Rect BarOf(int lane, TextOverlay text)
    {
        double left = X(text.Start), right = Math.Max(left + 4, X(text.End));
        return new Rect(left, LanesTop + lane * (LaneHeight + LaneGap), right - left, LaneHeight);
    }

    // ---- drawing ------------------------------------------------------------------------------

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize)); // the whole area takes clicks
        var muted = (Brush)FindResource("MutedBrush");
        var faint = (Brush)FindResource("FaintBrush");
        double dip = VisualTreeHelper.GetDpi(this).PixelsPerDip;

        // Ruler: a tick every "nice" step that leaves room for its label.
        if (Duration.Ticks > 0)
        {
            double[] steps = { 0.5, 1, 2, 5, 10, 15, 30, 60, 120, 300, 600 };
            double seconds = Duration.TotalSeconds;
            double step = steps.FirstOrDefault(s => s / seconds * Usable >= 64, 1200);
            var tick = new Pen(faint, 1);
            for (double t = 0; t <= seconds + 1e-6; t += step)
            {
                double x = Math.Round(X(TimeSpan.FromSeconds(t))) + 0.5;
                dc.DrawLine(tick, new Point(x, RulerHeight - 6), new Point(x, RulerHeight));
                var label = Label(FormatTime(TimeSpan.FromSeconds(t), step < 1), 10.5, muted, dip);
                dc.DrawText(label, new Point(Math.Min(x + 3, ActualWidth - label.Width), 2));
            }
        }

        // Video track: the kept part bright, the trimmed-off parts dim, with grips at the trim points.
        var track = new Rect(Side, TrackTop, Usable, TrackHeight);
        dc.DrawRoundedRectangle(CutBrush, null, track, 6, 6);
        double keptLeft = X(Edit.TrimStart), keptRight = X(TrimEnd);
        var kept = new Rect(keptLeft, TrackTop, Math.Max(0, keptRight - keptLeft), TrackHeight);
        dc.DrawRectangle(KeptBrush, new Pen(TrimBrush, 2), kept);
        DrawGrip(dc, keptLeft, left: true);
        DrawGrip(dc, keptRight, left: false);
        var videoLabel = Label("Video", 11.5, (Brush)FindResource("TextBrush"), dip);
        if (kept.Width > videoLabel.Width + 24)
            dc.DrawText(videoLabel, new Point(keptLeft + 12, TrackTop + (TrackHeight - videoLabel.Height) / 2));

        // Text lanes.
        if (Edit.Texts.Count == 0)
        {
            var hint = Label("Text you add shows here: drag it to change when it appears", 11.5, faint, dip);
            dc.DrawText(hint, new Point(Side + 4, LanesTop + (LaneHeight - hint.Height) / 2));
        }
        for (int i = 0; i < Edit.Texts.Count; i++)
        {
            var text = Edit.Texts[i];
            var bar = BarOf(i, text);
            bool selected = text == Selected;
            dc.DrawRoundedRectangle(selected ? TextBarBrush : TextBarDimBrush, selected ? new Pen(Brushes.White, 1.5) : null, bar, 5, 5);
            if (bar.Width > 24)
            {
                var name = Label(string.IsNullOrWhiteSpace(text.Text) ? "(empty)" : text.Text.ReplaceLineEndings(" "), 11.5, Brushes.White, dip);
                name.MaxTextWidth = bar.Width - 14;
                name.MaxLineCount = 1;
                name.Trimming = TextTrimming.CharacterEllipsis;
                dc.DrawText(name, new Point(bar.X + 7, bar.Y + (LaneHeight - name.Height) / 2));
            }
            if (selected)
            {
                var grip = new Pen(Brushes.White, 2);
                dc.DrawLine(grip, new Point(bar.Left + 3, bar.Top + 6), new Point(bar.Left + 3, bar.Bottom - 6));
                dc.DrawLine(grip, new Point(bar.Right - 3, bar.Top + 6), new Point(bar.Right - 3, bar.Bottom - 6));
            }
        }

        // Playhead on top of everything.
        double px = Math.Round(X(Position)) + 0.5;
        dc.DrawLine(new Pen(Brushes.White, 1.5), new Point(px, 4), new Point(px, ActualHeight));
        var knob = new StreamGeometry();
        using (var g = knob.Open())
        {
            g.BeginFigure(new Point(px - 6, 0), true, true);
            g.LineTo(new Point(px + 6, 0), true, false);
            g.LineTo(new Point(px, 8), true, false);
        }
        dc.DrawGeometry(Brushes.White, null, knob);
    }

    static void DrawGrip(DrawingContext dc, double x, bool left)
    {
        var grip = new Rect(left ? x - 5 : x - 3, TrackTop - 2, 8, TrackHeight + 4);
        dc.DrawRoundedRectangle(TrimBrush, null, grip, 3, 3);
        var notch = new Pen(new SolidColorBrush(Color.FromRgb(0x5A, 0x44, 0x00)), 1.5);
        dc.DrawLine(notch, new Point(grip.X + 4, TrackTop + 10), new Point(grip.X + 4, TrackTop + TrackHeight - 10));
    }

    static FormattedText Label(string text, double size, Brush brush, double dip) =>
        new(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), size, brush, dip);

    /// <summary>"1:05.3" (or "1:05" without tenths).</summary>
    public static string FormatTime(TimeSpan time, bool tenths = true)
    {
        if (time < TimeSpan.Zero)
            time = TimeSpan.Zero;
        string seconds = tenths ? $"{time.Seconds + time.Milliseconds / 1000.0:00.0}" : $"{time.Seconds:00}";
        return time.TotalHours >= 1 ? $"{(int)time.TotalHours}:{time.Minutes:00}:{seconds}" : $"{(int)time.TotalMinutes}:{seconds}";
    }

    /// <summary>Reads "1:05.3", "65.3" or "1:00:05"; null if it isn't a time.</summary>
    public static TimeSpan? ParseTime(string text)
    {
        var parts = text.Trim().Split(':');
        if (parts.Length is < 1 or > 3)
            return null;
        double total = 0;
        foreach (var part in parts)
        {
            if (!double.TryParse(part, NumberStyles.Float, CultureInfo.InvariantCulture, out double value) || value < 0)
                return null;
            total = total * 60 + value;
        }
        return TimeSpan.FromSeconds(total);
    }

    // ---- mouse --------------------------------------------------------------------------------

    (Drag, TextOverlay?) HitTest(Point p)
    {
        for (int i = Edit.Texts.Count - 1; i >= 0; i--)
        {
            var bar = BarOf(i, Edit.Texts[i]);
            if (!new Rect(bar.X - Grip / 2, bar.Y, bar.Width + Grip, bar.Height).Contains(p))
                continue;
            var drag = Math.Abs(p.X - bar.Left) <= Grip ? Drag.ResizeStart : Math.Abs(p.X - bar.Right) <= Grip ? Drag.ResizeEnd : Drag.Move;
            return (drag, Edit.Texts[i]);
        }
        if (p.Y >= TrackTop - 2 && p.Y <= TrackTop + TrackHeight + 2)
        {
            if (Math.Abs(p.X - X(Edit.TrimStart)) <= Grip)
                return (Drag.TrimStart, null);
            if (Math.Abs(p.X - X(TrimEnd)) <= Grip)
                return (Drag.TrimEnd, null);
        }
        return (Drag.Scrub, null);
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        if (Duration.Ticks <= 0)
            return;
        var p = e.GetPosition(this);
        (_drag, _dragText) = HitTest(p);
        _pressedAt = p;
        _moved = false;
        if (_dragText is not null)
        {
            Selected = _dragText;
            SelectionChanged?.Invoke(_dragText);
            _grabOffset = TimeAt(p.X) - _dragText.Start;
            _grabLength = _dragText.End - _dragText.Start;
        }
        else if (_drag == Drag.Scrub)
            Seek?.Invoke(TimeAt(p.X));
        CaptureMouse();
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        var p = e.GetPosition(this);
        if (_drag == Drag.None || !IsMouseCaptured)
        {
            var (hover, _) = HitTest(p);
            Cursor = hover is Drag.TrimStart or Drag.TrimEnd or Drag.ResizeStart or Drag.ResizeEnd ? Cursors.SizeWE
                : hover == Drag.Move ? Cursors.Hand : Cursors.Arrow;
            return;
        }
        if (!_moved && Math.Abs(p.X - _pressedAt.X) < 3)
            return;
        if (!_moved && _drag != Drag.Scrub)
            EditStarting?.Invoke($"timeline-{Guid.NewGuid()}");
        _moved = true;

        var at = SnapToPlayhead(TimeAt(p.X), p.X);
        var min = TextOverlay.MinimumLength;
        switch (_drag)
        {
            case Drag.Scrub:
                Seek?.Invoke(TimeAt(p.X));
                return;
            case Drag.TrimStart:
                Edit.TrimStart = Clamp(at, TimeSpan.Zero, TrimEnd - min);
                Seek?.Invoke(Edit.TrimStart);
                break;
            case Drag.TrimEnd:
                var end = Clamp(at, Edit.TrimStart + min, Duration);
                Edit.TrimEnd = end >= Duration ? null : end;
                Seek?.Invoke(end);
                break;
            case Drag.Move when _dragText is not null:
                var start = Clamp(SnapToPlayhead(TimeAt(p.X) - _grabOffset, X(TimeAt(p.X) - _grabOffset)), TimeSpan.Zero, Duration - _grabLength);
                _dragText.Start = start;
                _dragText.End = start + _grabLength;
                break;
            case Drag.ResizeStart when _dragText is not null:
                _dragText.Start = Clamp(at, TimeSpan.Zero, _dragText.End - min);
                break;
            case Drag.ResizeEnd when _dragText is not null:
                _dragText.End = Clamp(at, _dragText.Start + min, Duration);
                break;
        }
        Edited?.Invoke();
        InvalidateVisual();
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        // A click on a text that isn't on screen at the playhead shows it.
        if (!_moved && _dragText is not null && (Position < _dragText.Start || Position >= _dragText.End))
            Seek?.Invoke(_dragText.Start);
        _drag = Drag.None;
        _dragText = null;
        ReleaseMouseCapture();
    }

    /// <summary>Edges let go of exactly at the playhead when dragged close to it.</summary>
    TimeSpan SnapToPlayhead(TimeSpan time, double x) => Math.Abs(x - X(Position)) <= Snap ? Position : time;

    static TimeSpan Clamp(TimeSpan value, TimeSpan min, TimeSpan max) => value < min ? min : value > max ? max : value;

    static Brush Frozen(Brush brush)
    {
        brush.Freeze();
        return brush;
    }
}
