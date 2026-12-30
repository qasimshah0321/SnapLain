using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Windows.AI.MachineLearning;
using RandomAccessStreamReference = Windows.Storage.Streams.RandomAccessStreamReference;

namespace SnapLain.Capture.Recording;

/// <summary>What is behind the person in the camera picture.</summary>
public enum CameraBackground { None, Blur, StrongBlur, Studio, Sunrise, Ocean, Picture }

/// <summary>
/// Blurs or replaces the background behind the person in the camera picture, as video-call apps do. It sits
/// between the camera and its readers (the bubble and the recorder), so what is previewed is what is recorded.
/// On its own thread it finds the person in each new frame (<see cref="PersonSegmenter"/>), then draws the
/// chosen background around them. The background can be changed at any time, also while recording.
/// </summary>
public sealed class CameraBackgroundEffect : ICameraFrames
{
    readonly ICameraFrames _camera;
    readonly bool _mirror;
    readonly object _gate = new();
    volatile Choice _choice;
    volatile bool _stopping;
    readonly Thread _thread, _finder;

    // Shared with readers, under _gate.
    byte[] _latest = Array.Empty<byte>();
    int _width, _height;
    long _version;

    // Frames for the finder thread, under _findGate: it works on the newest one when it's free.
    readonly object _findGate = new();
    readonly AutoResetEvent _findReady = new(false);
    byte[] _toFind = Array.Empty<byte>();
    int _findWidth, _findHeight;
    bool _findFresh;
    volatile MaskData? _mask; // the newest outline found
    volatile bool _finderFailed;

    // Worker thread only.
    float[] _alpha = Array.Empty<float>();
    float[] _small = Array.Empty<float>(), _smallTemp = Array.Empty<float>();
    byte[] _scenery = Array.Empty<byte>();
    (int Width, int Height, Choice? Choice) _sceneryKey;

    sealed record Choice(CameraBackground Kind, string? Picture);

    /// <param name="camera">Where frames come from; disposing this disposes it.</param>
    /// <param name="mirror">Whether readers show the picture mirrored: a picture background is pre-flipped so it reads the right way.</param>
    public CameraBackgroundEffect(ICameraFrames camera, CameraBackground background, string? picture, bool mirror)
    {
        _camera = camera;
        _mirror = mirror;
        _choice = new Choice(background, picture);
        _thread = new Thread(Run) { IsBackground = true, Name = "SnapLain camera background" };
        _thread.SetApartmentState(ApartmentState.STA); // WPF imaging decodes the picture background here
        // Finding the person runs beside the drawing, so a slow PC lags the outline a little rather than the video.
        _finder = new Thread(Find) { IsBackground = true, Name = "SnapLain camera person finder" };
        _thread.Start();
        _finder.Start();
    }

    public CameraBackground Background => _choice.Kind;

    /// <summary>Changes the background from the next frame on.</summary>
    public void SetBackground(CameraBackground background, string? picture)
    {
        Problem = null;
        _choice = new Choice(background, picture);
    }

    /// <summary>Set when the background couldn't be applied (the camera picture then shows unchanged).</summary>
    public string? Problem { get; private set; }

    /// <summary>Raised on the worker thread when <see cref="Problem"/> is set.</summary>
    public event Action<string>? ProblemFound;

    public string? Failure => _camera.Failure;

    public bool TryGetFrame(ref byte[] buffer, ref long version, out int width, out int height)
    {
        lock (_gate)
        {
            width = _width;
            height = _height;
            if (_version == version || _version == 0)
                return false;
            if (buffer.Length != _latest.Length)
                buffer = new byte[_latest.Length];
            Buffer.BlockCopy(_latest, 0, buffer, 0, _latest.Length);
            version = _version;
            return true;
        }
    }

    public void Dispose()
    {
        _stopping = true;
        _findReady.Set();
        _thread.Join(TimeSpan.FromSeconds(2));
        _finder.Join(TimeSpan.FromSeconds(2));
        _camera.Dispose();
    }

