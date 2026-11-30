using System.Windows;

namespace SnapLain.Capture.Recording;

public enum CameraShape { Rounded, Circle }

public enum CameraSize { Small, Medium, Large }

/// <summary>Where camera frames come from: <see cref="Webcam"/>, or a stand-in in tests. Disposing closes the camera.</summary>
public interface ICameraFrames : IDisposable
{
    /// <summary>Copies the newest top-down BGRA frame if it is newer than <paramref name="version"/>.</summary>
    bool TryGetFrame(ref byte[] buffer, ref long version, out int width, out int height);

    /// <summary>Set if the camera stopped after starting.</summary>
    string? Failure { get; }
}

/// <summary>
/// The camera picture in a recording: the bubble window says where it is on screen, and the recorder
/// draws the camera there into each frame, cropped to the bubble's shape with soft edges and a thin
/// light border. Drawing it into the video, rather than recording the window, keeps it sharp at any
/// scaling; the window itself is left out of the capture.
/// </summary>
public sealed class CameraOverlay
{
    readonly ICameraFrames _frames;
    volatile Placement? _placement;

    // Recorder thread only.
    byte[] _frame = Array.Empty<byte>();
    long _version;
    int _frameWidth, _frameHeight;
    float[] _coverage = Array.Empty<float>(), _rim = Array.Empty<float>();
    (int Width, int Height, CameraShape Shape) _mask;
    int[] _x0 = Array.Empty<int>();
    float[] _xf = Array.Empty<float>();

    sealed record Placement(Int32Rect Screen, CameraShape Shape, bool Mirror);

    public CameraOverlay(ICameraFrames frames) => _frames = frames;

    /// <summary>The camera's pictures (for a camera-only recording, where they're the whole video).</summary>
    public ICameraFrames Frames => _frames;

    /// <summary>Puts the camera at <paramref name="screen"/> (physical pixels) in the frames recorded from now on.</summary>
    public void Show(Int32Rect screen, CameraShape shape, bool mirror) => _placement = new Placement(screen, shape, mirror);

    /// <summary>Leaves the camera out from now on (the bubble was closed).</summary>
    public void Hide() => _placement = null;

    public bool IsShown => _placement is not null;

    // ---- size and shape, shared with the bubble window ----

    const int Margin = 16;

    /// <summary>The bubble's size in pixels for a recording area: a share of its width, kept inside it.</summary>
    public static (int Width, int Height) BubbleSize(Int32Rect area, CameraShape shape, CameraSize size)
    {
        double share = size switch { CameraSize.Small => 0.16, CameraSize.Large => 0.30, _ => 0.22 };
        double width = Math.Max(120, area.Width * share), height = width * 3 / 4;
        if (shape == CameraShape.Circle)
            width = height = width * 0.8; // a circle of about the same area as the 4:3 bubble
        double fit = Math.Min(1, Math.Min((area.Width - 2.0 * Margin) / width, (area.Height - 2.0 * Margin) / height));
        if (fit > 0)
        {
            width *= fit;
            height *= fit;
        }
        return (Math.Max(24, (int)width), Math.Max(24, (int)height));
    }

    /// <summary>
    /// The bubble's rectangle for a position given as 0–1 across the room left inside the area's margins
    /// (0, 0 is the top-left corner; 1, 1 the bottom-right).
    /// </summary>
    public static Int32Rect Place(Int32Rect area, (int Width, int Height) size, double x, double y)
    {
        int roomX = Math.Max(0, area.Width - 2 * Margin - size.Width), roomY = Math.Max(0, area.Height - 2 * Margin - size.Height);
        return new Int32Rect(area.X + Margin + (int)Math.Round(roomX * Math.Clamp(x, 0, 1)),
            area.Y + Margin + (int)Math.Round(roomY * Math.Clamp(y, 0, 1)), size.Width, size.Height);
    }

    /// <summary>The opposite of <see cref="Place"/>: the 0–1 position of a bubble at <paramref name="rect"/>.</summary>
    public static (double X, double Y) Position(Int32Rect area, Int32Rect rect)
    {
        int roomX = area.Width - 2 * Margin - rect.Width, roomY = area.Height - 2 * Margin - rect.Height;
        return (roomX <= 0 ? 1 : Math.Clamp((rect.X - area.X - Margin) / (double)roomX, 0, 1),
            roomY <= 0 ? 1 : Math.Clamp((rect.Y - area.Y - Margin) / (double)roomY, 0, 1));
    }

    /// <summary>Corner radius as a share of the shorter side: gently rounded, or a full circle.</summary>
    public static double CornerShare(CameraShape shape) => shape == CameraShape.Circle ? 0.5 : 0.14;

    /// <summary>The light rim, as a share of the shorter side (at least 2 pixels).</summary>
    public static double RimWidth(int width, int height) => Math.Max(2, Math.Round(Math.Min(width, height) * 0.012));

