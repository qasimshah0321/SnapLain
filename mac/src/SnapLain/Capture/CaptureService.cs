using Avalonia.Controls;
using Avalonia.Media.Imaging;
using SnapLain.IO;
using SnapLain.Platform;

namespace SnapLain.Capture;

/// <summary>
/// Captures through macOS's own screencapture tool, so selection works exactly like ⌘⇧4: drag a region,
/// or press Space and click a window. Returns null when the user cancels (Esc).
/// </summary>
public static class CaptureService
{
    const string Tool = "/usr/sbin/screencapture";

    // Time for the hidden window's fade-out animation to finish before the screen is copied.
    const int HideSettleMs = 250;

    public static bool IsSupported => OperatingSystem.IsMacOS();

    /// <summary>All-in-one capture: drag a region, or press Space and click a window (no window shadow).</summary>
    public static Task<Bitmap?> CaptureInteractiveAsync(Window? hide) => RunAsync(hide, HideSettleMs, "-i", "-o");

    /// <summary>The main display, after <paramref name="delayMs"/> (time to open a menu first).</summary>
    public static Task<Bitmap?> CaptureFullscreenAsync(Window? hide, int delayMs = 0) =>
        RunAsync(hide, Math.Max(HideSettleMs, delayMs), "-m");

    static async Task<Bitmap?> RunAsync(Window? hide, int delayMs, params string[] mode)
    {
        if (!IsSupported)
            throw new PlatformNotSupportedException("Capturing the screen needs macOS.");

        string file = Path.Combine(Path.GetTempPath(), $"snaplain-capture-{Guid.NewGuid():N}.png");
        hide?.Hide();
        try
        {
            await Task.Delay(delayMs);
            // -x: no camera sound.
            await MacShell.RunAsync(Tool, [.. mode, "-x", file]);
            if (!File.Exists(file) || new FileInfo(file).Length == 0)
                return null; // cancelled
            using var stream = File.OpenRead(file);
            return Images.Load(stream);
        }
        finally
        {
            hide?.Show();
            File.Delete(file);
        }
    }
}