    void Run()
    {
        byte[] frame = Array.Empty<byte>();
        long version = 0;
        while (!_stopping)
        {
            if (!_camera.TryGetFrame(ref frame, ref version, out int width, out int height) || frame.Length < width * height * 4)
            {
                Thread.Sleep(4);
                continue;
            }
            var choice = _choice;
            if (choice.Kind != CameraBackground.None && !_finderFailed)
            {
                Offer(frame, width, height);
                try
                {
                    // Until the first outline is found (a moment after choosing), the camera shows as it is.
                    if (_mask is { } mask)
                        Apply(frame, width, height, choice, mask);
                }
                catch (Exception ex) // on this thread anything uncaught would end the app; show the camera unchanged instead
                {
                    Report(ex is BackgroundException ? ex.Message : $"The background couldn't be changed ({ex.Message.TrimEnd('.')}).");
                    _choice = new Choice(CameraBackground.None, null);
                }
            }
            lock (_gate)
            {
                // Hand this frame to readers and take the old buffer for the next one.
                (_latest, frame) = (frame, _latest);
                _width = width;
                _height = height;
                _version++;
            }
        }
    }

    void Report(string problem)
    {
        Problem = problem;
        ProblemFound?.Invoke(problem);
    }

    /// <summary>Gives the finder thread this frame to look at next (replacing one it hasn't started on).</summary>
    void Offer(byte[] frame, int width, int height)
    {
        lock (_findGate)
        {
            if (_toFind.Length != frame.Length)
                _toFind = new byte[frame.Length];
            Buffer.BlockCopy(frame, 0, _toFind, 0, frame.Length);
            (_findWidth, _findHeight, _findFresh) = (width, height, true);
        }
        _findReady.Set();
    }

    /// <summary>The finder thread: finds the person in the newest offered frame, again and again.</summary>
    void Find()
    {
        PersonSegmenter? segmenter = null;
        byte[] frame = Array.Empty<byte>();
        try
        {
            while (!_stopping)
            {
                _findReady.WaitOne(250);
                int width, height;
                lock (_findGate)
                {
                    if (!_findFresh)
                        continue;
                    (_toFind, frame) = (frame, _toFind);
                    (width, height, _findFresh) = (_findWidth, _findHeight, false);
                }
                try
                {
                    segmenter ??= new PersonSegmenter();
                    _mask = segmenter.Find(frame, width, height);
                }
                catch (Exception ex) // on this thread anything uncaught would end the app; show the camera unchanged instead
                {
                    _finderFailed = true;
                    Report("Windows couldn't run the background effect on this PC, so the camera shows as it is. " +
                        $"({ex.Message.TrimEnd('.')})");
                    return;
                }
            }
        }
        finally
        {
            segmenter?.Dispose();
        }
    }

    void Apply(byte[] frame, int width, int height, Choice choice, MaskData mask)
    {
        MakeAlpha(mask, width, height);
        if (choice.Kind is CameraBackground.Blur or CameraBackground.StrongBlur)
            BlurBehind(frame, width, height, choice.Kind == CameraBackground.StrongBlur);
        else
            PutInFront(frame, width, height, Scenery(width, height, choice));
    }

    /// <summary>How much of each pixel is the person (0–1), from the segmenter's small mask.</summary>
    void MakeAlpha(MaskData found, int width, int height)
    {
        if (_alpha.Length != width * height)
            _alpha = new float[width * height];
        var mask = found.Values;
        int mw = found.Width, mh = found.Height;
        var alpha = _alpha;
        Parallel.For(0, height, y =>
        {
            float v = Math.Clamp((y + 0.5f) * mh / height - 0.5f, 0, mh - 1.001f);
            int y0 = (int)v;
            float fy = v - y0;
            int row0 = y0 * mw, row1 = Math.Min(y0 + 1, mh - 1) * mw;
            for (int x = 0; x < width; x++)
            {
                float u = Math.Clamp((x + 0.5f) * mw / width - 0.5f, 0, mw - 1.001f);
                int x0 = (int)u;
                float fx = u - x0;
                float top = mask[row0 + x0] + (mask[row0 + x0 + 1] - mask[row0 + x0]) * fx;
                float bottom = mask[row1 + x0] + (mask[row1 + x0 + 1] - mask[row1 + x0]) * fx;
                float m = top + (bottom - top) * fy;
                // Firm up the soft mask so the edge is crisp but not jagged. Its soft outer part is mostly
                // background, so the edge is drawn a little inside it, which keeps a fringe of the room off the person.
                float t = Math.Clamp((m - 0.5f) * 3.3f, 0, 1);
                alpha[y * width + x] = t * t * (3 - 2 * t);
            }
        });
    }

