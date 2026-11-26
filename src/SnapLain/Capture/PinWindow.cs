using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using static SnapLain.Native.NativeMethods;

namespace SnapLain.Capture;

/// <summary>
/// A picture pinned on top of every window, at its real size (one screen pixel per picture pixel), for keeping a
/// reference in view while working in another app. Drag to move, scroll to zoom, Ctrl+scroll for see-through,
/// double-click to edit, Esc or the middle button to close; right-click for the rest.
/// </summary>
public sealed class PinWindow : Window
{
    const double Frame = 10; // room around the picture for its shadow, in DIPs
    static readonly List<PinWindow> Open = new();

    readonly BitmapSource _image;
    readonly Int32Rect? _placeAt;
    readonly Image _picture;
    readonly Border _card;
    readonly Border _badge;
    readonly TextBlock _badgeText;
    double _zoom = 1;

    /// <summary>Raised to open the picture in the editor (double-click or Edit).</summary>
    public static event Action<BitmapSource>? EditRequested;

    /// <param name="screenArea">Where the picture was captured, in physical screen pixels: the pin covers it exactly.
    /// Null puts it near the pointer.</param>
    public PinWindow(BitmapSource image, Int32Rect? screenArea = null)
    {
        _image = image;
        _placeAt = screenArea;
        Title = "Pinned picture — SnapLain";
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Topmost = true;
        SizeToContent = SizeToContent.WidthAndHeight;
        WindowStartupLocation = WindowStartupLocation.Manual;
        UseLayoutRounding = true;
        FontFamily = (FontFamily)Application.Current.FindResource("UiFont");

        _picture = new Image { Source = image, Stretch = Stretch.Fill, SnapsToDevicePixels = true };
        _badgeText = new TextBlock { Foreground = Brushes.White, FontSize = 12, FontWeight = FontWeights.SemiBold };
        _badge = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(0xE6, 0x1B, 0x1D, 0x2A)), CornerRadius = new CornerRadius(6),
            Padding = new Thickness(8, 3, 8, 3), Margin = new Thickness(6), Child = _badgeText,
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom,
            Opacity = 0, IsHitTestVisible = false,
        };
        var layers = new Grid();
        layers.Children.Add(_picture);
        layers.Children.Add(_badge);
        _card = new Border
        {
            Margin = new Thickness(Frame),
            BorderThickness = new Thickness(1),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0xB0, 0x1E, 0x88, 0xE5)),
            Background = Brushes.White,
            Effect = new DropShadowEffect { BlurRadius = 14, ShadowDepth = 2, Opacity = 0.5 },
            Child = layers,
            Cursor = Cursors.SizeAll,
            ToolTip = "Pinned: drag to move · scroll to zoom · Ctrl+scroll to see through · double-click to edit · Esc to close",
        };
        ToolTipService.SetInitialShowDelay(_card, 1200);
        Content = _card;
        ContextMenu = BuildMenu();

        SourceInitialized += (_, _) => PlaceAndSize();
        DpiChanged += (_, _) => Resize(); // keep one picture pixel per screen pixel on a monitor with other scaling
        MouseLeftButtonDown += (_, e) =>
        {
            if (e.ClickCount == 2)
                Edit();
            else
                try { DragMove(); } catch (InvalidOperationException) { }
        };
        MouseDown += (_, e) =>
        {
            if (e.ChangedButton == MouseButton.Middle)
                Close();
        };
        MouseWheel += (_, e) =>
        {
            if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
                SetOpacity(Opacity + (e.Delta > 0 ? 0.1 : -0.1));
            else
                SetZoom(_zoom * (e.Delta > 0 ? 1.1 : 1 / 1.1), e.GetPosition(_picture));
        };
        KeyDown += OnKey;
        Closed += (_, _) => Open.Remove(this);
        Open.Add(this);
    }

    /// <summary>How many pictures are pinned now.</summary>
    public static int Count => Open.Count;

    public static void CloseAll()
    {
        foreach (var pin in Open.ToList())
            pin.Close();
    }

    /// <summary>Pins a picture, covering the spot it came from if given.</summary>
    public static PinWindow Pin(BitmapSource image, Int32Rect? screenArea = null)
    {
        var pin = new PinWindow(image, screenArea);
        pin.Show();
        pin.Activate();
        return pin;
    }

    double DpiScale => VisualTreeHelper.GetDpi(this).DpiScaleX;

    void Resize()
    {
        double scale = DpiScale;
        _picture.Width = _image.PixelWidth / scale * _zoom;
        _picture.Height = _image.PixelHeight / scale * _zoom;
        // Windows resizes the window itself when it moves to a monitor with other scaling, which turns
        // SizeToContent off and stretches the picture to that size: fit the window to the picture again.
        SizeToContent = SizeToContent.WidthAndHeight;
        // While the window is being created a size change can be lost; measure again once it's up.
        Dispatcher.BeginInvoke(() =>
        {
            _picture.InvalidateMeasure();
            InvalidateMeasure();
        }, System.Windows.Threading.DispatcherPriority.Loaded);
    }

    void PlaceAndSize()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        int x, y;
        if (_placeAt is Int32Rect area)
        {
            (x, y) = (area.X, area.Y);
        }
        else
        {
            GetCursorPos(out var cursor);
            (x, y) = (cursor.X + 16, cursor.Y + 16);
        }
        // The window's DPI is the monitor's it lands on, so move it there first, then size the picture for it.
        SetWindowPos(hwnd, HWND_TOPMOST, x, y, 0, 0, SWP_NOSIZE | SWP_NOACTIVATE);
        Resize();
        double scale = DpiScale;
        int frame = (int)Math.Round((Frame + 1) * scale); // the margin and the 1-pixel border
        SetWindowPos(hwnd, HWND_TOPMOST, x - frame, y - frame, 0, 0, SWP_NOSIZE | SWP_NOACTIVATE);
    }

    void OnKey(object sender, KeyEventArgs e)
    {
        bool ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        switch (e.Key)
        {
            case Key.Escape: Close(); break;
            case Key.C when ctrl: Copy(); break;
            case Key.S when ctrl: Save(); break;
            case Key.E when ctrl: Edit(); break;
            case Key.D0 or Key.NumPad0 when ctrl: SetZoom(1, null); break;
            case Key.OemPlus or Key.Add: SetZoom(_zoom * 1.25, null); break;
            case Key.OemMinus or Key.Subtract: SetZoom(_zoom / 1.25, null); break;
            case Key.Left: Nudge(-1, 0); break;
            case Key.Right: Nudge(1, 0); break;
            case Key.Up: Nudge(0, -1); break;
            case Key.Down: Nudge(0, 1); break;
            default: return;
        }
        e.Handled = true;
    }

    /// <summary>Moves the pin by one screen pixel (ten with Shift), to line it up exactly.</summary>
    void Nudge(int dx, int dy)
    {
        int step = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? 10 : 1;
        double scale = DpiScale;
        Left += dx * step / scale;
        Top += dy * step / scale;
    }

    /// <param name="anchor">The point on the picture that stays under the pointer; null keeps the top-left corner.</param>
    void SetZoom(double zoom, Point? anchor)
    {
        zoom = Math.Clamp(zoom, 0.1, 8);
        if (Math.Abs(zoom - 1) < 0.04)
            zoom = 1; // snap to real size on the way through
        if (anchor is Point at)
        {
            double change = zoom / _zoom;
            Left -= at.X * (change - 1);
            Top -= at.Y * (change - 1);
        }
        _zoom = zoom;
        Resize();
        ShowBadge($"{Math.Round(_zoom * 100)}%");
    }

    void SetOpacity(double opacity)
    {
        Opacity = Math.Clamp(Math.Round(opacity, 1), 0.2, 1);
        ShowBadge($"{Math.Round(Opacity * 100)}% visible");
    }

    void ShowBadge(string text)
    {
        _badgeText.Text = text;
        var fade = new DoubleAnimationUsingKeyFrames();
        fade.KeyFrames.Add(new LinearDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        fade.KeyFrames.Add(new LinearDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(1.1))));
        fade.KeyFrames.Add(new LinearDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(1.5))));
        _badge.BeginAnimation(OpacityProperty, fade);
    }

    ContextMenu BuildMenu()
    {
        MenuItem Item(string header, string? icon, string gesture, Action action)
        {
            var item = new MenuItem { Header = header, InputGestureText = gesture };
            if (icon is not null)
                item.Icon = new System.Windows.Shapes.Path
                {
                    Style = (Style)Application.Current.FindResource("Icon"),
                    Data = (Geometry)Application.Current.FindResource(icon), Width = 16, Height = 16,
                };
            item.Click += (_, _) => action();
            return item;
        }
        var see = new MenuItem { Header = "See through" };
        foreach (int percent in new[] { 100, 80, 60, 40 })
        {
            var choice = new MenuItem { Header = percent == 100 ? "Not at all" : $"{100 - percent}% (shows {percent}%)" };
            choice.Click += (_, _) => SetOpacity(percent / 100.0);
            see.Items.Add(choice);
        }
        var menu = new ContextMenu
        {
            Items =
            {
                Item("Copy", "IconCopy", "Ctrl+C", Copy),
                Item("Save as…", "IconSave", "Ctrl+S", Save),
                Item("Edit in SnapLain", "IconEdit", "Ctrl+E", Edit),
                new Separator(),
                Item("Real size (100%)", "IconFit", "Ctrl+0", () => SetZoom(1, null)),
                see,
                new Separator(),
                Item("Close", null, "Esc", Close),
            },
        };
        var closeAll = Item("Close all pinned pictures", null, "", CloseAll);
        menu.Opened += (_, _) => closeAll.Visibility = Open.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        menu.Items.Add(closeAll);
        return menu;
    }

    void Copy()
    {
        ShowBadge(Editor.EditorWindow.SetClipboardImage(_image) ? "Copied" : "Couldn't copy: try again");
    }

    void Save()
    {
        var dialog = new SaveFileDialog
        {
            Filter = "PNG image|*.png|JPEG image|*.jpg",
            FileName = $"SnapLain_pin_{DateTime.Now:yyyy-MM-dd_HH-mm-ss}",
            InitialDirectory = IO.CaptureLibrary.Folder,
        };
        Topmost = false; // the dialog must not hide behind the pin
        try
        {
            if (dialog.ShowDialog(this) != true)
                return;
            BitmapEncoder encoder = dialog.FilterIndex == 2 ? new JpegBitmapEncoder { QualityLevel = 92 } : new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(dialog.FilterIndex == 2 ? new FormatConvertedBitmap(_image, PixelFormats.Bgr24, null, 0) : _image));
            using var file = File.Create(dialog.FileName);
            encoder.Save(file);
            ShowBadge("Saved");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, $"Couldn't save the picture:\n{ex.Message}", "SnapLain", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            Topmost = true;
        }
    }

    void Edit() => EditRequested?.Invoke(_image);
}
