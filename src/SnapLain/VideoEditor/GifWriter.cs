using System.IO;
using System.Text;

namespace SnapLain.VideoEditor;

/// <summary>
/// Writes an animated GIF that loops forever. Each frame gets its own 255-colour palette (median cut), and only
/// the pixels that changed since the frame before are stored, the rest left transparent, which keeps screen
/// recordings small: most of the screen stays still. Frames that change nothing just lengthen the one before.
/// </summary>
public sealed class GifWriter : IDisposable
{
    const int Bits = 5, Bins = 1 << (Bits * 3); // colours are grouped 5 bits per channel to build the palette
    const int MaxColours = 255; // index 255 is kept for "unchanged" (transparent)
    const byte Transparent = 255;

    readonly Stream _stream;
    readonly int _width, _height;
    readonly uint[] _shown; // what the GIF shows so far, as 0x00RRGGBB
    bool _first = true;

    // The frame waiting to be written; it's held back so a following frame with no changes can add to its delay.
    byte[]? _pendingIndices;
    byte[]? _pendingPalette;
    int _pendingX, _pendingY, _pendingW, _pendingH, _pendingDelay;
    bool _pendingTransparent;

    // Palette building, reused from frame to frame.
    readonly int[] _count = new int[Bins];
    readonly long[] _sumR = new long[Bins], _sumG = new long[Bins], _sumB = new long[Bins];
    readonly int[] _lut = new int[Bins];

    public GifWriter(Stream stream, int width, int height)
    {
        _stream = stream;
        _width = width;
        _height = height;
        _shown = new uint[width * height];

        Write("GIF89a");
        WriteShort(width);
        WriteShort(height);
        _stream.WriteByte(0x70); // no global colour table; 8-bit colour resolution
        _stream.WriteByte(0);
        _stream.WriteByte(0);
        // NETSCAPE2.0 extension: loop forever.
        _stream.Write(new byte[] { 0x21, 0xFF, 0x0B });
        Write("NETSCAPE2.0");
        _stream.Write(new byte[] { 0x03, 0x01, 0x00, 0x00, 0x00 });
    }

    /// <summary>Adds a frame shown for <paramref name="delayCentiseconds"/>; <paramref name="pixels"/> are 0x00RRGGBB, top row first.</summary>
    public void AddFrame(uint[] pixels, int delayCentiseconds)
    {
        // The area that changed since what is shown now.
        int left = _width, top = _height, right = -1, bottom = -1;
        if (_first)
            (left, top, right, bottom) = (0, 0, _width - 1, _height - 1);
        else
        {
            for (int y = 0; y < _height; y++)
            {
                int row = y * _width;
                for (int x = 0; x < _width; x++)
                {
                    if ((pixels[row + x] & 0xFFFFFF) == _shown[row + x])
                        continue;
                    if (x < left) left = x;
                    if (x > right) right = x;
                    if (y < top) top = y;
                    bottom = y;
                }
            }
        }
        if (right < 0)
        {
            if (_pendingIndices is not null)
                _pendingDelay += delayCentiseconds; // nothing moved: the frame before just stays up longer
            return;
        }
        FlushPending();

        int w = right - left + 1, h = bottom - top + 1;
        bool transparent = !_first;
        BuildPalette(pixels, left, top, w, h, transparent, out var palette);

        var indices = new byte[w * h];
        for (int y = 0; y < h; y++)
        {
            int src = (top + y) * _width + left;
            for (int x = 0; x < w; x++, src++)
            {
                uint colour = pixels[src] & 0xFFFFFF;
                if (transparent && colour == _shown[src])
                {
                    indices[y * w + x] = Transparent;
                    continue;
                }
                int index = _lut[Bin(colour)];
                indices[y * w + x] = (byte)index;
                // Later frames compare against this: the same colour again means the pixel can stay as shown.
                _shown[src] = colour;
            }
        }
        _first = false;
        (_pendingIndices, _pendingPalette, _pendingX, _pendingY, _pendingW, _pendingH, _pendingDelay, _pendingTransparent) =
            (indices, palette, left, top, w, h, delayCentiseconds, transparent);
    }

    /// <summary>Writes the last frame and the end of the file.</summary>
    public void Finish()
    {
        FlushPending();
        _stream.WriteByte(0x3B);
        _stream.Flush();
    }

    public void Dispose() { }