    /// <summary>
    /// Blurs what is behind the person. The background is averaged without the person's own pixels, so the
    /// blur doesn't leave a halo of them around the outline.
    /// </summary>
    unsafe void BlurBehind(byte[] frame, int width, int height, bool strong)
    {
        // About 30 px of blur (Gaussian-like), or 60 px strong, on a 1280-wide camera.
        int factor = strong ? 16 : 8, radius = 4;
        int sw = (width + factor - 1) / factor, sh = (height + factor - 1) / factor;
        if (_small.Length != sw * sh * 4)
        {
            _small = new float[sw * sh * 4];
            _smallTemp = new float[sw * sh * 4];
        }
        var small = _small;
        var alpha = _alpha;
        // Shrink: per cell, the background colour weighted by how much each pixel is background (B, G, R, weight).
        fixed (byte* f = frame)
        {
            byte* pixels = f;
            Parallel.For(0, sh, cy =>
            {
                for (int cx = 0; cx < sw; cx++)
                {
                    float b = 0, g = 0, r = 0, weight = 0;
                    for (int y = cy * factor; y < Math.Min(height, cy * factor + factor); y++)
                        for (int x = cx * factor; x < Math.Min(width, cx * factor + factor); x++)
                        {
                            float wgt = 1 - alpha[y * width + x] + 0.004f; // a little of the person where there's no background
                            byte* p = pixels + ((long)y * width + x) * 4;
                            b += p[0] * wgt;
                            g += p[1] * wgt;
                            r += p[2] * wgt;
                            weight += wgt;
                        }
                    int i = (cy * sw + cx) * 4;
                    small[i] = b;
                    small[i + 1] = g;
                    small[i + 2] = r;
                    small[i + 3] = weight;
                }
            });
        }
        // Box blur twice each way (close to a Gaussian), on the weighted sums.
        for (int pass = 0; pass < 2; pass++)
        {
            BoxBlur(_small, _smallTemp, sw, sh, radius, horizontal: true);
            BoxBlur(_smallTemp, _small, sw, sh, radius, horizontal: false);
        }
        for (int i = 0; i < small.Length; i += 4)
        {
            float weight = Math.Max(small[i + 3], 1e-4f);
            small[i] /= weight;
            small[i + 1] /= weight;
            small[i + 2] /= weight;
        }
        // Put the person over the enlarged blur.
        fixed (byte* f = frame)
        {
            byte* pixels = f;
            Parallel.For(0, height, y =>
            {
                float v = Math.Clamp((y + 0.5f) / factor - 0.5f, 0, sh - 1.001f);
                int y0 = (int)v, y1 = Math.Min(y0 + 1, sh - 1);
                float fy = v - y0;
                byte* row = pixels + (long)y * width * 4;
                for (int x = 0; x < width; x++)
                {
                    float a = alpha[y * width + x];
                    if (a >= 0.999f)
                        continue;
                    float u = Math.Clamp((x + 0.5f) / factor - 0.5f, 0, sw - 1.001f);
                    int x0 = (int)u, x1 = Math.Min(x0 + 1, sw - 1);
                    float fx = u - x0;
                    byte* p = row + x * 4;
                    for (int c = 0; c < 3; c++)
                    {
                        float top = small[(y0 * sw + x0) * 4 + c] + (small[(y0 * sw + x1) * 4 + c] - small[(y0 * sw + x0) * 4 + c]) * fx;
                        float bottom = small[(y1 * sw + x0) * 4 + c] + (small[(y1 * sw + x1) * 4 + c] - small[(y1 * sw + x0) * 4 + c]) * fx;
                        float behind = top + (bottom - top) * fy;
                        p[c] = (byte)Math.Clamp(behind + (p[c] - behind) * a + 0.5f, 0, 255);
                    }
                }
            });
        }
    }

