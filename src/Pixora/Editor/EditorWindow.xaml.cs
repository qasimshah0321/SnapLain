using System.ComponentModel;
using System.IO;
using System.Printing;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using Pixora.Editor.Model;
using Pixora.IO;
using Pixora.Sharing;
using Pixora.Theme;

namespace Pixora.Editor;

public partial class EditorWindow : Window
{
    public const string OpenFilter = "Images and Pixora projects|*.pixora;*.snapit;*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.tif;*.tiff|All files|*.*";

    readonly UndoStack _undo = new();
    readonly ScaleTransform _zoom = new(1, 1);
    readonly SnapDocument _document;
    readonly string _displayName;
    readonly DateTime? _capturedAt;
    string? _projectPath;
    string? _autoSavePath;
    bool _dirty;
    bool _changedSinceAutoSave;

    /// <param name="capturedAt">Set for fresh captures, which are kept in the screenshot folder automatically.</param>
    public EditorWindow(SnapDocument document, string? path = null, DateTime? capturedAt = null)
    {
        InitializeComponent();
        DarkChrome.Apply(this);
        _document = document;
        _capturedAt = capturedAt;
        _changedSinceAutoSave = capturedAt is not null;
        _projectPath = path is not null && ProjectFile.IsProject(path) ? path : null;
        _displayName = path is null ? $"Capture {capturedAt ?? DateTime.Now:yyyy-MM-dd HH:mm:ss}" : Path.GetFileName(path);
        _dirty = path is null;

        Surface.LayoutTransform = _zoom;
        Surface.Document = document;

        Surface.BeforeChange += () => _undo.Push(_document.Snapshot());
        Surface.Changed += OnDocumentChanged;
        Surface.CropRequested += area =>
        {
            _undo.Push(_document.Snapshot());
            _document.Crop(area);
            Surface.Refresh();
            OnDocumentChanged();
        };

        // Menu icons take their item's text colour; the Icon style's ancestor lookup doesn't reach into the popup.
        foreach (var item in ShareMenu.Items.OfType<MenuItem>())
            if (item.Icon is System.Windows.Shapes.Path glyph)
                glyph.SetBinding(System.Windows.Shapes.Shape.StrokeProperty,
                    new System.Windows.Data.Binding(nameof(MenuItem.Foreground)) { Source = item });

        SelectTool(EditorTool.Arrow);
        SetColor(AnnotationCanvas.DefaultColor);
        Surface.KeepEditingWithin = StylePanel;
        Surface.TextContextChanged += ShowTextStyle;
        BuildFontMenu();
        ShowTextStyle();
        Loaded += (_, _) => FitToWindow();
        UpdateChrome();
    }

