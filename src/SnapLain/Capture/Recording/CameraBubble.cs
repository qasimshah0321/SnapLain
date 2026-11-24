using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using static SnapLain.Native.NativeMethods;

namespace SnapLain.Capture.Recording;

/// <summary>
/// The live camera in a rounded-corner (or round) bubble over the recording area. Drag it anywhere inside
/// the area and the camera moves there in the video; scroll on it to change its size. It is left out of
/// the screen capture: the recorder draws the camera into the video itself (<see cref="CameraOverlay"/>).
/// After recording stops it stays on screen until its × is clicked. It owns the camera and closes it.
/// </summary>
public sealed class CameraBubble : Window
{
    const int AreaMargin = 16; // as CameraOverlay.Place keeps the bubble inside the area

    readonly ICameraFrames _camera;
    readonly CameraOverlay _overlay;
    readonly Int32Rect _area;
    readonly CameraShape _shape;
    readonly bool _mirror;
    readonly Border _picture;
    readonly ImageBrush _brush;
    readonly StackPanel _message;
    readonly TextBlock _messageText;
    readonly Button _close;
    CameraSize _size;
    bool _recording = true;
    Int32Rect _rect;
    IntPtr _hwnd;
    WriteableBitmap? _bitmap;
    byte[] _frame = Array.Empty<byte>();
    long _version;
    POINT _dragFrom;
    Int32Rect _dragStart;

