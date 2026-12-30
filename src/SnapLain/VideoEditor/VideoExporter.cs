using System.IO;
using System.Runtime.InteropServices;
using SnapLain.Capture.Recording;
using static SnapLain.Native.MediaFoundation;

namespace SnapLain.VideoEditor;

/// <summary>
/// Writes an edited copy of a recording: decodes it with the Media Foundation Source Reader, keeps the trimmed
/// part, zooms where asked, blends the text into each frame and encodes the result with <see cref="Mp4Writer"/>. Sound is decoded
/// and encoded again too. Runs on a worker thread; the text must be rendered beforehand on the UI thread.
/// </summary>
public static unsafe class VideoExporter
{
    /// <param name="parts">The parts of the recording to keep, in order (the trim less any cuts); they're joined up,
    /// each at its own speed (a sped-up part keeps fewer frames and has no sound).</param>
    /// <param name="shapes">Arrows, boxes and highlights, drawn on the picture before it's zoomed.</param>
    /// <param name="blurs">Areas of the picture to blur, before it's zoomed (so the zoom can't show what's hidden).</param>
    /// <param name="frame">The part of the picture to keep and the size to write it at; null keeps it all, as it is.</param>
    public static void Export(string source, string destination, IReadOnlyList<VideoPart> parts,
        IReadOnlyList<RenderedText> texts, IProgress<double>? progress, CancellationToken cancel, IReadOnlyList<ZoomRange>? zooms = null,
        IReadOnlyList<RenderedText>? shapes = null, IReadOnlyList<TextOverlay>? blurs = null, OutputFrame? frame = null)
    {
        if (parts.Count == 0)
            throw new ArgumentException("Nothing of the video is left to export.");
        // Written under a temporary name and moved into place at the end, so a half-written file never shows up.
        string temp = Path.Combine(Path.GetDirectoryName(destination)!, "." + Path.GetFileName(destination) + ".exporting");
        try
        {
            using (var reader = new VideoReader(source))
            {
                // H.264 needs even sizes; an odd edge row or column is dropped.
                int width = reader.Width & ~1, height = reader.Height & ~1;
                var output = OutputFrame.Resolve(frame, width, height);
                using var writer = new Mp4Writer(temp, output.Width, output.Height, reader.FramesPerSecond, reader.AudioRate, reader.AudioChannels);
                var picture = new PictureEdits(shapes ?? Array.Empty<RenderedText>(), blurs ?? Array.Empty<TextOverlay>());
                Copy(reader, writer, width, height, output, Part.Plan(parts), texts, zooms ?? Array.Empty<ZoomRange>(), progress, cancel, picture);
                writer.Finish();
            }
            File.Move(temp, destination, overwrite: false);
        }
        catch
        {
            try { File.Delete(temp); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            throw;
        }
    }

    /// <summary>A kept part in ticks of the recording, where it starts in the edited video, and how fast it plays.</summary>
    internal readonly record struct Part(long Start, long End, long OutputStart, double Speed = 1)
    {
        public static List<Part> Plan(IReadOnlyList<VideoPart> parts)
        {
            var plan = new List<Part>();
            long output = 0;
            foreach (var part in parts)
            {
                double speed = Math.Max(1, part.Speed);
                plan.Add(new Part(part.Start.Ticks, part.End.Ticks, output, speed));
                output += (long)((part.End.Ticks - part.Start.Ticks) / speed);
            }
            return plan;
        }

        public bool Overlaps(long time, long end) => end > Start && time < End;

        /// <summary>Where <paramref name="time"/> (in the recording, inside this part) lands in the edited video.</summary>
        public long ToOutput(long time) => OutputStart + (long)((time - Start) / Speed);

        public long OutputEnd => ToOutput(End);
    }

    static void Copy(VideoReader reader, Mp4Writer writer, int width, int height, FrameLayout output, List<Part> parts,
        IReadOnlyList<RenderedText> texts, IReadOnlyList<ZoomRange> zooms, IProgress<double>? progress, CancellationToken cancel,
        PictureEdits picture)
    {
        uint[] scratch = Array.Empty<uint>();
        long last = parts[^1].End, total = Math.Max(1, parts[^1].OutputEnd);
        // The shortest gap between written frames: a sped-up part drops frames rather than crowding them in.
        long frameGap = TimeSpan.TicksPerSecond / reader.FramesPerSecond;
        long nextFrame = long.MinValue;
        var frame = Marshal.AllocHGlobal(width * height * 4);
        var shaped = output.IsWhole(width, height) ? IntPtr.Zero : Marshal.AllocHGlobal(output.Width * output.Height * 4);
        var (xs, ys) = output.Spans();
        try
        {
            short[] audio = Array.Empty<short>();
            double reported = -1;
            while (reader.Read(out var sample))
            {
                cancel.ThrowIfCancellationRequested();
                long sampleEnd = sample.Time + sample.Duration;
                if (sample.Time >= last)
                {
                    reader.StopStream(sample.Stream); // nothing more is needed from it
                    continue;
                }

                bool decoded = false;
                foreach (var part in parts)
                {
                    if (!part.Overlaps(sample.Time, sampleEnd))
                        continue;
                    if (sample.IsVideo)
                    {
                        long time = Math.Max(sample.Time, part.Start);
                        long outputTime = part.ToOutput(time);
                        long duration = Math.Max(1, part.ToOutput(Math.Min(sampleEnd, part.End)) - outputTime);
                        if (part.Speed > 1)
                        {
                            if (outputTime < nextFrame)
                                continue; // sped up: this frame falls between the ones kept
                            duration = Math.Max(duration, frameGap);
                        }
                        if (!decoded)
                        {
                            CopyFrame(sample, reader, (uint*)frame, width, height);
                            picture.Apply((uint*)frame, width, height, TimeSpan.FromTicks(sample.Time));
                            ZoomView.At(zooms, TimeSpan.FromTicks(sample.Time), width, height).Apply((uint*)frame, width, height, ref scratch);
                            BlendTexts((uint*)frame, width, height, texts, TimeSpan.FromTicks(sample.Time));
                            if (shaped != IntPtr.Zero)
                                OutputFrame.Shape((uint*)frame, width, height, (uint*)shaped, output.Width, output.Height, xs, ys);
                            decoded = true;
                        }
                        writer.WriteFrame(shaped != IntPtr.Zero ? shaped : frame, outputTime, duration);
                        nextFrame = outputTime + frameGap - frameGap / 4;

                        double done = (double)outputTime / total;
                        if (done - reported >= 0.01)
                            progress?.Report(reported = done);
                    }
                    else if (writer.HasAudio)
                    {
                        // Cut the sound exactly at the part's ends rather than at whole packets.
                        int channels = reader.AudioChannels, frames = sample.Length / 2 / channels;
                        long ticksPerFrame = TimeSpan.TicksPerSecond / reader.AudioRate;
                        int skip = sample.Time < part.Start ? (int)Math.Min(frames, (part.Start - sample.Time) * reader.AudioRate / TimeSpan.TicksPerSecond) : 0;
                        int keep = sampleEnd > part.End ? (int)Math.Max(0, (part.End - sample.Time) * reader.AudioRate / TimeSpan.TicksPerSecond) : frames;
                        keep = Math.Min(keep, frames) - skip;
                        if (part.Speed > 1)
                            keep = (int)(keep / part.Speed); // sped up: silence for the shorter time, rather than squeaky sound
                        if (keep <= 0)
                            continue;
                        int count = keep * channels;
                        if (audio.Length < count)
                            audio = new short[count];
                        if (part.Speed > 1)
                            Array.Clear(audio, 0, count);
                        else
                            fixed (short* target = audio)
                                Buffer.MemoryCopy((short*)sample.Data + skip * channels, target, count * 2L, count * 2L);
                        long time = part.ToOutput(sample.Time + skip * ticksPerFrame);
                        writer.WriteAudio(audio, count, Math.Max(0, time), (long)keep * TimeSpan.TicksPerSecond / reader.AudioRate);
                    }
                }
            }
            progress?.Report(1);
        }
        finally
        {
            Marshal.FreeHGlobal(frame);
            if (shaped != IntPtr.Zero)
                Marshal.FreeHGlobal(shaped);
        }
    }

    /// <summary>Blends each text shown at <paramref name="at"/> (a time in the recording) into the frame.</summary>
    internal static void BlendTexts(uint* frame, int width, int height, IReadOnlyList<RenderedText> texts, TimeSpan at)
    {
        foreach (var text in texts)
            if (text.Overlay.OpacityAt(at) is > 0 and var opacity)
                Blend(frame, width, height, text, opacity);
    }

    /// <summary>Copies a decoded frame into <paramref name="frame"/>, bottom row first, the layout the writer takes.</summary>
    internal static void CopyFrame(in DecodedSample sample, VideoReader reader, uint* frame, int width, int height)
    {
        int stride = reader.Stride;
        byte* data = (byte*)sample.Data;
        if (width > reader.Width || height > reader.Height || Math.Abs((long)stride) < reader.Width * 4L
            || sample.Length < Math.Abs((long)stride) * reader.Height)
            throw new InvalidDataException("A video frame is smaller than its size says.");
        for (int y = 0; y < height; y++)
        {
            // Row y counted from the top of the picture, in the decoded and in the bottom-up layout.
            byte* from = stride > 0 ? data + (long)y * stride : data + (long)(reader.Height - 1 - y) * -stride;
            Buffer.MemoryCopy(from, frame + (long)(height - 1 - y) * width, width * 4L, width * 4L);
        }
    }

    /// <summary>Blends premultiplied text pixels over the frame, at <paramref name="opacity"/>.</summary>
    static void Blend(uint* frame, int width, int height, RenderedText text, double opacity)
    {
        int scale = (int)Math.Round(opacity * 256);
        int x0 = Math.Max(0, text.X), x1 = Math.Min(width, text.X + text.Width);
        int y0 = Math.Max(0, text.Y), y1 = Math.Min(height, text.Y + text.Height);
        fixed (byte* pixels = text.Pixels)
        {
            for (int y = y0; y < y1; y++)
            {
                uint* row = frame + (long)(height - 1 - y) * width;
                byte* src = pixels + ((long)(y - text.Y) * text.Width + (x0 - text.X)) * 4;
                for (int x = x0; x < x1; x++, src += 4)
                {
                    int a = src[3] * scale >> 8;
                    if (a == 0)
                        continue;
                    uint dst = row[x];
                    int inverse = 255 - a;
                    int b = (src[0] * scale >> 8) + Div255((int)(dst & 0xFF) * inverse);
                    int g = (src[1] * scale >> 8) + Div255((int)(dst >> 8 & 0xFF) * inverse);
                    int r = (src[2] * scale >> 8) + Div255((int)(dst >> 16 & 0xFF) * inverse);
                    row[x] = 0xFF000000u | (uint)Math.Min(r, 255) << 16 | (uint)Math.Min(g, 255) << 8 | (uint)Math.Min(b, 255);
                }
            }
        }
    }

    static int Div255(int value) => (value + 128 + ((value + 128) >> 8)) >> 8;

    /// <summary>
    /// Blurs an area of the frame (top-down coordinates) so what's under it can't be read: three box-blur passes
    /// each way, which looks like the editor's Gaussian blur. Pixels outside the area are left as they are.
    /// </summary>
    internal static void BlurArea(uint* frame, int width, int height, System.Windows.Rect area, ref uint[] scratch)
    {
        int x0 = Math.Clamp((int)Math.Floor(area.X), 0, width), x1 = Math.Clamp((int)Math.Ceiling(area.Right), 0, width);
        int y0 = Math.Clamp((int)Math.Floor(area.Y), 0, height), y1 = Math.Clamp((int)Math.Ceiling(area.Bottom), 0, height);
        int w = x1 - x0, h = y1 - y0;
        if (w < 2 || h < 2)
            return;
        int radius = (int)Math.Round(BlurPreview.Radius(area));
        if (scratch.Length < w * h * 2)
            scratch = new uint[w * h * 2];
        fixed (uint* buffer = scratch)
        {
            uint* a = buffer, b = buffer + w * h;
            for (int y = 0; y < h; y++)
                Buffer.MemoryCopy(frame + (long)(height - 1 - (y0 + y)) * width + x0, a + (long)y * w, w * 4L, w * 4L);
            for (int pass = 0; pass < 3; pass++)
            {
                BoxPass(a, b, w, h, radius, horizontal: true);
                BoxPass(b, a, w, h, radius, horizontal: false);
            }
            for (int y = 0; y < h; y++)
                Buffer.MemoryCopy(a + (long)y * w, frame + (long)(height - 1 - (y0 + y)) * width + x0, w * 4L, w * 4L);
        }
    }

    /// <summary>One box-blur pass along rows or columns, with the edge pixels repeated beyond the area.</summary>
    static void BoxPass(uint* from, uint* to, int w, int h, int radius, bool horizontal)
    {
        int lines = horizontal ? h : w, length = horizontal ? w : h;
        int step = horizontal ? 1 : w, lineStep = horizontal ? w : 1;
        int span = radius * 2 + 1;
        for (int line = 0; line < lines; line++)
        {
            uint* src = from + (long)line * lineStep, dst = to + (long)line * lineStep;
            int r = 0, g = 0, bl = 0;
            for (int i = -radius; i <= radius; i++)
            {
                uint p = src[(long)Math.Clamp(i, 0, length - 1) * step];
                r += (int)(p >> 16 & 0xFF); g += (int)(p >> 8 & 0xFF); bl += (int)(p & 0xFF);
            }
            for (int i = 0; i < length; i++)
            {
                dst[(long)i * step] = 0xFF000000u | (uint)(r / span) << 16 | (uint)(g / span) << 8 | (uint)(bl / span);
                uint gone = src[(long)Math.Clamp(i - radius, 0, length - 1) * step];
                uint come = src[(long)Math.Clamp(i + radius + 1, 0, length - 1) * step];
                r += (int)(come >> 16 & 0xFF) - (int)(gone >> 16 & 0xFF);
                g += (int)(come >> 8 & 0xFF) - (int)(gone >> 8 & 0xFF);
                bl += (int)(come & 0xFF) - (int)(gone & 0xFF);
            }
        }
    }
}

/// <summary>What's done to the picture itself before it's zoomed: blurred areas, then arrows, boxes and highlights.</summary>
internal sealed unsafe class PictureEdits(IReadOnlyList<RenderedText> shapes, IReadOnlyList<TextOverlay> blurs)
{
    uint[] _blurScratch = Array.Empty<uint>();

