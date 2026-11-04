using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using SnapLain.Editor.Model;

namespace SnapLain.Editor;

public enum EditorTool { Select, Arrow, Line, Rectangle, Ellipse, Highlight, Pen, Pixelate, Step, Text, Eraser, Crop }

/// <summary>
/// Draws a <see cref="SnapDocument"/> at 1 DIP per image pixel and turns mouse input into
/// annotations. Zoom is applied from outside through LayoutTransform.
/// </summary>
public sealed class AnnotationCanvas : FrameworkElement
{
    static readonly Pen SelectionPen = MakeDashedPen(Color.FromRgb(0x2D, 0x9C, 0xDB));
    static readonly Pen CropPen = MakeDashedPen(Colors.White);
    static readonly Brush CropDim = Freeze(new SolidColorBrush(Color.FromArgb(0x99, 0, 0, 0)));
    static readonly Pen EraserRingOuter = MakePen(Color.FromArgb(0xB0, 0, 0, 0), 3);
    static readonly Pen EraserRingInner = MakePen(Colors.White, 1.2);

    SnapDocument? _document;
    Point _down, _last;
    TwoPointAnnotation? _creating;
    EraserAnnotation? _erasing;
    PenAnnotation? _drawing; // a pen stroke being drawn
    Point? _hover;
    bool _moving, _moved;
    LineHandle _dragging; // an end or the bend of the selected line being dragged
    Cursor? _cursorBeforeHandle;
    Rect? _cropRect;

    // Colour picking: the next click reports the screenshot's colour there, read from these pixels.
    Action<uint>? _pickColour;
    byte[]? _pickPixels;
    int _pickWidth, _pickHeight;
    Cursor? _cursorBeforePick;

    // Text being typed on the picture: the box sits exactly where the text is drawn.
    TextBox? _editor;
    TextAnnotation? _editing;
    int _editingIndex = -1; // where an existing text sits in the list (it's taken out while edited); -1 for new text
    string _editingOriginal = "";
    TextAnnotation? _editingBefore; // as it was, for undo and Esc

    public AnnotationCanvas()
    {
        Focusable = true;
        ClipToBounds = true;
        Cursor = Cursors.Cross;
    }

    /// <summary>Raised before the document is mutated, so the owner can take an undo snapshot.</summary>
    public event Action? BeforeChange;
    public event Action? Changed;
    public event Action<Int32Rect>? CropRequested;


    public SnapDocument? Document
    {
        get => _document;
        set { _document = value; Refresh(); }
    }

    public const uint DefaultColor = 0xFFE53935;

    public EditorTool Tool { get; set; } = EditorTool.Arrow;
    public uint CurrentColor { get; set; } = DefaultColor;
    public double CurrentWidth { get; set; } = 4;

    // The style new text gets; changing a text's style updates these too, so the next text matches.
    public string CurrentFont { get; set; } = TextAnnotation.DefaultFont;
    public double CurrentTextSize { get; set; } = 28;
    public bool CurrentBold { get; set; } = true;
    public bool CurrentItalic { get; set; }

    // The same for new rectangles; the outline is CurrentColor at CurrentWidth.
    public ShapeKind CurrentShape { get; set; }
    public uint? CurrentFill { get; set; }
    public bool CurrentOutline { get; set; } = true;
    public double CurrentOpacity { get; set; } = 1;

    // The same for new lines and arrows; the colour and width are CurrentColor and CurrentWidth.
    public double CurrentBend { get; set; }
    public LineDash CurrentDash { get; set; }
    public ArrowHead CurrentHead { get; set; }
    public double CurrentHeadSize { get; set; } = 1;
    public bool CurrentBothEnds { get; set; }

    Annotation? _selected;
    public Annotation? Selected
    {
        get => _selected;
        private set
        {
            if (_selected == value)
                return;
            _selected = value;
            StyleContextChanged?.Invoke();
        }
    }

    /// <summary>The text being typed or selected, whose style the text controls show and change.</summary>
    public TextAnnotation? ActiveText => _editing ?? Selected as TextAnnotation;

