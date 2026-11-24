namespace SnapLain.Capture.Recording;

/// <summary>
/// Takes steady background noise (fans, hum, hiss, room tone) out of a voice, the way call apps do. The sound
/// is cut into overlapping 21 ms slices; for each frequency in a slice the noise level is learnt from the
/// quietest moments, and the frequency is turned down by how much of it is noise (a decision-directed Wiener
/// gain, which avoids the warbly "musical noise" of plain subtraction). Speech is louder than the learnt noise
/// in the frequencies it uses, so it comes through. Works on 16-bit interleaved audio; both channels get the
/// cleaned mono voice, as a microphone is mono anyway. Delays the sound by one slice.
/// </summary>
public sealed class NoiseReducer
{
    const int Size = 1024, Hop = Size / 2, Bins = Size / 2 + 1;
    const float Floor = 0.1f;        // never turn a frequency down by more than 20 dB, so the voice stays natural
    const float Smoothing = 0.98f;   // how much each slice's estimate leans on the last one's
    const float NoiseFall = 0.85f, NoiseRise = 1.004f; // the noise level drops quickly to a quieter moment and creeps up slowly

    readonly int _channels;
    readonly float[] _window = new float[Size];
    readonly float[] _input = new float[Size];   // the newest Size mono samples
    readonly float[] _output = new float[Size];  // overlap-add of processed slices
    readonly float[] _re = new float[Size], _im = new float[Size];
    readonly float[] _noise = new float[Bins], _power = new float[Bins], _lastClean = new float[Bins];
    int _filled; // mono samples received since the last slice
    long _slices;

    public NoiseReducer(int channels)
    {
        _channels = channels;
        // A square-root Hann window both before and after: overlapping by half, the two add back to exactly one.
        for (int i = 0; i < Size; i++)
            _window[i] = MathF.Sqrt(0.5f - 0.5f * MathF.Cos(2 * MathF.PI * i / Size));
    }

    /// <summary>Cleans <paramref name="count"/> interleaved samples and adds the cleaned ones that are ready to <paramref name="output"/>.</summary>
    public unsafe void Process(short* samples, int count, Queue<short> output)
    {
        for (int i = 0; i + _channels <= count; i += _channels)
        {
            int sum = 0;
            for (int c = 0; c < _channels; c++)
                sum += samples[i + c];
            Push(sum / (float)_channels, output);
        }
    }

    /// <summary>The same for silence (a device's "silent" buffer), keeping the timing.</summary>
    public void ProcessSilence(int count, Queue<short> output)
    {
        for (int i = 0; i + _channels <= count; i += _channels)
            Push(0, output);
    }

    void Push(float sample, Queue<short> output)
    {
        _input[Size - Hop + _filled] = sample;
        if (++_filled < Hop)
            return;
        _filled = 0;
        Slice();
        // The first half of the overlap-add is complete: send it on.
        for (int i = 0; i < Hop; i++)
        {
            short value = (short)Math.Clamp(MathF.Round(_output[i]), short.MinValue, short.MaxValue);
            for (int c = 0; c < _channels; c++)
                output.Enqueue(value);
        }
        Array.Copy(_output, Hop, _output, 0, Size - Hop);
        Array.Clear(_output, Size - Hop, Hop);
        Array.Copy(_input, Hop, _input, 0, Size - Hop);
    }

    void Slice()
    {
        for (int i = 0; i < Size; i++)
        {
            _re[i] = _input[i] * _window[i];
            _im[i] = 0;
        }
        Fft(_re, _im, inverse: false);

        bool first = _slices++ == 0;
        for (int k = 0; k < Bins; k++)
        {
            float power = _re[k] * _re[k] + _im[k] * _im[k];
            _power[k] = first ? power : 0.7f * _power[k] + 0.3f * power;
            // Learn the noise from the quietest moments: follow the level down quickly, up only slowly.
            if (first)
                _noise[k] = Math.Max(power, 1e-3f);
            else if (_power[k] < _noise[k])
                _noise[k] = NoiseFall * _noise[k] + (1 - NoiseFall) * _power[k];
            else
                _noise[k] *= NoiseRise;
            _noise[k] = Math.Max(_noise[k], 1e-3f);

            float posteriori = power / _noise[k];
            float priori = Smoothing * _lastClean[k] / _noise[k] + (1 - Smoothing) * Math.Max(posteriori - 1, 0);
            float gain = Math.Max(Floor, priori / (1 + priori));
            _lastClean[k] = gain * gain * power;

            _re[k] *= gain;
            _im[k] *= gain;
            if (k > 0 && k < Size / 2)
            {
                // The mirrored half of a real signal's spectrum gets the same gain.
                _re[Size - k] *= gain;
                _im[Size - k] *= gain;
            }
        }

        Fft(_re, _im, inverse: true);
        for (int i = 0; i < Size; i++)
            _output[i] += _re[i] * _window[i];
    }

    /// <summary>In-place radix-2 FFT; the inverse is scaled by 1/N.</summary>
    static void Fft(float[] re, float[] im, bool inverse)
    {
        int n = re.Length;
        for (int i = 1, j = 0; i < n; i++)
        {
            int bit = n >> 1;
            for (; (j & bit) != 0; bit >>= 1)
                j ^= bit;
            j ^= bit;
            if (i < j)
            {
                (re[i], re[j]) = (re[j], re[i]);
                (im[i], im[j]) = (im[j], im[i]);
            }
        }
        for (int length = 2; length <= n; length <<= 1)
        {
            double angle = 2 * Math.PI / length * (inverse ? 1 : -1);
            float wr = (float)Math.Cos(angle), wi = (float)Math.Sin(angle);
            for (int start = 0; start < n; start += length)
            {
                float cr = 1, ci = 0;
                for (int k = 0; k < length / 2; k++)
                {
                    int a = start + k, b = a + length / 2;
                    float tr = re[b] * cr - im[b] * ci, ti = re[b] * ci + im[b] * cr;
                    re[b] = re[a] - tr;
                    im[b] = im[a] - ti;
                    re[a] += tr;
                    im[a] += ti;
                    float next = cr * wr - ci * wi;
                    ci = cr * wi + ci * wr;
                    cr = next;
                }
            }
        }
        if (inverse)
            for (int i = 0; i < n; i++)
            {
                re[i] /= n;
                im[i] /= n;
            }
    }
}
