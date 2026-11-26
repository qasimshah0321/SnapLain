using System.IO;
using System.Runtime.InteropServices;

namespace SnapLain.VideoEditor;

/// <summary>
/// Writes the edited video as an animated GIF: the kept parts joined up, the text blended in, scaled down to
/// <c>maxWidth</c> and sampled at <see cref="FramesPerSecond"/>. GIFs have no sound. Runs on a worker thread.
/// </summary>
public static unsafe class GifExporter
{
    public const int FramesPerSecond = 12;

    public static void Export(string source, string destination, IReadOnlyList<(TimeSpan Start, TimeSpan End)> parts,
        IReadOnlyList<RenderedText> texts, int maxWidth, IProgress<double>? progress, CancellationToken cancel, IReadOnlyList<ZoomRange>? zooms = null,
        IReadOnlyList<RenderedText>? shapes = null, IReadOnlyList<TextOverlay>? blurs = null)
    {
        if (parts.Count == 0)
            throw new ArgumentException("Nothing of the video is left to export.");
        string temp = Path.Combine(Path.GetDirectoryName(destination)!, "." + Path.GetFileName(destination) + ".exporting");
        try
        {
            using (var reader = new VideoReader(source, audio: false))
            using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16))
            {
                int width = reader.Width, height = reader.Height;
                int outW = Math.Min(width, maxWidth), outH = Math.Max(1, (int)Math.Round((double)height * outW / width));
                var gif = new GifWriter(file, outW, outH);
                var picture = new PictureEdits(shapes ?? Array.Empty<RenderedText>(), blurs ?? Array.Empty<TextOverlay>());
                Write(reader, gif, width, height, outW, outH, VideoExporter.Part.Plan(parts), texts, zooms ?? Array.Empty<ZoomRange>(), progress, cancel, picture);
                gif.Finish();
            }
            File.Move(temp, destination, overwrite: false);
        }
        catch
        {
            try { File.Delete(temp); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            throw;
        }
    }

    static void Write(VideoReader reader, GifWriter gif, int width, int height, int outW, int outH,
        List<VideoExporter.Part> parts, IReadOnlyList<RenderedText> texts, IReadOnlyList<ZoomRange> zooms, IProgress<double>? progress, CancellationToken cancel,
        PictureEdits picture)
    {
        uint[] scratch = Array.Empty<uint>();
        long last = parts[^1].End, total = Math.Max(1, parts[^1].OutputStart + parts[^1].End - parts[^1].Start);
        long step = TimeSpan.TicksPerSecond / FramesPerSecond;
        long nextFrame = 0; // the time in the GIF of the next frame to add
        int index = 0;
        var frame = Marshal.AllocHGlobal(width * height * 4);
        var scaled = new uint[outW * outH];
        var (xs, ys) = (Spans(width, outW), Spans(height, outH));
        try
        {
            double reported = -1;
            while (reader.Read(out var sample))
            {
                cancel.ThrowIfCancellationRequested();
                if (!sample.IsVideo)
                    continue;
                if (sample.Time >= last)
                    break;
                long sampleEnd = sample.Time + sample.Duration;
                bool decoded = false;
                foreach (var part in parts)
                {
                    if (!part.Overlaps(sample.Time, sampleEnd))
                        continue;
                    long to = part.OutputStart + Math.Min(sampleEnd, part.End) - part.Start;
                    // This frame is what shows at every GIF frame time up to its end (including any just before it,
                    // such as a first frame that starts a moment late).
                    while (nextFrame < to)
                    {
                        if (!decoded)
                        {
                            VideoExporter.CopyFrame(sample, reader, (uint*)frame, width, height);
                            picture.Apply((uint*)frame, width, height, TimeSpan.FromTicks(sample.Time));
                            ZoomView.At(zooms, TimeSpan.FromTicks(sample.Time), width, height).Apply((uint*)frame, width, height, ref scratch);
                            VideoExporter.BlendTexts((uint*)frame, width, height, texts, TimeSpan.FromTicks(sample.Time));
                            Scale((uint*)frame, width, height, scaled, outW, outH, xs, ys);
                            decoded = true;
                        }
                        // Delays in hundredths of a second, rounded so they add up to the right length.
                        int delay = (int)(Math.Round((index + 1) * 100.0 / FramesPerSecond) - Math.Round(index * 100.0 / FramesPerSecond));
                        gif.AddFrame(scaled, delay);
                        index++;
                        nextFrame += step;
                    }
                    double done = (double)to / total;
                    if (done - reported >= 0.01)
                        progress?.Report(reported = done);
                }
            }
            progress?.Report(1);
        }
        finally
        {
            Marshal.FreeHGlobal(frame);
        }
    }

    /// <summary>For each output column (or row), the range of source columns it averages.</summary>
    static (int From, int To)[] Spans(int source, int output)
    {
        var spans = new (int, int)[output];
        for (int i = 0; i < output; i++)
        {
            int from = (int)((long)i * source / output), to = (int)((long)(i + 1) * source / output);
            spans[i] = (from, Math.Max(from + 1, to));
        }
        return spans;
    }

    /// <summary>
    /// Averages the bottom-up BGRX <paramref name="frame"/> down to <paramref name="output"/> (0x00RRGGBB, top row first).
    /// </summary>
    static void Scale(uint* frame, int width, int height, uint[] output, int outW, int outH, (int From, int To)[] xs, (int From, int To)[] ys)
    {
        for (int oy = 0; oy < outH; oy++)
        {
            var (y0, y1) = ys[oy];
            for (int ox = 0; ox < outW; ox++)
            {
                var (x0, x1) = xs[ox];
                uint r = 0, g = 0, b = 0, n = 0;
                for (int y = y0; y < y1; y++)
                {
                    uint* row = frame + (long)(height - 1 - y) * width;
                    for (int x = x0; x < x1; x++)
                    {
                        uint p = row[x];
                        r += p >> 16 & 0xFF;
                        g += p >> 8 & 0xFF;
                        b += p & 0xFF;
                        n++;
                    }
                }
                output[oy * outW + ox] = (r / n) << 16 | (g / n) << 8 | (b / n);
            }
        }
    }
}