    /// <summary>The selected rectangle, whose shape controls show and change.</summary>
    public RectangleAnnotation? ActiveShape => Selected as RectangleAnnotation;

    /// <summary>The selected line or arrow, whose line controls show and change.</summary>
    public LineAnnotation? ActiveLine => Selected as LineAnnotation;

    /// <summary>Raised when <see cref="ActiveText"/>, <see cref="ActiveShape"/> or <see cref="ActiveLine"/> may have changed.</summary>
    public event Action? StyleContextChanged;

    /// <summary>Focus moving into this element (the style controls) doesn't end typing.</summary>
    public FrameworkElement? KeepEditingWithin { get; set; }

    /// <summary>Changes the style of the text being typed or the selected text (one undo step).</summary>
    public void ApplyTextStyle(Action<TextAnnotation> change)
    {
        if (_editing is not null)
        {
            change(_editing);
            StyleEditor();
            return; // becomes part of the edit's undo step when typing ends
        }
        if (Selected is TextAnnotation text)
        {
            BeforeChange?.Invoke();
            change(text);
            NotifyChanged();
        }
    }

    /// <summary>
    /// Changes the selected rectangle. <paramref name="checkpoint"/> false folds the change into the
    /// previous undo step, for a slider being dragged.
    /// </summary>
    public void ApplyShapeStyle(Action<RectangleAnnotation> change, bool checkpoint = true)
    {
        if (ActiveShape is not { } shape)
            return;
        if (checkpoint)
            BeforeChange?.Invoke();
        change(shape);
        NotifyChanged();
    }

    /// <summary>Changes the selected line or arrow (one undo step).</summary>
    public void ApplyLineStyle(Action<LineAnnotation> change)
    {
        if (ActiveLine is not { } line)
            return;
        BeforeChange?.Invoke();
        change(line);
        NotifyChanged();
    }

    /// <summary>Returns the keyboard to the text being typed, after using a style control.</summary>
    public void FocusTextEditor() => _editor?.Focus();

    public bool IsPickingColour => _pickColour is not null;

    /// <summary>Raised when colour picking ends, by a click or by cancelling.</summary>
    public event Action? ColourPickEnded;

    /// <summary>
    /// Waits for a click on the picture and passes the screenshot's colour there (annotations aside)
    /// to <paramref name="picked"/>. The selection is kept, so the colour can go to the selected shape.
    /// </summary>
    public void BeginColourPick(Action<uint> picked)
    {
        if (_document is null)
            return;
        var source = new System.Windows.Media.Imaging.FormatConvertedBitmap(_document.BaseImage, PixelFormats.Bgra32, null, 0);
        _pickWidth = source.PixelWidth;
        _pickHeight = source.PixelHeight;
        _pickPixels = new byte[_pickWidth * _pickHeight * 4];
        source.CopyPixels(_pickPixels, _pickWidth * 4, 0);
        if (_pickColour is null)
            _cursorBeforePick = Cursor;
        _pickColour = picked;
        Cursor = Cursors.Cross;
        Focus();
        InvalidateVisual();
    }

    public void CancelColourPick()
    {
        if (IsPickingColour)
            EndColourPick(null);
    }

    void EndColourPick(uint? colour)
    {
        var picked = _pickColour;
        _pickColour = null;
        _pickPixels = null;
        Cursor = _cursorBeforePick;
        InvalidateVisual();
        ColourPickEnded?.Invoke();
        if (colour is uint c)
            picked?.Invoke(c);
    }

    /// <summary>The opaque screenshot colour under <paramref name="p"/> while picking.</summary>
    uint? ColourAt(Point p)
    {
        if (_pickPixels is null || _pickWidth == 0 || _pickHeight == 0)
            return null;
        int x = Math.Clamp((int)Math.Floor(p.X), 0, _pickWidth - 1);
        int y = Math.Clamp((int)Math.Floor(p.Y), 0, _pickHeight - 1);
        int i = (y * _pickWidth + x) * 4;
        return 0xFF000000 | (uint)_pickPixels[i + 2] << 16 | (uint)_pickPixels[i + 1] << 8 | _pickPixels[i];
    }