    static void BoxBlur(float[] from, float[] to, int width, int height, int radius, bool horizontal)
    {
        int lines = horizontal ? height : width, length = horizontal ? width : height;
        Parallel.For(0, lines, line =>
        {
            int Index(int i) => (horizontal ? line * width + i : i * width + line) * 4;
            Span<float> sum = stackalloc float[4];
            sum.Clear();
            // Edges repeat the end pixel.
            for (int i = -radius; i <= radius; i++)
            {
                int k = Index(Math.Clamp(i, 0, length - 1));
                for (int c = 0; c < 4; c++)
                    sum[c] += from[k + c];
            }
            float scale = 1f / (2 * radius + 1);
            for (int i = 0; i < length; i++)
            {
                int k = Index(i);
                for (int c = 0; c < 4; c++)
                    to[k + c] = sum[c] * scale;
                int add = Index(Math.Min(i + radius + 1, length - 1)), remove = Index(Math.Max(i - radius, 0));
                for (int c = 0; c < 4; c++)
                    sum[c] += from[add + c] - from[remove + c];
            }
        });
    }

    unsafe void PutInFront(byte[] frame, int width, int height, byte[] scenery)
    {
        var alpha = _alpha;
        fixed (byte* f = frame, s = scenery)
        {
            byte* pixels = f, behind = s;
            Parallel.For(0, height, y =>
            {
                for (int x = 0; x < width; x++)
                {
                    int i = y * width + x;
                    float a = alpha[i];
                    if (a >= 0.999f)
                        continue;
                    byte* p = pixels + (long)i * 4, b = behind + (long)i * 4;
                    for (int c = 0; c < 3; c++)
                        p[c] = (byte)(b[c] + (p[c] - b[c]) * a + 0.5f);
                }
            });
        }
    }

    /// <summary>The replacement background at the frame's size, made once per size and choice.</summary>
    byte[] Scenery(int width, int height, Choice choice)
    {
        if (_sceneryKey == (width, height, choice))
            return _scenery;
        var pixels = choice.Kind == CameraBackground.Picture
            ? Picture(choice.Picture, width, height)
            : Backdrops.Draw(choice.Kind, width, height);
        if (_mirror)
            FlipRows(pixels, width, height); // readers mirror the camera; this turns the background back the right way
        _scenery = pixels;
        _sceneryKey = (width, height, choice);
        return pixels;
    }

    /// <summary>The picture, scaled to fill the frame (cropping the overflow), as top-down BGRA.</summary>
    static byte[] Picture(string? path, int width, int height)
    {
        if (string.IsNullOrEmpty(path) || !File.Exists(path))
            throw new BackgroundException("The background picture wasn't found. Choose it again in Settings › Screen recording.");
        BitmapSource image;
        try
        {
            var decoded = new BitmapImage();
            decoded.BeginInit();
            decoded.UriSource = new Uri(path);
            decoded.CacheOption = BitmapCacheOption.OnLoad;
            decoded.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            decoded.EndInit();
            decoded.Freeze();
            image = decoded;
        }
        catch (Exception ex) when (ex is IOException or NotSupportedException or FileFormatException or UnauthorizedAccessException or ArgumentException)
        {
            throw new BackgroundException("The background picture couldn't be opened. Choose another in Settings › Screen recording.");
        }
        double scale = Math.Max(width / (double)image.PixelWidth, height / (double)image.PixelHeight);
        var scaled = new TransformedBitmap(image, new ScaleTransform(scale, scale));
        int cropX = Math.Max(0, (scaled.PixelWidth - width) / 2), cropY = Math.Max(0, (scaled.PixelHeight - height) / 2);
        int w = Math.Min(width, scaled.PixelWidth - cropX), h = Math.Min(height, scaled.PixelHeight - cropY);
        var bgra = new FormatConvertedBitmap(new CroppedBitmap(scaled, new Int32Rect(cropX, cropY, w, h)), PixelFormats.Bgra32, null, 0);
        var pixels = new byte[width * height * 4];
        bgra.CopyPixels(new Int32Rect(0, 0, w, h), pixels, width * 4, 0); // rounding can leave the last row/column; it stays black
        return pixels;
    }

