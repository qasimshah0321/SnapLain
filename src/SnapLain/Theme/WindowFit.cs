using System.Windows;

namespace SnapLain.Theme;

/// <summary>Keeps a window's opening size within the screen, so small or high-DPI screens don't cut it off.</summary>
public static class WindowFit
{
    /// <summary>
    /// Shrinks a window that would be taller or wider than the work area (for example 1080p at 150%, 672 px tall):
    /// WPF opens it at its set size and centres it, which puts the title bar and toolbar above the screen. Call
    /// before the window is shown.
    /// </summary>
    public static void ToWorkArea(Window window)
    {
        var area = SystemParameters.WorkArea;
        window.MinWidth = Math.Min(window.MinWidth, area.Width);
        window.MinHeight = Math.Min(window.MinHeight, area.Height);
        if (window.Width > area.Width)
            window.Width = area.Width;
        if (window.Height > area.Height)
            window.Height = area.Height;
    }
}