    /// <summary>Opens a file in a new editor window, reporting errors to the user.</summary>
    public static void OpenFile(string path, Window owner)
    {
        try
        {
            new EditorWindow(ProjectFile.Open(path), path).Show();
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or NotSupportedException or System.Text.Json.JsonException or UnauthorizedAccessException)
        {
            MessageBox.Show(owner, $"Couldn't open {Path.GetFileName(path)}:\n{ex.Message}", "Pixora", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    /// <summary>True for an editor holding a fresh capture rather than an opened file.</summary>
    public bool IsCapture => _capturedAt is not null;

    /// <summary>
    /// Writes the capture, annotations included, to the screenshot folder as
    /// <c>Pixora_date_time.png</c>. Later calls overwrite that file only if something changed.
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
            MessageBox.Show(this, $"Couldn't save the capture to {CaptureLibrary.Folder}:\n{ex.Message}", "Pixora",
                MessageBoxButton.OK, MessageBoxImage.Warning);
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
        Title = $"{(_dirty ? "• " : "")}{name} — Pixora";
        UndoButton.IsEnabled = _undo.CanUndo;
        RedoButton.IsEnabled = _undo.CanRedo;
        string kept = _autoSavePath is null ? "" : $"   ·   Saved as {Path.GetFileName(_autoSavePath)}";
        StatusText.Text = $"{_document.PixelWidth} × {_document.PixelHeight} px   ·   {_document.ObjectCount} object(s)   ·   Tool: {Surface.Tool}{kept}";
    }

    // ---- tools & style -------------------------------------------------------------------

    void SelectTool(EditorTool tool)
    {
        foreach (var radio in ToolsBar.Children.OfType<RadioButton>())
            if ((string)radio.Tag == tool.ToString())
                radio.IsChecked = true;
    }

    void Tool_Checked(object sender, RoutedEventArgs e)
    {
        if (Surface is null || sender is not RadioButton { Tag: string tag })
            return;
        Surface.Tool = Enum.Parse<EditorTool>(tag);
        ShowTextStyle();
        Surface.Cursor = Surface.Tool switch
        {
            EditorTool.Select => Cursors.Arrow,
            EditorTool.Eraser => Cursors.None, // the canvas draws the brush ring
            _ => Cursors.Cross,
        };
        Surface.InvalidateVisual();
        UpdateChrome();
    }

    void Color_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string hex })
        {
            SetColor(Annotation.ToArgb((Color)ColorConverter.ConvertFromString(hex)));
            Surface.ApplyStyleToSelected();
        }
    }

    void SetColor(uint argb)
    {
        Surface.CurrentColor = argb;
        CurrentSwatch.Background = new SolidColorBrush(Annotation.ToColor(argb));
    }

    // ---- text style ----------------------------------------------------------------------

    /// <summary>Common Windows fonts, each listed in its own typeface; ones not installed are left out.</summary>
    static readonly string[] Fonts =
    {
        "Segoe UI", "Arial", "Calibri", "Verdana", "Tahoma", "Trebuchet MS", "Georgia", "Times New Roman",
        "Cambria", "Consolas", "Courier New", "Segoe Print", "Segoe Script", "Comic Sans MS", "Impact",
    };

    static readonly double[] TextSizes = { 8, 10, 12, 14, 16, 18, 20, 24, 28, 32, 36, 40, 48, 56, 64, 72, 80, 96, 120, 144, 180, 240 };

    void BuildFontMenu()
    {
        var installed = Fonts.Where(name => System.Windows.Media.Fonts.SystemFontFamilies.Any(f => f.Source == name));
        foreach (var name in installed)
        {
            var item = new MenuItem { Header = name, FontFamily = new FontFamily(name), FontSize = 14, Tag = name, IsCheckable = false };
            item.Click += (_, _) => ApplyText(t => t.Font = name, () => Surface.CurrentFont = name);
            FontMenu.Items.Add(item);
        }
    }

    void FontButton_Click(object sender, RoutedEventArgs e)
    {
        string current = Surface.ActiveText?.FontName ?? Surface.CurrentFont;
        foreach (var item in FontMenu.Items.OfType<MenuItem>())
            item.IsChecked = (string)item.Tag == current;
        FontMenu.PlacementTarget = FontButton;
        FontMenu.IsOpen = true;
    }

    /// <summary>Shows the text controls for the Text tool or a text, set to its style (or the style new text gets).</summary>
    void ShowTextStyle()
    {
        var text = Surface.ActiveText;
        bool show = text is not null || Surface.Tool == EditorTool.Text;
        TextStylePanel.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        WidthGroup.Visibility = show ? Visibility.Collapsed : Visibility.Visible;
        ColourLabel.Visibility = show ? Visibility.Collapsed : Visibility.Visible; // room for the font controls
        if (!show)
            return;
        string font = text?.FontName ?? Surface.CurrentFont;
        FontText.Text = font;
        FontText.FontFamily = new FontFamily(font);
        if (!SizeBox.IsKeyboardFocused)
            SizeBox.Text = $"{text?.FontSize ?? Surface.CurrentTextSize:0}";
        BoldToggle.IsChecked = text?.IsBold ?? Surface.CurrentBold;
        ItalicToggle.IsChecked = text?.Italic ?? Surface.CurrentItalic;
        if (text is not null)
            SetColor(text.ColorArgb);
    }

    /// <summary>Changes the active text (if any) and the style new text gets, then goes back to typing.</summary>
    void ApplyText(Action<TextAnnotation> change, Action setDefault)
    {
        setDefault();
        Surface.ApplyTextStyle(change);
        ShowTextStyle();
        Surface.FocusTextEditor();
    }

    void SetTextSize(double size)
    {
        size = Math.Clamp(Math.Round(size), 6, 400);
        ApplyText(t => t.Size = size, () => Surface.CurrentTextSize = size);
    }

    double CurrentTextSize => Surface.ActiveText?.FontSize ?? Surface.CurrentTextSize;

    void SmallerText_Click(object sender, RoutedEventArgs e) => StepTextSize(-1);
    void LargerText_Click(object sender, RoutedEventArgs e) => StepTextSize(+1);

    /// <summary>To the next common size up or down.</summary>
    void StepTextSize(int direction)
    {
        double current = CurrentTextSize;
        double next = direction > 0
            ? TextSizes.FirstOrDefault(s => s > current + 0.5, current + 24)
            : TextSizes.LastOrDefault(s => s < current - 0.5, Math.Max(6, current - 2));
        SetTextSize(next);
    }

    void SizeBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            CommitSizeBox();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            ShowTextStyle();
            Surface.FocusTextEditor();
            e.Handled = true;
        }
    }

    void SizeBox_LostFocus(object sender, KeyboardFocusChangedEventArgs e) => CommitSizeBox();

    void CommitSizeBox()
    {
        if (double.TryParse(SizeBox.Text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.CurrentCulture, out double size) && size > 0)
        {
            if (Math.Abs(size - CurrentTextSize) >= 0.5)
            {
                SetTextSize(size);
                return;
            }
        }
        SizeBox.Text = $"{CurrentTextSize:0}";
        Surface.FocusTextEditor();
    }

    void Bold_Click(object sender, RoutedEventArgs e) => ToggleBold();
    void Italic_Click(object sender, RoutedEventArgs e) => ToggleItalic();

    void ToggleBold()
    {
        bool bold = !(Surface.ActiveText?.IsBold ?? Surface.CurrentBold);
        ApplyText(t => t.Bold = bold, () => Surface.CurrentBold = bold);
    }

    void ToggleItalic()
    {
        bool italic = !(Surface.ActiveText?.Italic ?? Surface.CurrentItalic);
        ApplyText(t => t.Italic = italic, () => Surface.CurrentItalic = italic);
    }

    void Width_Checked(object sender, RoutedEventArgs e)
    {
        if (Surface is null || sender is not RadioButton { Tag: string text })
            return;
        Surface.CurrentWidth = double.Parse(text);
        Surface.ApplyStyleToSelected();
    }

    // ---- zoom ----------------------------------------------------------------------------

    void Zoom_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (ZoomText is null)
            return;
        _zoom.ScaleX = _zoom.ScaleY = e.NewValue;
        ZoomText.Text = $"{e.NewValue:P0}";
        RenderOptions.SetBitmapScalingMode(Surface, e.NewValue >= 2 ? BitmapScalingMode.NearestNeighbor : BitmapScalingMode.HighQuality);
    }

    void Fit_Click(object sender, RoutedEventArgs e) => FitToWindow();

    void FitToWindow()
    {
        double availableW = Viewport.ActualWidth - 60, availableH = Viewport.ActualHeight - 60;
        if (availableW <= 0 || availableH <= 0)
            return;
        double fit = Math.Min(1, Math.Min(availableW / _document.PixelWidth, availableH / _document.PixelHeight));
        ZoomSlider.Value = Math.Max(ZoomSlider.Minimum, fit);
        ZoomText.Text = $"{ZoomSlider.Value:P0}";
    }

    // ---- commands ------------------------------------------------------------------------

    void Undo_Click(object sender, RoutedEventArgs e) => Undo();
    void Redo_Click(object sender, RoutedEventArgs e) => Redo();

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

    void Open_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = OpenFilter };
        if (dialog.ShowDialog(this) == true)
            OpenFile(dialog.FileName, this);
    }

    void Save_Click(object sender, RoutedEventArgs e) => Save();

    bool Save()
    {
        string? path = _projectPath;
        if (path is null)
        {
            var dialog = new SaveFileDialog
            {
                Filter = "Pixora project|*.pixora",
                DefaultExt = ProjectFile.Extension,
                FileName = $"Capture {DateTime.Now:yyyy-MM-dd HHmmss}",
            };
            if (dialog.ShowDialog(this) != true)
                return false;
            path = dialog.FileName;
        }
        try
        {
            ProjectFile.Save(path, _document);
        }
        catch (IOException ex)
        {
            MessageBox.Show(this, $"Couldn't save:\n{ex.Message}", "Pixora", MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }
        _projectPath = path;
        _dirty = false;
        UpdateChrome();
        return true;
    }

    void Export_Click(object sender, RoutedEventArgs e) => Export();

    void Export()
    {
        var dialog = new SaveFileDialog
        {
            Filter = "PNG image|*.png|JPEG image|*.jpg|Bitmap|*.bmp",
            DefaultExt = ".png",
            FileName = Path.GetFileNameWithoutExtension(_projectPath) ?? $"Capture {DateTime.Now:yyyy-MM-dd HHmmss}",
        };
        if (dialog.ShowDialog(this) != true)
            return;
        try
        {
            ProjectFile.Export(dialog.FileName, _document.Flatten());
        }
        catch (IOException ex)
        {
            MessageBox.Show(this, $"Couldn't export:\n{ex.Message}", "Pixora", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    void Copy_Click(object sender, RoutedEventArgs e) => CopyToClipboard();

    void CopyToClipboard()
    {
        // Many apps paste premultiplied alpha as black; hand them opaque pixels.
        var opaque = new FormatConvertedBitmap(_document.Flatten(), PixelFormats.Bgr32, null, 0);
        opaque.Freeze();
        Clipboard.SetImage(opaque);
        StatusText.Text = "Copied to clipboard.";
    }

    // ---- share ---------------------------------------------------------------------------

    /// <summary>File name (without extension) used when the image leaves Pixora.</summary>
    string ShareName => Path.GetFileNameWithoutExtension(_autoSavePath ?? _projectPath)
        ?? (_capturedAt is DateTime taken ? $"Pixora_{taken:yyyy-MM-dd_HH-mm-ss}" : Path.GetFileNameWithoutExtension(_displayName));

    void Share_Click(object sender, RoutedEventArgs e)
    {
        ShareMenu.PlacementTarget = ShareButton;
        ShareMenu.IsOpen = true;
    }

    void Print_Click(object sender, RoutedEventArgs e) => Print();

    void Print()
    {
        try
        {
            if (ShareService.Print(_document.Flatten(), ShareName))
                StatusText.Text = "Sent to the printer.";
        }
        catch (Exception ex) when (ex is PrintSystemException or InvalidOperationException)
        {
            MessageBox.Show(this, $"Couldn't print:\n{ex.Message}", "Pixora", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    async void Email_Click(object sender, RoutedEventArgs e)
    {
        if (WriteShareFile() is not string file)
            return;
        StatusText.Text = "Opening your email program…";
        switch (await ShareService.EmailAsync(file, ShareName))
        {
            case EmailResult.Opened:
                StatusText.Text = "Email handed to your email program.";
                break;
            case EmailResult.Cancelled:
                StatusText.Text = "Email cancelled.";
                break;
            default:
                // Windows Mail and the new Outlook don't accept attachments from other apps directly;
                // the Windows share panel reaches them.
                StatusText.Text = "Your email app doesn't take attachments directly — choose Mail or Outlook in the share panel.";
                ShowSharePanel(file);
                break;
        }
    }

    void WhatsApp_Click(object sender, RoutedEventArgs e)
    {
        bool desktop;
        try
        {
            desktop = ShareService.OpenWhatsAppWithImage(_document.Flatten());
        }
        catch (Exception ex) when (ex is Win32Exception or COMException)
        {
            MessageBox.Show(this, $"Couldn't open WhatsApp:\n{ex.Message}", "Pixora", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        string where = desktop ? "WhatsApp" : "WhatsApp Web";
        StatusText.Text = $"Image copied. In {where}, open a chat and press Ctrl+V to send it.";
        (Application.Current.MainWindow as MainWindow)?.Notify("Image copied for WhatsApp",
            $"Open a chat in {where} and press Ctrl+V to send it.");
    }

    void MoreApps_Click(object sender, RoutedEventArgs e)
    {
        if (WriteShareFile() is string file)
            ShowSharePanel(file);
    }

    void ShowSharePanel(string file)
    {
        try
        {
            ShareService.ShowSharePanel(this, file, ShareName);
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException)
        {
            MessageBox.Show(this, $"Couldn't open the Windows share panel:\n{ex.Message}", "Pixora", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    string? WriteShareFile()
    {
        try
        {
            return ShareService.WriteTempFile(_document.Flatten(), ShareName);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, $"Couldn't prepare the image:\n{ex.Message}", "Pixora", MessageBoxButton.OK, MessageBoxImage.Warning);
            return null;
        }
    }


    // ---- keyboard ------------------------------------------------------------------------

    void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        bool ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        // Text formatting works while typing on the picture too.
        if (ctrl && TextStylePanel.IsVisible && e.OriginalSource != SizeBox)
        {
            switch (e.Key)
            {
                case Key.B: ToggleBold(); e.Handled = true; return;
                case Key.I: ToggleItalic(); e.Handled = true; return;
                case Key.OemOpenBrackets: StepTextSize(-1); e.Handled = true; return;
                case Key.OemCloseBrackets: StepTextSize(+1); e.Handled = true; return;
            }
        }
        if (e.OriginalSource is TextBoxBase or ComboBox)
            return;

        e.Handled = true;
        switch (e.Key)
        {
            case Key.Z when ctrl: Undo(); break;
            case Key.Y when ctrl: Redo(); break;
            case Key.S when ctrl: Save(); break;
            case Key.E when ctrl: Export(); break;
            case Key.C when ctrl: CopyToClipboard(); break;
            case Key.O when ctrl: Open_Click(sender, e); break;
            case Key.P when ctrl: Print(); break;
            case Key.Delete or Key.Back: Surface.DeleteSelected(); break;
            case Key.V: SelectTool(EditorTool.Select); break;
            case Key.A: SelectTool(EditorTool.Arrow); break;
            case Key.L: SelectTool(EditorTool.Line); break;
            case Key.R: SelectTool(EditorTool.Rectangle); break;
            case Key.E: SelectTool(EditorTool.Ellipse); break;
            case Key.H: SelectTool(EditorTool.Highlight); break;
            case Key.B: SelectTool(EditorTool.Pixelate); break;
            case Key.N: SelectTool(EditorTool.Step); break;
            case Key.T: SelectTool(EditorTool.Text); break;
            case Key.X: SelectTool(EditorTool.Eraser); break;
            case Key.C: SelectTool(EditorTool.Crop); break;
            default: e.Handled = false; break;
        }
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        AutoSave();
        // A capture without its own project file is kept in the screenshot folder instead of prompting.
        if (IsCapture && _projectPath is null)
            return;
        if (!_dirty)
            return;
        var answer = MessageBox.Show(this, "Save changes to this capture?", "Pixora",
            MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
        if (answer == MessageBoxResult.Cancel || (answer == MessageBoxResult.Yes && !Save()))
            e.Cancel = true;
    }
}