    static void FlipRows(byte[] pixels, int width, int height)
    {
        var span = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, uint>(pixels.AsSpan());
        for (int y = 0; y < height; y++)
            span.Slice(y * width, width).Reverse();
    }

    sealed class BackgroundException(string message) : Exception(message);
}

/// <summary>
/// Finds the person in a camera frame with the MediaPipe selfie segmentation model (see THIRD-PARTY-NOTICES.md),
/// run by Windows ML, which is part of Windows, on the processor.
/// </summary>
public sealed class PersonSegmenter : IDisposable
{
    /// <summary>The model reads and answers in squares of this many pixels.</summary>
    public const int Size = 256;

    const int Plane = Size * Size;

    static readonly Lazy<LearningModel> Model = new(Load, LazyThreadSafetyMode.ExecutionAndPublication);

    readonly LearningModelSession _session;
    readonly string _input, _output;
    // Up to two squares, read together as a batch of two.
    readonly float[] _one = new float[3 * Plane], _two = new float[2 * 3 * Plane];
    static readonly long[] OneShape = { 1, 3, Size, Size }, TwoShape = { 2, 3, Size, Size };
    MaskData? _last;

    public PersonSegmenter()
    {
        var model = Model.Value;
        _input = model.InputFeatures[0].Name;
        _output = model.OutputFeatures[0].Name;
        _session = new LearningModelSession(model, new LearningModelDevice(LearningModelDeviceKind.Cpu));
    }

    static LearningModel Load()
    {
        using var resource = typeof(PersonSegmenter).Assembly.GetManifestResourceStream("SnapLain.selfie_segmentation.onnx")
            ?? throw new InvalidOperationException("The background model is missing from SnapLain.");
        var bytes = new byte[resource.Length];
        resource.ReadExactly(bytes);
        // Windows ML clones the stream it's given, which only a Windows in-memory stream supports.
        var stream = new Windows.Storage.Streams.InMemoryRandomAccessStream();
        var writer = new Windows.Storage.Streams.DataWriter(stream);
        writer.WriteBytes(bytes);
        writer.StoreAsync().AsTask().Wait();
        writer.DetachStream();
        stream.Seek(0);
        return LearningModel.LoadFromStream(RandomAccessStreamReference.CreateFromStream(stream));
    }

    /// <summary>
    /// Reads a top-down BGRA frame: how much each point of it is the person, eased with the last answer so the
    /// edge doesn't flicker. The model reads squares, and finds the outline much more closely in an unstretched
    /// picture, so a wide (or tall) frame is read as two overlapping squares, one at each end, blended where
    /// they overlap.
    /// </summary>
    public MaskData Find(byte[] frame, int width, int height)
    {
        bool wide = width >= height;
        int side = Math.Min(width, height), length = Math.Max(width, height);
        bool two = length > side * 1.15;
        // The mask keeps the frame's proportions: Size points across the short side.
        int maskLong = two ? (int)Math.Round(Size * (double)length / side) : Size;
        int mw = wide ? maskLong : Size, mh = wide ? Size : maskLong;
        var mask = new float[mw * mh];

        if (!two)
        {
            // Close to square: the whole frame, slightly stretched, in one read.
            Shrink(frame, width, 0, 0, width, height, _one, 0);
            Evaluate(_one, OneShape).CopyTo(mask, 0);
        }
        else
        {
            int offset = length - side; // the second square sits at the far end
            Shrink(frame, width, 0, 0, wide ? side : width, wide ? height : side, _two, 0);
            Shrink(frame, width, wide ? offset : 0, wide ? 0 : offset, wide ? side : width, wide ? height : side, _two, 3 * Plane);
            var both = Evaluate(_two, TwoShape);
            double perPoint = side / (double)Size; // frame pixels per mask point
            for (int along = 0; along < maskLong; along++)
            {
                double at = (along + 0.5) * perPoint; // in frame pixels along the long side
                double inSecond = (at - offset) / perPoint - 0.5; // the same place in the second square's points
                float weight = (float)Math.Clamp((at - offset) / (side - (double)offset), 0, 1); // across the overlap
                for (int across = 0; across < Size; across++)
                {
                    float a = along < Size ? Point(both, 0, along, across, wide) : 0;
                    float b = inSecond >= -0.5 ? Sample(both, Plane, inSecond, across, wide) : 0;
                    float value = along >= Size ? b : inSecond < -0.5 ? a : a + (b - a) * weight;
                    mask[wide ? across * mw + along : along * mw + across] = value;
                }
            }
        }

        if (_last is { } last && last.Values.Length == mask.Length)
            for (int i = 0; i < mask.Length; i++)
                mask[i] = last.Values[i] * 0.3f + mask[i] * 0.7f;
        return _last = new MaskData(mask, mw, mh);
    }