    public static readonly PictureEdits None = new(Array.Empty<RenderedText>(), Array.Empty<TextOverlay>());

    public void Apply(uint* frame, int width, int height, TimeSpan at)
    {
        foreach (var blur in blurs)
            if (blur.OpacityAt(at) > 0)
                VideoExporter.BlurArea(frame, width, height, blur.Bounds, ref _blurScratch);
        VideoExporter.BlendTexts(frame, width, height, shapes, at);
    }
}

/// <summary>One decoded sample; <see cref="Data"/> is valid until the next read.</summary>
public readonly record struct DecodedSample(uint Stream, bool IsVideo, long Time, long Duration, IntPtr Data, int Length);

/// <summary>
/// Decodes an MP4 into 32-bit BGR frames at the video's own size and 16-bit PCM sound, in file order.
/// Not thread-safe.
/// </summary>
public sealed unsafe class VideoReader : IDisposable
{
    IntPtr _reader, _sample, _buffer;
    readonly Dictionary<uint, bool> _isVideo = new();
    readonly HashSet<uint> _ended = new();
    int _streams;
    bool _started;

    /// <param name="audio">False to decode the picture only (for a GIF, which has no sound).</param>
    /// <param name="picture">False to decode the sound only (for captions).</param>
    public VideoReader(string path, bool audio = true, bool picture = true)
    {
        Startup();
        _started = true;
        try
        {
            IntPtr attributes = CreateAttributes(1);
            try
            {
                // Converts the decoder's YUV to RGB and crops the encoder's padding, at the size asked for.
                SetUInt32(attributes, MF_SOURCE_READER_ENABLE_ADVANCED_VIDEO_PROCESSING, 1);
                _reader = CreateSourceReader(path, attributes);
            }
            finally
            {
                Release(ref attributes);
            }
            Duration = GetDuration(_reader);
            SetStreamSelection(_reader, MF_SOURCE_READER_ALL_STREAMS, false);
            if (picture)
                OpenVideo();
            if (audio)
                OpenAudio();
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    /// <summary>The widest or tallest video that's read (8K is 7680 × 4320); a frame of it still fits an int in bytes.</summary>
    const int MaxSide = 16384;

    public int Width { get; private set; }
    public int Height { get; private set; }

    /// <summary>Bytes from one row to the next; negative when the bottom row comes first.</summary>
    public int Stride { get; private set; }

    public int FramesPerSecond { get; private set; } = 30;
    public int AudioRate { get; private set; }
    public int AudioChannels { get; private set; } = 2;
    public long Duration { get; }

    void OpenVideo()
    {
        IntPtr native = GetNativeMediaType(_reader, MF_SOURCE_READER_FIRST_VIDEO_STREAM), wanted = IntPtr.Zero, current = IntPtr.Zero;
        try
        {
            ulong size = GetUInt64(native, MF_MT_FRAME_SIZE) ?? throw new InvalidDataException("The video has no frame size.");
            Width = (int)(size >> 32);
            Height = (int)(size & 0xFFFFFFFF);
            // Frames are copied with these sizes, so refuse any whose byte count wouldn't fit.
            if (Width is < 2 or > MaxSide || Height is < 2 or > MaxSide)
                throw new InvalidDataException("The video's picture size isn't supported.");
            if (GetUInt64(native, MF_MT_FRAME_RATE) is ulong rate && (uint)rate > 0)
                FramesPerSecond = Math.Clamp((int)Math.Round((double)(rate >> 32) / (uint)rate), 1, 120);

            wanted = CreateMediaType();
            SetGuid(wanted, MF_MT_MAJOR_TYPE, MFMediaType_Video);
            SetGuid(wanted, MF_MT_SUBTYPE, MFVideoFormat_RGB32);
            SetPair(wanted, MF_MT_FRAME_SIZE, (uint)Width, (uint)Height);
            SetStreamSelection(_reader, MF_SOURCE_READER_FIRST_VIDEO_STREAM, true);
            SetCurrentMediaType(_reader, MF_SOURCE_READER_FIRST_VIDEO_STREAM, wanted);

            current = GetCurrentMediaType(_reader, MF_SOURCE_READER_FIRST_VIDEO_STREAM);
            // Without a stated stride the reader's RGB comes top row first (unlike the writer's input, which is bottom-up).
            Stride = GetUInt32(current, MF_MT_DEFAULT_STRIDE) is uint stride ? (int)stride : Width * 4;
            _streams++;
        }
        finally
        {
            Release(ref current);
            Release(ref wanted);
            Release(ref native);
        }
    }

    void OpenAudio()
    {
        IntPtr wanted = IntPtr.Zero, current = IntPtr.Zero;
        try
        {
            SetStreamSelection(_reader, MF_SOURCE_READER_FIRST_AUDIO_STREAM, true);
        }
        catch (COMException)
        {
            return; // a silent recording has no sound track
        }
        try
        {
            wanted = CreateMediaType();
            SetGuid(wanted, MF_MT_MAJOR_TYPE, MFMediaType_Audio);
            SetGuid(wanted, MF_MT_SUBTYPE, MFAudioFormat_PCM);
            SetUInt32(wanted, MF_MT_AUDIO_BITS_PER_SAMPLE, 16);
            SetCurrentMediaType(_reader, MF_SOURCE_READER_FIRST_AUDIO_STREAM, wanted);
            current = GetCurrentMediaType(_reader, MF_SOURCE_READER_FIRST_AUDIO_STREAM);
            int rate = (int)(GetUInt32(current, MF_MT_AUDIO_SAMPLES_PER_SECOND) ?? 0);
            int channels = (int)(GetUInt32(current, MF_MT_AUDIO_NUM_CHANNELS) ?? 0);
            if (rate is not (44100 or 48000) || channels is not (1 or 2))
            {
                // The AAC encoder only takes these; anything else is left out rather than failing the export.
                SetStreamSelection(_reader, MF_SOURCE_READER_FIRST_AUDIO_STREAM, false);
                return;
            }
            AudioRate = rate;
            AudioChannels = channels;
            _streams++;
        }
        finally
        {
            Release(ref current);
            Release(ref wanted);
        }
    }

    /// <summary>The next sample of a selected stream, or false when every stream has ended.</summary>
    public bool Read(out DecodedSample sample)
    {
        while (_ended.Count < _streams)
        {
            ReleaseSample();
            var (stream, flags, time, data) = ReadSample(_reader, MF_SOURCE_READER_ANY_STREAM);
            _sample = data;
            if ((flags & MF_SOURCE_READERF_ERROR) != 0)
                throw new InvalidDataException("The video couldn't be decoded.");
            if ((flags & MF_SOURCE_READERF_ENDOFSTREAM) != 0)
                _ended.Add(stream);
            if (_sample == IntPtr.Zero || _ended.Contains(stream))
                continue;

            _buffer = ConvertToContiguousBuffer(_sample);
            byte* bytes = Lock(_buffer, out uint length);
            sample = new DecodedSample(stream, IsVideo(stream), time, GetSampleDuration(_sample), (IntPtr)bytes, (int)length);
            return true;
        }
        ReleaseSample();
        sample = default;
        return false;
    }

    /// <summary>
    /// Stops using a stream that isn't needed any more (past the end of the trim): its samples are skipped, and
    /// reading ends once every stream has ended or been stopped. The stream stays selected in the source reader:
    /// deselecting it while the reader is finishing it (a trim that ends at the end of the recording) can make the
    /// next read fail with E_FAIL, more often on a busy PC.
    /// </summary>
    public void StopStream(uint stream) => _ended.Add(stream);

    bool IsVideo(uint stream)
    {
        if (!_isVideo.TryGetValue(stream, out bool video))
        {
            IntPtr type = GetCurrentMediaType(_reader, stream);
            try
            {
                _isVideo[stream] = video = GetGuid(type, MF_MT_MAJOR_TYPE) == MFMediaType_Video;
            }
            finally
            {
                Release(ref type);
            }
        }
        return video;
    }

    void ReleaseSample()
    {
        if (_buffer != IntPtr.Zero)
        {
            Unlock(_buffer);
            Release(ref _buffer);
        }
        Release(ref _sample);
    }

    public void Dispose()
    {
        ReleaseSample();
        Release(ref _reader);
        if (_started)
            Shutdown();
        _started = false;
    }
}
