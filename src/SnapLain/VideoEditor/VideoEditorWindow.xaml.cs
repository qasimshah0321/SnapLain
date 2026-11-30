using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using SnapLain.IO;

namespace SnapLain.VideoEditor;

/// <summary>
/// Edits a recording: text over the video and a trim. Edits are kept per recording and exported as a new
/// video next to it; the recording itself is never changed.
/// </summary>
public partial class VideoEditorWindow : Window
{
    static readonly Dictionary<string, VideoEditorWindow> Open = new(StringComparer.OrdinalIgnoreCase);

    readonly string _path;
    VideoEdit _edit;
    TimeSpan _duration, _position;
    readonly Dictionary<TextOverlay, OverlayTextElement> _elements = new();
    readonly Dictionary<TextOverlay, BlurPreview> _blurs = new();
    TextOverlay? _selected;

    // Shapes: the tool picked (drag on the video to draw), a drawing under way, or a handle being dragged (1 or 2).
    OverlayKind? _tool;
    bool _drawing;
    int _handleDrag;
    Point _shapeDragOrigin;
    bool _playing, _showing;

    readonly Stack<string> _undo = new(), _redo = new();
    string? _checkpointKey;
    DateTime _checkpointAt;

    readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromMilliseconds(30) };
    readonly DispatcherTimer _saveSoon = new() { Interval = TimeSpan.FromMilliseconds(600) };

    Point? _dragFrom;
    Point _dragCenter;
    bool _dragMoved;

    CancellationTokenSource? _export;
    string? _exported;

    ZoomRange? _selectedZoom;
    Point? _zoomDragFrom;
    Point _zoomDragCenter;
    readonly Capture.Recording.ClickLog? _clicks;

    /// <summary>Opens the editor for <paramref name="path"/>, or brings its window forward if it's already open.</summary>
    public static void OpenFile(string path, Window? owner)
    {
        if (Open.TryGetValue(path, out var existing))
        {
            if (existing.WindowState == WindowState.Minimized)
                existing.WindowState = WindowState.Normal;
            existing.Activate();
            return;
        }
        var window = new VideoEditorWindow(path);
        if (owner is { IsVisible: true })
            window.Owner = owner;
        window.Show();
    }

    VideoEditorWindow(string path)
    {
        InitializeComponent();
        Theme.WindowFit.ToWorkArea(this);
        _path = path;
        _edit = VideoEdit.Load(path);
        Open[path] = this;
        Title = $"{Path.GetFileName(path)} — SnapLain Video Editor";
        TitleText.Text = Path.GetFileName(path);
        InfoText.Text = "Opening…";

        Timeline.Edit = _edit;
        Timeline.Seek += SeekTo;
        Timeline.EditStarting += Checkpoint;
        Timeline.Edited += OnTimelineEdited;
        Timeline.SelectionChanged += Select;
        Timeline.CutSelectionChanged += _ => ShowCut();
        Timeline.ZoomSelectionChanged += SelectZoom;
        _clicks = Capture.Recording.CursorEffects.Load(path);
        Timeline.Clicks = _clicks?.Clicks.Select(c => c.Time).ToList() ?? (IReadOnlyList<TimeSpan>)Array.Empty<TimeSpan>();
        AutoZoomButton.IsEnabled = _clicks is { Clicks.Count: > 0 };
        if (!AutoZoomButton.IsEnabled)
            AutoZoomButton.ToolTip = "Zooms in on the clicks made while recording. This video has none noted (recorded before SnapLain 0.12, or no clicks).";
        _clock.Tick += (_, _) => OnClock();
        _saveSoon.Tick += (_, _) => SaveEdits();
        Stage.SizeChanged += (_, _) => UpdateSelectionFrame();
        SizeChanged += (_, _) => UpdateSelectionFrame();

        Player.Source = new Uri(path);
        // Opening paused shows the first frame; ScrubbingEnabled then shows the frame at every seek.
        Player.Play();
        Player.Pause();
    }

    // ---- loading --------------------------------------------------------------------------------

    void Player_Opened(object sender, RoutedEventArgs e)
    {
        _duration = FileDuration(_path) ?? (Player.NaturalDuration.HasTimeSpan ? Player.NaturalDuration.TimeSpan : TimeSpan.Zero);
        Stage.Width = Math.Max(2, Player.NaturalVideoWidth);
        Stage.Height = Math.Max(2, Player.NaturalVideoHeight);
        LoadingText.Visibility = Visibility.Collapsed;
        InfoText.Text = $"{Player.NaturalVideoWidth} × {Player.NaturalVideoHeight}  ·  {VideoTimeline.FormatTime(_duration)}";
        DurationText.Text = $" / {VideoTimeline.FormatTime(_duration)}";
        Timeline.Duration = _duration;

        // Edits saved earlier may refer past the end if the file changed; keep them inside the video.
        if (_edit.TrimStart >= _duration)
            _edit.TrimStart = TimeSpan.Zero;
        Rebuild();
        SeekTo(_edit.TrimStart);
    }

    /// <summary>
    /// The video's length as Media Foundation reads it from the file. The player's own figure can be cut to
    /// whole seconds, which would leave the end of the recording off the timeline and out of exports.
    /// </summary>
    static TimeSpan? FileDuration(string path)
    {
        try
        {
            using var reader = new VideoReader(path, audio: false);
            return reader.Duration > 0 ? TimeSpan.FromTicks(reader.Duration) : null;
        }
        catch (Exception ex) when (ex is COMException or IOException or InvalidDataException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    void Player_Failed(object? sender, ExceptionRoutedEventArgs e)
    {
        LoadingText.Text = $"This video couldn't be opened.\n{e.ErrorException?.Message}";
        LoadingText.Visibility = Visibility.Visible;
        InfoText.Text = "";
        ExportButton.IsEnabled = GifButton.IsEnabled = false;
    }

    void Player_Ended(object sender, RoutedEventArgs e) => Pause();

    // ---- playback ------------------------------------------------------------------------------

    TimeSpan TrimEnd => _edit.EndWithin(_duration);

    void Play_Click(object sender, RoutedEventArgs e) => TogglePlay();

    void TogglePlay()
    {
        if (_duration <= TimeSpan.Zero)
            return;
        if (_playing)
        {
            Pause();
            return;
        }
        // Plays the part that will be exported: from the trim start if the playhead is outside it or at its end.
        if (_position < _edit.TrimStart || _position >= TrimEnd - TimeSpan.FromMilliseconds(50))
            SeekTo(_edit.TrimStart);
        if (_edit.SkipCut(_position) is TimeSpan afterCut)
            SeekTo(afterCut);
        if (_position >= TrimEnd - TimeSpan.FromMilliseconds(50))
            SeekTo(_edit.TrimStart);
        ShowPlaySpeed();
        Player.Play();
        Player.Position = _position; // MediaElement forgets a position set while paused once it plays
        _playing = true;
        _clock.Start();
        ShowPlayState();
    }

    void Pause()
    {
        if (!_playing)
            return;
        Player.Pause();
        _playing = false;
        _clock.Stop();
        _position = Player.Position;
        ShowPlayState();
        ShowPosition();
    }

    /// <summary>Plays a sped-up section faster, as it will be in the export (the sound goes quiet there too).</summary>
    void ShowPlaySpeed()
    {
        double speed = _edit.SpeedAt(_position);
        if (Player.SpeedRatio != speed)
            Player.SpeedRatio = speed;
        bool muted = speed > 1;
        if (Player.IsMuted != muted)
            Player.IsMuted = muted;
    }

    void ShowPlayState()
    {
        PlayIcon.Data = (Geometry)FindResource(_playing ? "IconPause" : "IconPlay");
        PlayButton.ToolTip = _playing ? "Pause (Space)" : "Play (Space)";
    }

    void OnClock()
    {
        _position = Player.Position;
        // Playing shows the video as it will be exported: cut sections are jumped over.
        if (_edit.SkipCut(_position) is TimeSpan afterCut && afterCut < TrimEnd)
        {
            _position = afterCut;
            Player.Position = afterCut;
        }
        if (_position >= TrimEnd || _edit.SkipCut(_position) is not null)
        {
            Pause();
            SeekTo(TrimEnd);
            return;
        }
        ShowPlaySpeed();
        ShowPosition();
    }

    void SeekTo(TimeSpan time)
    {
        _position = time < TimeSpan.Zero ? TimeSpan.Zero : time > _duration ? _duration : time;
        Player.Position = _position;
        ShowPosition();
    }

    void ShowPosition()
    {
        TimeText.Text = VideoTimeline.FormatTime(_position);
        Timeline.Position = _position;
        ShowOverlays();
    }

    // ---- text on the video ------------------------------------------------------------------------

    /// <summary>Recreates the text elements from the edit, after loading or undo.</summary>
    void Rebuild()
    {
        foreach (var element in _elements.Values)
            RemoveElement(element);
        _elements.Clear();
        foreach (var blur in _blurs.Values)
            ShapeLayer.Children.Remove(blur);
        _blurs.Clear();
        foreach (var text in _edit.Texts)
            AddElement(text);
        Timeline.Edit = _edit;
        Timeline.Refresh();
        Select(_selected is null ? null : _edit.Texts.FirstOrDefault(t => t.Id == _selected.Id));
        ShowTrim();
        ShowOverlays();
        UpdateHistoryButtons();
        ShowCaptionsButton();
        ShowFrame();
    }

    /// <summary>
    /// Puts an overlay's element on the video: text over everything (it stays put while the picture zooms), a shape
    /// on the picture's layer (which zooms with it), a blur with its live preview underneath.
    /// </summary>
    OverlayTextElement AddElement(TextOverlay overlay)
    {
        var element = new OverlayTextElement(overlay) { InEditor = true };
        _elements[overlay] = element;
        if (overlay.IsShape)
        {
            if (overlay.Kind == OverlayKind.Blur)
            {
                var blur = new BlurPreview(overlay, Player);
                _blurs[overlay] = blur;
                ShapeLayer.Children.Insert(0, blur); // blurs under the arrows and boxes, as in the export
            }
            ShapeLayer.Children.Add(element);
        }
        else
        {
            OverlayLayer.Children.Insert(OverlayLayer.Children.IndexOf(SelectionFrame), element); // below the selection frame
        }
        Place(element);
        return element;
    }

    void RemoveElement(OverlayTextElement element)
    {
        if (element.Overlay.IsShape)
            ShapeLayer.Children.Remove(element);
        else
            OverlayLayer.Children.Remove(element);
        if (_blurs.Remove(element.Overlay, out var blur))
            ShapeLayer.Children.Remove(blur);
    }

    void Place(OverlayTextElement element)
    {
        element.InvalidateMeasure();
        element.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var at = element.TopLeft;
        Canvas.SetLeft(element, at.X);
        Canvas.SetTop(element, at.Y);
        if (_blurs.TryGetValue(element.Overlay, out var blur))
            blur.Refresh();
    }

    /// <summary>Shows each text as it will look at the playhead. The selected one stays faintly visible while paused, to edit it.</summary>
    void ShowOverlays()
    {
        foreach (var (text, element) in _elements)
        {
            double opacity = text.OpacityAt(_position);
            if (text == _selected && !_playing)
                opacity = Math.Max(opacity, 0.45);
            element.Opacity = opacity;
            element.IsHitTestVisible = opacity > 0;
            // A blur is all or nothing: shown fully whenever it's on screen (or selected), never half.
            if (_blurs.TryGetValue(text, out var blur))
                blur.Visibility = opacity > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        ShowZoom();
        UpdateSelectionFrame();
    }

    void UpdateSelectionFrame()
    {
        if (_selected is null || !_elements.TryGetValue(_selected, out var element) || _playing)
        {
            SelectionFrame.Visibility = Handle1.Visibility = Handle2.Visibility = Visibility.Collapsed;
            return;
        }
        // Keep the frame about 1.5 screen pixels wide whatever the video's size on screen.
        double scale = OverlayLayer.TranslatePoint(new Point(100, 0), this).X - OverlayLayer.TranslatePoint(new Point(0, 0), this).X;
        scale = scale > 0 ? scale / 100 : 1;
        double pad = 6 / scale;
        SelectionFrame.StrokeThickness = 2 / scale;
        SelectionFrame.RadiusX = SelectionFrame.RadiusY = 4 / scale;
        Rect box;
        if (_selected.IsShape)
        {
            // A shape is on the zoomed layer: its frame and handles go where it shows.
            var toOverlay = ShapeLayer.RenderTransform;
            box = toOverlay.TransformBounds(_selected.Bounds);
            PlaceHandle(Handle1, toOverlay.Transform(new Point(_selected.X1, _selected.Y1)), scale);
            PlaceHandle(Handle2, toOverlay.Transform(new Point(_selected.X2, _selected.Y2)), scale);
            if (_selected.Kind == OverlayKind.Arrow)
                box = Rect.Inflate(box, 4 / scale, 4 / scale);
        }
        else
        {
            box = new Rect(Canvas.GetLeft(element), Canvas.GetTop(element), element.DesiredSize.Width, element.DesiredSize.Height);
            Handle1.Visibility = Handle2.Visibility = Visibility.Collapsed;
        }
        SelectionFrame.Width = box.Width + pad * 2;
        SelectionFrame.Height = box.Height + pad * 2;
        Canvas.SetLeft(SelectionFrame, box.X - pad);
        Canvas.SetTop(SelectionFrame, box.Y - pad);
        // An arrow is easier to see without a box round it: its two handles show it's selected.
        SelectionFrame.Visibility = _selected.Kind == OverlayKind.Arrow ? Visibility.Collapsed : Visibility.Visible;
    }

    static void PlaceHandle(System.Windows.Shapes.Ellipse handle, Point at, double scale)
    {
        double size = 12 / scale;
        handle.Width = handle.Height = size;
        handle.StrokeThickness = 2 / scale;
        Canvas.SetLeft(handle, at.X - size / 2);
        Canvas.SetTop(handle, at.Y - size / 2);
        handle.Visibility = Visibility.Visible;
    }

    void Overlay_MouseDown(object sender, MouseButtonEventArgs e)
    {
        // A selected shape's handle: reshape it.
        if ((e.OriginalSource == Handle1 || e.OriginalSource == Handle2) && _selected is { IsShape: true })
        {
            Pause();
            Checkpoint($"shape-point-{Guid.NewGuid()}");
            _handleDrag = e.OriginalSource == Handle1 ? 1 : 2;
            OverlayLayer.CaptureMouse();
            e.Handled = true;
            return;
        }
        // A shape tool is picked: drag out a new shape from here.
        if (_tool is OverlayKind kind)
        {
            StartShape(kind, ClampToPicture(e.GetPosition(ShapeLayer)));
            OverlayLayer.CaptureMouse();
            e.Handled = true;
            return;
        }
        if (_cropping)
        {
            StartCropDrag(ClampToPicture(e.GetPosition(OverlayLayer)));
            OverlayLayer.CaptureMouse();
            e.Handled = true;
            return;
        }
        var hit = (e.OriginalSource as DependencyObject)?.FindAncestor<OverlayTextElement>();
        if (hit is null && e.OriginalSource == ZoomFrame && _selectedZoom is not null)
        {
            Pause();
            _zoomDragFrom = e.GetPosition(OverlayLayer);
            _zoomDragCenter = new Point(_selectedZoom.CenterX, _selectedZoom.CenterY);
            _dragMoved = false;
            OverlayLayer.CaptureMouse();
            e.Handled = true;
            return;
        }
        if (hit is null)
        {
            if (e.ClickCount == 2)
                AddText(e.GetPosition(OverlayLayer));
            else
                Select(null);
            return;
        }
        Pause();
        Select(hit.Overlay);
        // Shapes move on the picture's layer, so a drag under a zoom moves them the right amount.
        _dragFrom = e.GetPosition(hit.Overlay.IsShape ? ShapeLayer : OverlayLayer);
        _dragCenter = new Point(hit.Overlay.CenterX, hit.Overlay.CenterY);
        _shapeDragOrigin = new Point(hit.Overlay.X1, hit.Overlay.Y1);
        _dragMoved = false;
        OverlayLayer.CaptureMouse();
        e.Handled = true;
    }

    Point ClampToPicture(Point p) => new(Math.Clamp(p.X, 0, Stage.Width), Math.Clamp(p.Y, 0, Stage.Height));

    void Overlay_MouseMove(object sender, MouseEventArgs e)
    {
        if (_cropDragFrom is not null)
        {
            DragCrop(ClampToPicture(e.GetPosition(OverlayLayer)));
            return;
        }
        if ((_drawing || _handleDrag != 0) && _selected is { IsShape: true } shape && _elements.TryGetValue(shape, out var shaped))
        {
            var p = ClampToPicture(e.GetPosition(ShapeLayer));
            // Shift keeps an arrow straight across, up, or at 45°, and a box square.
            if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
                p = Constrain(shape, _handleDrag == 1 ? new Point(shape.X2, shape.Y2) : new Point(shape.X1, shape.Y1), p);
            if (_handleDrag == 1)
                (shape.X1, shape.Y1) = (p.X, p.Y);
            else
                (shape.X2, shape.Y2) = (p.X, p.Y);
            Place(shaped);
            shaped.InvalidateVisual();
            UpdateSelectionFrame();
            ScheduleSave();
            return;
        }
        if (_dragFrom is Point shapeFrom && _selected is { IsShape: true } moving && _elements.TryGetValue(moving, out var movingElement))
        {
            var shift = e.GetPosition(ShapeLayer) - shapeFrom;
            if (!_dragMoved && shift.Length < 3)
                return;
            if (!_dragMoved)
                Checkpoint($"move-{Guid.NewGuid()}");
            _dragMoved = true;
            // The whole shape stays on the picture.
            var bounds = moving.Bounds;
            double offsetX = Math.Min(moving.X1, moving.X2) - moving.X1, offsetY = Math.Min(moving.Y1, moving.Y2) - moving.Y1;
            double left = Math.Clamp(_shapeDragOrigin.X + offsetX + shift.X, 0, Math.Max(0, Stage.Width - bounds.Width));
            double top = Math.Clamp(_shapeDragOrigin.Y + offsetY + shift.Y, 0, Math.Max(0, Stage.Height - bounds.Height));
            moving.MoveShape(left - offsetX - moving.X1, top - offsetY - moving.Y1);
            Place(movingElement);
            UpdateSelectionFrame();
            ScheduleSave();
            return;
        }
        if (_zoomDragFrom is Point zoomFrom && _selectedZoom is not null)
        {
            var moved = e.GetPosition(OverlayLayer) - zoomFrom;
            if (!_dragMoved && moved.Length < 3)
                return;
            if (!_dragMoved)
                Checkpoint($"zoom-move-{Guid.NewGuid()}");
            _dragMoved = true;
            // The box stays inside the picture: its centre can't go nearer an edge than half the box.
            double halfW = Stage.Width / _selectedZoom.Scale / 2, halfH = Stage.Height / _selectedZoom.Scale / 2;
            _selectedZoom.CenterX = Math.Clamp(_zoomDragCenter.X + moved.X, halfW, Stage.Width - halfW);
            _selectedZoom.CenterY = Math.Clamp(_zoomDragCenter.Y + moved.Y, halfH, Stage.Height - halfH);
            _selectedZoom.Auto = false;
            ShowZoom();
            ScheduleSave();
            return;
        }
        if (_dragFrom is not Point from || _selected is null || !_elements.TryGetValue(_selected, out var element))
            return;
        var delta = e.GetPosition(OverlayLayer) - from;
        if (!_dragMoved && delta.Length < 3)
            return;
        if (!_dragMoved)
            Checkpoint($"move-{Guid.NewGuid()}");
        _dragMoved = true;
        // The centre stays on the video so the text can't be lost off its edge.
        _selected.CenterX = Math.Clamp(_dragCenter.X + delta.X, 0, Stage.Width);
        _selected.CenterY = Math.Clamp(_dragCenter.Y + delta.Y, 0, Stage.Height);
        Place(element);
        UpdateSelectionFrame();
        ScheduleSave();
    }

    void Overlay_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (_drawing)
            FinishShape();
        if (_cropDragFrom is not null)
            FinishCropDrag();
        _handleDrag = 0;
        _dragFrom = null;
        _zoomDragFrom = null;
        OverlayLayer.ReleaseMouseCapture();
    }

    /// <summary>The point moved to keep a line at a multiple of 45° from <paramref name="anchor"/>, or a box square.</summary>
    static Point Constrain(TextOverlay shape, Point anchor, Point p)
    {
        var d = p - anchor;
        if (shape.Kind == OverlayKind.Arrow)
        {
            double angle = Math.Round(Math.Atan2(d.Y, d.X) / (Math.PI / 4)) * (Math.PI / 4);
            return anchor + new Vector(Math.Cos(angle), Math.Sin(angle)) * d.Length;
        }
        double side = Math.Max(Math.Abs(d.X), Math.Abs(d.Y));
        return anchor + new Vector(Math.Sign(d.X) * side, Math.Sign(d.Y) * side);
    }

    // ---- shapes: arrows, boxes, highlights and blurs --------------------------------------------------

    void ShapeTool_Click(object sender, RoutedEventArgs e) =>
        PickTool(Enum.Parse<OverlayKind>((string)((FrameworkElement)sender).Tag));

    /// <summary>Picks a shape tool (picking it again puts it down): the next drag on the video draws one.</summary>
    void PickTool(OverlayKind? kind)
    {
        if (_duration <= TimeSpan.Zero)
            return;
        _tool = _tool == kind ? null : kind;
        foreach (var button in ShapeTools.Children.OfType<Button>())
        {
            bool on = _tool is OverlayKind k && (string)button.Tag == k.ToString();
            button.BorderBrush = (Brush)FindResource(on ? "AccentBrush" : "BorderBrush");
            button.Background = on ? (Brush)FindResource("AccentSoftBrush") : Brushes.Transparent;
        }
        OverlayLayer.Cursor = _tool is null ? null : Cursors.Cross;
        if (_tool is OverlayKind picked)
        {
            Pause();
            InfoText.Text = picked switch
            {
                OverlayKind.Arrow => "Drag on the video from the tail to what the arrow points at  ·  Esc to cancel",
                OverlayKind.Blur => "Drag over what to hide: emails, names, keys  ·  Esc to cancel",
                _ => $"Drag on the video to draw the {picked.ToString().ToLowerInvariant()}  ·  Esc to cancel",
            };
        }
        else
        {
            InfoText.Text = $"{Player.NaturalVideoWidth} × {Player.NaturalVideoHeight}  ·  {VideoTimeline.FormatTime(_duration)}";
        }
    }

    /// <summary>Starts a new shape at <paramref name="at"/> (on the picture), shown from the playhead; the drag sets its other end.</summary>
    void StartShape(OverlayKind kind, Point at)
    {
        Pause();
        Checkpoint($"add-{Guid.NewGuid()}");
        // A blur usually has to hide something for the rest of the video; the others point something out for a moment.
        var start = _position < _edit.TrimStart || _position >= TrimEnd ? _edit.TrimStart : _position;
        var end = kind == OverlayKind.Blur ? TrimEnd : start + TimeSpan.FromSeconds(4) > TrimEnd ? TrimEnd : start + TimeSpan.FromSeconds(4);
        if (end - start < TextOverlay.MinimumLength)
            start = end - TimeSpan.FromSeconds(4) < _edit.TrimStart ? _edit.TrimStart : end - TimeSpan.FromSeconds(4);
        var shape = new TextOverlay
        {
            Kind = kind,
            X1 = at.X, Y1 = at.Y, X2 = at.X, Y2 = at.Y,
            Thickness = Math.Round(Math.Clamp(Stage.Height / 150, 3, 16)),
            Color = kind == OverlayKind.Highlight ? "#FFFDD835" : "#FFE53935",
            Fade = kind != OverlayKind.Blur,
            Start = start,
            End = end,
        };
        _edit.Texts.Add(shape);
        AddElement(shape);
        _drawing = true;
        _handleDrag = 2;
        Timeline.Refresh();
        Select(shape);
    }

    /// <summary>Ends drawing: a click without a drag gets a shape of a useful size there; the tool is put down.</summary>
    void FinishShape()
    {
        _drawing = false;
        if (_selected is { IsShape: true } shape && _elements.TryGetValue(shape, out var element))
        {
            if (Math.Abs(shape.X2 - shape.X1) < 8 && Math.Abs(shape.Y2 - shape.Y1) < 8)
            {
                double w = Stage.Width, h = Stage.Height;
                if (shape.Kind == OverlayKind.Arrow)
                {
                    // Pointing at the click, from below left.
                    (shape.X2, shape.Y2) = (shape.X1, shape.Y1);
                    shape.X1 = Math.Clamp(shape.X2 - w * 0.1, 0, w);
                    shape.Y1 = Math.Clamp(shape.Y2 + h * 0.12, 0, h);
                }
                else
                {
                    double bw = w * 0.18, bh = h * 0.1;
                    shape.X1 = Math.Clamp(shape.X1 - bw / 2, 0, w - bw);
                    shape.Y1 = Math.Clamp(shape.Y1 - bh / 2, 0, h - bh);
                    (shape.X2, shape.Y2) = (shape.X1 + bw, shape.Y1 + bh);
                }
            }
            if (shape.Kind != OverlayKind.Arrow)
            {
                // Corners in order, so the handles are top left and bottom right.
                var box = shape.Bounds;
                (shape.X1, shape.Y1, shape.X2, shape.Y2) = (box.Left, box.Top, box.Right, box.Bottom);
            }
            Place(element);
            element.InvalidateVisual();
            ShowProperties();
            ShowOverlays();
            Timeline.InvalidateVisual();
        }
        PickTool(null);
        ScheduleSave();
    }

    // ---- adding, selecting and changing text --------------------------------------------------------

    void AddText_Click(object sender, RoutedEventArgs e) => AddText(null);

    void AddText(Point? at)
    {
        if (_duration <= TimeSpan.Zero)
            return;
        Pause();
        Checkpoint($"add-{Guid.NewGuid()}");
        var length = TimeSpan.FromSeconds(3);
        var start = _position < _edit.TrimStart || _position >= TrimEnd ? _edit.TrimStart : _position;
        var end = start + length > TrimEnd ? TrimEnd : start + length;
        if (end - start < TextOverlay.MinimumLength)
            start = end - length < _edit.TrimStart ? _edit.TrimStart : end - length;
        var text = new TextOverlay
        {
            Text = "Your text",
            // Caption-sized and placed like a caption, unless a spot was double-clicked.
            FontSize = Math.Round(Math.Clamp(Stage.Height * 0.06, 16, 160)),
            CenterX = at?.X ?? Stage.Width / 2,
            CenterY = at?.Y ?? Stage.Height * 0.85,
            Start = start,
            End = end,
        };
        _edit.Texts.Add(text);
        AddElement(text);
        Timeline.Refresh();
        Select(text);
        if (_position < start || _position >= end)
            SeekTo(start);
        TextInput.Focus();
        TextInput.SelectAll();
        ScheduleSave();
    }

    void Select(TextOverlay? text)
    {
        _selected = text;
        Timeline.Selected = text;
        if (text is not null)
        {
            Timeline.SelectedCut = null;
            ShowCut();
            if (_selectedZoom is not null)
            {
                Timeline.SelectedZoom = null;
                SelectZoom(null);
            }
        }
        TextPanel.Visibility = text is null ? Visibility.Collapsed : Visibility.Visible;
        NoSelectionPanel.Visibility = text is null && _selectedZoom is null ? Visibility.Visible : Visibility.Collapsed;
        ShowProperties();
        ShowOverlays();
    }

    void ShowProperties()
    {
        if (_selected is not TextOverlay text)
            return;
        _showing = true;
        // Text has its words and style; a shape its line width and colour; a blur only when it shows.
        bool shape = text.IsShape, blur = text.Kind == OverlayKind.Blur, lined = text.Kind is OverlayKind.Arrow or OverlayKind.Box;
        var textOnly = shape ? Visibility.Collapsed : Visibility.Visible;
        TextInput.Visibility = BoxToggle.Visibility = BoldToggle.Visibility = textOnly;
        SizeLabel.Visibility = SizeRow.Visibility = !shape || lined ? Visibility.Visible : Visibility.Collapsed;
        ColorLabel.Visibility = Swatches.Visibility = blur ? Visibility.Collapsed : Visibility.Visible;
        FadeToggle.Visibility = blur ? Visibility.Collapsed : Visibility.Visible;
        KindLabel.Text = shape ? text.Name.ToUpperInvariant() : "TEXT";
        SizeLabel.Text = shape ? "THICKNESS" : "SIZE";
        DeleteText.Text = shape ? $"Delete {text.Name.ToLowerInvariant()}" : "Delete text";
        ShapeHint.Visibility = shape ? Visibility.Visible : Visibility.Collapsed;
        ShapeHint.Text = text.Kind switch
        {
            OverlayKind.Arrow => "Drag the arrow to move it, or its round ends to point it elsewhere. Shift keeps it straight.",
            OverlayKind.Blur => "Everything under the box is blurred in the exported video, also while it's zoomed in. Drag its corners to fit.",
            _ => "Drag it to move it, or its round corners to resize it. Shift keeps it square.",
        };
        SizeSlider.Minimum = shape ? 2 : 12;
        SizeSlider.Maximum = shape ? 40 : 200;
        SizeSlider.Value = shape ? text.Thickness : text.FontSize;
        SizeText.Text = $"{(shape ? text.Thickness : text.FontSize):0} px";
        if (TextInput.Text != text.Text)
            TextInput.Text = text.Text;
        BoxToggle.IsChecked = text.Box;
        BoldToggle.IsChecked = text.Bold;
        FadeToggle.IsChecked = text.Fade;
        StartInput.Text = VideoTimeline.FormatTime(text.Start);
        EndInput.Text = VideoTimeline.FormatTime(text.End);
        foreach (var swatch in Swatches.Children.OfType<Button>())
            swatch.BorderThickness = new Thickness(string.Equals((string)swatch.Tag, text.Color, StringComparison.OrdinalIgnoreCase) ? 3 : 0);
        _showing = false;
    }

    /// <summary>Applies a change to the selected text, as one undo step per <paramref name="key"/>.</summary>
    void Change(string key, Action<TextOverlay> change)
    {
        if (_showing || _selected is not TextOverlay text)
            return;
        Checkpoint($"{key}-{text.Id}");
        change(text);
        if (_elements.TryGetValue(text, out var element))
        {
            element.Refresh();
            Place(element);
        }
        Timeline.InvalidateVisual();
        ShowProperties();
        ShowOverlays();
        ScheduleSave();
    }

    void TextInput_Changed(object sender, TextChangedEventArgs e) => Change("text", t => t.Text = TextInput.Text);

    void Size_Changed(object sender, RoutedPropertyChangedEventArgs<double> e) => Change("size", t =>
    {
        if (t.IsShape)
            t.Thickness = Math.Round(SizeSlider.Value);
        else
            t.FontSize = Math.Round(SizeSlider.Value);
    });

    void Color_Click(object sender, RoutedEventArgs e) =>
        Change($"color-{Guid.NewGuid()}", t => t.Color = (string)((Button)sender).Tag);

    void Style_Changed(object sender, RoutedEventArgs e) => Change($"style-{Guid.NewGuid()}", t =>
    {
        t.Box = BoxToggle.IsChecked == true;
        t.Bold = BoldToggle.IsChecked == true;
        t.Fade = FadeToggle.IsChecked == true;
    });

    void Times_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            CommitTimes();
            e.Handled = true;
        }
    }

    void Times_Commit(object sender, KeyboardFocusChangedEventArgs e) => CommitTimes();

    void CommitTimes()
    {
        if (_selected is not TextOverlay text)
            return;
        var start = VideoTimeline.ParseTime(StartInput.Text) ?? text.Start;
        var end = VideoTimeline.ParseTime(EndInput.Text) ?? text.End;
        start = start > _duration - TextOverlay.MinimumLength ? _duration - TextOverlay.MinimumLength : start;
        end = end > _duration ? _duration : end < start + TextOverlay.MinimumLength ? start + TextOverlay.MinimumLength : end;
        if (start == text.Start && end == text.End)
        {
            ShowProperties(); // tidy what was typed
            return;
        }
        Change($"times-{Guid.NewGuid()}", t => { t.Start = start; t.End = end; });
    }

    void ShowFromHere_Click(object sender, RoutedEventArgs e) => Change($"times-{Guid.NewGuid()}", t =>
    {
        var length = t.End - t.Start;
        t.Start = _position;
        t.End = _position + length > _duration ? _duration : _position + length;
        if (t.End - t.Start < TextOverlay.MinimumLength)
            t.Start = t.End - TextOverlay.MinimumLength;
    });

    void DeleteText_Click(object sender, RoutedEventArgs e) => DeleteSelected();

    void DeleteSelected()
    {
        if (_selectedZoom is not null)
        {
            DeleteZoom();
            return;
        }
        if (Timeline.SelectedCut is not null)
        {
            DeleteCut();
            return;
        }
        if (_selected is not TextOverlay text)
            return;
        Checkpoint($"delete-{Guid.NewGuid()}");
        _edit.Texts.Remove(text);
        if (_elements.Remove(text, out var element))
            RemoveElement(element);
        Select(null);
        Timeline.Refresh();
        ScheduleSave();
    }

    // ---- trim -------------------------------------------------------------------------------------

    void OnTimelineEdited()
    {
        ShowTrim();
        ShowProperties();
        if (_selectedZoom is not null)
            _selectedZoom.Auto = false;
        ShowZoomProperties();
        ShowOverlays();
        ScheduleSave();
    }

    void ShowTrim()
    {
        bool trimmed = _edit.TrimStart > TimeSpan.Zero || TrimEnd < _duration;
        int cuts = _edit.Cuts.Count(c => !c.IsSpedUp), fast = _edit.Cuts.Count(c => c.IsSpedUp);
        string kept = VideoTimeline.FormatTime(_edit.KeptLength(_duration));
        var sections = new List<string>(2);
        if (cuts > 0) sections.Add($"{cuts} cut{(cuts == 1 ? "" : "s")}");
        if (fast > 0) sections.Add($"{fast} sped up");
        TrimText.Text = sections.Count > 0
            ? $"{string.Join(", ", sections)}  ·  the video is {kept} long"
            : trimmed
                ? $"Keeps {VideoTimeline.FormatTime(_edit.TrimStart)} – {VideoTimeline.FormatTime(TrimEnd)}  ({kept})"
                : "Whole recording";
        ResetTrimButton.IsEnabled = trimmed || sections.Count > 0;
        ShowCut();
    }

    // ---- cutting out a section, or speeding it up ------------------------------------------------

    static readonly TimeSpan NewCutLength = TimeSpan.FromSeconds(2);
    static readonly TimeSpan NewSpeedUpLength = TimeSpan.FromSeconds(6);
    const double NewSpeed = 4;

    void CutHere_Click(object sender, RoutedEventArgs e) => CutHere();
    void SpeedUpHere_Click(object sender, RoutedEventArgs e) => CutHere(NewSpeed);

    /// <summary>
    /// Cuts out a short section from the playhead (or, with a <paramref name="speed"/>, speeds one up), selected so
    /// its ends can be dragged to fit.
    /// </summary>
    void CutHere(double speed = 0)
    {
        if (_duration <= TimeSpan.Zero)
            return;
        Pause();
        var length = speed > 1 ? NewSpeedUpLength : NewCutLength;
        var start = _position;
        var end = start + length > _duration ? _duration : start + length;
        if (end - start < CutRange.MinimumLength)
            start = end - length < TimeSpan.Zero ? TimeSpan.Zero : end - length;
        Checkpoint($"cut-{Guid.NewGuid()}");
        var cut = new CutRange { Start = start, End = end, Speed = speed };
        _edit.Cuts.Add(cut);
        Select(null);
        Timeline.SelectedCut = cut;
        Timeline.InvalidateVisual();
        OnTimelineEdited();
    }

    /// <summary>The selected section is left out (0) or played faster (2, 4, 8).</summary>
    void CutSpeed_Click(object sender, RoutedEventArgs e)
    {
        if (Timeline.SelectedCut is not CutRange cut || sender is not FrameworkElement { Tag: string tag }
            || !double.TryParse(tag, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double speed)
            || cut.Speed == speed)
            return;
        Checkpoint($"cut-speed-{cut.Id}");
        cut.Speed = speed;
        Timeline.InvalidateVisual();
        OnTimelineEdited();
    }

    void DeleteCut_Click(object sender, RoutedEventArgs e) => DeleteCut();

    void DeleteCut()
    {
        if (Timeline.SelectedCut is not CutRange cut)
            return;
        Checkpoint($"uncut-{Guid.NewGuid()}");
        _edit.Cuts.Remove(cut);
        Timeline.SelectedCut = null;
        Timeline.InvalidateVisual();
        OnTimelineEdited();
    }

    /// <summary>The selected section's times in the side panel, or nothing when no section is selected.</summary>
    void ShowCut()
    {
        if (Timeline.SelectedCut is not CutRange cut || !_edit.Cuts.Contains(cut))
        {
            CutPanel.Visibility = Visibility.Collapsed;
            return;
        }
        CutPanel.Visibility = Visibility.Visible;
        string times = $"{VideoTimeline.FormatTime(cut.Start)} – {VideoTimeline.FormatTime(cut.End)}  ({VideoTimeline.FormatTime(cut.End - cut.Start)})";
        if (cut.IsSpedUp)
        {
            CutLabel.Text = "SPED UP SECTION";
            CutText.Text = $"{times} plays {cut.Speed:0}× as fast, in {VideoTimeline.FormatTime((cut.End - cut.Start) / cut.Speed)}, with no sound.";
            CutDeleteText.Text = "Normal speed";
        }
        else
        {
            CutLabel.Text = "CUT SELECTED";
            CutText.Text = $"{times} is left out.";
            CutDeleteText.Text = "Put it back";
        }
        foreach (var button in CutSpeeds.Children.OfType<Button>())
        {
            bool on = double.TryParse((string)button.Tag, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double s)
                && (s == cut.Speed || s == 0 && !cut.IsSpedUp);
            button.BorderBrush = (Brush)FindResource(on ? "AccentBrush" : "BorderBrush");
            button.Background = on ? (Brush)FindResource("AccentSoftBrush") : Brushes.Transparent;
        }
    }

    void TrimStartHere_Click(object sender, RoutedEventArgs e) => TrimStartHere();
    void TrimEndHere_Click(object sender, RoutedEventArgs e) => TrimEndHere();

    void TrimStartHere()
    {
        if (_position >= TrimEnd - TextOverlay.MinimumLength)
            return;
        Checkpoint($"trim-{Guid.NewGuid()}");
        _edit.TrimStart = _position;
        Timeline.InvalidateVisual();
        OnTimelineEdited();
    }

    void TrimEndHere()
    {
        if (_position <= _edit.TrimStart + TextOverlay.MinimumLength)
            return;
        Checkpoint($"trim-{Guid.NewGuid()}");
        _edit.TrimEnd = _position >= _duration ? null : _position;
        Timeline.InvalidateVisual();
        OnTimelineEdited();
    }

    void ResetTrim_Click(object sender, RoutedEventArgs e)
    {
        Checkpoint($"trim-{Guid.NewGuid()}");
        _edit.TrimStart = TimeSpan.Zero;
        _edit.TrimEnd = null;
        _edit.Cuts.Clear();
        Timeline.SelectedCut = null;
        Timeline.InvalidateVisual();
        OnTimelineEdited();
    }

    // ---- zoom ----------------------------------------------------------------------------------------

    void AddZoom_Click(object sender, RoutedEventArgs e) => AddZoom();

    /// <summary>
    /// Zooms in for a few seconds from the playhead: on the nearest click if one was made around then, else on
    /// the middle of the picture. Selected, so its box can be dragged to the spot wanted.
    /// </summary>
    void AddZoom()
    {
        if (_duration <= TimeSpan.Zero)
            return;
        Pause();
        var start = _position >= _duration - ZoomRange.MinimumLength ? _duration - TimeSpan.FromSeconds(3) : _position;
        if (start < TimeSpan.Zero)
            start = TimeSpan.Zero;
        var end = start + TimeSpan.FromSeconds(3) > _duration ? _duration : start + TimeSpan.FromSeconds(3);
        double x = Stage.Width / 2, y = Stage.Height / 2;
        if (_clicks?.Clicks.Where(c => Math.Abs((c.Time - _position).TotalSeconds) < 2).OrderBy(c => Math.Abs((c.Time - _position).Ticks)).FirstOrDefault() is { } near)
        {
            x = near.X * Stage.Width / Math.Max(1, _clicks.Width);
            y = near.Y * Stage.Height / Math.Max(1, _clicks.Height);
        }
        Checkpoint($"zoom-add-{Guid.NewGuid()}");
        var zoom = new ZoomRange { Start = start, End = end, Scale = 2 };
        double halfW = Stage.Width / zoom.Scale / 2, halfH = Stage.Height / zoom.Scale / 2;
        zoom.CenterX = Math.Clamp(x, halfW, Stage.Width - halfW);
        zoom.CenterY = Math.Clamp(y, halfH, Stage.Height - halfH);
        _edit.Zooms.Add(zoom);
        Select(null);
        Timeline.SelectedCut = null;
        ShowCut();
        Timeline.SelectedZoom = zoom;
        SelectZoom(zoom);
        Timeline.InvalidateVisual();
        SeekTo(start + TimeSpan.FromTicks(Math.Min(ZoomRange.EaseTime.Ticks, (end - start).Ticks / 2)));
        ScheduleSave();
    }

    /// <summary>Replaces the zooms Auto zoom made before (zooms placed by hand stay) with one per run of clicks.</summary>
    void AutoZoom_Click(object sender, RoutedEventArgs e)
    {
        if (_clicks is not { Clicks.Count: > 0 } || _duration <= TimeSpan.Zero)
            return;
        Pause();
        Checkpoint($"zoom-auto-{Guid.NewGuid()}");
        _edit.Zooms.RemoveAll(z => z.Auto);
        var made = AutoZoom.FromClicks(_clicks, (int)Stage.Width, (int)Stage.Height, _duration);
        // Hand-placed zooms win where they overlap.
        made.RemoveAll(z => _edit.Zooms.Any(h => z.Start < h.End && h.Start < z.End));
        _edit.Zooms.AddRange(made);
        _edit.Zooms.Sort((a, b) => a.Start.CompareTo(b.Start));
        Timeline.SelectedZoom = null;
        SelectZoom(null);
        Timeline.InvalidateVisual();
        InfoText.Text = made.Count == 0 ? "No zooms added: every click is already covered by a zoom"
            : $"Added {made.Count} zoom{(made.Count == 1 ? "" : "s")} on {_clicks.Clicks.Count} click{(_clicks.Clicks.Count == 1 ? "" : "s")}  ·  press Space to watch";
        ScheduleSave();
    }

    void SelectZoom(ZoomRange? zoom)
    {
        _selectedZoom = zoom;
        if (zoom is not null)
        {
            if (_selected is not null)
            {
                _selected = null;
                Timeline.Selected = null;
                TextPanel.Visibility = Visibility.Collapsed;
            }
            Timeline.SelectedCut = null;
            ShowCut();
        }
        ZoomPanel.Visibility = zoom is null ? Visibility.Collapsed : Visibility.Visible;
        NoSelectionPanel.Visibility = zoom is null && _selected is null ? Visibility.Visible : Visibility.Collapsed;
        ShowZoomProperties();
        ShowOverlays();
    }

    void ShowZoomProperties()
    {
        if (_selectedZoom is not ZoomRange zoom)
            return;
        _showing = true;
        ZoomScaleSlider.Value = zoom.Scale;
        ZoomScaleText.Text = $"{zoom.Scale:0.0}×";
        ZoomTimesText.Text = $"{VideoTimeline.FormatTime(zoom.Start)} – {VideoTimeline.FormatTime(zoom.End)}  ({VideoTimeline.FormatTime(zoom.End - zoom.Start)})";
        _showing = false;
    }

    void ZoomScale_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_showing || _selectedZoom is not ZoomRange zoom)
            return;
        Checkpoint($"zoom-scale-{zoom.Id}");
        zoom.Scale = Math.Round(ZoomScaleSlider.Value, 1);
        zoom.Auto = false;
        // A closer zoom has a smaller box: keep it inside the picture.
        double halfW = Stage.Width / zoom.Scale / 2, halfH = Stage.Height / zoom.Scale / 2;
        zoom.CenterX = Math.Clamp(zoom.CenterX, halfW, Stage.Width - halfW);
        zoom.CenterY = Math.Clamp(zoom.CenterY, halfH, Stage.Height - halfH);
        ShowZoomProperties();
        Timeline.InvalidateVisual();
        ShowZoom();
        ScheduleSave();
    }

    void DeleteZoom_Click(object sender, RoutedEventArgs e) => DeleteZoom();

    void DeleteZoom()
    {
        if (_selectedZoom is not ZoomRange zoom)
            return;
        Checkpoint($"zoom-delete-{Guid.NewGuid()}");
        _edit.Zooms.Remove(zoom);
        Timeline.SelectedZoom = null;
        SelectZoom(null);
        Timeline.InvalidateVisual();
        ScheduleSave();
    }

    /// <summary>
    /// The picture as it will be exported: zoomed in where a zoom is. While a zoom is selected and paused, the
    /// whole picture shows instead, with the zoom's box on it to drag.
    /// </summary>
    void ShowZoom()
    {
        bool editing = _selectedZoom is not null && !_playing || _cropping; // a crop is chosen on the whole picture
        var view = editing ? ZoomView.Whole : ZoomView.At(_edit.Zooms, _position, Stage.Width, Stage.Height);
        PlayerHost.RenderTransform = view.IsWhole ? Transform.Identity
            : new MatrixTransform(view.Scale, 0, 0, view.Scale, -view.X * view.Scale, -view.Y * view.Scale);
        ShapeLayer.RenderTransform = PlayerHost.RenderTransform; // shapes and blurs zoom with the picture

        if (!editing || _selectedZoom is not ZoomRange zoom)
        {
            ZoomFrame.Visibility = ZoomShade.Visibility = Visibility.Collapsed;
            return;
        }
        double w = Stage.Width / zoom.Scale, h = Stage.Height / zoom.Scale;
        var box = new Rect(Math.Clamp(zoom.CenterX - w / 2, 0, Stage.Width - w), Math.Clamp(zoom.CenterY - h / 2, 0, Stage.Height - h), w, h);
        double scale = OverlayLayer.TranslatePoint(new Point(100, 0), this).X - OverlayLayer.TranslatePoint(new Point(0, 0), this).X;
        scale = scale > 0 ? scale / 100 : 1;
        ZoomFrame.StrokeThickness = 2 / scale;
        ZoomFrame.StrokeDashArray = new DoubleCollection { 4, 3 };
        ZoomFrame.Width = box.Width;
        ZoomFrame.Height = box.Height;
        Canvas.SetLeft(ZoomFrame, box.X);
        Canvas.SetTop(ZoomFrame, box.Y);
        ZoomShade.Data = new CombinedGeometry(GeometryCombineMode.Exclude, new RectangleGeometry(new Rect(0, 0, Stage.Width, Stage.Height)), new RectangleGeometry(box));
        ZoomFrame.Visibility = ZoomShade.Visibility = Visibility.Visible;
    }

    // ---- crop and export size -------------------------------------------------------------------------

    bool _cropping;
    Point? _cropDragFrom;
    bool _cropMoving;
    CropArea? _cropBefore;

    /// <summary>The smallest crop that's kept; a smaller drag leaves the crop as it was.</summary>
    const int MinimumCrop = 16;

    void Crop_Click(object sender, RoutedEventArgs e)
    {
        if (_cropping)
            EndCrop();
        else
            StartCrop();
    }

    /// <summary>Crop mode: the whole picture shows, and a drag on it chooses the part to keep.</summary>
    void StartCrop()
    {
        if (_duration <= TimeSpan.Zero || _cropping)
            return;
        Pause();
        PickTool(null);
        Select(null);
        _cropping = true;
        OverlayLayer.Cursor = Cursors.Cross;
        ShowZoom();
        ShowFrame();
    }

    void EndCrop()
    {
        if (!_cropping)
            return;
        _cropping = false;
        _cropDragFrom = null;
        OverlayLayer.Cursor = null;
        ShowZoom();
        ShowFrame();
    }

    Rect CropRect(CropArea crop) => new(crop.X, crop.Y, crop.Width, crop.Height);

    void StartCropDrag(Point p)
    {
        _cropDragFrom = p;
        _cropBefore = _edit.Crop;
        // Inside the crop moves it; anywhere else draws a new one.
        _cropMoving = _edit.Crop is { } crop && CropRect(crop).Contains(p);
    }

    void DragCrop(Point p)
    {
        if (_cropDragFrom is not Point from || (p - from).Length < 3 && _edit.Crop == _cropBefore)
            return;
        if (_edit.Crop == _cropBefore)
            Checkpoint($"crop-{Guid.NewGuid()}");
        double w = Stage.Width, h = Stage.Height;
        if (_cropMoving && _cropBefore is { } before)
        {
            double x = Math.Clamp(before.X + p.X - from.X, 0, w - before.Width), y = Math.Clamp(before.Y + p.Y - from.Y, 0, h - before.Height);
            _edit.Crop = before with { X = (int)Math.Round(x), Y = (int)Math.Round(y) };
        }
        else
        {
            var r = new Rect(from, p);
            _edit.Crop = new CropArea((int)Math.Round(r.X), (int)Math.Round(r.Y), Math.Max(1, (int)Math.Round(r.Width)), Math.Max(1, (int)Math.Round(r.Height)));
        }
        ShowFrame();
    }

    void FinishCropDrag()
    {
        _cropDragFrom = null;
        if (_edit.Crop is { } crop && (crop.Width < MinimumCrop || crop.Height < MinimumCrop))
            _edit.Crop = _cropBefore; // too small to mean it: a click, or a slip
        // The whole picture isn't a crop.
        if (_edit.Crop is { X: <= 0, Y: <= 0 } all && all.Width >= (int)Stage.Width && all.Height >= (int)Stage.Height)
            _edit.Crop = null;
        ShowFrame();
        ScheduleSave();
    }

    void ExportSize_Click(object sender, RoutedEventArgs e)
    {
        var layout = OutputFrame.Resolve(_edit.Crop is null ? null : new OutputFrame(_edit.Crop), (int)Stage.Width & ~1, (int)Stage.Height & ~1);
        var menu = new ContextMenu { PlacementTarget = ExportSizeButton, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        void Add(string header, int? height)
        {
            var item = new MenuItem { Header = header, IsChecked = _edit.ExportHeight == height };
            item.Click += (_, _) =>
            {
                Checkpoint($"export-size-{Guid.NewGuid()}");
                _edit.ExportHeight = height;
                ShowFrame();
                ScheduleSave();
            };
            menu.Items.Add(item);
        }
        Add($"Full size ({layout.Width} × {layout.Height})", null);
        // Only sizes smaller than the picture: a video is never blown up.
        foreach (int height in OutputFrame.Heights.Where(h => h < layout.Height))
            Add($"{height}p ({Math.Max(2, (int)Math.Round((double)layout.Width * height / layout.Height)) & ~1} × {height})", height);
        if (_edit.Crop is not null)
        {
            menu.Items.Add(new Separator());
            var uncrop = new MenuItem { Header = "Remove the crop" };
            uncrop.Click += (_, _) =>
            {
                Checkpoint($"uncrop-{Guid.NewGuid()}");
                _edit.Crop = null;
                ShowFrame();
                ScheduleSave();
            };
            menu.Items.Add(uncrop);
        }
        menu.IsOpen = true;
    }

    /// <summary>The crop on the video (dimmed outside it) and the size the export comes out at.</summary>
    void ShowFrame()
    {
        double w = Stage.Width, h = Stage.Height;
        var crop = _edit.Crop is { } c ? Rect.Intersect(CropRect(c), new Rect(0, 0, w, h)) : (Rect?)null;
        if (crop is Rect box && !box.IsEmpty)
        {
            CropShade.Data = new CombinedGeometry(GeometryCombineMode.Exclude, new RectangleGeometry(new Rect(0, 0, w, h)), new RectangleGeometry(box));
            CropShade.Fill = new SolidColorBrush(Color.FromArgb(_cropping ? (byte)0xA0 : (byte)0x70, 0, 0, 0));
            CropShade.Visibility = Visibility.Visible;
            double scale = OverlayLayer.TranslatePoint(new Point(100, 0), this).X - OverlayLayer.TranslatePoint(new Point(0, 0), this).X;
            scale = scale > 0 ? scale / 100 : 1;
            CropFrame.StrokeThickness = 2 / scale;
            CropFrame.StrokeDashArray = new DoubleCollection { 4, 3 };
            CropFrame.Width = box.Width;
            CropFrame.Height = box.Height;
            Canvas.SetLeft(CropFrame, box.X);
            Canvas.SetTop(CropFrame, box.Y);
            CropFrame.Visibility = _cropping ? Visibility.Visible : Visibility.Collapsed;
        }
        else
        {
            CropShade.Visibility = CropFrame.Visibility = Visibility.Collapsed;
        }

        CropButtonText.Text = _cropping ? "Done" : _edit.Crop is null ? "Crop" : "Change crop";
        CropButton.BorderBrush = (Brush)FindResource(_cropping ? "AccentBrush" : "BorderBrush");
        CropButton.Background = _cropping ? (Brush)FindResource("AccentSoftBrush") : Brushes.Transparent;
        // A height the (cropped) picture is already under doesn't shrink anything: that's still full size.
        var cropped = OutputFrame.Resolve(_edit.Crop is null ? null : new OutputFrame(_edit.Crop), (int)w & ~1, (int)h & ~1);
        ExportSizeText.Text = _edit.ExportHeight is int height && height < cropped.Height ? $"{height}p" : "Full size";
        if (_cropping)
        {
            FrameText.Text = "Drag on the video around the part to keep; drag inside the frame to move it. Enter when done.";
            return;
        }
        var layout = OutputFrame.Resolve(_edit.Frame, (int)w & ~1, (int)h & ~1);
        FrameText.Text = _edit.Frame is null
            ? $"Exports at {layout.Width} × {layout.Height}, as recorded."
            : $"Exports at {layout.Width} × {layout.Height}{(_edit.Crop is null ? "" : ", cropped")}.";
    }

    // ---- undo and saving ------------------------------------------------------------------------------

    /// <summary>
    /// Remembers the edit before a change. Changes with the same key in quick succession (typing, dragging a
    /// slider) are one step.
    /// </summary>
    void Checkpoint(string key)
    {
        var now = DateTime.UtcNow;
        bool sameStep = key == _checkpointKey && now - _checkpointAt < TimeSpan.FromSeconds(1.5);
        _checkpointKey = key;
        _checkpointAt = now;
        if (sameStep)
            return;
        _undo.Push(_edit.ToJson());
        _redo.Clear();
        UpdateHistoryButtons();
    }

    void Undo_Click(object sender, RoutedEventArgs e) => Undo();
    void Redo_Click(object sender, RoutedEventArgs e) => Redo();

    void Undo() => Restore(_undo, _redo);
    void Redo() => Restore(_redo, _undo);

    void Restore(Stack<string> from, Stack<string> to)
    {
        if (from.Count == 0)
            return;
        to.Push(_edit.ToJson());
        _edit = VideoEdit.FromJson(from.Pop());
        _checkpointKey = null;
        Timeline.SelectedCut = null;
        var zoomId = _selectedZoom?.Id;
        Rebuild();
        var zoom = _edit.Zooms.FirstOrDefault(z => z.Id == zoomId);
        Timeline.SelectedZoom = zoom;
        SelectZoom(zoom);
        ScheduleSave();
    }

    void UpdateHistoryButtons()
    {
        UndoButton.IsEnabled = _undo.Count > 0;
        RedoButton.IsEnabled = _redo.Count > 0;
    }

    void ScheduleSave()
    {
        _saveSoon.Stop();
        _saveSoon.Start();
    }

    void SaveEdits()
    {
        _saveSoon.Stop();
        if (!_edit.Save(_path))
            InfoText.Text = "Your edits couldn't be saved for next time";
    }

    // ---- export ---------------------------------------------------------------------------------------

    async void Export_Click(object sender, RoutedEventArgs e) => await ExportAsync();

    void GifButton_Click(object sender, RoutedEventArgs e)
    {
        GifMenu.PlacementTarget = GifButton;
        GifMenu.IsOpen = true;
    }

    async void ExportGif_Click(object sender, RoutedEventArgs e) =>
        await ExportAsync(gifWidth: int.Parse((string)((FrameworkElement)sender).Tag));

    /// <summary>Exports the edited video as an MP4, or as a GIF at most <paramref name="gifWidth"/> pixels wide.</summary>
    async Task ExportAsync(int? gifWidth = null)
    {
        if (_export is not null || _duration <= TimeSpan.Zero)
            return;
        Pause();
        CommitTimes();
        SaveEdits();

        var parts = _edit.KeptParts(_duration);
        if (parts.Count == 0)
        {
            ShowExportBar(exporting: false, "Everything is cut out: put a cut back or change the trim first.", failed: true);
            return;
        }
        // Text and shapes are drawn here, on the UI thread, exactly as the preview draws them; the frames are then made on a worker.
        var copy = VideoEdit.FromJson(_edit.ToJson()); // a copy: editing can go on while exporting
        var shown = copy.Texts.Where(t => parts.Any(p => t.End > p.Start && t.Start < p.End)).ToList();
        var texts = shown.Where(t => !t.IsShape && !string.IsNullOrWhiteSpace(t.Text)).Select(OverlayTextElement.Render).ToList();
        var shapes = shown.Where(t => t.Kind is OverlayKind.Arrow or OverlayKind.Box or OverlayKind.Highlight).Select(OverlayTextElement.Render).ToList();
        var blurs = shown.Where(t => t.Kind == OverlayKind.Blur && t.Bounds is { Width: >= 2, Height: >= 2 }).ToList();
        var zooms = copy.Zooms;
        bool gif = gifWidth is not null;
        string destination = CaptureLibrary.NewPath(DateTime.Now, gif ? "_edited.gif" : "_edited.mp4");

        _export = new CancellationTokenSource();
        ShowExportBar(exporting: true, "Exporting…");
        ExportButton.IsEnabled = GifButton.IsEnabled = false;
        var progress = new Progress<double>(p =>
        {
            ExportProgress.Value = p;
            ExportText.Text = $"Exporting…  {p:P0}";
        });
        var stopwatch = Stopwatch.StartNew();
        try
        {
            Directory.CreateDirectory(CaptureLibrary.Folder);
            var token = _export.Token;
            if (gifWidth is int width)
                await Task.Run(() => GifExporter.Export(_path, destination, parts, texts, width, progress, token, zooms, shapes, blurs, copy.Frame), token);
            else
                await Task.Run(() => VideoExporter.Export(_path, destination, parts, texts, progress, token, zooms, shapes, blurs, copy.Frame), token);
            _exported = destination;
            string size = gif ? $"  ·  {new FileInfo(destination).Length / 1024.0 / 1024.0:0.0} MB" : "";
            string subtitles = !gif && WriteSubtitles(destination, parts) ? "  ·  subtitles saved as .srt" : "";
            ShowExportBar(exporting: false, $"Saved as {Path.GetFileName(destination)}{size}{subtitles}  ·  {stopwatch.Elapsed.TotalSeconds:0} s");
            CaptureLibrary.NotifyChanged();
        }
        catch (OperationCanceledException)
        {
            ExportBar.Visibility = Visibility.Collapsed;
        }
        catch (Exception ex) when (ex is COMException or IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException)
        {
            ShowExportBar(exporting: false, $"The video couldn't be exported: {ex.Message}", failed: true);
        }
        finally
        {
            _export.Dispose();
            _export = null;
            ExportButton.IsEnabled = GifButton.IsEnabled = true;
        }
    }

    /// <param name="offerFile">False for a message that isn't about an exported file (no Play or Show in folder).</param>
    /// <summary>Saves the captions beside an exported video, for players and sites that show subtitles.</summary>
    bool WriteSubtitles(string video, IReadOnlyList<VideoPart> parts)
    {
        var captions = _edit.Texts.Where(t => t.Caption && !string.IsNullOrWhiteSpace(t.Text)).ToList();
        if (captions.Count == 0)
            return false;
        try
        {
            Captioner.WriteSrt(Path.ChangeExtension(video, ".srt"), captions, parts);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    // ---- captions -------------------------------------------------------------------------------------

    async void Captions_Click(object sender, RoutedEventArgs e) => await MakeCaptionsAsync();

    /// <summary>
    /// Writes down what's said and puts it on the video as captions (replacing captions made before; other
    /// text stays). Runs in the background with progress in the bar at the bottom, and can be cancelled.
    /// </summary>
    async Task MakeCaptionsAsync()
    {
        if (_export is not null || _duration <= TimeSpan.Zero)
            return;
        Pause();
        _export = new CancellationTokenSource();
        ShowExportBar(exporting: true, "Listening for speech…");
        ExportButton.IsEnabled = GifButton.IsEnabled = CaptionsButton.IsEnabled = false;
        var progress = new Progress<double>(p =>
        {
            ExportProgress.Value = p;
            ExportText.Text = $"Writing down what's said…  {p:P0}";
        });
        try
        {
            var token = _export.Token;
            var captions = await Task.Run(() => Captioner.Transcribe(_path, progress, token), token);
            if (captions.Count == 0)
            {
                ShowExportBar(exporting: false, "No speech was understood in this video.", failed: true, offerFile: false);
                return;
            }
            Checkpoint($"captions-{Guid.NewGuid()}");
            _edit.Texts.RemoveAll(t => t.Caption);
            double size = Math.Round(Math.Clamp(Stage.Height * 0.05, 16, 120));
            foreach (var caption in captions)
                _edit.Texts.Add(new TextOverlay
                {
                    Text = caption.Text,
                    Start = caption.Start,
                    End = caption.End > _duration ? _duration : caption.End,
                    CenterX = Stage.Width / 2,
                    CenterY = Stage.Height - size * 1.6,
                    FontSize = size,
                    Bold = false,
                    Fade = false,
                    Caption = true,
                });
            Select(null);
            Rebuild();
            ShowExportBar(exporting: false, $"Added {captions.Count} captions. Check them: click one on the video or timeline to correct it.", offerFile: false);
            ScheduleSave();
        }
        catch (OperationCanceledException)
        {
            ExportBar.Visibility = Visibility.Collapsed;
        }
        catch (Exception ex) when (ex is InvalidOperationException or COMException or IOException or InvalidDataException or UnauthorizedAccessException)
        {
            ShowExportBar(exporting: false, $"Captions couldn't be made: {ex.Message}", failed: true, offerFile: false);
        }
        finally
        {
            _export.Dispose();
            _export = null;
            ExportButton.IsEnabled = GifButton.IsEnabled = CaptionsButton.IsEnabled = true;
        }
    }

    void ShowCaptionsButton()
    {
        CaptionsButtonText.Text = _edit.Texts.Any(t => t.Caption) ? "Make captions again" : "Add captions";
        SilenceButtonText.Text = _edit.Cuts.Any(c => c.Silence) ? "Find silences again" : "Remove silences";
    }

    // ---- removing silences ------------------------------------------------------------------------

    async void RemoveSilences_Click(object sender, RoutedEventArgs e) => await RemoveSilencesAsync();

    /// <summary>
    /// Cuts out every long pause in the sound, as ordinary cuts on the timeline (replacing the ones made by this
    /// before; cuts made by hand stay). Each can be dragged or put back, and Undo takes them all back.
    /// </summary>
    async Task RemoveSilencesAsync()
    {
        if (_export is not null || _duration <= TimeSpan.Zero)
            return;
        Pause();
        _export = new CancellationTokenSource();
        ShowExportBar(exporting: true, "Listening for pauses…");
        ExportButton.IsEnabled = GifButton.IsEnabled = CaptionsButton.IsEnabled = SilenceButton.IsEnabled = false;
        var progress = new Progress<double>(p =>
        {
            ExportProgress.Value = p;
            ExportText.Text = $"Listening for pauses…  {p:P0}";
        });
        try
        {
            var token = _export.Token;
            var silences = await Task.Run(() => Silence.Find(_path, progress, token), token);
            Checkpoint($"silences-{Guid.NewGuid()}");
            _edit.Cuts.RemoveAll(c => c.Silence);
            var before = _edit.KeptLength(_duration);
            foreach (var (start, end) in silences)
                if (end - start >= CutRange.MinimumLength)
                    _edit.Cuts.Add(new CutRange { Start = start, End = end > _duration ? _duration : end, Silence = true });
            Timeline.SelectedCut = null;
            Timeline.InvalidateVisual();
            OnTimelineEdited();
            ShowCaptionsButton();
            int count = _edit.Cuts.Count(c => c.Silence);
            var saved = before - _edit.KeptLength(_duration);
            ShowExportBar(exporting: false, count == 0
                ? "No long pauses found: nothing was cut."
                : $"Cut {count} pause{(count == 1 ? "" : "s")}: the video is {VideoTimeline.FormatTime(saved)} shorter. Press Space to watch; Del on a cut puts it back.",
                offerFile: false);
        }
        catch (OperationCanceledException)
        {
            ExportBar.Visibility = Visibility.Collapsed;
        }
        catch (Exception ex) when (ex is COMException or IOException or InvalidDataException or InvalidOperationException)
        {
            ShowExportBar(exporting: false, ex.Message, failed: true, offerFile: false);
        }
        finally
        {
            _export.Dispose();
            _export = null;
            ExportButton.IsEnabled = GifButton.IsEnabled = CaptionsButton.IsEnabled = SilenceButton.IsEnabled = true;
        }
    }

    void ShowExportBar(bool exporting, string text, bool failed = false, bool offerFile = true)
    {
        ExportBar.Visibility = Visibility.Visible;
        ExportText.Text = text;
        ExportText.Foreground = (Brush)FindResource(failed ? "SparkBrush" : "TextBrush");
        ExportProgress.Visibility = exporting ? Visibility.Visible : Visibility.Collapsed;
        ExportProgress.Value = 0;
        CancelExportButton.Visibility = exporting ? Visibility.Visible : Visibility.Collapsed;
        bool done = !exporting && !failed && offerFile;
        PlayExportButton.Visibility = RevealExportButton.Visibility = done ? Visibility.Visible : Visibility.Collapsed;
        CloseExportBarButton.Visibility = exporting ? Visibility.Collapsed : Visibility.Visible;
    }

    void CancelExport_Click(object sender, RoutedEventArgs e) => _export?.Cancel();

    void CloseExportBar_Click(object sender, RoutedEventArgs e) => ExportBar.Visibility = Visibility.Collapsed;

    void PlayExport_Click(object sender, RoutedEventArgs e)
    {
        if (_exported is null)
            return;
        try
        {
            Process.Start(new ProcessStartInfo(_exported) { UseShellExecute = true });
        }
        catch (Win32Exception ex)
        {
            MessageBox.Show(this, $"Couldn't play the video:\n{ex.Message}", "SnapLain", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    void RevealExport_Click(object sender, RoutedEventArgs e)
    {
        if (_exported is not null)
            Process.Start("explorer.exe", $"/select,\"{_exported}\"");
    }

    // ---- keyboard and closing -------------------------------------------------------------------------

    void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        var modifiers = Keyboard.Modifiers;
        if (_cropping && Keyboard.FocusedElement is not TextBox && e.Key is Key.Enter or Key.Escape or Key.C)
        {
            EndCrop();
            e.Handled = true;
            return;
        }
        if (Keyboard.FocusedElement is TextBox box)
        {
            // Typing goes to the box; Esc leaves it.
            if (e.Key == Key.Escape)
            {
                if (box != TextInput)
                    CommitTimes();
                Keyboard.ClearFocus();
                FocusManager.SetFocusedElement(this, this);
                e.Handled = true;
            }
            // Ctrl+E exports from inside a box too, with what was typed there.
            else if (e.Key == Key.E && modifiers == ModifierKeys.Control)
            {
                if (box != TextInput)
                    CommitTimes();
                _ = ExportAsync();
                e.Handled = true;
            }
            return;
        }

        bool handled = true;
        switch (e.Key)
        {
            case Key.Z when modifiers == ModifierKeys.Control: Undo(); break;
            case Key.Z when modifiers == (ModifierKeys.Control | ModifierKeys.Shift):
            case Key.Y when modifiers == ModifierKeys.Control: Redo(); break;
            case Key.E when modifiers == ModifierKeys.Control: _ = ExportAsync(); break;
            case Key.Space: TogglePlay(); break;
            case Key.T when modifiers == ModifierKeys.None: AddText(null); break;
            case Key.Delete or Key.Back: DeleteSelected(); break;
            case Key.I when modifiers == ModifierKeys.None: TrimStartHere(); break;
            case Key.O when modifiers == ModifierKeys.None: TrimEndHere(); break;
            case Key.X when modifiers == ModifierKeys.None: CutHere(); break;
            case Key.S when modifiers == ModifierKeys.None: CutHere(NewSpeed); break;
            case Key.C when modifiers == ModifierKeys.None: StartCrop(); break;
            case Key.Z when modifiers == ModifierKeys.None: AddZoom(); break;
            case Key.A when modifiers == ModifierKeys.None: PickTool(OverlayKind.Arrow); break;
            case Key.R when modifiers == ModifierKeys.None: PickTool(OverlayKind.Box); break;
            case Key.H when modifiers == ModifierKeys.None: PickTool(OverlayKind.Highlight); break;
            case Key.B when modifiers == ModifierKeys.None: PickTool(OverlayKind.Blur); break;
            case Key.Home: Pause(); SeekTo(_edit.TrimStart); break;
            case Key.End: Pause(); SeekTo(TrimEnd); break;
            // A frame at a time, or a second with Shift.
            case Key.Left: Pause(); SeekTo(_position - Step(modifiers)); break;
            case Key.Right: Pause(); SeekTo(_position + Step(modifiers)); break;
            case Key.Escape when _tool is not null:
                PickTool(null);
                break;
            case Key.Escape:
                Select(null);
                Timeline.SelectedCut = null;
                ShowCut();
                Timeline.SelectedZoom = null;
                SelectZoom(null);
                break;
            default: handled = false; break;
        }
        e.Handled = handled;
    }

    static TimeSpan Step(ModifierKeys modifiers) =>
        modifiers.HasFlag(ModifierKeys.Shift) ? TimeSpan.FromSeconds(1) : TimeSpan.FromSeconds(1.0 / 30);

    protected override void OnClosing(CancelEventArgs e)
    {
        if (_export is not null)
        {
            if (MessageBox.Show(this, "The video is still being exported. Stop the export and close?", "SnapLain",
                    MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            {
                e.Cancel = true;
                return;
            }
            _export.Cancel();
        }
        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        CommitTimes();
        SaveEdits();
        _clock.Stop();
        Player.Close();
        Open.Remove(_path);
        base.OnClosed(e);
    }
}
