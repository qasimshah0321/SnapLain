namespace SnapLain.VideoEditor;

/// <summary>
/// Finds long quiet stretches in a recording's sound ("um, let me find that…"), to cut out. What counts as quiet is
/// worked out from the recording itself: its noise floor (fans, hiss) against its speech, so a noisy room isn't taken
/// for talking and a quiet voice isn't taken for silence. Each stretch is trimmed at both ends so words aren't clipped.
/// </summary>
public static class Silence
{
    /// <summary>The sound is measured in steps this long.</summary>
    public static readonly TimeSpan Step = TimeSpan.FromMilliseconds(50);

    /// <summary>Silences at least this long are cut.</summary>
    public static readonly TimeSpan MinimumLength = TimeSpan.FromSeconds(2);

    /// <summary>Quiet kept either side of a cut, so speech doesn't start or stop abruptly.</summary>
    public static readonly TimeSpan Keep = TimeSpan.FromMilliseconds(400);

    /// <summary>The quiet stretches of <paramref name="video"/> to cut, in order; none if it has no sound.</summary>
    /// <exception cref="InvalidOperationException">The video has no sound.</exception>
    public static List<(TimeSpan Start, TimeSpan End)> Find(string video, IProgress<double>? progress, CancellationToken cancel) =>
        FromLevels(Levels(video, progress, cancel), Step, MinimumLength, Keep);

    /// <summary>The loudness of each <see cref="Step"/> of the sound, in dB below full scale (−100 for digital silence).</summary>
    public static unsafe List<double> Levels(string video, IProgress<double>? progress, CancellationToken cancel)
    {
        using var reader = new VideoReader(video, audio: true, picture: false);
        if (reader.AudioRate == 0)
            throw new InvalidOperationException("This video has no sound, so there are no silences to find.");
        int channels = reader.AudioChannels;
        long perStep = reader.AudioRate * Step.Ticks / TimeSpan.TicksPerSecond;
        long total = Math.Max(1, reader.Duration);
        var levels = new List<double>();
        double sum = 0;
        long count = 0;
        double reported = 0;
        while (reader.Read(out var sample))
        {
            cancel.ThrowIfCancellationRequested();
            if (sample.IsVideo)
                continue;
            short* pcm = (short*)sample.Data;
            int frames = sample.Length / 2 / channels;
            for (int f = 0; f < frames; f++)
            {
                for (int c = 0; c < channels; c++)
                {
                    double v = pcm[f * channels + c];
                    sum += v * v;
                }
                count += channels;
                if (count >= perStep * channels)
                {
                    levels.Add(Decibels(sum, count));
                    sum = 0;
                    count = 0;
                }
            }
            double done = (double)sample.Time / total;
            if (done - reported >= 0.02)
                progress?.Report(reported = done);
        }
        if (count > 0)
            levels.Add(Decibels(sum, count));
        progress?.Report(1);
        return levels;
    }

    static double Decibels(double sumOfSquares, long count)
    {
        double rms = Math.Sqrt(sumOfSquares / Math.Max(1, count)) / 32768;
        return rms <= 1e-5 ? -100 : Math.Max(-100, 20 * Math.Log10(rms));
    }

    /// <summary>
    /// The stretches at least <paramref name="minimum"/> long where every <paramref name="step"/> is quiet, less
    /// <paramref name="keep"/> at each end. None when the sound has no clear difference between talk and quiet.
    /// </summary>
    public static List<(TimeSpan Start, TimeSpan End)> FromLevels(IReadOnlyList<double> levels, TimeSpan step, TimeSpan minimum, TimeSpan keep)
    {
        var cuts = new List<(TimeSpan, TimeSpan)>();
        if (levels.Count == 0)
            return cuts;
        var sorted = levels.OrderBy(l => l).ToArray();
        double floor = sorted[(int)(sorted.Length * 0.1)], loud = sorted[Math.Min(sorted.Length - 1, (int)(sorted.Length * 0.9))];
        if (loud - floor < 10)
            return cuts; // all talk, all quiet, or all noise: nothing can be told apart safely
        double threshold = floor + Math.Max(6, (loud - floor) * 0.3);

        // A step counts as quiet only with its neighbours quiet too, so a single click or breath doesn't split a silence
        // and a single dip between words doesn't make one.
        bool Quiet(int i) => Median(levels, i) < threshold;
        int start = -1;
        for (int i = 0; i <= levels.Count; i++)
        {
            bool quiet = i < levels.Count && Quiet(i);
            if (quiet && start < 0)
                start = i;
            else if (!quiet && start >= 0)
            {
                var from = step * start;
                var to = step * i;
                if (to - from >= minimum)
                    cuts.Add((from == TimeSpan.Zero ? from : from + keep, i == levels.Count ? to : to - keep));
                start = -1;
            }
        }
        return cuts;
    }

    static double Median(IReadOnlyList<double> levels, int i)
    {
        double a = levels[Math.Max(0, i - 1)], b = levels[i], c = levels[Math.Min(levels.Count - 1, i + 1)];
        return Math.Max(Math.Min(a, b), Math.Min(Math.Max(a, b), c));
    }
}