    public void Refresh()
    {
        CancelColourPick(); // the picture may have changed (undo, crop)
        DropEditor(); // the document was replaced (undo, crop): the text being typed belonged to the old one
        Selected = null;
        InvalidateMeasure();
        InvalidateVisual();
    }

    /// <summary>Adds <paramref name="annotation"/> on top (one undo step) and selects it, ready to move.</summary>
    public void AddAndSelect(Annotation annotation)
    {
        if (_document is null)
            return;
        BeforeChange?.Invoke();
        _document.Annotations.Add(annotation);
        Selected = annotation;
        NotifyChanged();
    }

    public void DeleteSelected()
    {
        if (_document is null || Selected is null)
            return;
        BeforeChange?.Invoke();
        _document.Annotations.Remove(Selected);
        Selected = null;
        NotifyChanged();
    }

    public void ApplyStyleToSelected()
    {
        if (_editing is not null)
        {
            _editing.ColorArgb = CurrentColor; // a text's size has its own control; width doesn't apply
            StyleEditor();
            return;
        }
        if (Selected is null)
            return;
        if (Selected is TextAnnotation { Size: not null } styled)
        {
            BeforeChange?.Invoke();
            styled.ColorArgb = CurrentColor;
            NotifyChanged();
            return;
        }
        BeforeChange?.Invoke();
        Selected.ColorArgb = CurrentColor;
        Selected.StrokeWidth = CurrentWidth;
        NotifyChanged();
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        _editor?.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        return _document is null ? new Size(0, 0) : new Size(_document.PixelWidth, _document.PixelHeight);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        if (_editor is not null && _editing is not null)
            _editor.Arrange(new Rect(EditorOrigin(_editing), _editor.DesiredSize));
        return finalSize;
    }

    protected override int VisualChildrenCount => _editor is null ? 0 : 1;

    protected override Visual GetVisualChild(int index) => _editor ?? throw new ArgumentOutOfRangeException(nameof(index));

