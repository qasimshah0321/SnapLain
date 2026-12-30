using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using SnapLain.Native;

namespace SnapLain.Capture.Recording;

/// <summary>
/// Shows keyboard shortcuts in a recording, as a key label ("Ctrl + Shift + S") near the bottom of the video, for
/// software tutorials. Only shortcuts are shown, never typing: a key counts when Ctrl, Alt or Win is held, or when
/// it's a key that doesn't type text (F-keys, Esc, Tab, Enter, arrows, Delete…). Letters, digits and punctuation
/// on their own (or with only Shift) never show, so passwords and messages stay out of the video.
/// </summary>
public sealed class KeystrokeOverlay : IDisposable
{
    /// <summary>How long a label stays after its last press; it fades over the last part.</summary>
    public static readonly TimeSpan ShowTime = TimeSpan.FromMilliseconds(1600);
    static readonly TimeSpan FadeTime = TimeSpan.FromMilliseconds(300);

    const int VK_SHIFT = 0x10, VK_CONTROL = 0x11, VK_MENU = 0x12, VK_LWIN = 0x5B, VK_RWIN = 0x5C, VK_RCONTROL = 0xA3, VK_RMENU = 0xA5;

    readonly int _width, _height;
    readonly Func<TimeSpan> _clock;
    readonly Func<bool> _paused;
    readonly KeyboardHook? _hook;
    readonly object _gate = new();

    // Written by the hook thread, read by the recording thread.
    string? _label;
    int _repeat;
    TimeSpan _pressedAt;

    // The label as pixels, made on the recording thread when it changes.
    string? _drawnText;
    byte[]? _pixels;
    int _pixelWidth, _pixelHeight;

    /// <param name="width">Video width in pixels, as is <paramref name="height"/>: the label is sized for the video.</param>
    public KeystrokeOverlay(int width, int height, Func<TimeSpan> clock, Func<bool> paused)
    {
        _width = width;
        _height = height;
        _clock = clock;
        _paused = paused;
        _hook = new KeyboardHook(OnPressed);
    }

    void OnPressed(int key)
    {
        if (_paused())
            return;
        // AltGr reaches programs as Ctrl + right Alt, but it types characters (@, €, {), so it isn't a shortcut.
        if (TypesText(key) && KeyboardHook.IsDown(VK_RMENU) && KeyboardHook.IsDown(VK_CONTROL) && !KeyboardHook.IsDown(VK_RCONTROL))
            return;
        string? label = Label(key, KeyboardHook.IsDown(VK_CONTROL), KeyboardHook.IsDown(VK_MENU), KeyboardHook.IsDown(VK_SHIFT),
            KeyboardHook.IsDown(VK_LWIN) || KeyboardHook.IsDown(VK_RWIN), KeyboardHook.CharOf);
        if (label is null)
            return;
        lock (_gate)
        {
            var now = _clock();
            // The same shortcut again while it shows counts up ("Ctrl + Z ×3") instead of flashing.
            _repeat = label == _label && now - _pressedAt < ShowTime ? _repeat + 1 : 1;
            _label = label;
            _pressedAt = now;
        }
    }

    /// <summary>
    /// The label for a key press, or null when it mustn't show (typing, or a modifier on its own).
    /// <paramref name="charOf"/> gives the character of punctuation keys.
    /// </summary>
    public static string? Label(int key, bool ctrl, bool alt, bool shift, bool win, Func<int, char>? charOf = null)
    {
        if (key is VK_SHIFT or VK_CONTROL or VK_MENU or VK_LWIN or VK_RWIN or >= 0xA0 and <= 0xA5)
            return null; // modifiers show with the key they go with
        string? name = Name(key, charOf);
        if (name is null)
            return null;
        bool shortcut = ctrl || alt || win;
        if (!shortcut && TypesText(key))
            return null;
        if (!shortcut && key == 0x08)
            return null; // Backspace alone is part of typing
        var parts = new List<string>(5);
        if (ctrl) parts.Add("Ctrl");
        if (alt) parts.Add("Alt");
        if (shift) parts.Add("Shift");
        if (win) parts.Add("Win");
        parts.Add(name);
        return string.Join(" + ", parts);
    }

    static bool TypesText(int key) =>
        key is >= 0x30 and <= 0x39 or >= 0x41 and <= 0x5A or >= 0x60 and <= 0x6F or >= 0xBA and <= 0xE2 or 0x20;

    static string? Name(int key, Func<int, char>? charOf) => key switch
    {
        >= 0x41 and <= 0x5A or >= 0x30 and <= 0x39 => ((char)key).ToString(),
        >= 0x70 and <= 0x87 => "F" + (key - 0x6F),
        >= 0x60 and <= 0x69 => "Num " + (key - 0x60),
        0x08 => "Backspace",
        0x09 => "Tab",
        0x0D => "Enter",
        0x1B => "Esc",
        0x20 => "Space",
        0x21 => "Page Up",
        0x22 => "Page Down",
        0x23 => "End",
        0x24 => "Home",
        0x25 => "←",
        0x26 => "↑",
        0x27 => "→",
        0x28 => "↓",
        0x2C => "Print Screen",
        0x2D => "Insert",
        0x2E => "Delete",
        0x6A => "Num *",
        0x6B => "Num +",
        0x6D => "Num -",
        0x6E => "Num .",
        0x6F => "Num /",
        >= 0xBA and <= 0xE2 => Punctuation(key, charOf),
        _ => null,
    };