    static int Bin(uint rgb) =>
        (int)((rgb >> (16 + 8 - Bits) & 0x1F) << (Bits * 2) | (rgb >> (8 + 8 - Bits) & 0x1F) << Bits | (rgb >> (8 - Bits) & 0x1F));

    /// <summary>
    /// Median cut: the changed pixels' colours (grouped into bins) are split into boxes until there are 255,
    /// each box becoming one palette entry, the average of its pixels. Fills <see cref="_lut"/> from bin to entry.
    /// </summary>
    void BuildPalette(uint[] pixels, int left, int top, int w, int h, bool skipUnchanged, out byte[] palette)
    {
        var used = new List<int>();
        for (int y = 0; y < h; y++)
        {
            int src = (top + y) * _width + left;
            for (int x = 0; x < w; x++, src++)
            {
                uint c = pixels[src] & 0xFFFFFF;
                if (skipUnchanged && c == _shown[src])
                    continue;
                int bin = Bin(c);
                if (_count[bin]++ == 0)
                    used.Add(bin);
                _sumR[bin] += c >> 16 & 0xFF;
                _sumG[bin] += c >> 8 & 0xFF;
                _sumB[bin] += c & 0xFF;
            }
        }

        var boxes = new List<Box> { MakeBox(used) };
        while (boxes.Count < MaxColours)
        {
            // Split the box with the most pixels spread over the widest range of a channel.
            int best = -1;
            long bestScore = 0;
            for (int i = 0; i < boxes.Count; i++)
                if (boxes[i].Bins.Count >= 2 && boxes[i].Score > bestScore)
                    (best, bestScore) = (i, boxes[i].Score);
            if (best < 0)
                break;
            var box = boxes[best];
            int shift = (2 - box.Channel) * Bits;
            box.Bins.Sort((a, b) => (a >> shift & 0x1F).CompareTo(b >> shift & 0x1F));
            // At the weighted median, but always leaving at least one bin on each side.
            long half = 0;
            int split = 1;
            for (int i = 0; i < box.Bins.Count - 1; i++)
            {
                half += _count[box.Bins[i]];
                split = i + 1;
                if (half * 2 >= box.Population)
                    break;
            }
            boxes[best] = MakeBox(box.Bins.GetRange(0, split));
            boxes.Add(MakeBox(box.Bins.GetRange(split, box.Bins.Count - split)));
        }

        palette = new byte[256 * 3];
        for (int i = 0; i < boxes.Count; i++)
        {
            long n = 0, r = 0, g = 0, b = 0;
            foreach (int bin in boxes[i].Bins)
            {
                n += _count[bin];
                r += _sumR[bin];
                g += _sumG[bin];
                b += _sumB[bin];
                _lut[bin] = i;
            }
            if (n > 0)
                (palette[i * 3], palette[i * 3 + 1], palette[i * 3 + 2]) = ((byte)(r / n), (byte)(g / n), (byte)(b / n));
        }
        foreach (int bin in used)
            _count[bin] = 0;
        foreach (int bin in used)
            _sumR[bin] = _sumG[bin] = _sumB[bin] = 0;
    }

    sealed record Box(List<int> Bins, long Population, int Channel, long Score);

    /// <summary>A box with its pixel count and widest channel worked out once.</summary>
    Box MakeBox(List<int> bins)
    {
        long population = 0;
        Span<int> min = stackalloc int[] { 31, 31, 31 }, max = stackalloc int[] { 0, 0, 0 };
        foreach (int bin in bins)
        {
            population += _count[bin];
            for (int channel = 0; channel < 3; channel++)
            {
                int v = bin >> (2 - channel) * Bits & 0x1F;
                if (v < min[channel]) min[channel] = v;
                if (v > max[channel]) max[channel] = v;
            }
        }
        int widest = 0;
        for (int channel = 1; channel < 3; channel++)
            if (max[channel] - min[channel] > max[widest] - min[widest])
                widest = channel;
        return new Box(bins, population, widest, population * (max[widest] - min[widest]));
    }