    protected override void OnRender(DrawingContext dc)
    {
        if (_document is null)
            return;
        double ppd = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        _document.Render(dc, ppd, _erasing);
        _creating?.Render(dc, new RenderContext(_document.BaseImage, ppd));
        _drawing?.Render(dc, new RenderContext(_document.BaseImage, ppd));

        if (Tool == EditorTool.Eraser && _hover is Point brush)
        {
            double radius = CurrentWidth * 2; // EraserAnnotation.Diameter / 2
            dc.DrawEllipse(null, EraserRingOuter, brush, radius, radius);
            dc.DrawEllipse(null, EraserRingInner, brush, radius, radius);
        }

        if (Selected is LineAnnotation line)
            DrawLineHandles(dc, line);
        else if (Selected is not null)
        {
            var bounds = Selected.GetBounds();
            bounds.Inflate(4, 4);
            dc.DrawRectangle(null, SelectionPen, bounds);
        }
        if (_editor is not null && _editing is not null)
        {
            var bounds = new Rect(EditorOrigin(_editing), _editor.DesiredSize);
            bounds.Inflate(3, 3);
            dc.DrawRectangle(null, SelectionPen, bounds);
        }

        // The colour a click would pick, in a swatch beside the cursor, kept the same size at any zoom.
        if (IsPickingColour && _hover is Point at && ColourAt(at) is uint under)
        {
            double scale = LayoutTransform.Value.M11 is > 0 and var s ? s : 1;
            var centre = at + new Vector(22, 22) / scale;
            double radius = 13 / scale;
            dc.DrawEllipse(Freeze(new SolidColorBrush(Annotation.ToColor(under))), null, centre, radius, radius);
            dc.DrawEllipse(null, new Pen(Brushes.White, 2.5 / scale), centre, radius, radius);
            dc.DrawEllipse(null, new Pen(EraserRingOuter.Brush, 1 / scale), centre, radius + 1.6 / scale, radius + 1.6 / scale);
        }

        if (_cropRect is Rect crop)
        {
            var full = new Rect(0, 0, _document.PixelWidth, _document.PixelHeight);
            dc.DrawGeometry(CropDim, null, new CombinedGeometry(GeometryCombineMode.Exclude,
                new RectangleGeometry(full), new RectangleGeometry(crop)));
            dc.DrawRectangle(null, CropPen, crop);
        }
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        if (_document is null)
            return;
        if (IsPickingColour)
        {
            EndColourPick(ColourAt(Clamp(e.GetPosition(this))));
            e.Handled = true;
            return;
        }
        if (_editor is not null)
        {
            // A click outside the text being typed finishes it, and does nothing else.
            EndTextEdit(commit: true);
            Focus();
            e.Handled = true;
            return;
        }
        Focus();
        _down = _last = Clamp(e.GetPosition(this));
        e.Handled = true;

        // The selected line's handles work with the drawing tools too, so a new arrow can be bent right away.
        if (HandlesActive && Selected is LineAnnotation selectedLine
            && HandleAt(selectedLine, e.GetPosition(this)) is var handle and not LineHandle.None)
        {
            _dragging = handle;
            _moved = false;
            CaptureMouse();
            return;
        }

        switch (Tool)
        {
            case EditorTool.Select:
                Selected = HitTopmost(_down);
                if (e.ClickCount == 2 && Selected is TextAnnotation clicked)
                {
                    BeginTextEdit(clicked);
                    break;
                }
                _moving = Selected is not null;
                _moved = false;
                CaptureMouse();
                InvalidateVisual();
                break;

            case EditorTool.Step:
                BeforeChange?.Invoke();
                Add(new StepAnnotation { X = _down.X, Y = _down.Y, Number = _document.NextStep++ });
                break;

            case EditorTool.Text:
                // Clicking existing text edits it rather than adding more on top.
                if (HitTopmost(_down) is TextAnnotation existing)
                    BeginTextEdit(existing);
                else
                    BeginTextEdit(new TextAnnotation
                    {
                        X = _down.X, Y = _down.Y, ColorArgb = CurrentColor, StrokeWidth = CurrentWidth,
                        Size = CurrentTextSize, Font = CurrentFont, Bold = CurrentBold, Italic = CurrentItalic,
                    });
                break;

            case EditorTool.Crop:
                _cropRect = new Rect(_down, _down);
                CaptureMouse();
                break;

            case EditorTool.Pen:
                Selected = null;
                _drawing = new PenAnnotation { ColorArgb = CurrentColor, StrokeWidth = CurrentWidth };
                _drawing.AddPoint(_down);
                CaptureMouse();
                InvalidateVisual();
                break;

            case EditorTool.Eraser:
                Selected = null;
                _erasing = new EraserAnnotation { StrokeWidth = CurrentWidth };
                _erasing.AddPoint(_down);
                CaptureMouse();
                InvalidateVisual();
                break;

            default:
                _creating = CreateShape(Tool);
                // The highlighter keeps its own yellow until the user picks a colour other than the default.
                if (_creating is not HighlightAnnotation || CurrentColor != DefaultColor)
                    _creating.ColorArgb = CurrentColor;
                _creating.StrokeWidth = CurrentWidth;
                if (_creating is RectangleAnnotation shape)
                {
                    shape.Shape = CurrentShape;
                    shape.FillArgb = CurrentFill;
                    shape.Outline = CurrentOutline;
                    shape.Opacity = CurrentOpacity;
                }
                if (_creating is LineAnnotation newLine)
                {
                    newLine.Bend = CurrentBend;
                    newLine.Dash = CurrentDash;
                }
                if (_creating is ArrowAnnotation arrow)
                {
                    arrow.Head = CurrentHead;
                    arrow.HeadSize = CurrentHeadSize;
                    arrow.BothEnds = CurrentBothEnds;
                }
                _creating.Start = _creating.End = _down;
                CaptureMouse();
                break;
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (Tool == EditorTool.Eraser || IsPickingColour)
        {
            _hover = e.GetPosition(this);
            InvalidateVisual();
        }
        if (!IsMouseCaptured)
        {
            UpdateHandleCursor(e.GetPosition(this));
            return;
        }
        var p = Clamp(e.GetPosition(this));

        if (_dragging != LineHandle.None && Selected is LineAnnotation dragged)
        {
            if (!_moved)
            {
                BeforeChange?.Invoke();
                _moved = true;
            }
            bool snap = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
            switch (_dragging)
            {
                case LineHandle.Start: dragged.Start = snap ? Snap(dragged, dragged.End, p) : p; break;
                case LineHandle.End: dragged.End = snap ? Snap(dragged, dragged.Start, p) : p; break;
                default:
                    dragged.BendThrough(p);
                    if (snap)
                        dragged.Bend = Math.Round(dragged.Bend * 10) / 10; // Shift steps the bend
                    break;
            }
        }
        else if (_moving && Selected is not null)
        {
            if (!_moved)
            {
                BeforeChange?.Invoke();
                _moved = true;
            }
            Selected.Offset(p.X - _last.X, p.Y - _last.Y);
            _last = p;
        }
        else if (_creating is not null)
        {
            bool snap = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
            _creating.End = snap ? Snap(_creating, _down, p) : p;
        }
        else if (_cropRect is not null)
        {
            _cropRect = new Rect(_down, p);
        }
        else if (_erasing is not null && (p - _erasing.Points[^1]).Length >= 1.5)
        {
            _erasing.AddPoint(p);
        }
        else if (_drawing is not null && (p - _drawing.Points[^1]).Length >= 1.5)
        {
            _drawing.AddPoint(p);
        }
        InvalidateVisual();
    }

    protected override void OnMouseRightButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseRightButtonDown(e);
        if (IsPickingColour)
        {
            CancelColourPick();
            e.Handled = true;
        }
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        _hover = null;
        InvalidateVisual();
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (!IsMouseCaptured)
            return;
        ReleaseMouseCapture();

        if (_dragging != LineHandle.None)
        {
            _dragging = LineHandle.None;
            if (_moved)
            {
                NotifyChanged();
                StyleContextChanged?.Invoke(); // the line controls show whether it's curved
            }
        }
        else if (_moving)
        {
            _moving = false;
            if (_moved)
                NotifyChanged();
        }
        else if (_creating is not null)
        {
            var shape = _creating;
            _creating = null;
            var b = shape.GetBounds();
            if (b.Width + b.Height > 4)
            {
                BeforeChange?.Invoke();
                Add(shape);
            }
            InvalidateVisual();
        }
        else if (_drawing is not null)
        {
            var stroke = _drawing;
            _drawing = null;
            BeforeChange?.Invoke();
            _document!.Annotations.Add(stroke);
            NotifyChanged(); // not selected, so the next stroke can start right away without a selection frame
        }
        else if (_erasing is not null)
        {
            var stroke = _erasing;
            _erasing = null;
            // A stroke over bare screenshot erases nothing; don't keep it or add an undo step for it.
            var area = stroke.GetBounds();
            if (_document!.Annotations.Any(a => a is not EraserAnnotation && a.GetBounds().IntersectsWith(area)))
            {
                BeforeChange?.Invoke();
                _document.Annotations.Add(stroke);
                NotifyChanged();
            }
            else
                InvalidateVisual();
        }
        else if (_cropRect is Rect crop)
        {
            _cropRect = null;
            var area = new Int32Rect((int)crop.X, (int)crop.Y, (int)crop.Width, (int)crop.Height);
            if (area.Width > 4 && area.Height > 4)
                CropRequested?.Invoke(area);
            InvalidateVisual();
        }
    }

