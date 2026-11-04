namespace SnapLain.Capture.Scrolling;

/// <summary>A vertical band of frame rows, [Top, Bottom).</summary>
public readonly record struct RowBand(int Top, int Bottom)
{
    public int Height => Bottom - Top;
    public RowBand Union(RowBand other) => new(Math.Min(Top, other.Top), Math.Max(Bottom, other.Bottom));
}

/// <summary>
/// Joins frames of a vertically scrolled area into one tall image.
/// Rows that never change between frames (sticky headers, footers, window chrome) are kept once,
/// and each frame contributes only the content it newly revealed.
/// </summary>
public static class Stitcher
{
    const int ChangeThreshold = 16;      // grey levels; smaller differences count as unchanged
    public const int MinOverlapRows = 24; // neighbouring frames must share at least this much content
    const double MaxMatchError = 2.5;    // mean grey difference accepted for a row-matched shift
    const double MaxFallbackError = 8;   // looser limit for the brute-force search (resampled content)
    const int MaxRowCandidates = 4;      // rows repeated more often than this are too ambiguous to vote
    const double ScrollbarMismatch = 0.03;

    /// <summary>
    /// Columns used for matching. The edges are left out because that is where scrollbars live,
    /// and a moving scrollbar thumb never lines up with the content.
    /// </summary>
    public static (int Left, int Right) MatchColumns(int width)
    {
        int margin = Math.Clamp(width / 16, 2, 48);
        return (margin, width - margin);
    }

    /// <summary>Rows that differ between two same-sized frames, or null when nothing changed.</summary>
    public static RowBand? ChangedRows(Frame a, Frame b)
    {
        var (left, right) = MatchColumns(a.Width);
        int top = -1, bottom = -1;
        for (int y = 0; y < a.Height; y++)
        {
            if (!RowDiffers(a, b, y, left, right))
                continue;
            if (top < 0)
                top = y;
            bottom = y + 1;
        }
        return top < 0 ? null : new RowBand(top, bottom);
    }

    /// <summary>
    /// How many pixels the content inside <paramref name="band"/> moved up from <paramref name="a"/>
    /// to <paramref name="b"/>, i.e. b's row y shows what a showed at row y + shift. Null if no shift
    /// with enough overlap explains the change.
    /// </summary>
    public static int? FindShift(Frame a, Frame b, RowBand band)
    {
        int maxShift = band.Height - MinOverlapRows;
        if (maxShift < 1)
            return null;

        // Pass 1: exact row hashes vote for a shift; the leaders are verified pixel by pixel.
        var hashA = RowHashes(a, band);
        var hashB = RowHashes(b, band);
        var rowsByHash = new Dictionary<ulong, List<int>>();
        for (int i = 0; i < hashA.Length; i++)
        {
            if (hashA[i] == 0)
                continue;
            if (!rowsByHash.TryGetValue(hashA[i], out var rows))
                rowsByHash[hashA[i]] = rows = new List<int>(1);
            rows.Add(i);
        }

        var votes = new int[maxShift + 1];
        for (int i = 0; i < hashB.Length; i++)
        {
            if (hashB[i] == 0 || !rowsByHash.TryGetValue(hashB[i], out var rows) || rows.Count > MaxRowCandidates)
                continue;
            foreach (int j in rows)
            {
                int shift = j - i;
                if (shift >= 1 && shift <= maxShift)
                    votes[shift]++;
            }
        }

        int? best = null;
        double bestError = MaxMatchError;
        foreach (int shift in Enumerable.Range(0, votes.Length).Where(s => votes[s] > 0).OrderByDescending(s => votes[s]).Take(3))
        {
            double error = MatchError(a, b, band, shift, rowStep: 1, colStep: 2, limit: bestError);
            if (error < bestError)
                (best, bestError) = (shift, error);
        }
        if (best is not null)
            return best;

        // Pass 2: sampled search over every shift, for content that is not pixel-identical after scrolling.
        bestError = MaxFallbackError;
        for (int shift = 1; shift <= maxShift; shift++)
        {
            double error = MatchError(a, b, band, shift, rowStep: 3, colStep: 6, limit: bestError);
            if (error < bestError)
                (best, bestError) = (shift, error);
        }
        return best;
    }

    /// <summary>
    /// Builds the tall image. <paramref name="shifts"/>[i] is the shift from frame i-1 to frame i
    /// (shifts[0] is ignored); <paramref name="content"/> is the band of rows that scroll.
    /// </summary>
    public static Frame Stitch(IReadOnlyList<Frame> frames, IReadOnlyList<int> shifts, RowBand content)
    {
        var first = frames[0];
        int width = first.Width, height = first.Height, stride = first.Stride;
        int total = shifts.Skip(1).Sum();
        var output = new byte[stride * (height + total)];

        // Header and the first frame's content as-is.
        CopyRows(first, 0, content.Bottom, output, 0);

        int offset = 0;
        for (int i = 1; i < frames.Count; i++)
        {
            int shift = shifts[i];
            offset += shift;
            // Start each frame halfway through the overlap so seams fall inside shared content,
            // away from the band edges where partially scrolled rows tend to be.
            int seam = content.Top + (content.Height - shift) / 2;
            CopyRows(frames[i], seam, content.Bottom, output, offset + seam);
        }

        // The footer comes from the last frame, where it is final.
        CopyRows(frames[^1], content.Bottom, height, output, offset + content.Bottom);

        var stitched = new Frame(width, height + total, output);
        var (left, right) = StableColumns(frames, shifts, content);
        return left == 0 && right == width ? stitched : CropColumns(stitched, left, right);
    }

