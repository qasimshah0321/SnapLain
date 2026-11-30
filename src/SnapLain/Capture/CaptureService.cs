using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using SnapLain.Capture.Scrolling;
using static SnapLain.Native.NativeMethods;

namespace SnapLain.Capture;

/// <summary>What to record: an area in screen pixels, which sound to include, and whether to show the camera.</summary>
public sealed record RecordingRequest(Int32Rect Area, bool Microphone, bool SystemSound, bool Countdown, bool Camera);

public static class CaptureService
{
    // Extra time after a hidden window has left the screen, before the screen is copied.
    const int HideSettleMs = 250;

    /// <summary>
    /// Hides a window so it's out of the next shot: its fade-out animation is switched off first, since the
    /// animation can outlast the wait on a busy PC and leave the window in the capture. <see cref="ShowAfterCapture"/>
    /// switches it back on.
    /// </summary>
    public static void HideForCapture(Window window)
    {
        SetTransitions(window, enabled: false);
        window.Hide();
    }

    public static void ShowAfterCapture(Window window)
    {
        window.Show();
        SetTransitions(window, enabled: true);
    }

    static void SetTransitions(Window window, bool enabled)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero)
            return;
        int disabled = enabled ? 0 : 1;
        DwmSetWindowAttribute(hwnd, DWMWA_TRANSITIONS_FORCEDISABLED, ref disabled, sizeof(int));
    }

    /// <summary>Waits until windows just hidden are gone from the screen: the compositor has drawn without them.</summary>
    public static async Task SettleAsync()
    {
        DwmFlush();
        await Task.Delay(HideSettleMs);
        DwmFlush();
    }

    /// <summary>
    /// All-in-one capture: freezes the screen, then lets the user drag a region or click a window.
    /// Returns null when cancelled.
    /// </summary>
    public static async Task<BitmapSource?> CaptureInteractiveAsync(Window? hide, int delaySeconds = 0) =>
        (await CaptureAreaAsync(hide, delaySeconds))?.Image;

    /// <summary>As <see cref="CaptureInteractiveAsync"/>, with where the picture was on the screen (physical pixels).</summary>
    public static async Task<(BitmapSource Image, Int32Rect ScreenArea)?> CaptureAreaAsync(Window? hide, int delaySeconds = 0,
        string? hint = null)
    {
        if (hide is not null)
            HideForCapture(hide);
        try
        {
            await SettleAsync();
            // The seconds left show in a badge that's gone before the screen is copied; Esc calls it off.
            if (delaySeconds > 0)
            {
                if (!await CountdownWindow.RunAsync(delaySeconds))
                    return null;
                await SettleAsync();
            }
            var shot = ScreenCapture.CaptureVirtualScreen();
            var overlay = new CaptureOverlay(shot, ScreenCapture.GetTopLevelWindows(), hint) { RepeatArea = LastAreaIn(shot) };
            if (overlay.ShowDialog() != true || overlay.Result is not Int32Rect region)
                return null;

            var cropped = new CroppedBitmap(shot.Image, region);
            cropped.Freeze();
            var origin = shot.VirtualBounds;
            var area = new Int32Rect(region.X + origin.X, region.Y + origin.Y, region.Width, region.Height);
            RememberArea(area);
            return (cropped, area);
        }
        finally
        {
            if (hide is not null)
                ShowAfterCapture(hide);
        }
    }

    /// <summary>
    /// Scrolling capture: the user picks the area that scrolls (or a window), then SnapLain scrolls it
    /// and stitches the frames into one tall image. Returns null when cancelled.
    /// </summary>
    public static async Task<BitmapSource?> CaptureScrollingAsync(Window? hide)
    {
        if (hide is not null)
            HideForCapture(hide);
        try
        {
            await SettleAsync();
            var shot = ScreenCapture.CaptureVirtualScreen();
            var overlay = new CaptureOverlay(shot, ScreenCapture.GetTopLevelWindows(),
                "Drag over the part that scrolls, or click a window  ·  Esc to cancel") { RepeatArea = LastAreaIn(shot) };
            if (overlay.ShowDialog() != true || overlay.Result is not Int32Rect region)
                return null;

            var origin = shot.VirtualBounds;
            var area = new Int32Rect(region.X + origin.X, region.Y + origin.Y, region.Width, region.Height);
            RememberArea(area);
            return await ScrollingCapture.RunAsync(area);
        }
        finally
        {
            if (hide is not null)
                ShowAfterCapture(hide);
        }
    }

    /// <summary>
    /// Lets the user drag an area or click a window to record, on a frozen copy of the screen, confirm it and
    /// choose the sound; null when cancelled. The caller hides its windows first and decides when to show them.
    /// </summary>
    public static async Task<RecordingRequest?> PickAreaToRecordAsync()
    {
        await SettleAsync();
        var shot = ScreenCapture.CaptureVirtualScreen();
        var overlay = new CaptureOverlay(shot, ScreenCapture.GetTopLevelWindows(),
            "Drag the area to record, click a window, or press F for the full screen  ·  Esc to cancel", confirm: true)
            { RepeatArea = LastAreaIn(shot) };
        if (overlay.ShowDialog() != true || overlay.Result is not Int32Rect region)
            return null;
        var origin = shot.VirtualBounds;
        var area = new Int32Rect(region.X + origin.X, region.Y + origin.Y, region.Width, region.Height);
        RememberArea(area);
        return new RecordingRequest(area,
            overlay.RecordMicrophone, overlay.RecordSystemSound, overlay.RecordCountdown, overlay.RecordCamera);
    }

    // ---- the same area again ----------------------------------------------------------------------

    /// <summary>The last area captured or recorded, in screen pixels; null if there's none yet.</summary>
    public static Int32Rect? LastArea =>
        Settings.AppSettings.Current.LastCaptureArea is [int x, int y, int w, int h] && w > 1 && h > 1 ? new Int32Rect(x, y, w, h) : null;

    static void RememberArea(Int32Rect area)
    {
        if (area.Width < 2 || area.Height < 2)
            return;
        Settings.AppSettings.Current.LastCaptureArea = [area.X, area.Y, area.Width, area.Height];
        Settings.AppSettings.Current.Save();
    }

    /// <summary>The last area as pixels of <paramref name="shot"/>, cut to what's on the screens now; null if it's off them.</summary>
    internal static Int32Rect? LastAreaIn(ScreenShot shot) => LastAreaIn(shot.VirtualBounds);

    internal static Int32Rect? LastAreaIn(Int32Rect screens)
    {
        if (LastArea is not Int32Rect last)
            return null;
        var b = screens;
        int x1 = Math.Max(last.X, b.X), y1 = Math.Max(last.Y, b.Y);
        int x2 = Math.Min(last.X + last.Width, b.X + b.Width), y2 = Math.Min(last.Y + last.Height, b.Y + b.Height);
        return x2 - x1 > 1 && y2 - y1 > 1 ? new Int32Rect(x1 - b.X, y1 - b.Y, x2 - x1, y2 - y1) : null;
    }

    /// <summary>
    /// Captures the last area again straight away, without choosing (for before/after shots). Null when there's no
    /// last area, or it's no longer on any screen (a monitor was unplugged).
    /// </summary>
    public static async Task<BitmapSource?> CaptureLastAreaAsync(Window? hide)
    {
        if (LastArea is null)
            return null;
        if (hide is not null)
            HideForCapture(hide);
        try
        {
            await SettleAsync();
            var shot = ScreenCapture.CaptureVirtualScreen();
            if (LastAreaIn(shot) is not Int32Rect region)
                return null;
            var cropped = new CroppedBitmap(shot.Image, region);
            cropped.Freeze();
            return cropped;
        }
        finally
        {
            if (hide is not null)
                ShowAfterCapture(hide);
        }
    }

    public static async Task<BitmapSource> CaptureFullscreenAsync(Window? hide)
    {
        if (hide is not null)
            HideForCapture(hide);
        try
        {
            await SettleAsync();
            return ScreenCapture.CaptureVirtualScreen().Image;
        }
        finally
        {
            if (hide is not null)
                ShowAfterCapture(hide);
        }
    }
}