    // ---- typing text on the picture ---------------------------------------------------------------

    /// <summary>
    /// Turns <paramref name="text"/> into a box to type in, in its own font, size and colour, right where it is drawn.
    /// Enter (or a click elsewhere) keeps the change; Shift+Enter starts a new line; Esc puts the text back as it was.
    /// </summary>
    void BeginTextEdit(TextAnnotation text)
    {
        if (_document is null)
            return;
        EndTextEdit(commit: true);
        _editing = text;
        _editingOriginal = text.Text;
        _editingBefore = (TextAnnotation)text.Clone();
        _editingIndex = _document.Annotations.IndexOf(text);
        if (_editingIndex >= 0)
            _document.Annotations.RemoveAt(_editingIndex); // drawn by the box while it's being typed
        Selected = null;

        _editor = new TextBox
        {
            Text = text.Text,
            // A light veil keeps the words readable while typing, whatever the picture; the halo returns when done.
            Background = new SolidColorBrush(Color.FromArgb(0x40, 0, 0, 0)),
            BorderThickness = new Thickness(0),
            Padding = new Thickness(0),
            AcceptsReturn = true,
            TextWrapping = TextWrapping.NoWrap,
            Cursor = Cursors.IBeam,
        };
        _editor.Template = PlainTextBoxTemplate;
        StyleEditor();
        _editor.PreviewKeyDown += OnEditorKey;
        _editor.TextChanged += (_, _) => { InvalidateMeasure(); InvalidateVisual(); };
        // Typing ends when the focus moves elsewhere in SnapLain, not when switching to another app.
        _editor.LostKeyboardFocus += (_, e) =>
        {
            if (e.NewFocus is DependencyObject next && !IsWithin(next, KeepEditingWithin))
                EndTextEdit(commit: true);
        };
        AddVisualChild(_editor);
        StyleContextChanged?.Invoke();
        InvalidateMeasure();
        InvalidateVisual();
        var editor = _editor;
        Dispatcher.BeginInvoke(() =>
        {
            editor.Focus();
            editor.SelectAll();
        }, DispatcherPriority.Input);
    }

