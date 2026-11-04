using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media.Imaging;
using static SnapLain.Native.NativeMethods;

namespace SnapLain.Capture.Scrolling;

/// <summary>
/// Scrolls the window under a screen area with the mouse wheel, grabbing a frame after each step,
/// until the content stops moving, the user presses Esc, or a size limit is reached.
/// </summary>
public static class ScrollingCapture
{
    const int MaxFrames = 80;
    const int MaxHeight = 30000;          // pixels; keeps the result within what editors and codecs handle well
    const int FocusSettleMs = 150;
    const int ScrollSettleMs = 100;
    const int StablePollMs = 60;
    const int StableTimeoutMs = 1500;     // animated content never settles; take what is there
    const double TargetAdvance = 0.6;     // scroll ~60% of the visible content per step so frames overlap
    const int MaxNotches = 25;
    const int MaxStalls = 2;              // consecutive steps without movement before we call it the end

    public static async Task<BitmapSource?> RunAsync(Int32Rect area)
    {
        GetCursorPos(out var savedCursor);
        var center = new POINT(area.X + area.Width / 2, area.Y + area.Height / 2);
        var hud = new ScrollingHud(area);
        hud.Show();
        try
        {
            SetForegroundWindow(GetAncestor(WindowFromPoint(center), GA_ROOT));
            await Task.Delay(FocusSettleMs);
            GetAsyncKeyState(VK_ESCAPE); // clear the "pressed since last call" bit

            var frames = new List<Frame> { await CaptureStableAsync(area) };
            var shifts = new List<int> { 0 };
            RowBand? content = null;
            int notches = 1, stalls = 0, height = area.Height;

            while (frames.Count < MaxFrames && height < MaxHeight && stalls < MaxStalls)
            {
                hud.Status = $"{frames.Count} frame{(frames.Count == 1 ? "" : "s")} · {height} px tall";
                if (EscapePressed())
                    break;

                ScrollDown(center, notches);
                await Task.Delay(ScrollSettleMs);
                var frame = await CaptureStableAsync(area);
                var previous = frames[^1];

                var changed = Stitcher.ChangedRows(previous, frame);
                if (changed is not RowBand band || band.Height <= Stitcher.MinOverlapRows)
                {
                    stalls++; // nothing scrolled: the end of the page, or the app ignored the wheel
                    continue;
                }

                if (Stitcher.FindShift(previous, frame, band) is not int shift)
                {
                    if (notches > 1)
                    {
                        // Scrolled past the overlap; go back and take smaller steps.
                        ScrollDown(center, -notches);
                        notches = Math.Max(1, notches / 2);
                        await Task.Delay(ScrollSettleMs);
                        await CaptureStableAsync(area);
                        continue;
                    }
                    stalls++;
                    continue;
                }

                stalls = 0;
                frames.Add(frame);
                shifts.Add(shift);
                content = content?.Union(band) ?? band;
                height += shift;

                double pixelsPerNotch = (double)shift / notches;
                notches = Math.Clamp((int)(band.Height * TargetAdvance / pixelsPerNotch), 1, MaxNotches);
            }

            if (frames.Count == 1 || content is not RowBand rows)
                return frames[0].ToBitmap();

            hud.Status = $"Stitching {frames.Count} frames…";
            return await Task.Run(() => Stitcher.Stitch(frames, shifts, rows).ToBitmap());
        }
        finally
        {
            hud.Close();
            SetCursorPos(savedCursor.X, savedCursor.Y);
        }
    }

    /// <summary>Captures until two consecutive grabs match, so smooth-scroll animations have finished.</summary>
    static async Task<Frame> CaptureStableAsync(Int32Rect area)
    {
        var frame = Frame.FromBitmap(ScreenCapture.CaptureRect(area));
        for (int waited = 0; waited < StableTimeoutMs; waited += StablePollMs)
        {
            await Task.Delay(StablePollMs);
            var next = Frame.FromBitmap(ScreenCapture.CaptureRect(area));
            if (next.PixelsEqual(frame))
                return next;
            frame = next;
        }
        return frame;
    }

    /// <summary>Wheel input goes to the window under the cursor, so park it in the area first.</summary>
    static void ScrollDown(POINT at, int notches)
    {
        SetCursorPos(at.X, at.Y);
        int count = Math.Abs(notches);
        int delta = notches > 0 ? -WHEEL_DELTA : WHEEL_DELTA;
        var inputs = new INPUT[count];
        for (int i = 0; i < count; i++)
            inputs[i] = new INPUT { Type = INPUT_MOUSE, Mouse = new MOUSEINPUT { MouseData = delta, Flags = MOUSEEVENTF_WHEEL } };
        SendInput((uint)count, inputs, Marshal.SizeOf<INPUT>());
    }

    static bool EscapePressed() => (GetAsyncKeyState(VK_ESCAPE) & 0x8001) != 0;
}