    // ---- drawing into recorded frames ----

    /// <summary>
    /// Draws the camera into a recorded frame (bottom-up BGRA, <paramref name="width"/> × <paramref name="height"/>,
    /// scaled from <paramref name="area"/>). Does nothing while hidden or before the first camera frame.
    /// </summary>
    public unsafe void DrawInto(IntPtr bottomUpPixels, int width, int height, Int32Rect area)
    {
        if (_placement is not { } placement)
            return;
        _frames.TryGetFrame(ref _frame, ref _version, out _frameWidth, out _frameHeight);
        if (_frameWidth == 0 || _frameHeight == 0 || _frame.Length < _frameWidth * _frameHeight * 4)
            return;

        double sx = width / (double)area.Width, sy = height / (double)area.Height;
        int left = (int)Math.Round((placement.Screen.X - area.X) * sx), top = (int)Math.Round((placement.Screen.Y - area.Y) * sy);
        int w = (int)Math.Round(placement.Screen.Width * sx), h = (int)Math.Round(placement.Screen.Height * sy);
        if (w < 4 || h < 4)
            return;
        PrepareMask(w, h, placement.Shape);

        // Fill the bubble from the middle of the camera picture, keeping its proportions.
        double cropW = _frameWidth, cropH = _frameHeight;
        if (cropW / cropH > w / (double)h)
            cropW = cropH * w / h;
        else
            cropH = cropW * h / w;
        double cropX = (_frameWidth - cropW) / 2, cropY = (_frameHeight - cropH) / 2;

        if (_x0.Length < w)
        {
            _x0 = new int[w];
            _xf = new float[w];
        }
        for (int x = 0; x < w; x++)
        {
            double u = (x + 0.5) * cropW / w;
            if (placement.Mirror)
                u = cropW - u;
            u = Math.Clamp(cropX + u - 0.5, 0, _frameWidth - 1.001);
            _x0[x] = (int)u;
            _xf[x] = (float)(u - (int)u);
        }

        fixed (byte* frame = _frame)
        {
            byte* target = (byte*)bottomUpPixels;
            int stride = width * 4, frameStride = _frameWidth * 4;
            for (int y = 0; y < h; y++)
            {
                int outY = top + y;
                if (outY < 0 || outY >= height)
                    continue;
                double v = Math.Clamp(cropY + (y + 0.5) * cropH / h - 0.5, 0, _frameHeight - 1.001);
                int y0 = (int)v;
                float fy = (float)(v - y0);
                byte* row0 = frame + (long)y0 * frameStride, row1 = row0 + frameStride;
                byte* outRow = target + (long)(height - 1 - outY) * stride;
                int maskRow = y * w;
                for (int x = 0; x < w; x++)
                {
                    int outX = left + x;
                    float cover = _coverage[maskRow + x];
                    if (outX < 0 || outX >= width || cover <= 0)
                        continue;
                    float rim = _rim[maskRow + x] * 0.9f, fx = _xf[x];
                    byte* a = row0 + _x0[x] * 4, b = row1 + _x0[x] * 4;
                    byte* o = outRow + outX * 4;
                    for (int c = 0; c < 3; c++)
                    {
                        float top0 = a[c] + (a[c + 4] - a[c]) * fx, bottom0 = b[c] + (b[c + 4] - b[c]) * fx;
                        float camera = top0 + (bottom0 - top0) * fy;
                        camera += (255 - camera) * rim;
                        o[c] = (byte)(o[c] + (camera - o[c]) * cover + 0.5f);
                    }
                }
            }
        }
    }

    /// <summary>Per-pixel coverage (soft edge) and rim strength for a bubble of this size and shape.</summary>
    void PrepareMask(int w, int h, CameraShape shape)
    {
        if (_mask == (w, h, shape))
            return;
        _coverage = new float[w * h];
        _rim = new float[w * h];
        double radius = Math.Min(w, h) * CornerShare(shape), rim = RimWidth(w, h);
        double halfW = w / 2.0, halfH = h / 2.0;
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                // Signed distance to the rounded rectangle's edge: negative inside.
                double qx = Math.Abs(x + 0.5 - halfW) - (halfW - radius), qy = Math.Abs(y + 0.5 - halfH) - (halfH - radius);
                double outside = Math.Sqrt(Math.Max(qx, 0) * Math.Max(qx, 0) + Math.Max(qy, 0) * Math.Max(qy, 0));
                double d = outside + Math.Min(Math.Max(qx, qy), 0) - radius;
                _coverage[y * w + x] = (float)Math.Clamp(0.5 - d, 0, 1);
                _rim[y * w + x] = (float)Math.Clamp(d + rim + 0.5, 0, 1);
            }
        _mask = (w, h, shape);
    }
}
