using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using SnapLain.Editor.Model;
using SnapLain.IO;
using SnapLain.Platform;
using SnapLain.Sharing;

namespace SnapLain.Editor;

public partial class EditorWindow : Window
{
    public static readonly FilePickerFileType[] OpenTypes =
    {
        new("Images and SnapLain projects") { Patterns = new[] { "*.snaplain", "*.pixora", "*.snapit", "*.png", "*.jpg", "*.jpeg", "*.gif", "*.bmp", "*.webp" } },
        FilePickerFileTypes.All,
    };

    readonly UndoStack _undo = new();
    readonly SnapDocument _document;
    readonly string _displayName;
    readonly DateTime? _capturedAt;
    string? _projectPath;
    string? _autoSavePath;
    bool _dirty;
    bool _changedSinceAutoSave;
    bool _closeConfirmed;

    /// <summary>For the XAML previewer only.</summary>
    public EditorWindow() : this(new SnapDocument(Images.FromPixels(new byte[4], 1, 1, Avalonia.Platform.PixelFormat.Bgra8888, Avalonia.Platform.AlphaFormat.Premul))) { }

    /// <param name="capturedAt">Set for fresh captures, which are kept in the screenshot folder automatically.</param>
    public EditorWindow(SnapDocument document, string? path = null, DateTime? capturedAt = null)
    {
        InitializeComponent();
        _document = document;
        _capturedAt = capturedAt;
        _changedSinceAutoSave = capturedAt is not null;
        _projectPath = path is not null && ProjectFile.IsProject(path) ? path : null;
        _displayName = path is null ? $"Capture {capturedAt ?? DateTime.Now:yyyy-MM-dd HH:mm:ss}" : Path.GetFileName(path);
        _dirty = path is null;

        Surface.Document = document;
        Surface.RequestText = () => new TextPromptWindow().ShowDialog<string?>(this);
        Surface.BeforeChange += () => _undo.Push(_document.Snapshot());
        Surface.Changed += OnDocumentChanged;
        Surface.CropRequested += area =>
        {
            _undo.Push(_document.Snapshot());
            _document.Crop(area);
            Surface.Refresh();
            OnDocumentChanged();
        };

        AddHandler(KeyDownEvent, OnPreviewKeyDown, RoutingStrategies.Tunnel);
        SelectTool(EditorTool.Arrow);
        SetColor(AnnotationCanvas.DefaultColor);
        Opened += (_, _) => Avalonia.Threading.Dispatcher.UIThread.Post(FitToWindow, Avalonia.Threading.DispatcherPriority.Loaded);
        UpdateChrome();
    }

    /// <summary>Opens a file in a new editor window, reporting errors to the user.</summary>
    public static async Task OpenFileAsync(string path, Window owner)
    {
        try
        {
            new EditorWindow(ProjectFile.Open(path), path).Show();
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or NotSupportedException or System.Text.Json.JsonException or UnauthorizedAccessException or ArgumentException)
        {
            await MessageDialog.ShowAsync(owner, $"Couldn't open {Path.GetFileName(path)}:\n{ex.Message}");
        }
    }

