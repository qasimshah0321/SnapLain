using System.Windows;
using System.Windows.Media.Imaging;
using Pixora.Capture.Scrolling;

namespace Pixora.Capture;

/// <summary>What to record: an area in screen pixels, which sound to include, and whether to show the camera.</summary>
public sealed record RecordingRequest(Int32Rect Area, bool Microphone, bool SystemSound, bool Countdown, bool Camera);

public static class CaptureService
{
    // Time for the hidden window's fade-out animation to finish before the screen is copied.
    const int HideSettleMs = 250;

    /// <summary>
    /// All-in-one capture: freezes the screen, then lets the user drag a region or click a window.
    /// Returns null when cancelled.
    /// </summary>
    public static async Task<BitmapSource?> CaptureInteractiveAsync(Window? hide, int delayMs = 0)
    {
        hide?.Hide();
        try
        {
            await Task.Delay(Math.Max(HideSettleMs, delayMs));
            var shot = ScreenCapture.CaptureVirtualScreen();
            var overlay = new CaptureOverlay(shot, ScreenCapture.GetTopLevelWindows());
            if (overlay.ShowDialog() != true || overlay.Result is not Int32Rect region)
                return null;

            var cropped = new CroppedBitmap(shot.Image, region);
            cropped.Freeze();
            return cropped;
        }
        finally
        {
            hide?.Show();
        }
    }

    /// <summary>
    /// Scrolling capture: the user picks the area that scrolls (or a window), then Pixora scrolls it
    /// and stitches the frames into one tall image. Returns null when cancelled.
    /// </summary>
    public static async Task<BitmapSource?> CaptureScrollingAsync(Window? hide)
    {
        hide?.Hide();
        try
        {
            await Task.Delay(HideSettleMs);
            var shot = ScreenCapture.CaptureVirtualScreen();
            var overlay = new CaptureOverlay(shot, ScreenCapture.GetTopLevelWindows(),
                "Drag over the part that scrolls, or click a window  ·  Esc to cancel");
            if (overlay.ShowDialog() != true || overlay.Result is not Int32Rect region)
                return null;

            var origin = shot.VirtualBounds;
            var area = new Int32Rect(region.X + origin.X, region.Y + origin.Y, region.Width, region.Height);
            return await ScrollingCapture.RunAsync(area);
        }
        finally
        {
            hide?.Show();
        }
    }

    /// <summary>
    /// Lets the user drag an area or click a window to record, on a frozen copy of the screen, confirm it and
    /// choose the sound; null when cancelled. The caller hides its windows first and decides when to show them.
    /// </summary>
    public static async Task<RecordingRequest?> PickAreaToRecordAsync()
    {
        await Task.Delay(HideSettleMs);
        var shot = ScreenCapture.CaptureVirtualScreen();
        var overlay = new CaptureOverlay(shot, ScreenCapture.GetTopLevelWindows(),
            "Drag the area to record, click a window, or press F for the full screen  ·  Esc to cancel", confirm: true);
        if (overlay.ShowDialog() != true || overlay.Result is not Int32Rect region)
            return null;
        var origin = shot.VirtualBounds;
        return new RecordingRequest(new Int32Rect(region.X + origin.X, region.Y + origin.Y, region.Width, region.Height),
            overlay.RecordMicrophone, overlay.RecordSystemSound, overlay.RecordCountdown, overlay.RecordCamera);
    }

    public static async Task<BitmapSource> CaptureFullscreenAsync(Window? hide)
    {
        hide?.Hide();
        try
        {
            await Task.Delay(HideSettleMs);
            return ScreenCapture.CaptureVirtualScreen().Image;
        }
        finally
        {
            hide?.Show();
        }
    }
}
