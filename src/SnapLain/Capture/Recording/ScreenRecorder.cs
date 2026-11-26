using System.Diagnostics;
using System.IO;
using System.Windows;
using static SnapLain.Native.NativeMethods;

namespace SnapLain.Capture.Recording;

/// <summary>
/// Records a screen area (physical pixels) to an MP4 file on its own thread: grabs the screen with GDI at a
/// steady frame rate, draws the mouse pointer in, and hands each frame to <see cref="Mp4Writer"/>, along with
/// the microphone and/or system sound if asked for. The file is written under a temporary name and only
/// appears at the given path once complete.
/// </summary>
public sealed class ScreenRecorder
{
    /// <summary>Frames a second when nothing else is chosen.</summary>
    public const int DefaultFramesPerSecond = 30;

    // The largest frame Windows' own H.264 encoder takes (level 5.1); bigger areas are scaled down to fit.
    const int MaxWidth = 4096, MaxHeight = 2304;

    // At 60 fps the encoder (and the screen grab) has half the time per frame, so frames are kept to about 1440p.
    const long MaxPixelsAt60 = 2560L * 1440;

    readonly Int32Rect _area;
    readonly string _path;
    readonly bool _microphone, _systemSound;
    readonly CameraOverlay? _camera;
    readonly RecordingOptions _options;
    readonly Stopwatch _clock = new();
    readonly TaskCompletionSource<TimeSpan> _done = new(TaskCreationOptions.RunContinuationsAsynchronously);
    readonly TaskCompletionSource<IReadOnlyList<string>> _started = new(TaskCreationOptions.RunContinuationsAsynchronously);
    volatile bool _stopping, _paused;

    /// <param name="camera">Draws the camera picture into each frame while its bubble is shown.</param>
    /// <param name="options">Pointer effects and sound clean-up; none when null.</param>
    public ScreenRecorder(Int32Rect area, string path, bool microphone = false, bool systemSound = false, CameraOverlay? camera = null,
        RecordingOptions? options = null)
    {
        _area = area;
        _options = options ?? new RecordingOptions();
        _camera = camera;
        _path = path;
        _microphone = microphone;
        _systemSound = systemSound;
        FramesPerSecond = _options.FramesPerSecond == 60 ? 60 : DefaultFramesPerSecond;
        (Width, Height) = OutputSize(area.Width, area.Height, FramesPerSecond);
    }

    /// <summary>Frames a second in the video: 30, or 60 when chosen in Settings.</summary>
    public int FramesPerSecond { get; }

    /// <summary>Size of the video: the area, scaled down if over the encoder's limit, rounded down to even.</summary>
    public int Width { get; }
    public int Height { get; }

    /// <summary>
    /// Completes once recording is under way, with the reasons any requested sound source couldn't be opened
    /// (empty when all could). Faults, as does <see cref="Completion"/>, if recording couldn't start at all.
    /// </summary>
    public Task<IReadOnlyList<string>> Started => _started.Task;

    /// <summary>Completes with the video's length once the file is saved; faults if recording failed.</summary>
    public Task<TimeSpan> Completion => _done.Task;

    /// <summary>Recorded time so far, not counting pauses.</summary>
    public TimeSpan Elapsed => _clock.Elapsed;

    public bool IsPaused
    {
        get => _paused;
        set => _paused = value;
    }

    public static (int Width, int Height) OutputSize(int width, int height, int framesPerSecond = DefaultFramesPerSecond)
    {
        double scale = Math.Min(1, Math.Min(MaxWidth / (double)width, MaxHeight / (double)height));
        if (framesPerSecond > DefaultFramesPerSecond)
            scale = Math.Min(scale, Math.Sqrt(MaxPixelsAt60 / ((double)width * height)));
        return (Math.Max(2, (int)(width * scale) & ~1), Math.Max(2, (int)(height * scale) & ~1));
    }

    public void Start()
    {
        var thread = new Thread(Run) { IsBackground = true, Name = "SnapLain screen recorder" };
        thread.SetApartmentState(ApartmentState.MTA); // WASAPI and Media Foundation objects live on this thread
        thread.Start();
    }

    public void Stop() => _stopping = true;

    public bool IsStopping => _stopping;

