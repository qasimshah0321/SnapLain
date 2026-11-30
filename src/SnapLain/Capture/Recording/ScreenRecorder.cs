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
    readonly ICameraFrames? _cameraOnly;
    readonly RecordingOptions _options;
    readonly Stopwatch _clock = new();
    readonly TaskCompletionSource<TimeSpan> _done = new(TaskCreationOptions.RunContinuationsAsynchronously);
    readonly TaskCompletionSource<IReadOnlyList<string>> _started = new(TaskCreationOptions.RunContinuationsAsynchronously);
    volatile bool _stopping, _paused;

    /// <param name="camera">Draws the camera picture into each frame while its bubble is shown.</param>
    /// <param name="options">Pointer effects and sound clean-up, and what's recorded (the screen, the camera alone, or sound alone).</param>
    /// <param name="cameraOnly">The camera, for <see cref="RecordingSource.Camera"/>: its picture is the whole video.</param>
    public ScreenRecorder(Int32Rect area, string path, bool microphone = false, bool systemSound = false, CameraOverlay? camera = null,
        RecordingOptions? options = null, ICameraFrames? cameraOnly = null)
    {
        _cameraOnly = cameraOnly;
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

    /// <summary>
    /// Size of the video: the area, scaled down if over the encoder's limit, rounded down to even. A camera-only
    /// recording takes the camera's size once it starts.
    /// </summary>
    public int Width { get; private set; }
    public int Height { get; private set; }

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
            IReadOnlyList<RecordedClick>? clicks = null;
            var source = _options.Source;
            using (var audio = new AudioMixer(_microphone, _systemSound, problems, Settings.AppSettings.Current.MicrophoneId, _options.ReduceNoise))
            using (var camera = source == RecordingSource.Camera ? CameraFrames.Open(_cameraOnly ?? throw new InvalidOperationException("No camera given."), TimeSpan.FromSeconds(8)) : null)
            {
                if (camera is not null)
                    (Width, Height) = (camera.Width, camera.Height);
                if (source == RecordingSource.Sound && !audio.HasSources)
                    throw new IOException("There's no sound to record: " + (problems.Count > 0 ? string.Join(" ", problems) : "turn on the microphone or the computer's sound."));
                bool screen = source == RecordingSource.Screen;
                using var grabber = screen ? new FrameGrabber(_area, Width, Height) : null;
                using var cursor = screen ? new CursorEffects(_area, Width, Height, _options.CursorHighlight, _options.ClickRings, () => _clock.Elapsed, () => _paused) : null;
                using var keys = screen && _options.ShowKeys ? new KeystrokeOverlay(Width, Height, () => _clock.Elapsed, () => _paused) : null;
                bool picture = source != RecordingSource.Sound;
                using var writer = new Mp4Writer(partial, picture ? Width : 0, picture ? Height : 0, FramesPerSecond,
                    audio.HasSources ? AudioMixer.SampleRate : 0, AudioMixer.Channels, Mp4Writer.QualityFactor(_options.Quality));

                long frameTicks = TimeSpan.TicksPerSecond / FramesPerSecond;
                long written = picture ? -1 : 0; // a video needs at least one frame; sound alone needs nothing
                audio.Start();
                _clock.Start();
                _started.SetResult(problems);
                while (!_stopping || written < 0)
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
                    if (!picture)
                    {
                        Thread.Sleep(10);
                        continue;
                    }
                    // Frames sit on a fixed grid; if a grab runs late the slot is skipped and the previous frame shows longer.
                    long index = _clock.Elapsed.Ticks / frameTicks;
                    if (index <= written)
                    {
                        Thread.Sleep((int)Math.Max(1, ((written + 1) * frameTicks - _clock.Elapsed.Ticks) / TimeSpan.TicksPerMillisecond));
                        continue;
                    }
                    var at = TimeSpan.FromTicks(index * frameTicks);
                    IntPtr pixels;
                    if (grabber is not null)
                    {
                        grabber.Grab((frame, pointer) =>
                        {
                            cursor!.DrawInto(frame, pointer, at);
                            keys?.DrawInto(frame, at);
                        });
                        _camera?.DrawInto(grabber.Pixels, Width, Height, _area);
                        pixels = grabber.Pixels;
                    }
                    else
                    {
                        camera!.Grab();
                        pixels = camera.Pixels;
                    }
                    writer.WriteFrame(pixels, index * frameTicks, frameTicks);
                    written = index;
                }
                _clock.Stop();
                audio.Pump(_clock.Elapsed.Ticks, final: true, writer.WriteAudio);
                writer.Finish();
                clicks = cursor?.Clicks;
            }
            File.Move(partial, _path);
            if (clicks is not null)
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

    /// <summary>
    /// The camera as the whole picture (a camera-only recording): its newest frame each time, turned bottom-up for
    /// the writer, at the size of the first frame (kept to even sizes the encoder takes).
    /// </summary>
    sealed unsafe class CameraFrames : IDisposable
    {
        readonly ICameraFrames _source;
        byte[] _frame = Array.Empty<byte>();
        long _version;
        int _frameWidth, _frameHeight;

        CameraFrames(ICameraFrames source, int width, int height)
        {
            _source = source;
            Width = width;
            Height = height;
            Pixels = System.Runtime.InteropServices.Marshal.AllocHGlobal(width * height * 4);
        }

        public int Width { get; }
        public int Height { get; }

        /// <summary>The frame to write: bottom-up 32-bit pixels.</summary>
        public IntPtr Pixels { get; }

        /// <summary>Waits for the camera's first picture, which sets the video's size.</summary>
        public static CameraFrames Open(ICameraFrames source, TimeSpan wait)
        {
            var frame = Array.Empty<byte>();
            long version = 0;
            var clock = Stopwatch.StartNew();
            while (true)
            {
                if (source.TryGetFrame(ref frame, ref version, out int w, out int h) && w > 1 && h > 1)
                {
                    var (width, height) = OutputSize(w, h);
                    var frames = new CameraFrames(source, width, height) { _frame = frame, _version = version, _frameWidth = w, _frameHeight = h };
                    frames.Convert();
                    return frames;
                }
                if (source.Failure is { } failure)
                    throw new IOException(failure);
                if (clock.Elapsed > wait)
                    throw new IOException("The camera didn't send a picture. Check it isn't in use by another app, then try again.");
                Thread.Sleep(30);
            }
        }

        /// <summary>Takes the newest picture, if there's a new one; otherwise the last one shows on.</summary>
        public void Grab()
        {
            if (_source.TryGetFrame(ref _frame, ref _version, out int w, out int h) && w > 1 && h > 1)
            {
                (_frameWidth, _frameHeight) = (w, h);
                Convert();
            }
        }

        /// <summary>The top-down BGRA frame into <see cref="Pixels"/>, bottom row first, stretched if its size changed.</summary>
        void Convert()
        {
            uint* target = (uint*)Pixels;
            fixed (byte* source = _frame)
            {
                uint* from = (uint*)source;
                bool same = _frameWidth >= Width && _frameHeight >= Height && _frameWidth - Width < 2 && _frameHeight - Height < 2;
                for (int y = 0; y < Height; y++)
                {
                    int sy = same ? y : (int)((long)y * _frameHeight / Height);
                    uint* row = from + (long)sy * _frameWidth;
                    uint* outRow = target + (long)(Height - 1 - y) * Width;
                    for (int x = 0; x < Width; x++)
                        outRow[x] = row[same ? x : (int)((long)x * _frameWidth / Width)] | 0xFF000000u;
                }
            }
        }

        public void Dispose() => System.Runtime.InteropServices.Marshal.FreeHGlobal(Pixels);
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
/// <param name="ShowKeys">Keyboard shortcuts show in the video (<see cref="KeystrokeOverlay"/>; never plain typing).</param>
/// <param name="Source">What's recorded: the screen area, the camera alone, or sound alone (an .m4a).</param>
public sealed record RecordingOptions(bool CursorHighlight = false, bool ClickRings = false, bool ReduceNoise = false,
    int FramesPerSecond = ScreenRecorder.DefaultFramesPerSecond, VideoQuality Quality = VideoQuality.Standard, bool ShowKeys = false,
    RecordingSource Source = RecordingSource.Screen);

/// <summary>What a recording records.</summary>
public enum RecordingSource
{
    /// <summary>An area of the screen (with the camera bubble and sound if chosen).</summary>
    Screen,
    /// <summary>The camera's picture alone, as the whole video, with sound if chosen.</summary>
    Camera,
    /// <summary>The microphone and/or the computer's sound, with no picture.</summary>
    Sound,
}

/// <summary>Video quality of recordings: how many bits a second the encoder aims for.</summary>
public enum VideoQuality { Smaller, Standard, High }