    /// <summary>Gives the typing box the text's current font, size, weight, slant and colour.</summary>
    void StyleEditor()
    {
        if (_editor is null || _editing is not TextAnnotation text)
            return;
        var brush = new SolidColorBrush(Annotation.ToColor(text.ColorArgb));
        _editor.FontFamily = new FontFamily(text.FontName);
        _editor.FontSize = text.FontSize;
        _editor.FontWeight = text.Weight;
        _editor.FontStyle = text.Italic ? FontStyles.Italic : FontStyles.Normal;
        _editor.Foreground = brush;
        _editor.CaretBrush = brush;
        _editor.MinWidth = text.FontSize;
        InvalidateMeasure();
        InvalidateVisual();
    }

    /// <summary>Whether <paramref name="node"/> is inside <paramref name="area"/>, counting menus opened from it.</summary>
    static bool IsWithin(DependencyObject node, DependencyObject? area)
    {
        for (var current = node; current is not null && area is not null;)
        {
            if (current == area)
                return true;
            current = current is System.Windows.Controls.ContextMenu menu ? menu.PlacementTarget
                : (current is Visual ? VisualTreeHelper.GetParent(current) : null) ?? LogicalTreeHelper.GetParent(current);
        }
        return false;
    }

    void OnEditorKey(object sender, KeyEventArgs e)
    {
        // Esc keeps what was typed, like clicking away; Ctrl+Z takes it back out.
        if (e.Key == Key.Escape)
        {
            EndTextEdit(commit: true);
            Focus();
            e.Handled = true;
        }
        else if (e.Key == Key.Enter && !Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
        {
            EndTextEdit(commit: true);
            Focus();
            e.Handled = true;
        }
    }

    /// <summary>
    /// Puts the text back in the picture. A changed text is one undo step; new text left empty is dropped, and
    /// clearing an existing text removes it.
    /// </summary>
    void EndTextEdit(bool commit)
    {
        if (_editor is null || _editing is null || _document is null)
            return;
        var editor = _editor;
        var text = _editing;
        _editor = null; // first, so focus changes from removing the box don't end it twice
        _editing = null;
        RemoveVisualChild(editor);

        var before = _editingBefore!;
        if (!commit)
        {
            // Esc: the text goes back exactly as it was (words and style); new text is dropped.
            if (_editingIndex >= 0)
                _document.Annotations.Insert(Math.Min(_editingIndex, _document.Annotations.Count), before);
            Selected = _editingIndex >= 0 ? before : null;
            Finish();
            return;
        }

        string value = editor.Text.ReplaceLineEndings("\n").Trim();
        bool changed = value != _editingOriginal || !text.SameStyle(before);
        text.Text = value;
        if (_editingIndex >= 0)
        {
            int index = Math.Min(_editingIndex, _document.Annotations.Count);
            // The undo snapshot is taken with the text as it was, then the edited one takes its place.
            _document.Annotations.Insert(index, changed ? before : text);
            if (changed)
            {
                BeforeChange?.Invoke();
                if (value.Length == 0)
                    _document.Annotations.RemoveAt(index);
                else
                    _document.Annotations[index] = text;
            }
        }
        else if (value.Length > 0)
        {
            BeforeChange?.Invoke();
            _document.Annotations.Add(text);
        }
        Selected = value.Length > 0 ? text : null;
        if (changed || (_editingIndex < 0 && value.Length > 0))
            Changed?.Invoke();
        Finish();

        void Finish()
        {
            _editingBefore = null;
            InvalidateMeasure();
            InvalidateVisual();
            StyleContextChanged?.Invoke();
        }
    }

    /// <summary>Removes the box without touching the document (which has been replaced).</summary>
    void DropEditor()
    {
        if (_editor is null)
            return;
        var editor = _editor;
        _editor = null;
        _editing = null;
        _editingBefore = null;
        RemoveVisualChild(editor);
        StyleContextChanged?.Invoke();
    }

    /// <summary>The box's corner, so its text lines up with where the annotation draws it.</summary>
    static Point EditorOrigin(TextAnnotation text) => new(text.X - EditorTextInset, text.Y);

    /// <summary>A TextBox indents its text by this much from its edge.</summary>
    const double EditorTextInset = 2;

    /// <summary>Just the text area: no border, padding or focus visuals of the app's text box style.</summary>
    static readonly ControlTemplate PlainTextBoxTemplate = CreatePlainTemplate();

    static ControlTemplate CreatePlainTemplate()
    {
        var host = new FrameworkElementFactory(typeof(ScrollViewer), "PART_ContentHost");
        host.SetValue(ScrollViewer.HorizontalScrollBarVisibilityProperty, ScrollBarVisibility.Hidden);
        host.SetValue(ScrollViewer.VerticalScrollBarVisibilityProperty, ScrollBarVisibility.Hidden);
        host.SetValue(Control.FocusVisualStyleProperty, null);
        var border = new FrameworkElementFactory(typeof(Border));
        border.SetBinding(Border.BackgroundProperty, new System.Windows.Data.Binding(nameof(Control.Background))
        {
            RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent,
        });
        border.AppendChild(host);
        var template = new ControlTemplate(typeof(TextBox)) { VisualTree = border };
        template.Seal();
        return template;
    }

    void Add(Annotation annotation)
    {
        if (annotation is not TwoPointAnnotation)
        {
            annotation.ColorArgb = CurrentColor;
            annotation.StrokeWidth = CurrentWidth;
        }
        _document!.Annotations.Add(annotation);
        Selected = annotation;
        NotifyChanged();
    }

    void NotifyChanged()
    {
        InvalidateVisual();
        Changed?.Invoke();
    }

    Annotation? HitTopmost(Point p)
    {
        for (int i = _document!.Annotations.Count - 1; i >= 0; i--)
            if (_document.Annotations[i].HitTest(p))
                return _document.Annotations[i];
        return null;
    }

    Point Clamp(Point p) => new(
        Math.Clamp(p.X, 0, _document?.PixelWidth ?? 0),
        Math.Clamp(p.Y, 0, _document?.PixelHeight ?? 0));

    static TwoPointAnnotation CreateShape(EditorTool tool) => tool switch
    {
        EditorTool.Arrow => new ArrowAnnotation(),
        EditorTool.Line => new LineAnnotation(),
        EditorTool.Rectangle => new RectangleAnnotation(),
        EditorTool.Ellipse => new EllipseAnnotation(),
        EditorTool.Highlight => new HighlightAnnotation(),
        EditorTool.Pixelate => new PixelateAnnotation(),
        _ => throw new ArgumentOutOfRangeException(nameof(tool)),
    };

    enum LineHandle { None, Start, End, Bend }

    /// <summary>Screen pixels per image pixel, so handles keep their size at any zoom.</summary>
    double ZoomScale => LayoutTransform.Value.M11 is > 0 and var s ? s : 1;

    const double HandleRadius = 5.5; // on screen

    bool HandlesActive => !IsPickingColour && Tool is not (EditorTool.Crop or EditorTool.Eraser or EditorTool.Pen);

    LineHandle HandleAt(LineAnnotation line, Point p)
    {
        double reach = (HandleRadius + 4) / ZoomScale;
        if ((p - line.End).Length <= reach)
            return LineHandle.End;
        if ((p - line.Start).Length <= reach)
            return LineHandle.Start;
        if ((p - line.Middle).Length <= reach)
            return LineHandle.Bend;
        return LineHandle.None;
    }

    /// <summary>A hand over the selected line's handles, so they read as something to drag.</summary>
    void UpdateHandleCursor(Point p)
    {
        bool over = HandlesActive && Selected is LineAnnotation line && HandleAt(line, p) != LineHandle.None;
        if (over && _cursorBeforeHandle is null)
        {
            _cursorBeforeHandle = Cursor;
            Cursor = Cursors.Hand;
        }
        else if (!over && _cursorBeforeHandle is not null)
        {
            Cursor = _cursorBeforeHandle;
            _cursorBeforeHandle = null;
        }
    }

    /// <summary>Round handles on the ends to move them, and a diamond in the middle to bend the line.</summary>
    void DrawLineHandles(DrawingContext dc, LineAnnotation line)
    {
        double scale = ZoomScale, r = HandleRadius / scale;
        var outline = new Pen(SelectionPen.Brush, 1.5 / scale);
        outline.Freeze();
        var white = new Pen(Brushes.White, 1.5 / scale);
        white.Freeze();
        if (line.IsCurved)
        {
            // A faint guide through the bend handle shows what it does.
            var guide = new Pen(SelectionPen.Brush, 1 / scale) { DashStyle = DashStyles.Dot };
            guide.Freeze();
            dc.DrawLine(guide, line.Start, line.Middle);
            dc.DrawLine(guide, line.Middle, line.End);
        }
        foreach (var end in new[] { line.Start, line.End })
            dc.DrawEllipse(Brushes.White, outline, end, r, r);
        var m = line.Middle;
        double d = r * 1.3;
        var diamond = new StreamGeometry();
        using (var g = diamond.Open())
        {
            g.BeginFigure(new Point(m.X, m.Y - d), isFilled: true, isClosed: true);
            g.PolyLineTo(new[] { new Point(m.X + d, m.Y), new Point(m.X, m.Y + d), new Point(m.X - d, m.Y) }, true, false);
        }
        diamond.Freeze();
        dc.DrawGeometry(SelectionPen.Brush, white, diamond);
    }

    /// <summary>Shift-drag: lines snap to 45° steps, boxes become squares.</summary>
    static Point Snap(TwoPointAnnotation shape, Point start, Point p)
    {
        var v = p - start;
        if (shape is LineAnnotation)
        {
            double angle = Math.Round(Math.Atan2(v.Y, v.X) / (Math.PI / 4)) * (Math.PI / 4);
            return start + new Vector(Math.Cos(angle), Math.Sin(angle)) * v.Length;
        }
        double side = Math.Max(Math.Abs(v.X), Math.Abs(v.Y));
        return start + new Vector(Math.Sign(v.X) * side, Math.Sign(v.Y) * side);
    }

    static Pen MakePen(Color color, double thickness)
    {
        var pen = new Pen(new SolidColorBrush(color), thickness);
        pen.Freeze();
        return pen;
    }

    static Pen MakeDashedPen(Color color)
    {
        var pen = new Pen(new SolidColorBrush(color), 1.5) { DashStyle = DashStyles.Dash };
        pen.Freeze();
        return pen;
    }

    static Brush Freeze(Brush brush)
    {
        brush.Freeze();
        return brush;
    }
}
