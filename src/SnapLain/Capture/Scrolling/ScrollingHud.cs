using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using static SnapLain.Native.NativeMethods;

namespace SnapLain.Capture.Scrolling;

/// <summary>
/// Status badge shown while a scrolling capture runs. It is click-through, never takes focus,
/// and is excluded from screen capture, so it cannot end up in the frames or catch the wheel.
/// </summary>
public sealed class ScrollingHud : Window
{
    const int Gap = 8;

    readonly Int32Rect _area;
    readonly TextBlock _status = new() { Foreground = Brushes.LightGray, FontSize = 12, Text = "Starting…" };

    public ScrollingHud(Int32Rect area)
    {
        _area = area;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.WidthAndHeight;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;

        var text = new StackPanel();
        text.Children.Add(new TextBlock { Foreground = Brushes.White, Text = "Scrolling capture · press Esc to stop" });
        text.Children.Add(_status);
        Content = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(0xF0, 0x1B, 0x1D, 0x2A)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(0x22, 0xD3, 0xEE)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(14, 8, 14, 8),
            Child = text,
        };

        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            long style = GetWindowLongPtr(hwnd, GWL_EXSTYLE).ToInt64();
            SetWindowLongPtr(hwnd, GWL_EXSTYLE, new IntPtr(style | WS_EX_TRANSPARENT | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW));
            SetWindowDisplayAffinity(hwnd, WDA_EXCLUDEFROMCAPTURE);
        };
        ContentRendered += (_, _) => PlaceOutsideArea();
    }

    public string Status
    {
        set => _status.Text = value;
    }

    /// <summary>Above the area if there is room, else below it, else inside its top edge.</summary>
    void PlaceOutsideArea()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (!GetWindowRect(hwnd, out var size))
            return;
        var screen = ScreenCapture.VirtualScreen;
        int x = Math.Clamp(_area.X + (_area.Width - size.Width) / 2, screen.X, screen.X + screen.Width - size.Width);
        int y = _area.Y - size.Height - Gap;
        if (y < screen.Y)
            y = _area.Y + _area.Height + Gap;
        if (y + size.Height > screen.Y + screen.Height)
            y = _area.Y + Gap;
        SetWindowPos(hwnd, HWND_TOPMOST, x, y, 0, 0, SWP_NOSIZE | SWP_NOACTIVATE | SWP_SHOWWINDOW);
    }
}
