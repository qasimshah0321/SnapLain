using System.ComponentModel;
using System.IO;
using System.Printing;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using SnapLain.Editor.Model;
using SnapLain.IO;
using SnapLain.Sharing;
using SnapLain.Theme;

namespace SnapLain.Editor;

public partial class EditorWindow : Window
{
    public const string OpenFilter = "Images and SnapLain projects|*.snaplain;*.pixora;*.snapit;*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.tif;*.tiff|All files|*.*";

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
    /// <param name="blankName">Set for a new empty picture: shown as its name, and nothing to save until it's drawn on.</param>
    public EditorWindow(SnapDocument document, string? path = null, DateTime? capturedAt = null, string? blankName = null)
    {
        InitializeComponent();
        DarkChrome.Apply(this);
        WindowFit.ToWorkArea(this);
        _document = document;
        _capturedAt = capturedAt;
        _changedSinceAutoSave = capturedAt is not null;
        _projectPath = path is not null && ProjectFile.IsProject(path) ? path : null;
        _displayName = blankName ?? (path is null ? $"Capture {capturedAt ?? DateTime.Now:yyyy-MM-dd HH:mm:ss}" : Path.GetFileName(path));
        _dirty = path is null && blankName is null;

        Surface.LayoutTransform = _zoom;
        Surface.Document = document;

        Surface.BeforeChange += () => _undo.Push(_document.Snapshot());
        Surface.Changed += OnDocumentChanged;
        Surface.CropRequested += CopyArea;

        // Menu icons take their item's text colour; the Icon style's ancestor lookup doesn't reach into the popup.
        foreach (var item in ShareMenu.Items.OfType<MenuItem>().Concat(ImageMenu.Items.OfType<MenuItem>()))
            if (item.Icon is System.Windows.Shapes.Path glyph)
                glyph.SetBinding(System.Windows.Shapes.Shape.StrokeProperty,
                    new System.Windows.Data.Binding(nameof(MenuItem.Foreground)) { Source = item });

        SelectTool(EditorTool.Arrow);
        SetColor(AnnotationCanvas.DefaultColor);
        Surface.KeepEditingWithin = StylePanel;
        Surface.StyleContextChanged += ShowStyle;
        Surface.ColourPickEnded += UpdateChrome;
        BuildFontMenu();
        BuildShapeMenu();
        BuildLineMenus();
        BuildMenuBar();
        ShowStyle();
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
            MessageBox.Show(owner, $"Couldn't open {Path.GetFileName(path)}:\n{ex.Message}", "SnapLain", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    /// <summary>A new editor with an empty white picture of <paramref name="width"/> × <paramref name="height"/> pixels.</summary>
    public static EditorWindow NewBlank(int width, int height)
    {
        int stride = width * 4;
        var white = new byte[stride * height];
        Array.Fill(white, (byte)0xFF);
        var image = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, white, stride);
        image.Freeze();
        return new EditorWindow(new SnapDocument(image), blankName: $"Untitled {++_untitled}");
    }

    static int _untitled;

    /// <summary>
    /// Crop: the dragged area, markup included, is copied to the clipboard; the picture stays as it is. Ctrl+V pastes
    /// it at the top left of this editor, or File → New opens an empty editor that size to paste it into.
    /// </summary>
    void CopyArea(Int32Rect area)
    {
        var piece = new CroppedBitmap(_document.Flatten(), area);
        piece.Freeze();
        StatusText.Text = SetClipboardImage(piece)
            ? $"Copied {area.Width} × {area.Height} px   ·   Ctrl+V pastes it at the top left   ·   File › New opens an empty editor this size"
            : "Couldn't copy: another app is using the clipboard. Try again.";
    }

    /// <summary>Edit → Paste: the picture on the clipboard as a piece at the top left, selected so it can be dragged.</summary>
    void Paste()
    {
        if (ReadClipboardImage() is not BitmapSource image)
        {
            StatusText.Text = "Nothing to paste: copy a picture first, or drag an area with Crop.";
            return;
        }
        SelectTool(EditorTool.Select);
        Surface.AddAndSelect(ImageAnnotation.From(image, new Point(0, 0)));
        StatusText.Text = $"Pasted {image.PixelWidth} × {image.PixelHeight} px at the top left   ·   drag it to move it, Delete removes it";
    }

    /// <summary>The picture on the clipboard: SnapLain's and most apps' PNG first, keeping its pixels exact, else the bitmap.</summary>
    static BitmapSource? ReadClipboardImage()
    {
        try
        {
            if (Clipboard.ContainsData("PNG") && Clipboard.GetData("PNG") is MemoryStream png)
            {
                var frame = BitmapDecoder.Create(png, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad).Frames[0];
                frame.Freeze();
                return frame;
            }
            if (Clipboard.ContainsImage() && Clipboard.GetImage() is BitmapSource bitmap)
            {
                // A clipboard bitmap's alpha is often unset; show it opaque.
                var opaque = new FormatConvertedBitmap(bitmap, PixelFormats.Bgr32, null, 0);
                opaque.Freeze();
                return opaque;
            }
        }
        catch (Exception ex) when (ex is COMException or NotSupportedException or FileFormatException or OutOfMemoryException)
        {
        }
        return null;
    }

    /// <summary>Shows a new editor a little down and right of this one, so both can be seen.</summary>
    void ShowBeside(EditorWindow editor)
    {
        if (WindowState == WindowState.Normal)
        {
            editor.WindowStartupLocation = WindowStartupLocation.Manual;
            var area = SystemParameters.WorkArea;
            editor.Left = Math.Min(Left + 32, Math.Max(area.Left, area.Right - editor.Width));
            editor.Top = Math.Min(Top + 32, Math.Max(area.Top, area.Bottom - editor.Height));
        }
        editor.Show();
    }

    /// <summary>Puts a picture on the clipboard; false if another app is holding the clipboard.</summary>
    internal static bool SetClipboardImage(BitmapSource image)
    {
        // Many apps paste premultiplied alpha as black; hand them opaque pixels. PNG alongside, for exact pastes.
        var opaque = new FormatConvertedBitmap(image, PixelFormats.Bgr32, null, 0);
        opaque.Freeze();
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(opaque));
        var png = new MemoryStream();
        encoder.Save(png);
        png.Position = 0;
        var data = new DataObject();
        data.SetImage(opaque);
        data.SetData("PNG", png, false);
        try
        {
            Clipboard.SetDataObject(data, true);
            return true;
        }
        catch (COMException)
        {
            return false;
        }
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
            MessageBox.Show(this, $"Couldn't save the capture to {CaptureLibrary.Folder}:\n{ex.Message}", "SnapLain",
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
        Title = $"{(_dirty ? "• " : "")}{name} — SnapLain";
        UndoButton.IsEnabled = _undo.CanUndo;
        RedoButton.IsEnabled = _undo.CanRedo;
        string kept = _autoSavePath is null ? "" : $"   ·   Saved as {Path.GetFileName(_autoSavePath)}";
        StatusText.Text = $"{_document.PixelWidth} × {_document.PixelHeight} px   ·   {(_document.ObjectCount == 1 ? "1 object" : $"{_document.ObjectCount} objects")}   ·   Tool: {Surface.Tool}{kept}";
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
        Surface.CancelColourPick();
        Surface.Tool = Enum.Parse<EditorTool>(tag);
        ShowStyle();
        Surface.Cursor = Surface.Tool switch
        {
            EditorTool.Select => Cursors.Arrow,
            EditorTool.Eraser => Cursors.None, // the canvas draws the brush ring
            EditorTool.Pen => Cursors.Pen,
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

    /// <summary>
    /// Shows the text controls for the Text tool or a text, the shape controls for the Rect tool or a
    /// rectangle, the line controls for the Line and Arrow tools or a line, or else the colours and width; each set to the selection's style or the one new marks get.
    /// </summary>
    void ShowStyle()
    {
        var text = Surface.ActiveText;
        bool textMode = text is not null || Surface.Tool == EditorTool.Text;
        var shape = Surface.ActiveShape;
        bool shapeMode = !textMode && (shape is not null || Surface.Tool == EditorTool.Rectangle);
        var line = Surface.ActiveLine;
        bool lineMode = !textMode && !shapeMode
            && (line is not null || (Surface.Selected is null && Surface.Tool is EditorTool.Arrow or EditorTool.Line));
        TextStylePanel.Visibility = textMode ? Visibility.Visible : Visibility.Collapsed;
        WidthGroup.Visibility = textMode ? Visibility.Collapsed : Visibility.Visible;
        // Room for the font controls, and for the line controls beside the colours.
        ColourLabel.Visibility = textMode || lineMode ? Visibility.Collapsed : Visibility.Visible;
        WidthLabel.Visibility = lineMode ? Visibility.Collapsed : Visibility.Visible;
        ColourGroup.Visibility = shapeMode ? Visibility.Collapsed : Visibility.Visible;
        ShapeStylePanel.Visibility = shapeMode ? Visibility.Visible : Visibility.Collapsed;
        LineStylePanel.Visibility = lineMode ? Visibility.Visible : Visibility.Collapsed;
        WidthLabel.Text = shapeMode ? "THICKNESS" : "WIDTH";
        if (shapeMode)
            ShowShapeStyle(shape);
        if (lineMode)
            ShowLineStyle(line);
        if (!textMode)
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
        ShowStyle();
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
            ShowStyle();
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

    // ---- shape style (Rect tool) ---------------------------------------------------------

    static readonly (string Name, uint Argb)[] Palette =
    {
        ("Red", 0xFFE53935), ("Orange", 0xFFFB8C00), ("Yellow", 0xFFFDD835), ("Green", 0xFF43A047),
        ("Blue", 0xFF1E88E5), ("Purple", 0xFF8E24AA), ("Black", 0xFF212121), ("White", 0xFFFFFFFF),
        ("Pink", 0xFFF48FB1), ("Peach", 0xFFFFCC80), ("Light yellow", 0xFFFFF59D), ("Light green", 0xFFA5D6A7),
        ("Light blue", 0xFF90CAF9), ("Lavender", 0xFFCE93D8), ("Grey", 0xFF9E9E9E), ("Light grey", 0xFFE0E0E0),
    };

    static string ShapeName(ShapeKind kind) => kind switch
    {
        ShapeKind.Rounded => "Rounded rectangle",
        _ => kind.ToString(),
    };

    // At icon size the drawn corner would be too small to tell the rounded rectangle apart.
    static Geometry ShapeGeometry(ShapeKind kind) => kind == ShapeKind.Rounded
        ? new RectangleGeometry(new Rect(3, 5, 18, 14), 5, 5)
        : RectangleAnnotation.MakeGeometry(kind, new Rect(3, 5, 18, 14));

    // Set while the controls are being made to show a selection, so they don't apply it back.
    bool _syncingStyle;
    // An opacity drag is one undo step: only its first change takes a checkpoint.
    bool _opacityCheckpointed;
    // "More colours…" remembers the custom colours between uses, as the Windows dialog shows them.
    int[] _customColours = Array.Empty<int>();

    void BuildShapeMenu()
    {
        foreach (var kind in Enum.GetValues<ShapeKind>())
        {
            var item = new MenuItem { Header = ShapeName(kind), Tag = kind };
            var icon = new System.Windows.Shapes.Path { Style = (Style)FindResource("Icon"), Data = ShapeGeometry(kind), Width = 16, Height = 16 };
            icon.SetBinding(System.Windows.Shapes.Shape.StrokeProperty, new System.Windows.Data.Binding(nameof(MenuItem.Foreground)) { Source = item });
            item.Icon = icon;
            item.Click += (_, _) => ApplyShape(s => s.Shape = kind, () => Surface.CurrentShape = kind);
            ShapeMenu.Items.Add(item);
        }
    }

    /// <summary>Sets the shape controls to the selected rectangle, or to what new rectangles get.</summary>
    void ShowShapeStyle(RectangleAnnotation? shape)
    {
        if (shape is not null)
        {
            SetColor(shape.ColorArgb);
            ShowWidth(shape.StrokeWidth);
        }
        var kind = shape?.Shape ?? Surface.CurrentShape;
        uint? fill = shape is null ? Surface.CurrentFill : shape.FillArgb;
        bool outline = shape?.Outline ?? Surface.CurrentOutline;
        double opacity = shape?.Opacity ?? Surface.CurrentOpacity;

        ShapeIcon.Data = ShapeGeometry(kind);
        ShapeButton.ToolTip = $"Shape: {ShapeName(kind)}";
        OutlineSwatch.BorderBrush = outline ? new SolidColorBrush(Annotation.ToColor(Surface.CurrentColor)) : FillSwatch.BorderBrush;
        OutlineSwatch.BorderThickness = new Thickness(outline ? 4 : 1);
        NoOutlineMark.Visibility = outline ? Visibility.Collapsed : Visibility.Visible;
        FillSwatch.Background = fill is uint f ? new SolidColorBrush(Annotation.ToColor(f)) : Brushes.Transparent;
        NoFillMark.Visibility = fill is null ? Visibility.Visible : Visibility.Collapsed;
        OpacityText.Text = $"{opacity * 100:0}%";
    }

    /// <summary>Changes the selected rectangle (if any) and what new rectangles get.</summary>
    void ApplyShape(Action<RectangleAnnotation> change, Action setDefault, bool checkpoint = true)
    {
        setDefault();
        Surface.ApplyShapeStyle(change, checkpoint);
        ShowStyle();
    }

    void ShapeButton_Click(object sender, RoutedEventArgs e)
    {
        var current = Surface.ActiveShape?.Shape ?? Surface.CurrentShape;
        foreach (var item in ShapeMenu.Items.OfType<MenuItem>())
            item.IsChecked = (ShapeKind)item.Tag == current;
        ShapeMenu.PlacementTarget = ShapeButton;
        ShapeMenu.IsOpen = true;
    }

    void OutlineButton_Click(object sender, RoutedEventArgs e) => ShowColourPopup(OutlineButton, fill: false);
    void FillButton_Click(object sender, RoutedEventArgs e) => ShowColourPopup(FillButton, fill: true);

    /// <summary>The palette for the outline or fill: colours, "No outline"/"No fill", and "More colours…".</summary>
    void ShowColourPopup(FrameworkElement target, bool fill)
    {
        var shape = Surface.ActiveShape;
        bool hasFill = (shape is null ? Surface.CurrentFill : shape.FillArgb) is not null;
        bool hasOutline = shape?.Outline ?? Surface.CurrentOutline;
        uint current = fill ? (shape is null ? Surface.CurrentFill : shape.FillArgb) ?? 0xFFFFFFFF : Surface.CurrentColor;

        var swatches = new UniformGrid { Columns = 8 };
        foreach (var (name, argb) in Palette)
        {
            var swatch = new Button
            {
                Style = (Style)FindResource("Swatch"), Margin = new Thickness(4),
                Background = new SolidColorBrush(Annotation.ToColor(argb)), ToolTip = name,
            };
            swatch.Click += (_, _) => PickShapeColour(fill, argb);
            swatches.Children.Add(swatch);
        }

        // A shape keeps at least one of its outline and fill.
        var none = PopupButton(fill ? "No fill" : "No outline", () => PickShapeColour(fill, null));
        none.IsEnabled = fill ? hasOutline : hasFill;
        if (!none.IsEnabled)
            none.ToolTip = fill ? "Turn the outline on first: a shape needs an outline or a fill" : "Pick a fill first: a shape needs an outline or a fill";
        ToolTipService.SetShowOnDisabled(none, true);
        var more = PopupButton("More colours…", () =>
        {
            if (PickCustomColour(current) is uint custom)
                PickShapeColour(fill, custom);
        });

        var dropper = new StackPanel { Orientation = Orientation.Horizontal };
        dropper.Children.Add(new System.Windows.Shapes.Path { Style = (Style)FindResource("Icon"), Data = EyedropperIcon, Width = 16, Height = 16 });
        dropper.Children.Add(new TextBlock { Text = "Pick a colour from the screenshot", Margin = new Thickness(8, 0, 0, 0) });
        var pick = PopupButton(dropper, () => StartColourPick(fill));
        pick.HorizontalAlignment = HorizontalAlignment.Stretch;
        pick.HorizontalContentAlignment = HorizontalAlignment.Left;
        pick.ToolTip = "Then click anywhere on the picture · Esc or right-click cancels";

        var panel = new StackPanel();
        panel.Children.Add(new TextBlock { Text = fill ? "FILL" : "OUTLINE", Style = (Style)FindResource("SectionLabel"), Margin = new Thickness(4, 0, 0, 6) });
        panel.Children.Add(pick);
        panel.Children.Add(new Border { Height = 1, Background = (Brush)FindResource("BorderBrush"), Margin = new Thickness(4, 4, 4, 6) });
        panel.Children.Add(swatches);
        var actions = new DockPanel { Margin = new Thickness(0, 6, 0, 0), LastChildFill = false };
        actions.Children.Add(none);
        DockPanel.SetDock(more, Dock.Right);
        actions.Children.Add(more);
        panel.Children.Add(actions);

        ColourPopup.Child = new Border
        {
            Background = (Brush)FindResource("SurfaceBrush"), BorderBrush = (Brush)FindResource("BorderBrush"),
            BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Padding = new Thickness(10),
            Margin = new Thickness(0, 4, 0, 0), Child = panel,
        };
        ColourPopup.PlacementTarget = target;
        ColourPopup.IsOpen = true;
    }

    static readonly Geometry EyedropperIcon = Geometry.Parse(
        "M4,20 L4.8,16.4 L13.5,7.7 L16.3,10.5 L7.6,19.2 Z M11.8,6 L18,12.2 M15,9 L18.8,5.2 A2,2 0 0 0 16,2.4 L12.2,6.2");

    /// <summary>The next click on the picture takes the screenshot's colour for the outline or fill.</summary>
    void StartColourPick(bool fill)
    {
        Surface.BeginColourPick(argb => PickShapeColour(fill, argb));
        StatusText.Text = $"Click the picture to pick the {(fill ? "fill" : "outline")} colour   ·   Esc or right-click cancels";
    }

    Button PopupButton(object content, Action click)
    {
        var button = new Button { Style = (Style)FindResource("GhostButton"), Content = content, Padding = new Thickness(6, 4, 6, 4) };
        button.Click += (_, _) =>
        {
            ColourPopup.IsOpen = false;
            click();
        };
        return button;
    }

    void PickShapeColour(bool fill, uint? argb)
    {
        ColourPopup.IsOpen = false;
        if (fill)
            ApplyShape(s => s.FillArgb = argb, () => Surface.CurrentFill = argb);
        else if (argb is uint colour)
        {
            SetColor(colour);
            ApplyShape(s => { s.ColorArgb = colour; s.Outline = true; }, () => Surface.CurrentOutline = true);
        }
        else
            ApplyShape(s => s.Outline = false, () => Surface.CurrentOutline = false);
    }

    /// <summary>The Windows colour dialog, opened at <paramref name="argb"/>; null if cancelled.</summary>
    uint? PickCustomColour(uint argb)
    {
        using var dialog = new System.Windows.Forms.ColorDialog
        {
            FullOpen = true, AnyColor = true, CustomColors = _customColours,
            Color = System.Drawing.Color.FromArgb((int)(argb | 0xFF000000)),
        };
        var owner = new System.Windows.Forms.NativeWindow();
        owner.AssignHandle(new System.Windows.Interop.WindowInteropHelper(this).Handle);
        try
        {
            if (dialog.ShowDialog(owner) != System.Windows.Forms.DialogResult.OK)
                return null;
        }
        finally
        {
            owner.ReleaseHandle();
        }
        _customColours = dialog.CustomColors;
        return (uint)dialog.Color.ToArgb() | 0xFF000000;
    }

    void OpacityButton_Click(object sender, RoutedEventArgs e)
    {
        _syncingStyle = true;
        OpacitySlider.Value = (Surface.ActiveShape?.Opacity ?? Surface.CurrentOpacity) * 100;
        _syncingStyle = false;
        _opacityCheckpointed = false;
        OpacityPopup.IsOpen = true;
    }

    void OpacitySlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (Surface is null || _syncingStyle)
            return;
        double opacity = e.NewValue / 100;
        ApplyShape(s => s.Opacity = opacity, () => Surface.CurrentOpacity = opacity, checkpoint: !_opacityCheckpointed);
        _opacityCheckpointed = true;
    }

    void OpacityPopup_Closed(object? sender, EventArgs e) => _opacityCheckpointed = false;

    // ---- line style (Line and Arrow tools) -----------------------------------------------

    /// <summary>The bend "Curved" gives a straight line: a gentle arc. The handle in its middle bends it further.</summary>
    const double DefaultCurve = 0.3;

    static readonly Geometry StraightIcon = Geometry.Parse("M4,20 L20,4");
    static readonly Geometry CurvedIcon = Geometry.Parse("M4,20 Q4,4 20,4");
    static readonly Geometry FlipCurveIcon = Geometry.Parse("M4,20 Q20,20 20,4");
    static readonly Geometry FilledHeadIcon = Geometry.Parse("M3,12 H15 M15,7 L21,12 L15,17 Z");
    static readonly Geometry OpenHeadIcon = Geometry.Parse("M3,12 H20 M14,6 L20,12 L14,18");
    static readonly Geometry BothEndsIcon = Geometry.Parse("M8,7 L3,12 L8,17 M3,12 H21 M16,7 L21,12 L16,17");

    static readonly (string Name, double Size)[] HeadSizes = { ("Small", 0.7), ("Medium", 1), ("Large", 1.5), ("Extra large", 2.2) };

    void BuildLineMenus()
    {
        AddMenuItem(CurveMenu, "Straight", StraightIcon, "straight", () => ApplyLine(l => l.Bend = 0, () => Surface.CurrentBend = 0));
        AddMenuItem(CurveMenu, "Curved", CurvedIcon, "curved", () =>
        {
            double bend = CurveOf(Surface.ActiveLine?.Bend ?? Surface.CurrentBend);
            ApplyLine(l => l.Bend = CurveOf(l.Bend), () => Surface.CurrentBend = bend);
        });
        AddMenuItem(CurveMenu, "Curve the other way", FlipCurveIcon, null, () =>
        {
            double bend = -CurveOf(Surface.ActiveLine?.Bend ?? Surface.CurrentBend);
            ApplyLine(l => l.Bend = -CurveOf(l.Bend), () => Surface.CurrentBend = bend);
        });
        CurveMenu.Items.Add(new Separator());
        CurveMenu.Items.Add(new MenuItem { Header = "Tip: drag the diamond in the middle of a selected line to bend it", IsEnabled = false });

        foreach (var dash in Enum.GetValues<LineDash>())
            AddMenuItem(DashMenu, dash.ToString(), DashGeometry, dash, () => ApplyLine(l => l.Dash = dash, () => Surface.CurrentDash = dash), dash);

        AddMenuItem(HeadMenu, "Filled head", FilledHeadIcon, ArrowHead.Filled,
            () => ApplyArrow(a => a.Head = ArrowHead.Filled, () => Surface.CurrentHead = ArrowHead.Filled));
        AddMenuItem(HeadMenu, "Open head", OpenHeadIcon, ArrowHead.Open,
            () => ApplyArrow(a => a.Head = ArrowHead.Open, () => Surface.CurrentHead = ArrowHead.Open));
        HeadMenu.Items.Add(new Separator());
        foreach (var (name, size) in HeadSizes)
            AddMenuItem(HeadMenu, $"{name} head", null, size, () => ApplyArrow(a => a.HeadSize = size, () => Surface.CurrentHeadSize = size));
        HeadMenu.Items.Add(new Separator());
        AddMenuItem(HeadMenu, "Heads on both ends", BothEndsIcon, "both", () =>
        {
            bool both = !((Surface.ActiveLine as ArrowAnnotation)?.BothEnds ?? Surface.CurrentBothEnds);
            ApplyArrow(a => a.BothEnds = both, () => Surface.CurrentBothEnds = both);
        });
    }

    /// <summary>A curved bend: the line's own if it has one, else the default arc (so flipping a straight line curves it).</summary>
    static double CurveOf(double bend) => Math.Abs(bend) > 0.005 ? bend : DefaultCurve;

    // The dash icon is drawn with the menu item's own dash pattern; its geometry is just a line.
    static readonly Geometry DashGeometry = Geometry.Parse("M2,9 L16,9");

    void AddMenuItem(ContextMenu menu, string header, Geometry? icon, object? tag, Action click, LineDash? dash = null)
    {
        var item = new MenuItem { Header = header, Tag = tag };
        if (icon is not null)
        {
            var glyph = new System.Windows.Shapes.Path { Style = (Style)FindResource("Icon"), Data = icon, Width = 16, Height = 16 };
            if (dash is LineDash d)
            {
                glyph.Stretch = Stretch.None;
                glyph.StrokeDashArray = DashArray(d);
                glyph.StrokeDashCap = PenLineCap.Round;
            }
            glyph.SetBinding(System.Windows.Shapes.Shape.StrokeProperty, new System.Windows.Data.Binding(nameof(MenuItem.Foreground)) { Source = item });
            if (icon == FilledHeadIcon)
                glyph.SetBinding(System.Windows.Shapes.Shape.FillProperty, new System.Windows.Data.Binding(nameof(MenuItem.Foreground)) { Source = item });
            item.Icon = glyph;
        }
        item.Click += (_, _) => click();
        menu.Items.Add(item);
    }

    static DoubleCollection DashArray(LineDash dash) => dash switch
    {
        LineDash.Dashed => new DoubleCollection { 2, 2.5 },
        LineDash.Dotted => new DoubleCollection { 0, 2 },
        _ => new DoubleCollection(),
    };

    /// <summary>Whether the line controls are for an arrow: the selected one, or the Arrow tool's next one.</summary>
    bool ArrowContext => Surface.ActiveLine is ArrowAnnotation || (Surface.ActiveLine is null && Surface.Tool == EditorTool.Arrow);

    /// <summary>Sets the line controls to the selected line or arrow, or to what new ones get.</summary>
    void ShowLineStyle(LineAnnotation? line)
    {
        if (line is not null)
        {
            SetColor(line.ColorArgb);
            ShowWidth(line.StrokeWidth);
        }
        double bend = line?.Bend ?? Surface.CurrentBend;
        bool curved = Math.Abs(bend) > 0.005;
        CurveIcon.Data = !curved ? StraightIcon : bend > 0 ? CurvedIcon : FlipCurveIcon;
        CurveButton.ToolTip = curved ? "Curved · drag the diamond in the middle of a selected line to bend it" : "Straight";

        var dash = line?.Dash ?? Surface.CurrentDash;
        DashIcon.Data = DashGeometry;
        DashIcon.StrokeDashArray = DashArray(dash);
        DashIcon.StrokeDashCap = PenLineCap.Round;
        DashButton.ToolTip = $"Line style: {dash}";

        bool arrow = ArrowContext;
        HeadButton.Visibility = arrow ? Visibility.Visible : Visibility.Collapsed;
        if (!arrow)
            return;
        var a = line as ArrowAnnotation;
        var head = a?.Head ?? Surface.CurrentHead;
        bool both = a?.BothEnds ?? Surface.CurrentBothEnds;
        HeadIcon.Data = both ? BothEndsIcon : head == ArrowHead.Filled ? FilledHeadIcon : OpenHeadIcon;
        if (head == ArrowHead.Filled && !both)
            HeadIcon.SetBinding(System.Windows.Shapes.Shape.FillProperty, new System.Windows.Data.Binding(nameof(HeadIcon.Stroke)) { Source = HeadIcon });
        else
            HeadIcon.ClearValue(System.Windows.Shapes.Shape.FillProperty);
        double size = a?.HeadSize ?? Surface.CurrentHeadSize;
        string sizeName = HeadSizes.MinBy(s => Math.Abs(s.Size - size)).Name;
        HeadButton.ToolTip = $"Arrow head: {(head == ArrowHead.Filled ? "filled" : "open")}, {sizeName.ToLowerInvariant()}{(both ? ", both ends" : "")}";
    }

    void ApplyLine(Action<LineAnnotation> change, Action setDefault)
    {
        setDefault();
        Surface.ApplyLineStyle(change);
        ShowStyle();
    }

    void ApplyArrow(Action<ArrowAnnotation> change, Action setDefault) =>
        ApplyLine(l => { if (l is ArrowAnnotation a) change(a); }, setDefault);

    void CurveButton_Click(object sender, RoutedEventArgs e)
    {
        bool curved = (Surface.ActiveLine?.IsCurved) ?? Math.Abs(Surface.CurrentBend) > 0.005;
        foreach (var item in CurveMenu.Items.OfType<MenuItem>())
            item.IsChecked = item.Tag as string == (curved ? "curved" : "straight");
        OpenMenu(CurveMenu, CurveButton);
    }

    void DashButton_Click(object sender, RoutedEventArgs e)
    {
        var dash = Surface.ActiveLine?.Dash ?? Surface.CurrentDash;
        foreach (var item in DashMenu.Items.OfType<MenuItem>())
            item.IsChecked = item.Tag is LineDash d && d == dash;
        OpenMenu(DashMenu, DashButton);
    }

    void HeadButton_Click(object sender, RoutedEventArgs e)
    {
        var arrow = Surface.ActiveLine as ArrowAnnotation;
        var head = arrow?.Head ?? Surface.CurrentHead;
        double size = arrow?.HeadSize ?? Surface.CurrentHeadSize;
        bool both = arrow?.BothEnds ?? Surface.CurrentBothEnds;
        double nearest = HeadSizes.MinBy(s => Math.Abs(s.Size - size)).Size;
        foreach (var item in HeadMenu.Items.OfType<MenuItem>())
            item.IsChecked = item.Tag switch
            {
                ArrowHead h => h == head,
                double s => s == nearest,
                "both" => both,
                _ => false,
            };
        OpenMenu(HeadMenu, HeadButton);
    }

    static void OpenMenu(ContextMenu menu, FrameworkElement target)
    {
        menu.PlacementTarget = target;
        menu.IsOpen = true;
    }

    // ---- more colours (any tool) ---------------------------------------------------------

    void MoreColours_Click(object sender, MouseButtonEventArgs e) => OpenMenu(MoreColoursMenu, CurrentSwatch);

    void CustomColour_Click(object sender, RoutedEventArgs e)
    {
        if (PickCustomColour(Surface.CurrentColor) is uint colour)
            UseColour(colour);
    }

    void PickColour_Click(object sender, RoutedEventArgs e)
    {
        Surface.BeginColourPick(UseColour);
        StatusText.Text = "Click the picture to pick a colour   ·   Esc or right-click cancels";
    }

    /// <summary>A colour from the dialog or the eyedropper, as if its swatch had been clicked.</summary>
    void UseColour(uint argb)
    {
        SetColor(argb);
        Surface.ApplyStyleToSelected();
        ShowStyle();
    }

    /// <summary>Checks the width button for <paramref name="width"/> without applying it.</summary>
    void ShowWidth(double width)
    {
        Surface.CurrentWidth = width;
        _syncingStyle = true;
        foreach (var radio in WidthPanel.Children.OfType<RadioButton>())
            radio.IsChecked = double.Parse((string)radio.Tag) == width;
        _syncingStyle = false;
    }

    void Width_Checked(object sender, RoutedEventArgs e)
    {
        if (Surface is null || _syncingStyle || sender is not RadioButton { Tag: string text })
            return;
        Surface.CurrentWidth = double.Parse(text);
        Surface.ApplyStyleToSelected();
    }

    // ---- zoom ----------------------------------------------------------------------------

    void Zoom_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (ZoomText is null)
            return;
        ApplyZoom();
    }

    /// <summary>The surface is one DIP per image pixel; 100% zoom shows one image pixel per screen pixel,
    /// so on a 150% display the surface is scaled by 1/1.5 and captures appear at their real size, sharp.</summary>
    void ApplyZoom()
    {
        double zoom = ZoomSlider.Value;
        _zoom.ScaleX = _zoom.ScaleY = zoom / PixelsPerDip;
        ZoomText.Text = $"{zoom:P0}";
        RenderOptions.SetBitmapScalingMode(Surface, zoom >= 2 ? BitmapScalingMode.NearestNeighbor : BitmapScalingMode.HighQuality);
    }

    double PixelsPerDip => VisualTreeHelper.GetDpi(this).PixelsPerDip;

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        ApplyZoom();
    }

    void Fit_Click(object sender, RoutedEventArgs e) => FitToWindow();

    void FitToWindow()
    {
        double availableW = Viewport.ActualWidth - 60, availableH = Viewport.ActualHeight - 60;
        if (availableW <= 0 || availableH <= 0)
            return;
        double ppd = PixelsPerDip;
        double fit = Math.Min(1, Math.Min(availableW * ppd / _document.PixelWidth, availableH * ppd / _document.PixelHeight));
        ZoomSlider.Value = Math.Max(ZoomSlider.Minimum, fit);
        ApplyZoom();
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
        int width = _document.PixelWidth, height = _document.PixelHeight;
        _document.Restore(state);
        Surface.Refresh();
        OnDocumentChanged();
        // Undoing a rotate, resize or crop changes the picture's size: fit it again, as the change itself did.
        if (_document.PixelWidth != width || _document.PixelHeight != height)
            Dispatcher.BeginInvoke(FitToWindow, System.Windows.Threading.DispatcherPriority.Loaded);
    }

    void Open_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = OpenFilter };
        if (dialog.ShowDialog(this) == true)
            OpenFile(dialog.FileName, this);
    }

    bool _toldAboutOriginal; // that a project keeps what's under pixelated areas

    void Save_Click(object sender, RoutedEventArgs e) => Save();

    /// <param name="saveAs">Always ask where to save, even for a project that already has a file.</param>
    bool Save(bool saveAs = false)
    {
        string? path = saveAs ? null : _projectPath;
        if (path is null)
        {
            var dialog = new SaveFileDialog
            {
                Filter = "SnapLain project|*.snaplain",
                DefaultExt = ProjectFile.Extension,
                FileName = _projectPath is not null ? Path.GetFileNameWithoutExtension(_projectPath) : $"Capture {DateTime.Now:yyyy-MM-dd HHmmss}",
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
            MessageBox.Show(this, $"Couldn't save:\n{ex.Message}", "SnapLain", MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }
        _projectPath = path;
        _dirty = false;
        UpdateChrome();
        if (!_toldAboutOriginal && _document.Annotations.Any(a => a is PixelateAnnotation))
        {
            _toldAboutOriginal = true;
            MessageBox.Show(this, "This project keeps the original picture, so anyone you send it to can remove the pixelated areas.\n\n" +
                "To share it with them hidden, use Export.", "SnapLain", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        return true;
    }

    void Export_Click(object sender, RoutedEventArgs e) => Export();

    void Export()
    {
        var dialog = new SaveFileDialog
        {
            Filter = "PNG image|*.png|JPEG image|*.jpg|Bitmap|*.bmp|PDF document|*.pdf",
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
            MessageBox.Show(this, $"Couldn't export:\n{ex.Message}", "SnapLain", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    // ---- image: rotate, flip, resize --------------------------------------------------------

    void ImageButton_Click(object sender, RoutedEventArgs e) => OpenMenu(ImageMenu, ImageButton);

    void ImageTransform_Click(object sender, RoutedEventArgs e)
    {
        Transform transform = (string)((FrameworkElement)sender).Tag switch
        {
            "left" => new RotateTransform(-90),
            "right" => new RotateTransform(90),
            "flipH" => new ScaleTransform(-1, 1),
            _ => new ScaleTransform(1, -1),
        };
        ChangePicture(() => _document.Transform(transform));
    }

    void Resize_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new ResizeWindow(_document.PixelWidth, _document.PixelHeight) { Owner = this };
        if (dialog.ShowDialog() == true && (dialog.NewWidth != _document.PixelWidth || dialog.NewHeight != _document.PixelHeight))
            ChangePicture(() => _document.Resize(dialog.NewWidth, dialog.NewHeight));
    }

    /// <summary>A change to the picture itself (one undo step), then the view fitted to its new size.</summary>
    void ChangePicture(Action change)
    {
        _undo.Push(_document.Snapshot());
        change();
        Surface.Refresh();
        OnDocumentChanged();
        Dispatcher.BeginInvoke(FitToWindow, System.Windows.Threading.DispatcherPriority.Loaded);
    }

    // ---- copy text (OCR) ------------------------------------------------------------------

    void CopyText_Click(object sender, RoutedEventArgs e) => _ = CopyTextAsync();

    /// <summary>
    /// Reads the text in the picture as it looks now (so blurred areas stay unreadable), copies it and shows it
    /// to check or copy part of.
    /// </summary>
    async Task CopyTextAsync()
    {
        CopyTextButton.IsEnabled = false;
        StatusText.Text = "Reading the text in the picture…";
        try
        {
            string text = await Capture.TextRecognition.RecognizeAsync(_document.Flatten());
            if (text.Length == 0)
            {
                StatusText.Text = "No text was found in the picture.";
                return;
            }
            bool copied = MainWindow.TrySetClipboardText(text);
            int lines = text.Split('\n').Length;
            StatusText.Text = copied ? $"Copied {lines} line{(lines == 1 ? "" : "s")} of text." : $"Read {lines} line{(lines == 1 ? "" : "s")} of text.";
            new TextResultWindow(text, copied) { Owner = this }.Show();
        }
        catch (Capture.TextRecognition.NoLanguageException ex)
        {
            StatusText.Text = "";
            MessageBox.Show(this, ex.Message, "SnapLain", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or ArgumentException)
        {
            StatusText.Text = $"The text couldn't be read: {ex.Message}";
        }
        finally
        {
            CopyTextButton.IsEnabled = true;
        }
    }

    void Copy_Click(object sender, RoutedEventArgs e) => CopyToClipboard();

    void CopyToClipboard()
    {
        StatusText.Text = SetClipboardImage(_document.Flatten())
            ? "Copied to clipboard."
            : "Couldn't copy: another app is using the clipboard. Try again.";
    }

    // ---- share ---------------------------------------------------------------------------

    /// <summary>File name (without extension) used when the image leaves SnapLain.</summary>
    string ShareName => Path.GetFileNameWithoutExtension(_autoSavePath ?? _projectPath)
        ?? (_capturedAt is DateTime taken ? $"SnapLain_{taken:yyyy-MM-dd_HH-mm-ss}" : Path.GetFileNameWithoutExtension(_displayName));

    void Share_Click(object sender, RoutedEventArgs e)
    {
        ShareMenu.PlacementTarget = ShareButton;
        ShareMenu.IsOpen = true;
    }

    void Pin_Click(object sender, RoutedEventArgs e)
    {
        Capture.PinWindow.Pin(_document.Flatten());
        StatusText.Text = "Pinned on top. Drag it anywhere; Esc on the pin closes it.";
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
            MessageBox.Show(this, $"Couldn't print:\n{ex.Message}", "SnapLain", MessageBoxButton.OK, MessageBoxImage.Warning);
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
            MessageBox.Show(this, $"Couldn't open WhatsApp:\n{ex.Message}", "SnapLain", MessageBoxButton.OK, MessageBoxImage.Warning);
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
            MessageBox.Show(this, $"Couldn't open the Windows share panel:\n{ex.Message}", "SnapLain", MessageBoxButton.OK, MessageBoxImage.Warning);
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
            MessageBox.Show(this, $"Couldn't prepare the image:\n{ex.Message}", "SnapLain", MessageBoxButton.OK, MessageBoxImage.Warning);
            return null;
        }
    }


    // ---- menu bar ------------------------------------------------------------------------

    readonly Dictionary<Key, (Button Button, ContextMenu Menu)> _menus = new();

    static readonly (EditorTool Tool, string Name, string Key)[] ToolNames =
    {
        (EditorTool.Select, "Select / move", "V"), (EditorTool.Arrow, "Arrow", "A"), (EditorTool.Line, "Line", "L"),
        (EditorTool.Rectangle, "Rectangle", "R"), (EditorTool.Ellipse, "Ellipse", "E"), (EditorTool.Highlight, "Highlight", "H"),
        (EditorTool.Pen, "Pen", "P"), (EditorTool.Pixelate, "Blur", "B"), (EditorTool.Step, "Step number", "N"),
        (EditorTool.Text, "Text", "T"), (EditorTool.Eraser, "Eraser", "X"), (EditorTool.Crop, "Crop: copy an area", "C"),
    };

    void BuildMenuBar()
    {
        AddMenu("File", Key.F,
            Command("New", "Ctrl+N", NewPicture),
            Command("Open…", "Ctrl+O", () => Open_Click(this, new RoutedEventArgs())),
            null,
            Command("Save", "Ctrl+S", () => Save()),
            Command("Save as…", "Ctrl+Shift+S", () => Save(saveAs: true)),
            Command("Export…", "Ctrl+E", Export),
            null,
            Command("Print…", "Ctrl+P", Print),
            Command("Email…", "", () => Email_Click(this, new RoutedEventArgs())),
            Command("Send to WhatsApp", "", () => WhatsApp_Click(this, new RoutedEventArgs())),
            Command("Share with more apps…", "", () => MoreApps_Click(this, new RoutedEventArgs())),
            null,
            Command("Close", "Ctrl+W", Close));

        var undo = Command("Undo", "Ctrl+Z", Undo);
        var redo = Command("Redo", "Ctrl+Y", Redo);
        var delete = Command("Delete selected", "Del", Surface.DeleteSelected);
        var copyText = Command("Copy text (OCR)", "Ctrl+Shift+C", () => _ = CopyTextAsync());
        var edit = AddMenu("Edit", Key.E,
            undo, redo,
            null,
            Command("Copy picture", "Ctrl+C", CopyToClipboard),
            Command("Paste", "Ctrl+V", Paste),
            delete,
            null,
            copyText,
            Command("Pick a colour from the picture", "", () => PickColour_Click(this, new RoutedEventArgs())),
            Command("More colours…", "", () => CustomColour_Click(this, new RoutedEventArgs())));
        edit.Opened += (_, _) =>
        {
            undo.IsEnabled = _undo.CanUndo;
            redo.IsEnabled = _undo.CanRedo;
            delete.IsEnabled = Surface.Selected is not null;
            copyText.IsEnabled = CopyTextButton.IsEnabled;
        };

        AddMenu("Image", Key.I,
            Command("Rotate left", "", () => TransformPicture("left")),
            Command("Rotate right", "", () => TransformPicture("right")),
            Command("Flip horizontally", "", () => TransformPicture("flipH")),
            Command("Flip vertically", "", () => TransformPicture("flipV")),
            null,
            Command("Resize…", "", () => Resize_Click(this, new RoutedEventArgs())),
            Command("Crop: copy an area", "C", () => SelectTool(EditorTool.Crop)));

        var toolItems = ToolNames.Select(t => (t.Tool, Item: Command(t.Name, t.Key, () => SelectTool(t.Tool)))).ToList();
        var tools = AddMenu("Tools", Key.T, toolItems.Select(t => (MenuItem?)t.Item).ToArray());
        tools.Opened += (_, _) =>
        {
            foreach (var (tool, item) in toolItems)
                item.IsChecked = Surface.Tool == tool;
        };

        AddMenu("View", Key.V,
            Command("Zoom in", "Ctrl+Plus", () => StepZoom(+1)),
            Command("Zoom out", "Ctrl+Minus", () => StepZoom(-1)),
            Command("Actual size (100%)", "Ctrl+0", () => ZoomSlider.Value = 1),
            Command("Fit to window", "Ctrl+1", FitToWindow));
    }

    /// <summary>A menu-bar button that opens <paramref name="items"/> (null for a separator); Alt+<paramref name="accessKey"/> opens it too.</summary>
    ContextMenu AddMenu(string name, Key accessKey, params MenuItem?[] items)
    {
        var menu = new ContextMenu { Placement = PlacementMode.Bottom };
        foreach (var item in items)
            menu.Items.Add(item is null ? new Separator() : item);
        var button = new Button
        {
            Style = (Style)FindResource("GhostButton"),
            Content = name,
            Padding = new Thickness(10, 3, 10, 3),
            Focusable = false,
            ToolTip = $"{name} (Alt+{accessKey})",
        };
        AutomationProperties.SetName(button, name);
        button.Click += (_, _) => OpenMenu(menu, button);
        MenuBarItems.Children.Add(button);
        _menus[accessKey] = (button, menu);
        return menu;
    }

    static MenuItem Command(string header, string gesture, Action run)
    {
        var item = new MenuItem { Header = header, InputGestureText = gesture };
        item.Click += (_, _) => run();
        return item;
    }

    void TransformPicture(string tag) => ImageTransform_Click(new FrameworkElement { Tag = tag }, new RoutedEventArgs());

    /// <summary>
    /// File → New: an empty white picture in its own editor, the size of the picture on the clipboard (an area copied
    /// with Crop, ready to paste) or else of this one.
    /// </summary>
    void NewPicture()
    {
        var copied = ReadClipboardImage();
        ShowBeside(NewBlank(copied?.PixelWidth ?? _document.PixelWidth, copied?.PixelHeight ?? _document.PixelHeight));
    }

    static readonly double[] ZoomSteps = { 0.1, 0.25, 0.33, 0.5, 0.67, 0.75, 1, 1.25, 1.5, 2, 3, 4 };

    void StepZoom(int direction)
    {
        double current = ZoomSlider.Value;
        ZoomSlider.Value = direction > 0
            ? ZoomSteps.FirstOrDefault(z => z > current + 0.001, ZoomSlider.Maximum)
            : ZoomSteps.LastOrDefault(z => z < current - 0.001, ZoomSlider.Minimum);
    }

    // ---- keyboard ------------------------------------------------------------------------

    void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        bool ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        // Alt+F, E, I, T or V opens that menu of the menu bar.
        if (e.Key == Key.System && Keyboard.Modifiers == ModifierKeys.Alt && _menus.TryGetValue(e.SystemKey, out var menu))
        {
            OpenMenu(menu.Menu, menu.Button);
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Escape && Surface.IsPickingColour)
        {
            Surface.CancelColourPick();
            e.Handled = true;
            return;
        }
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
        bool shift = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
        switch (e.Key)
        {
            case Key.C when ctrl && shift: _ = CopyTextAsync(); break;
            case Key.Z when ctrl: Undo(); break;
            case Key.Y when ctrl: Redo(); break;
            case Key.S when ctrl && shift: Save(saveAs: true); break;
            case Key.S when ctrl: Save(); break;
            case Key.N when ctrl: NewPicture(); break;
            case Key.W when ctrl: Close(); break;
            case Key.OemPlus or Key.Add when ctrl: StepZoom(+1); break;
            case Key.OemMinus or Key.Subtract when ctrl: StepZoom(-1); break;
            case Key.D0 or Key.NumPad0 when ctrl: ZoomSlider.Value = 1; break;
            case Key.D1 or Key.NumPad1 when ctrl: FitToWindow(); break;
            case Key.E when ctrl: Export(); break;
            case Key.C when ctrl: CopyToClipboard(); break;
            case Key.V when ctrl: Paste(); break;
            case Key.O when ctrl: Open_Click(sender, e); break;
            case Key.P when ctrl: Print(); break;
            case Key.Delete or Key.Back: Surface.DeleteSelected(); break;
            case Key.V: SelectTool(EditorTool.Select); break;
            case Key.A: SelectTool(EditorTool.Arrow); break;
            case Key.L: SelectTool(EditorTool.Line); break;
            case Key.R: SelectTool(EditorTool.Rectangle); break;
            case Key.E: SelectTool(EditorTool.Ellipse); break;
            case Key.H: SelectTool(EditorTool.Highlight); break;
            case Key.P: SelectTool(EditorTool.Pen); break;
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
        var answer = MessageBox.Show(this, "Save changes to this capture?", "SnapLain",
            MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
        if (answer == MessageBoxResult.Cancel || (answer == MessageBoxResult.Yes && !Save()))
            e.Cancel = true;
    }
}
