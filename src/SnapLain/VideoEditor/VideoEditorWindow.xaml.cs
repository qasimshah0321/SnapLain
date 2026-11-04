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
    TextOverlay? _selected;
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
        _duration = Player.NaturalDuration.HasTimeSpan ? Player.NaturalDuration.TimeSpan : TimeSpan.Zero;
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
            OverlayLayer.Children.Remove(element);
        _elements.Clear();
        foreach (var text in _edit.Texts)
        {
            var element = new OverlayTextElement(text);
            _elements[text] = element;
            OverlayLayer.Children.Insert(OverlayLayer.Children.Count - 1, element); // below the selection frame
            Place(element);
        }
        Timeline.Edit = _edit;
        Timeline.Refresh();
        Select(_selected is null ? null : _edit.Texts.FirstOrDefault(t => t.Id == _selected.Id));
        ShowTrim();
        ShowOverlays();
        UpdateHistoryButtons();
    }

    void Place(OverlayTextElement element)
    {
        element.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var at = element.TopLeft;
        Canvas.SetLeft(element, at.X);
        Canvas.SetTop(element, at.Y);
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
        }
        UpdateSelectionFrame();
    }

    void UpdateSelectionFrame()
    {
        if (_selected is null || !_elements.TryGetValue(_selected, out var element) || _playing)
        {
            SelectionFrame.Visibility = Visibility.Collapsed;
            return;
        }
        // Keep the frame about 1.5 screen pixels wide whatever the video's size on screen.
        double scale = OverlayLayer.TranslatePoint(new Point(100, 0), this).X - OverlayLayer.TranslatePoint(new Point(0, 0), this).X;
        scale = scale > 0 ? scale / 100 : 1;
        double pad = 6 / scale;
        SelectionFrame.StrokeThickness = 2 / scale;
        SelectionFrame.RadiusX = SelectionFrame.RadiusY = 4 / scale;
        SelectionFrame.Width = element.DesiredSize.Width + pad * 2;
        SelectionFrame.Height = element.DesiredSize.Height + pad * 2;
        Canvas.SetLeft(SelectionFrame, Canvas.GetLeft(element) - pad);
        Canvas.SetTop(SelectionFrame, Canvas.GetTop(element) - pad);
        SelectionFrame.Visibility = Visibility.Visible;
    }

    void Overlay_MouseDown(object sender, MouseButtonEventArgs e)
    {
        var hit = (e.OriginalSource as DependencyObject)?.FindAncestor<OverlayTextElement>();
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
        _dragFrom = e.GetPosition(OverlayLayer);
        _dragCenter = new Point(hit.Overlay.CenterX, hit.Overlay.CenterY);
        _dragMoved = false;
        OverlayLayer.CaptureMouse();
        e.Handled = true;
    }

    void Overlay_MouseMove(object sender, MouseEventArgs e)
    {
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
        _dragFrom = null;
        OverlayLayer.ReleaseMouseCapture();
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
        var element = new OverlayTextElement(text);
        _elements[text] = element;
        OverlayLayer.Children.Insert(OverlayLayer.Children.Count - 1, element);
        Place(element);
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
        }
        TextPanel.Visibility = text is null ? Visibility.Collapsed : Visibility.Visible;
        NoSelectionPanel.Visibility = text is null ? Visibility.Visible : Visibility.Collapsed;
        ShowProperties();
        ShowOverlays();
    }

    void ShowProperties()
    {
        if (_selected is not TextOverlay text)
            return;
        _showing = true;
        if (TextInput.Text != text.Text)
            TextInput.Text = text.Text;
        SizeSlider.Value = text.FontSize;
        SizeText.Text = $"{text.FontSize:0} px";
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

    void Size_Changed(object sender, RoutedPropertyChangedEventArgs<double> e) => Change("size", t => t.FontSize = Math.Round(SizeSlider.Value));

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
            OverlayLayer.Children.Remove(element);
        Select(null);
        Timeline.Refresh();
        ScheduleSave();
    }

    // ---- trim -------------------------------------------------------------------------------------

    void OnTimelineEdited()
    {
        ShowTrim();
        ShowProperties();
        ShowOverlays();
        ScheduleSave();
    }

    void ShowTrim()
    {
        bool trimmed = _edit.TrimStart > TimeSpan.Zero || TrimEnd < _duration;
        int cuts = _edit.Cuts.Count;
        string kept = VideoTimeline.FormatTime(_edit.KeptLength(_duration));
        TrimText.Text = cuts > 0
            ? $"{cuts} cut{(cuts == 1 ? "" : "s")}  ·  the video is {kept} long"
            : trimmed
                ? $"Keeps {VideoTimeline.FormatTime(_edit.TrimStart)} – {VideoTimeline.FormatTime(TrimEnd)}  ({kept})"
                : "Whole recording";
        ResetTrimButton.IsEnabled = trimmed || cuts > 0;
        ShowCut();
    }

    // ---- cutting out a section ------------------------------------------------------------------

    static readonly TimeSpan NewCutLength = TimeSpan.FromSeconds(2);

    void CutHere_Click(object sender, RoutedEventArgs e) => CutHere();

    /// <summary>Cuts out a short section from the playhead, selected so its ends can be dragged to fit.</summary>
    void CutHere()
    {
        if (_duration <= TimeSpan.Zero)
            return;
        Pause();
        var start = _position;
        var end = start + NewCutLength > _duration ? _duration : start + NewCutLength;
        if (end - start < CutRange.MinimumLength)
            start = end - NewCutLength < TimeSpan.Zero ? TimeSpan.Zero : end - NewCutLength;
        Checkpoint($"cut-{Guid.NewGuid()}");
        var cut = new CutRange { Start = start, End = end };
        _edit.Cuts.Add(cut);
        Select(null);
        Timeline.SelectedCut = cut;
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

    /// <summary>The selected cut's times in the side panel, or nothing when no cut is selected.</summary>
    void ShowCut()
    {
        if (Timeline.SelectedCut is not CutRange cut || !_edit.Cuts.Contains(cut))
        {
            CutPanel.Visibility = Visibility.Collapsed;
            return;
        }
        CutPanel.Visibility = Visibility.Visible;
        CutText.Text = $"{VideoTimeline.FormatTime(cut.Start)} – {VideoTimeline.FormatTime(cut.End)}  ({VideoTimeline.FormatTime(cut.End - cut.Start)}) is left out.";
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
        Rebuild();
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
        // Text is drawn here, on the UI thread, exactly as the preview draws it; the frames are then made on a worker.
        var texts = _edit.Texts.Where(t => !string.IsNullOrWhiteSpace(t.Text) && parts.Any(p => t.End > p.Start && t.Start < p.End))
            .Select(OverlayTextElement.Render).ToList();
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
                await Task.Run(() => GifExporter.Export(_path, destination, parts, texts, width, progress, token), token);
            else
                await Task.Run(() => VideoExporter.Export(_path, destination, parts, texts, progress, token), token);
            _exported = destination;
            string size = gif ? $"  ·  {new FileInfo(destination).Length / 1024.0 / 1024.0:0.0} MB" : "";
            ShowExportBar(exporting: false, $"Saved as {Path.GetFileName(destination)}{size}  ·  {stopwatch.Elapsed.TotalSeconds:0} s");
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

    void ShowExportBar(bool exporting, string text, bool failed = false)
    {
        ExportBar.Visibility = Visibility.Visible;
        ExportText.Text = text;
        ExportText.Foreground = (Brush)FindResource(failed ? "SparkBrush" : "TextBrush");
        ExportProgress.Visibility = exporting ? Visibility.Visible : Visibility.Collapsed;
        ExportProgress.Value = 0;
        CancelExportButton.Visibility = exporting ? Visibility.Visible : Visibility.Collapsed;
        bool done = !exporting && !failed;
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
            case Key.Home: Pause(); SeekTo(_edit.TrimStart); break;
            case Key.End: Pause(); SeekTo(TrimEnd); break;
            // A frame at a time, or a second with Shift.
            case Key.Left: Pause(); SeekTo(_position - Step(modifiers)); break;
            case Key.Right: Pause(); SeekTo(_position + Step(modifiers)); break;
            case Key.Escape:
                Select(null);
                Timeline.SelectedCut = null;
                ShowCut();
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