    /// <summary>Asks for a file to open and opens it in a new editor.</summary>
    public static async Task PickAndOpenAsync(Window owner)
    {
        var files = await owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { FileTypeFilter = OpenTypes });
        if (files.Count > 0 && files[0].TryGetLocalPath() is string path)
            await OpenFileAsync(path, owner);
    }

    /// <summary>True for an editor holding a fresh capture rather than an opened file.</summary>
    public bool IsCapture => _capturedAt is not null;

    /// <summary>
    /// Writes the capture, annotations included, to the screenshot folder as
    /// <c>SnapLain_date_time.png</c>. Later calls overwrite that file only if something changed.
    /// </summary>
    public void AutoSave()
    {
        if (_capturedAt is not DateTime takenAt || !_changedSinceAutoSave)
            return;
        try
        {
            _autoSavePath ??= CaptureLibrary.NewPath(takenAt);
            CaptureLibrary.Save(_autoSavePath, _document.Flatten());
            _changedSinceAutoSave = false;
            UpdateChrome();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _ = MessageDialog.ShowAsync(this, $"Couldn't save the capture to {CaptureLibrary.Folder}:\n{ex.Message}");
        }
    }

    void OnDocumentChanged()
    {
        _dirty = true;
        _changedSinceAutoSave = true;
        UpdateChrome();
    }

    void UpdateChrome()
    {
        string name = _projectPath is null ? _displayName : Path.GetFileName(_projectPath);
        Title = $"{(_dirty ? "• " : "")}{name} — SnapLain";
        UndoButton.IsEnabled = _undo.CanUndo;
        RedoButton.IsEnabled = _undo.CanRedo;
        string kept = _autoSavePath is null ? "" : $"   ·   Saved as {Path.GetFileName(_autoSavePath)}";
        StatusText.Text = $"{_document.PixelWidth} × {_document.PixelHeight} px   ·   {_document.ObjectCount} object(s)   ·   Tool: {Surface.Tool}{kept}";
    }

    // ---- tools & style -------------------------------------------------------------------

    void SelectTool(EditorTool tool)
    {
        foreach (var radio in ToolsBar.Children.OfType<RadioButton>())
            if ((string?)radio.Tag == tool.ToString())
                radio.IsChecked = true;
    }

    void Tool_Changed(object? sender, RoutedEventArgs e)
    {
        if (Surface is null || sender is not RadioButton { IsChecked: true, Tag: string tag })
            return;
        Surface.Tool = Enum.Parse<EditorTool>(tag);
        Surface.Cursor = new Cursor(Surface.Tool switch
        {
            EditorTool.Select => StandardCursorType.Arrow,
            EditorTool.Eraser => StandardCursorType.None, // the canvas draws the brush ring
            _ => StandardCursorType.Cross,
        });
        Surface.InvalidateVisual();
        UpdateChrome();
    }

    void Color_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { Tag: string hex })
        {
            SetColor(Annotation.ToArgb(Color.Parse(hex)));
            Surface.ApplyStyleToSelected();
        }
    }

    void SetColor(uint argb)
    {
        Surface.CurrentColor = argb;
        CurrentSwatch.Background = new SolidColorBrush(Annotation.ToColor(argb));
    }

    void Width_Changed(object? sender, RoutedEventArgs e)
    {
        if (Surface is null || sender is not RadioButton { IsChecked: true, Tag: string text })
            return;
        Surface.CurrentWidth = double.Parse(text, CultureInfo.InvariantCulture);
        Surface.ApplyStyleToSelected();
    }

    // ---- zoom ----------------------------------------------------------------------------

    void Zoom_Changed(object? sender, RangeBaseValueChangedEventArgs e)
    {
        if (ZoomText is null)
            return;
        ZoomHost.LayoutTransform = new ScaleTransform(e.NewValue, e.NewValue);
        ZoomText.Text = $"{e.NewValue:P0}";
        RenderOptions.SetBitmapInterpolationMode(Surface, e.NewValue >= 2 ? BitmapInterpolationMode.None : BitmapInterpolationMode.HighQuality);
    }

    void Fit_Click(object? sender, RoutedEventArgs e) => FitToWindow();

    void FitToWindow()
    {
        double availableW = Viewport.Bounds.Width - 60, availableH = Viewport.Bounds.Height - 60;
        if (availableW <= 0 || availableH <= 0)
            return;
        double fit = Math.Min(1, Math.Min(availableW / _document.PixelWidth, availableH / _document.PixelHeight));
        ZoomSlider.Value = Math.Max(ZoomSlider.Minimum, fit);
        ZoomText.Text = $"{ZoomSlider.Value:P0}";
    }

    // ---- commands ------------------------------------------------------------------------

    void Undo_Click(object? sender, RoutedEventArgs e) => Undo();
    void Redo_Click(object? sender, RoutedEventArgs e) => Redo();

    void Undo()
    {
        if (_undo.Undo(_document.Snapshot()) is DocumentState state)
            ApplyState(state);
    }

    void Redo()
    {
        if (_undo.Redo(_document.Snapshot()) is DocumentState state)
            ApplyState(state);
    }

    void ApplyState(DocumentState state)
    {
        _document.Restore(state);
        Surface.Refresh();
        OnDocumentChanged();
    }

    void Open_Click(object? sender, RoutedEventArgs e) => _ = PickAndOpenAsync(this);

    void Save_Click(object? sender, RoutedEventArgs e) => _ = SaveAsync();

    async Task<bool> SaveAsync()
    {
        string? path = _projectPath;
        if (path is null)
        {
            var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                FileTypeChoices = new[] { new FilePickerFileType("SnapLain project") { Patterns = new[] { "*.snaplain" } } },
                DefaultExtension = "snaplain",
                SuggestedFileName = $"Capture {DateTime.Now:yyyy-MM-dd HHmmss}",
            });
            if (file?.TryGetLocalPath() is not string chosen)
                return false;
            path = chosen;
        }
        try
        {
            ProjectFile.Save(path, _document);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            await MessageDialog.ShowAsync(this, $"Couldn't save:\n{ex.Message}");
            return false;
        }
        _projectPath = path;
        _dirty = false;
        UpdateChrome();
        return true;
    }

    void Export_Click(object? sender, RoutedEventArgs e) => _ = ExportAsync();

    async Task ExportAsync()
    {
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            FileTypeChoices = new[]
            {
                new FilePickerFileType("PNG image") { Patterns = new[] { "*.png" } },
                new FilePickerFileType("JPEG image") { Patterns = new[] { "*.jpg", "*.jpeg" } },
            },
            DefaultExtension = "png",
            SuggestedFileName = Path.GetFileNameWithoutExtension(_projectPath) ?? $"Capture {DateTime.Now:yyyy-MM-dd HHmmss}",
        });
        if (file?.TryGetLocalPath() is not string path)
            return;
        try
        {
            ProjectFile.Export(path, _document.Flatten());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            await MessageDialog.ShowAsync(this, $"Couldn't export:\n{ex.Message}");
        }
    }

    void Copy_Click(object? sender, RoutedEventArgs e) => _ = CopyToClipboardAsync();

    async Task CopyToClipboardAsync()
    {
        if (WriteShareFile() is not string file)
            return;
        StatusText.Text = await ShareService.CopyImageAsync(file) ? "Copied to clipboard." : "Couldn't copy the image to the clipboard.";
    }

    // ---- share ---------------------------------------------------------------------------

    /// <summary>File name (without extension) used when the image leaves SnapLain.</summary>
    string ShareName => Path.GetFileNameWithoutExtension(_autoSavePath ?? _projectPath)
        ?? (_capturedAt is DateTime taken ? $"SnapLain_{taken:yyyy-MM-dd_HH-mm-ss}" : Path.GetFileNameWithoutExtension(_displayName));

    void Print_Click(object? sender, RoutedEventArgs e) => _ = PrintAsync();

    async Task PrintAsync()
    {
        if (WriteShareFile() is not string file)
            return;
        StatusText.Text = await ShareService.OpenForPrintingAsync(file)
            ? "Opened in Preview. Press ⌘P there to print."
            : "Couldn't open Preview to print.";
    }

    async void Email_Click(object? sender, RoutedEventArgs e)
    {
        if (WriteShareFile() is not string file)
            return;
        StatusText.Text = "Opening Mail…";
        StatusText.Text = await ShareService.EmailAsync(file, ShareName) switch
        {
            ShareResult.Done => "Email ready in Mail.",
            _ => "Mail isn't available, so a blank message opened. Drag the image from the Finder window into it.",
        };
    }

    async void WhatsApp_Click(object? sender, RoutedEventArgs e)
    {
        if (WriteShareFile() is not string file)
            return;
        var result = await ShareService.OpenWhatsAppWithImageAsync(file);
        if (result == ShareResult.Failed)
        {
            StatusText.Text = "Couldn't copy the image for WhatsApp.";
            return;
        }
        string where = result == ShareResult.Done ? "WhatsApp" : "WhatsApp Web";
        StatusText.Text = $"Image copied. In {where}, open a chat and press ⌘V to send it.";
        MacShell.Notify("Image copied for WhatsApp", $"Open a chat in {where} and press ⌘V to send it.");
    }

    void ShowInFinder_Click(object? sender, RoutedEventArgs e)
    {
        if (WriteShareFile() is string file)
            MacShell.Reveal(file);
    }

    string? WriteShareFile()
    {
        try
        {
            return ShareService.WriteTempFile(_document.Flatten(), ShareName);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _ = MessageDialog.ShowAsync(this, $"Couldn't prepare the image:\n{ex.Message}");
            return null;
        }
    }

    // ---- keyboard ------------------------------------------------------------------------

    void OnPreviewKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Source is TextBox)
            return;

        // ⌘ on macOS; Ctrl when this build runs on Windows for UI work.
        var command = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;
        bool cmd = e.KeyModifiers.HasFlag(command);
        bool shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        e.Handled = true;
        switch (e.Key)
        {
            case Key.Z when cmd && shift: Redo(); break;
            case Key.Z when cmd: Undo(); break;
            case Key.Y when cmd: Redo(); break;
            case Key.S when cmd: _ = SaveAsync(); break;
            case Key.E when cmd: _ = ExportAsync(); break;
            case Key.C when cmd: _ = CopyToClipboardAsync(); break;
            case Key.O when cmd: _ = PickAndOpenAsync(this); break;
            case Key.P when cmd: _ = PrintAsync(); break;
            case Key.W when cmd: Close(); break;
            case Key.Delete or Key.Back: Surface.DeleteSelected(); break;
            case Key.V when !cmd: SelectTool(EditorTool.Select); break;
            case Key.A when !cmd: SelectTool(EditorTool.Arrow); break;
            case Key.L when !cmd: SelectTool(EditorTool.Line); break;
            case Key.R when !cmd: SelectTool(EditorTool.Rectangle); break;
            case Key.E: SelectTool(EditorTool.Ellipse); break;
            case Key.H when !cmd: SelectTool(EditorTool.Highlight); break;
            case Key.B when !cmd: SelectTool(EditorTool.Pixelate); break;
            case Key.N when !cmd: SelectTool(EditorTool.Step); break;
            case Key.T when !cmd: SelectTool(EditorTool.Text); break;
            case Key.X when !cmd: SelectTool(EditorTool.Eraser); break;
            case Key.C: SelectTool(EditorTool.Crop); break;
            default: e.Handled = false; break;
        }
    }

    // ---- closing -------------------------------------------------------------------------

    /// <summary>
    /// Closes the editor, keeping a capture in the screenshot folder and asking about unsaved project
    /// changes. Returns false if the user chose to keep it open.
    /// </summary>
    public async Task<bool> TryCloseAsync()
    {
        AutoSave();
        // A capture without its own project file is kept in the screenshot folder instead of prompting.
        if (_dirty && !(IsCapture && _projectPath is null))
        {
            Show();
            Activate();
            var answer = await MessageDialog.ShowAsync(this, "Save changes to this capture?", "Save", "Don't Save", "Cancel");
            if (answer is null or "Cancel" || (answer == "Save" && !await SaveAsync()))
                return false;
        }
        _closeConfirmed = true;
        Close();
        return true;
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        base.OnClosing(e);
        if (_closeConfirmed)
            return;
        // Closing may need to ask a question, which can't be awaited here: cancel, then close when answered.
        e.Cancel = true;
        _ = TryCloseAsync();
    }
}