    void Run()
    {
        string partial = Path.Combine(Path.GetDirectoryName(_path)!, "." + Path.GetFileName(_path) + ".recording");
        timeBeginPeriod(1); // 1 ms sleeps, so frames land on time
        try
        {
            var problems = new List<string>();
            IReadOnlyList<RecordedClick> clicks;
            using (var audio = new AudioMixer(_microphone, _systemSound, problems, Settings.AppSettings.Current.MicrophoneId, _options.ReduceNoise))
            using (var grabber = new FrameGrabber(_area, Width, Height))
            using (var cursor = new CursorEffects(_area, Width, Height, _options.CursorHighlight, _options.ClickRings, () => _clock.Elapsed, () => _paused))
            using (var writer = new Mp4Writer(partial, Width, Height, FramesPerSecond, audio.HasSources ? AudioMixer.SampleRate : 0, AudioMixer.Channels,
                       Mp4Writer.QualityFactor(_options.Quality)))
            {
                long frameTicks = TimeSpan.TicksPerSecond / FramesPerSecond;
                long written = -1;
                audio.Start();
                _clock.Start();
                _started.SetResult(problems);
                while (!_stopping || written < 0) // an MP4 needs at least one frame
                {
                    if (_paused && written >= 0)
                    {
                        if (_clock.IsRunning)
                        {
                            _clock.Stop();
                            audio.Pump(_clock.Elapsed.Ticks, final: true, writer.WriteAudio); // the sound up to the pause
                        }
                        audio.Discard();
                        Thread.Sleep(20);
                        continue;
                    }
                    _clock.Start();
                    audio.Pump(_clock.Elapsed.Ticks, final: false, writer.WriteAudio);
                    // Frames sit on a fixed grid; if a grab runs late the slot is skipped and the previous frame shows longer.
                    long index = _clock.Elapsed.Ticks / frameTicks;
                    if (index <= written)
                    {
                        Thread.Sleep((int)Math.Max(1, ((written + 1) * frameTicks - _clock.Elapsed.Ticks) / TimeSpan.TicksPerMillisecond));
                        continue;
                    }
                    var at = TimeSpan.FromTicks(index * frameTicks);
                    grabber.Grab((pixels, pointer) => cursor.DrawInto(pixels, pointer, at));
                    _camera?.DrawInto(grabber.Pixels, Width, Height, _area);
                    writer.WriteFrame(grabber.Pixels, index * frameTicks, frameTicks);
                    written = index;
                }
                _clock.Stop();
                audio.Pump(_clock.Elapsed.Ticks, final: true, writer.WriteAudio);
                writer.Finish();
                clicks = cursor.Clicks;
            }
            File.Move(partial, _path);
            CursorEffects.Save(_path, Width, Height, clicks);
            _done.SetResult(_clock.Elapsed);
        }
        catch (Exception ex)
        {
            try { File.Delete(partial); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            _started.TrySetException(ex);
            _done.SetException(ex);
        }
        finally
        {
            timeEndPeriod(1);
        }
    }
    /// <summary>Copies the area into a bottom-up 32-bit DIB section, scaling if needed, pointer included.</summary>
    sealed class FrameGrabber : IDisposable
    {
        readonly Int32Rect _area;
        readonly int _width, _height;
        readonly double _scale;
        readonly IntPtr _screenDc, _memDc, _bitmap, _previous;
        readonly Dictionary<IntPtr, POINT> _hotspots = new();

        public FrameGrabber(Int32Rect area, int width, int height)
        {
            _area = area;
            _width = width;
            _height = height;
            _scale = width / (double)area.Width;
            _screenDc = GetDC(IntPtr.Zero);
            _memDc = CreateCompatibleDC(_screenDc);
            var header = new BITMAPINFOHEADER
            {
                Size = (uint)System.Runtime.InteropServices.Marshal.SizeOf<BITMAPINFOHEADER>(),
                Width = width,
                Height = height,
                Planes = 1,
                BitCount = 32,
                Compression = BI_RGB,
            };
            _bitmap = CreateDIBSection(_memDc, ref header, DIB_RGB_COLORS, out var bits, IntPtr.Zero, 0);
            if (_bitmap == IntPtr.Zero)
            {
                Dispose();
                throw new OutOfMemoryException($"Couldn't create a {width} × {height} frame buffer.");
            }
            Pixels = bits;
            _previous = SelectObject(_memDc, _bitmap);
            if (Scaled)
            {
                SetStretchBltMode(_memDc, HALFTONE);
                SetBrushOrgEx(_memDc, 0, 0, IntPtr.Zero);
            }
        }

        public IntPtr Pixels { get; }

        // Even rounding alone (dropping the last column or row) isn't scaling.
        bool Scaled => _width < _area.Width - 1 || _height < _area.Height - 1;

        /// <param name="beforePointer">Draws into the frame (with the pointer's hot spot in frame pixels, null if
        /// hidden) after the screen is copied and before the pointer goes on top.</param>
        public void Grab(Action<IntPtr, (double X, double Y)?>? beforePointer = null)
        {
            // No CAPTUREBLT: under DWM layered windows are included anyway, and the flag makes the pointer flicker.
            if (Scaled)
                StretchBlt(_memDc, 0, 0, _width, _height, _screenDc, _area.X, _area.Y, _area.Width, _area.Height, SRCCOPY);
            else
                BitBlt(_memDc, 0, 0, _width, _height, _screenDc, _area.X, _area.Y, SRCCOPY);
            var info = new CURSORINFO { Size = System.Runtime.InteropServices.Marshal.SizeOf<CURSORINFO>() };
            bool showing = GetCursorInfo(ref info) && (info.Flags & CURSOR_SHOWING) != 0 && info.Cursor != IntPtr.Zero;
            if (beforePointer is not null)
            {
                GdiFlush(); // the copy must be in memory before drawing over it directly
                beforePointer(Pixels, showing
                    ? ((info.ScreenPos.X - _area.X + 0.5) * _scale, (info.ScreenPos.Y - _area.Y + 0.5) * _scale)
                    : null);
            }
            if (showing)
                DrawPointer(info);
            GdiFlush();
        }

        void DrawPointer(CURSORINFO info)
        {
            if (!_hotspots.TryGetValue(info.Cursor, out var hotspot))
            {
                if (GetIconInfo(info.Cursor, out var icon))
                {
                    hotspot = new POINT(icon.HotspotX, icon.HotspotY);
                    if (icon.MaskBitmap != IntPtr.Zero) DeleteObject(icon.MaskBitmap);
                    if (icon.ColorBitmap != IntPtr.Zero) DeleteObject(icon.ColorBitmap);
                }
                _hotspots[info.Cursor] = hotspot;
            }
            int x = (int)Math.Round((info.ScreenPos.X - _area.X) * _scale) - hotspot.X;
            int y = (int)Math.Round((info.ScreenPos.Y - _area.Y) * _scale) - hotspot.Y;
            DrawIconEx(_memDc, x, y, info.Cursor, 0, 0, 0, IntPtr.Zero, DI_NORMAL);
        }

        public void Dispose()
        {
            if (_previous != IntPtr.Zero)
                SelectObject(_memDc, _previous);
            if (_bitmap != IntPtr.Zero)
                DeleteObject(_bitmap);
            if (_memDc != IntPtr.Zero)
                DeleteDC(_memDc);
            if (_screenDc != IntPtr.Zero)
                ReleaseDC(IntPtr.Zero, _screenDc);
        }
    }
}

/// <summary>Extras for a recording, chosen in Settings.</summary>
/// <param name="CursorHighlight">A soft circle behind the pointer.</param>
/// <param name="ClickRings">A ring spreads from each click.</param>
/// <param name="ReduceNoise">The microphone goes through Windows' voice clean-up (noise and echo).</param>
/// <param name="FramesPerSecond">30, or 60 for smooth scrolling and animation.</param>
/// <param name="Quality">How much detail the video keeps, against how big the file gets.</param>
public sealed record RecordingOptions(bool CursorHighlight = false, bool ClickRings = false, bool ReduceNoise = false,
    int FramesPerSecond = ScreenRecorder.DefaultFramesPerSecond, VideoQuality Quality = VideoQuality.Standard);

/// <summary>Video quality of recordings: how many bits a second the encoder aims for.</summary>
public enum VideoQuality { Smaller, Standard, High }
