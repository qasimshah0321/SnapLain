using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using static SnapLain.Native.NativeMethods;

namespace SnapLain.Theme;

/// <summary>Makes a window's system title bar match the dark theme.</summary>
public static class DarkChrome
{
    public static void Apply(Window window) => window.SourceInitialized += (_, _) =>
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        int on = 1;
        DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref on, sizeof(int));

        // Windows 11 also accepts explicit caption colours; earlier versions ignore these calls.
        int caption = ToColorRef((Color)Application.Current.FindResource("SurfaceColor"));
        int text = ToColorRef(Color.FromRgb(0xEE, 0xF0, 0xF8));
        DwmSetWindowAttribute(hwnd, DWMWA_CAPTION_COLOR, ref caption, sizeof(int));
        DwmSetWindowAttribute(hwnd, DWMWA_TEXT_COLOR, ref text, sizeof(int));
    };

    static int ToColorRef(Color c) => c.R | (c.G << 8) | (c.B << 16);
}