    void FlushPending()
    {
        if (_pendingIndices is null)
            return;
        // Graphic control: leave the frame in place for the next one to draw over; maybe a transparent index.
        _stream.Write(new byte[] { 0x21, 0xF9, 0x04, (byte)(0x04 | (_pendingTransparent ? 1 : 0)) });
        WriteShort(Math.Clamp(_pendingDelay, 2, 65535));
        _stream.WriteByte(_pendingTransparent ? Transparent : (byte)0);
        _stream.WriteByte(0);
        // Image descriptor with a 256-entry local colour table.
        _stream.WriteByte(0x2C);
        WriteShort(_pendingX);
        WriteShort(_pendingY);
        WriteShort(_pendingW);
        WriteShort(_pendingH);
        _stream.WriteByte(0x87);
        _stream.Write(_pendingPalette!);
        new LzwEncoder(_stream).Encode(_pendingIndices);
        _pendingIndices = null;
    }

    void Write(string ascii) => _stream.Write(Encoding.ASCII.GetBytes(ascii));

    void WriteShort(int value)
    {
        _stream.WriteByte((byte)value);
        _stream.WriteByte((byte)(value >> 8));
    }

    /// <summary>GIF's variable-length LZW, after the classic compress/GIFENCOD algorithm, for 8-bit pixels.</summary>
    sealed class LzwEncoder
    {
        const int MaxBits = 12, MaxMaxCode = 1 << MaxBits, HashSize = 5003, InitBits = 9;
        const int ClearCode = 256, EndCode = 257;

        readonly Stream _stream;
        readonly int[] _hashes = new int[HashSize], _codes = new int[HashSize];
        readonly byte[] _block = new byte[256];
        int _blockLength, _bits = InitBits, _maxCode = (1 << InitBits) - 1, _nextCode = ClearCode + 2;
        int _accumulator, _accumulated;
        bool _clearing;

        public LzwEncoder(Stream stream) => _stream = stream;

        public void Encode(byte[] pixels)
        {
            _stream.WriteByte(8); // minimum code size
            Array.Fill(_hashes, -1);
            Output(ClearCode);
            int prefix = pixels[0];
            for (int p = 1; p < pixels.Length; p++)
            {
                int c = pixels[p];
                int key = (c << MaxBits) + prefix;
                int i = (c << 4) ^ prefix; // 4 = the hash shift for a table of 5003
                if (_hashes[i] == key)
                {
                    prefix = _codes[i];
                    continue;
                }
                if (_hashes[i] >= 0)
                {
                    int step = i == 0 ? 1 : HashSize - i;
                    bool found = false;
                    do
                    {
                        if ((i -= step) < 0)
                            i += HashSize;
                        if (_hashes[i] == key)
                        {
                            prefix = _codes[i];
                            found = true;
                            break;
                        }
                    } while (_hashes[i] >= 0);
                    if (found)
                        continue;
                }
                Output(prefix);
                prefix = c;
                if (_nextCode < MaxMaxCode)
                {
                    _codes[i] = _nextCode++;
                    _hashes[i] = key;
                }
                else
                {
                    // The table is full: start a new one.
                    Array.Fill(_hashes, -1);
                    _nextCode = ClearCode + 2;
                    _clearing = true;
                    Output(ClearCode);
                }
            }
            Output(prefix);
            Output(EndCode);
            _stream.WriteByte(0); // end of the image data
        }

        void Output(int code)
        {
            _accumulator &= (1 << _accumulated) - 1;
            _accumulator |= code << _accumulated;
            _accumulated += _bits;
            while (_accumulated >= 8)
            {
                Add((byte)_accumulator);
                _accumulator >>= 8;
                _accumulated -= 8;
            }
            if (_nextCode > _maxCode || _clearing)
            {
                if (_clearing)
                {
                    _bits = InitBits;
                    _maxCode = (1 << _bits) - 1;
                    _clearing = false;
                }
                else
                {
                    _bits++;
                    _maxCode = _bits == MaxBits ? MaxMaxCode : (1 << _bits) - 1;
                }
            }
            if (code == EndCode)
            {
                while (_accumulated > 0)
                {
                    Add((byte)_accumulator);
                    _accumulator >>= 8;
                    _accumulated -= 8;
                }
                Flush();
            }
        }

        void Add(byte value)
        {
            _block[_blockLength++] = value;
            if (_blockLength == 255)
                Flush();
        }

        void Flush()
        {
            if (_blockLength == 0)
                return;
            _stream.WriteByte((byte)_blockLength);
            _stream.Write(_block, 0, _blockLength);
            _blockLength = 0;
        }
    }
}