    static string? Punctuation(int key, Func<int, char>? charOf) =>
        charOf?.Invoke(key) is char c && c > ' ' ? c.ToString() : null;

    /// <summary>Draws the current label into a bottom-up 32-bit frame, fading out after the last press.</summary>
    public unsafe void DrawInto(IntPtr bottomUpPixels, TimeSpan now)
    {
        string? text;
        TimeSpan age;
        lock (_gate)
        {
            if (_label is null)
                return;
            age = now - _pressedAt;
            text = _repeat > 1 ? $"{_label}  ×{_repeat}" : _label;
        }
        if (age < TimeSpan.Zero || age >= ShowTime)
            return;
        double opacity = age < ShowTime - FadeTime ? 1 : (ShowTime - age) / FadeTime;
        if (text != _drawnText)
            Render(text);
        if (_pixels is null)
            return;

        // Centred, a little above the bottom edge.
        int left = (_width - _pixelWidth) / 2;
        int top = _height - _pixelHeight - (int)(_height * 0.06);
        uint* frame = (uint*)bottomUpPixels;
        int alphaScale = (int)(opacity * 256);
        fixed (byte* src = _pixels)
        {
            for (int y = 0; y < _pixelHeight; y++)
            {
                int fy = top + y;
                if (fy < 0 || fy >= _height)
                    continue;
                uint* row = frame + (long)(_height - 1 - fy) * _width; // bottom-up
                uint* s = (uint*)(src + y * _pixelWidth * 4);
                for (int x = 0; x < _pixelWidth; x++)
                {
                    int fx = left + x;
                    if (fx < 0 || fx >= _width)
                        continue;
                    uint p = s[x];
                    int a = (int)(p >> 24) * alphaScale >> 8;
                    if (a == 0)
                        continue;
                    // Premultiplied source, scaled by the fade.
                    int sr = (int)((p >> 16) & 255) * alphaScale >> 8, sg = (int)((p >> 8) & 255) * alphaScale >> 8, sb = (int)(p & 255) * alphaScale >> 8;
                    uint d = row[fx];
                    int inv = 255 - a;
                    int r = sr + (int)((d >> 16) & 255) * inv / 255;
                    int g = sg + (int)((d >> 8) & 255) * inv / 255;
                    int b = sb + (int)(d & 255) * inv / 255;
                    row[fx] = 0xFF000000u | (uint)(Math.Min(r, 255) << 16) | (uint)(Math.Min(g, 255) << 8) | (uint)Math.Min(b, 255);
                }
            }
        }
    }

    /// <summary>Draws the label as a dark rounded key cap with white text, sized for the video.</summary>
    void Render(string text)
    {
        _drawnText = text;
        float fontPx = Math.Clamp(_height / 22f, 14, 48);
        using var font = new Font("Segoe UI Semibold", fontPx, FontStyle.Regular, GraphicsUnit.Pixel);
        SizeF size;
        using (var probe = new Bitmap(1, 1))
        using (var g = Graphics.FromImage(probe))
            size = g.MeasureString(text, font, PointF.Empty, StringFormat.GenericTypographic);
        float padX = fontPx * 0.8f, padY = fontPx * 0.45f;
        int w = Math.Min(_width, (int)Math.Ceiling(size.Width + padX * 2)), h = (int)Math.Ceiling(size.Height + padY * 2);
        using var bitmap = new Bitmap(w, h, PixelFormat.Format32bppPArgb);
        using (var g = Graphics.FromImage(bitmap))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            float radius = h * 0.3f;
            using var path = new GraphicsPath();
            var r = new RectangleF(0.5f, 0.5f, w - 1, h - 1);
            path.AddArc(r.Left, r.Top, radius * 2, radius * 2, 180, 90);
            path.AddArc(r.Right - radius * 2, r.Top, radius * 2, radius * 2, 270, 90);
            path.AddArc(r.Right - radius * 2, r.Bottom - radius * 2, radius * 2, radius * 2, 0, 90);
            path.AddArc(r.Left, r.Bottom - radius * 2, radius * 2, radius * 2, 90, 90);
            path.CloseFigure();
            using (var fill = new SolidBrush(Color.FromArgb(225, 24, 26, 38)))
                g.FillPath(fill, path);
            using (var edge = new Pen(Color.FromArgb(120, 255, 255, 255), Math.Max(1, fontPx / 20)))
                g.DrawPath(edge, path);
            using var white = new SolidBrush(Color.White);
            g.DrawString(text, font, white, padX, padY, StringFormat.GenericTypographic);
        }
        var data = bitmap.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppPArgb);
        try
        {
            var pixels = new byte[w * h * 4];
            for (int y = 0; y < h; y++)
                System.Runtime.InteropServices.Marshal.Copy(data.Scan0 + y * data.Stride, pixels, y * w * 4, w * 4);
            _pixels = pixels;
            _pixelWidth = w;
            _pixelHeight = h;
        }
        finally
        {
            bitmap.UnlockBits(data);
        }
    }

    public void Dispose() => _hook?.Dispose();
}