    static float Point(float[] squares, int start, int along, int across, bool wide) =>
        squares[start + (wide ? across * Size + along : along * Size + across)];

    /// <summary>The square's value part way between points along the long side.</summary>
    static float Sample(float[] squares, int start, double along, int across, bool wide)
    {
        double u = Math.Clamp(along, 0, Size - 1.001);
        int i = (int)u;
        float f = (float)(u - i);
        float a = Point(squares, start, i, across, wide), b = Point(squares, start, i + 1, across, wide);
        return a + (b - a) * f;
    }

    float[] Evaluate(float[] input, long[] shape)
    {
        var binding = new LearningModelBinding(_session);
        binding.Bind(_input, TensorFloat.CreateFromArray(shape, input));
        var result = _session.Evaluate(binding, "");
        return ((TensorFloat)result.Outputs[_output]).GetAsVectorView().ToArray();
    }

    /// <summary>
    /// Shrinks part of the frame to the model's square at <paramref name="start"/> in <paramref name="pixels"/>:
    /// each point averages its block of the frame. RGB, 0–1, planes one after another.
    /// </summary>
    static unsafe void Shrink(byte[] frame, int frameWidth, int left, int top, int width, int height, float[] pixels, int start)
    {
        fixed (byte* f = frame)
        {
            byte* source = f + ((long)top * frameWidth + left) * 4;
            Parallel.For(0, Size, oy =>
            {
                int y0 = oy * height / Size, y1 = Math.Max(y0 + 1, (oy + 1) * height / Size);
                for (int ox = 0; ox < Size; ox++)
                {
                    int x0 = ox * width / Size, x1 = Math.Max(x0 + 1, (ox + 1) * width / Size);
                    int sb = 0, sg = 0, sr = 0, n = 0;
                    for (int y = y0; y < y1; y++)
                    {
                        byte* p = source + ((long)y * frameWidth + x0) * 4;
                        for (int x = x0; x < x1; x++, p += 4)
                        {
                            sb += p[0];
                            sg += p[1];
                            sr += p[2];
                            n++;
                        }
                    }
                    float scale = 1f / (255f * n);
                    int i = start + oy * Size + ox;
                    pixels[i] = sr * scale;
                    pixels[Plane + i] = sg * scale;
                    pixels[2 * Plane + i] = sb * scale;
                }
            });
        }
    }

    public void Dispose() => _session.Dispose();
}

/// <summary>How much each point of a frame is the person (0–1), top-down, Width × Height points spread over the whole frame.</summary>
public sealed record MaskData(float[] Values, int Width, int Height);