    static bool RowDiffers(Frame a, Frame b, int y, int left, int right)
    {
        var rowA = a.Gray.AsSpan(y * a.Width + left, right - left);
        var rowB = b.Gray.AsSpan(y * b.Width + left, right - left);
        for (int x = 0; x < rowA.Length; x++)
            if (Math.Abs(rowA[x] - rowB[x]) > ChangeThreshold)
                return true;
        return false;
    }

    /// <summary>FNV-1a hash of each band row over the match columns; 0 marks a single-colour row.</summary>
    static ulong[] RowHashes(Frame frame, RowBand band)
    {
        var (left, right) = MatchColumns(frame.Width);
        var hashes = new ulong[band.Height];
        for (int i = 0; i < hashes.Length; i++)
        {
            var row = frame.Gray.AsSpan((band.Top + i) * frame.Width + left, right - left);
            ulong hash = 14695981039346656037UL;
            bool uniform = true;
            foreach (byte v in row)
            {
                hash = (hash ^ v) * 1099511628211UL;
                uniform &= v == row[0];
            }
            // Blank rows match everywhere, so they carry no information about the shift.
            hashes[i] = uniform ? 0 : hash | 1;
        }
        return hashes;
    }

    /// <summary>Mean grey difference between b's band rows and a's rows <paramref name="shift"/> lower.</summary>
    static double MatchError(Frame a, Frame b, RowBand band, int shift, int rowStep, int colStep, double limit)
    {
        var (left, right) = MatchColumns(a.Width);
        int rows = (band.Height - shift + rowStep - 1) / rowStep;
        int cols = (right - left + colStep - 1) / colStep;
        double budget = limit * rows * cols;
        long sum = 0;
        for (int y = band.Top; y < band.Bottom - shift; y += rowStep)
        {
            int rowA = (y + shift) * a.Width, rowB = y * b.Width;
            for (int x = left; x < right; x += colStep)
                sum += Math.Abs(a.Gray[rowA + x] - b.Gray[rowB + x]);
            if (sum > budget)
                return double.MaxValue;
        }
        return (double)sum / ((long)rows * cols);
    }

    /// <summary>
    /// Columns at the left/right edges that disagree with the matched content (a scrollbar whose
    /// thumb moves) are excluded from the result. Returns the kept range [Left, Right).
    /// </summary>
    static (int Left, int Right) StableColumns(IReadOnlyList<Frame> frames, IReadOnlyList<int> shifts, RowBand content)
    {
        int width = frames[0].Width;
        var (margin, _) = MatchColumns(width);
        var mismatches = new int[width];
        int samples = 0;
        for (int i = 1; i < frames.Count; i++)
        {
            Frame a = frames[i - 1], b = frames[i];
            for (int y = content.Top; y < content.Bottom - shifts[i]; y += 4)
            {
                samples++;
                int rowA = (y + shifts[i]) * width, rowB = y * width;
                for (int x = 0; x < width; x++)
                    if (x < margin || x >= width - margin)
                        if (Math.Abs(a.Gray[rowA + x] - b.Gray[rowB + x]) > ChangeThreshold)
                            mismatches[x]++;
            }
        }
        if (samples == 0)
            return (0, width);

        double limit = samples * ScrollbarMismatch;
        int left = 0, right = width;
        // Trim through the innermost moving column so a scrollbar's static outline doesn't survive.
        for (int x = 0; x < margin; x++)
            if (mismatches[x] > limit)
                left = x + 1;
        for (int x = width - 1; x >= width - margin; x--)
            if (mismatches[x] > limit)
                right = x;
        return (left, right);
    }

    static void CopyRows(Frame source, int fromRow, int toRow, byte[] target, int targetRow)
    {
        if (toRow <= fromRow)
            return;
        Buffer.BlockCopy(source.Bgra, fromRow * source.Stride, target, targetRow * source.Stride, (toRow - fromRow) * source.Stride);
    }

    static Frame CropColumns(Frame frame, int left, int right)
    {
        int width = right - left, stride = width * 4;
        var pixels = new byte[stride * frame.Height];
        for (int y = 0; y < frame.Height; y++)
            Buffer.BlockCopy(frame.Bgra, y * frame.Stride + left * 4, pixels, y * stride, stride);
        return new Frame(width, frame.Height, pixels);
    }
}
