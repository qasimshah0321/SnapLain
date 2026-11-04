using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using static SnapLain.Native.NativeMethods;

namespace SnapLain.Capture;

/// <summary>A frozen screenshot of the virtual desktop plus its position in screen pixels.</summary>
public sealed record ScreenShot(BitmapSource Image, Int32Rect VirtualBounds);

/// <summary>A visible top-level window and its on-screen frame (physical pixels).</summary>
public sealed record WindowInfo(IntPtr Handle, Int32Rect Bounds);

public static class ScreenCapture
{
    public static Int32Rect VirtualScreen => new(
        GetSystemMetrics(SM_XVIRTUALSCREEN), GetSystemMetrics(SM_YVIRTUALSCREEN),
        GetSystemMetrics(SM_CXVIRTUALSCREEN), GetSystemMetrics(SM_CYVIRTUALSCREEN));

    public static ScreenShot CaptureVirtualScreen()
    {
        var bounds = VirtualScreen;
        return new ScreenShot(CaptureRect(bounds), bounds);
    }

    public static BitmapSource CaptureRect(Int32Rect rect)
    {
        IntPtr screenDc = GetDC(IntPtr.Zero);
        IntPtr memDc = CreateCompatibleDC(screenDc);
        IntPtr bitmap = CreateCompatibleBitmap(screenDc, rect.Width, rect.Height);
        IntPtr previous = SelectObject(memDc, bitmap);
        try
        {
            // CAPTUREBLT includes layered (transparent) windows in the copy.
            BitBlt(memDc, 0, 0, rect.Width, rect.Height, screenDc, rect.X, rect.Y, SRCCOPY | CAPTUREBLT);
            SelectObject(memDc, previous);
            var source = Imaging.CreateBitmapSourceFromHBitmap(bitmap, IntPtr.Zero, Int32Rect.Empty,
                BitmapSizeOptions.FromEmptyOptions());
            source.Freeze();
            return source;
        }
        finally
        {
            DeleteObject(bitmap);
            DeleteDC(memDc);
            ReleaseDC(IntPtr.Zero, screenDc);
        }
    }

    /// <summary>Visible top-level windows in z-order (topmost first).</summary>
    public static List<WindowInfo> GetTopLevelWindows()
    {
        var windows = new List<WindowInfo>();
        EnumWindows((hwnd, _) =>
        {
            if (!IsWindowVisible(hwnd) || IsIconic(hwnd))
                return true;
            // Suspended UWP apps and windows on other virtual desktops are "cloaked".
            if (DwmGetWindowAttribute(hwnd, DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 && cloaked != 0)
                return true;
            if ((GetWindowLongPtr(hwnd, GWL_EXSTYLE).ToInt64() & WS_EX_TOOLWINDOW) != 0)
                return true;

            // The extended frame excludes the invisible resize borders Windows 10+ adds.
            RECT rect;
            if (DwmGetWindowAttribute(hwnd, DWMWA_EXTENDED_FRAME_BOUNDS, out rect, Marshal.SizeOf<RECT>()) != 0
                && !GetWindowRect(hwnd, out rect))
                return true;
            if (rect.Width < 8 || rect.Height < 8)
                return true;

            windows.Add(new WindowInfo(hwnd, new Int32Rect(rect.Left, rect.Top, rect.Width, rect.Height)));
            return true;
        }, IntPtr.Zero);
        return windows;
    }
}
