using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using static SnapLain.Native.NativeMethods;

namespace SnapLain.Capture;

/// <summary>
/// The seconds left before a delayed capture, in a small badge near the bottom right of the screen the mouse is on.
/// It never takes the focus (so an open menu stays open), lets clicks through, and is left out of screenshots.
/// </summary>
public sealed class CountdownWindow : Window
{
    readonly TextBlock _number = new()
    {
        FontSize = 30, FontWeight = FontWeights.Bold, Foreground = Brushes.White,
        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
    };

    CountdownWindow()
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowActivated = false;
        ShowInTaskbar = false;
        Topmost = true;
        ResizeMode = ResizeMode.NoResize;
        Width = Height = 76;
        FontFamily = (FontFamily)FindResource("UiFont");

        var label = new TextBlock
        {
            Text = "Esc cancels", FontSize = 10.5, Foreground = new SolidColorBrush(Color.FromArgb(0xCC, 0xFF, 0xFF, 0xFF)),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 9),
        };
        var grid = new Grid();
        grid.Children.Add(_number);
        grid.Children.Add(label);
        Content = new Border
        {
            CornerRadius = new CornerRadius(38), Background = new SolidColorBrush(Color.FromArgb(0xE6, 0x1E, 0x88, 0xE5)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x80, 0xFF, 0xFF, 0xFF)), BorderThickness = new Thickness(2),
            Child = grid,
        };
        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            long style = GetWindowLongPtr(hwnd, GWL_EXSTYLE).ToInt64();
            SetWindowLongPtr(hwnd, GWL_EXSTYLE, new IntPtr(style | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW | WS_EX_TRANSPARENT));
            SetWindowDisplayAffinity(hwnd, WDA_EXCLUDEFROMCAPTURE);
        };
    }

    /// <summary>
    /// Counts down <paramref name="seconds"/>; false if Esc was pressed meanwhile (checked without taking the focus,
    /// so the app being captured keeps its menus open).
    /// </summary>
    public static async Task<bool> RunAsync(int seconds)
    {
        var window = new CountdownWindow();
        var area = System.Windows.Forms.Screen.FromPoint(System.Windows.Forms.Cursor.Position).WorkingArea;
        var dpi = VisualTreeHelper.GetDpi(Application.Current.MainWindow ?? (Visual)window);
        window.Left = area.Right / dpi.DpiScaleX - window.Width - 28;
        window.Top = area.Bottom / dpi.DpiScaleY - window.Height - 28;
        window.Show();
        GetAsyncKeyState(VK_ESCAPE); // clear the "pressed since last call" bit
        try
        {
            for (int left = seconds; left > 0; left--)
            {
                window._number.Text = left.ToString();
                for (int tick = 0; tick < 10; tick++)
                {
                    await Task.Delay(100);
                    // Held now, or tapped since the last look: a quick tap can fall between two looks.
                    if ((GetAsyncKeyState(VK_ESCAPE) & 0x8001) != 0)
                        return false;
                }
            }
            return true;
        }
        finally
        {
            window.Close();
        }
    }
}