    public CameraBubble(ICameraFrames camera, CameraOverlay overlay, Int32Rect area, CameraShape shape, CameraSize size,
        bool mirror, double x, double y)
    {
        _camera = camera;
        _overlay = overlay;
        _area = area;
        _shape = shape;
        _size = size;
        _mirror = mirror;
        _rect = CameraOverlay.Place(area, CameraOverlay.BubbleSize(area, shape, size), x, y);

        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        FontFamily = (FontFamily)Application.Current.FindResource("UiFont");
        Title = "SnapLain camera";

        _brush = new ImageBrush { Stretch = Stretch.UniformToFill };
        if (mirror)
            _brush.RelativeTransform = new ScaleTransform(-1, 1, 0.5, 0.5);
        _picture = new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(0x1B, 0x1D, 0x2A)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0xE6, 0xFF, 0xFF, 0xFF)),
            Cursor = Cursors.SizeAll,
        };

        var icon = new Path { Style = (Style)Application.Current.FindResource("Icon"), Data = (Geometry)Application.Current.FindResource("IconCamera"), Width = 22, Height = 22, Stroke = Brushes.White };
        _messageText = new TextBlock { Text = "Starting camera…", Foreground = Brushes.White, FontSize = 12, Margin = new Thickness(0, 6, 0, 0), TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap };
        _message = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(10), IsHitTestVisible = false };
        _message.Children.Add(icon);
        _message.Children.Add(_messageText);

        var closeIcon = new Path { Data = Geometry.Parse("M0,0 L8,8 M8,0 L0,8"), Stroke = Brushes.White, StrokeThickness = 1.8, Width = 8, Height = 8, Stretch = Stretch.Fill };
        _close = new Button
        {
            Width = 24, Height = 24, Cursor = Cursors.Hand, ToolTip = "Close the camera", Visibility = Visibility.Hidden,
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top,
            Template = CloseTemplate(), Content = closeIcon, Focusable = false,
        };
        _close.Click += (_, _) => Close();

        var root = new Grid();
        root.Children.Add(_picture);
        root.Children.Add(_message);
        root.Children.Add(_close);
        Content = root;
        ToolTip = "Your camera  ·  drag to move it in the video  ·  scroll to resize  ·  right-click for background";

        SourceInitialized += (_, _) =>
        {
            _hwnd = new WindowInteropHelper(this).Handle;
            long style = GetWindowLongPtr(_hwnd, GWL_EXSTYLE).ToInt64();
            SetWindowLongPtr(_hwnd, GWL_EXSTYLE, new IntPtr(style | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW));
            SetWindowDisplayAffinity(_hwnd, WDA_EXCLUDEFROMCAPTURE);
            MoveTo(_rect);
        };
        SizeChanged += (_, _) => StyleShape();
        MouseEnter += (_, _) => _close.Visibility = Visibility.Visible;
        MouseLeave += (_, _) => _close.Visibility = _recording ? Visibility.Hidden : Visibility.Visible;
        MouseLeftButtonDown += OnDragStart;
        MouseMove += OnDrag;
        MouseLeftButtonUp += OnDragEnd;
        MouseWheel += OnWheel;
        CompositionTarget.Rendering += ShowFrame;
        Closed += (_, _) =>
        {
            CompositionTarget.Rendering -= ShowFrame;
            _overlay.Hide();
            _camera.Dispose();
        };
    }

    /// <summary>Raised when the user moves or resizes the bubble during a recording, to remember it for next time.</summary>
    public event Action<double, double, CameraSize>? PlacementChanged;

    /// <summary>The bubble on screen, in physical pixels.</summary>
    public Int32Rect ScreenRect => _rect;

    public CameraSize Size => _size;

    /// <summary>Recording is over: the bubble may leave the area and shows its × until closed.</summary>
    public void EndRecording()
    {
        _recording = false;
        _close.Visibility = Visibility.Visible;
        ToolTip = "Your camera  ·  click × to close it";
    }

    /// <summary>Shows why there's no picture (the camera wouldn't start or stopped).</summary>
    public void ShowProblem(string text)
    {
        _messageText.Text = text;
        _message.Visibility = Visibility.Visible;
        _close.Visibility = Visibility.Visible;
    }

    void ShowFrame(object? sender, EventArgs e)
    {
        if (_camera.Failure is { } failure && _message.Visibility != Visibility.Visible)
            ShowProblem(failure);
        if (!_camera.TryGetFrame(ref _frame, ref _version, out int width, out int height))
            return;
        if (_bitmap is null || _bitmap.PixelWidth != width || _bitmap.PixelHeight != height)
        {
            _bitmap = new WriteableBitmap(width, height, 96, 96, PixelFormats.Bgra32, null);
            _brush.ImageSource = _bitmap;
            _picture.Background = _brush;
        }
        _bitmap.WritePixels(new Int32Rect(0, 0, width, height), _frame, width * 4, 0);
        if (_camera.Failure is null)
            _message.Visibility = Visibility.Collapsed;
    }

    /// <summary>Corner radius and rim to match what the recorder draws, converted from pixels to DIPs.</summary>
    void StyleShape()
    {
        double perDip = PresentationSource.FromVisual(this)?.CompositionTarget?.TransformToDevice.M11 ?? 1;
        _picture.CornerRadius = new CornerRadius(Math.Min(ActualWidth, ActualHeight) * CameraOverlay.CornerShare(_shape));
        _picture.BorderThickness = new Thickness(CameraOverlay.RimWidth(_rect.Width, _rect.Height) / perDip);
        // The × sits inside the curve: further in for a circle.
        double inset = _shape == CameraShape.Circle ? Math.Min(ActualWidth, ActualHeight) * 0.13 : 6;
        _close.Margin = new Thickness(0, inset, inset, 0);
    }

    void MoveTo(Int32Rect rect)
    {
        // Inside the area (less its margin) while recording, so the camera stays in the video; on screen after.
        var bounds = _recording
            ? new Int32Rect(_area.X + AreaMargin, _area.Y + AreaMargin, Math.Max(rect.Width, _area.Width - 2 * AreaMargin), Math.Max(rect.Height, _area.Height - 2 * AreaMargin))
            : ScreenCapture.VirtualScreen;
        int x = Math.Clamp(rect.X, bounds.X, Math.Max(bounds.X, bounds.X + bounds.Width - rect.Width));
        int y = Math.Clamp(rect.Y, bounds.Y, Math.Max(bounds.Y, bounds.Y + bounds.Height - rect.Height));
        _rect = new Int32Rect(x, y, rect.Width, rect.Height);
        if (_hwnd != IntPtr.Zero)
            SetWindowPos(_hwnd, HWND_TOPMOST, x, y, rect.Width, rect.Height, SWP_NOACTIVATE | SWP_SHOWWINDOW);
        if (_recording)
            _overlay.Show(_rect, _shape, _mirror);
    }

    void OnDragStart(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject source && source.FindAncestor<Button>() is not null)
            return;
        GetCursorPos(out _dragFrom);
        _dragStart = _rect;
        CaptureMouse();
        e.Handled = true;
    }

    void OnDrag(object sender, MouseEventArgs e)
    {
        if (!IsMouseCaptured)
            return;
        GetCursorPos(out var at);
        MoveTo(new Int32Rect(_dragStart.X + at.X - _dragFrom.X, _dragStart.Y + at.Y - _dragFrom.Y, _rect.Width, _rect.Height));
    }

    void OnDragEnd(object sender, MouseButtonEventArgs e)
    {
        if (!IsMouseCaptured)
            return;
        ReleaseMouseCapture();
        Remember();
    }

    void OnWheel(object sender, MouseWheelEventArgs e)
    {
        var next = (CameraSize)Math.Clamp((int)_size + Math.Sign(e.Delta), (int)CameraSize.Small, (int)CameraSize.Large);
        e.Handled = true;
        if (next == _size)
            return;
        _size = next;
        // Grow or shrink about the middle, then keep it in bounds.
        var (w, h) = CameraOverlay.BubbleSize(_area, _shape, _size);
        MoveTo(new Int32Rect(_rect.X + (_rect.Width - w) / 2, _rect.Y + (_rect.Height - h) / 2, w, h));
        Remember();
    }

    void Remember()
    {
        if (!_recording)
            return;
        var (x, y) = CameraOverlay.Position(_area, _rect);
        PlacementChanged?.Invoke(x, y, _size);
    }

    static ControlTemplate CloseTemplate()
    {
        var template = new ControlTemplate(typeof(Button));
        var circle = new FrameworkElementFactory(typeof(Border));
        circle.SetValue(Border.CornerRadiusProperty, new CornerRadius(12));
        circle.SetValue(Border.BackgroundProperty, new SolidColorBrush(Color.FromArgb(0xCC, 0x10, 0x11, 0x18)));
        var content = new FrameworkElementFactory(typeof(ContentPresenter));
        content.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Center);
        content.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
        circle.AppendChild(content);
        template.VisualTree = circle;
        return template;
    }
}