/// <summary>SnapLain's own replacement backgrounds, drawn to any size: soft, out-of-focus looking light, so the person stands out.</summary>
public static class Backdrops
{
    public static string Name(CameraBackground background) => background switch
    {
        CameraBackground.None => "No effect",
        CameraBackground.Blur => "Blur",
        CameraBackground.StrongBlur => "Strong blur",
        CameraBackground.Studio => "Studio",
        CameraBackground.Sunrise => "Sunrise",
        CameraBackground.Ocean => "Ocean",
        _ => "Your picture",
    };

    /// <summary>Top-down BGRA pixels of a built-in backdrop.</summary>
    public static byte[] Draw(CameraBackground kind, int width, int height)
    {
        var pixels = new byte[width * height * 4];
        Parallel.For(0, height, y =>
        {
            float v = (y + 0.5f) / height;
            for (int x = 0; x < width; x++)
            {
                float u = (x + 0.5f) / width;
                var (r, g, b) = kind switch
                {
                    CameraBackground.Sunrise => Sunrise(u, v, width / (float)height),
                    CameraBackground.Ocean => Ocean(u, v, width / (float)height),
                    _ => Studio(u, v, width / (float)height),
                };
                // A touch of noise keeps the gradients from banding in the video.
                float noise = (Hash(x, y) - 0.5f) * 2.5f;
                int i = (y * width + x) * 4;
                pixels[i] = (byte)Math.Clamp(b + noise, 0, 255);
                pixels[i + 1] = (byte)Math.Clamp(g + noise, 0, 255);
                pixels[i + 2] = (byte)Math.Clamp(r + noise, 0, 255);
                pixels[i + 3] = 255;
            }
        });
        return pixels;
    }

    /// <summary>A dark navy room with a soft light behind the person's head.</summary>
    static (float, float, float) Studio(float u, float v, float aspect)
    {
        float dx = (u - 0.5f) * aspect, dy = v - 0.32f;
        float glow = MathF.Exp(-(dx * dx + dy * dy) * 3.2f);
        float floor = Smooth(0.72f, 1f, v) * 0.25f;
        float vignette = 1 - 0.45f * Smooth(0.35f, 1.1f, MathF.Sqrt(dx * dx * 0.6f + (v - 0.45f) * (v - 0.45f)));
        return (Mix(14, 70, glow) * vignette + floor * 10, Mix(20, 92, glow) * vignette + floor * 14, Mix(38, 140, glow) * vignette + floor * 26);
    }

    /// <summary>A warm sky from peach to lavender with a low, blurred sun.</summary>
    static (float, float, float) Sunrise(float u, float v, float aspect)
    {
        float r = Mix(176, 252, v), g = Mix(150, 186, v), b = Mix(214, 150, v);
        float dx = (u - 0.72f) * aspect, dy = v - 0.62f;
        float sun = MathF.Exp(-(dx * dx + dy * dy) * 9f);
        return (Mix(r, 255, sun), Mix(g, 226, sun), Mix(b, 170, sun));
    }

    /// <summary>The SnapLain blues: a diagonal sweep from brand blue to sky, with soft light bands.</summary>
    static (float, float, float) Ocean(float u, float v, float aspect)
    {
        float t = Math.Clamp((u * aspect * 0.6f + v * 0.8f) / (aspect * 0.6f + 0.8f), 0, 1);
        float band = 0.5f + 0.5f * MathF.Sin((u * aspect * 1.4f - v * 2.2f) * 3.1f);
        float light = band * band * 0.12f;
        return (Mix(30, 58, t) + light * 255 * 0.4f, Mix(136, 193, t) + light * 255 * 0.4f, Mix(229, 241, t) + light * 255 * 0.2f);
    }

    static float Mix(float a, float b, float t) => a + (b - a) * Math.Clamp(t, 0, 1);

    static float Smooth(float edge0, float edge1, float x)
    {
        float t = Math.Clamp((x - edge0) / (edge1 - edge0), 0, 1);
        return t * t * (3 - 2 * t);
    }

    static float Hash(int x, int y)
    {
        uint h = (uint)(x * 374761393 + y * 668265263);
        h = (h ^ (h >> 13)) * 1274126177;
        return (h ^ (h >> 16)) / (float)uint.MaxValue;
    }
}
