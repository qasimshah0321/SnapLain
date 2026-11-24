using System.Runtime.InteropServices;
using static SnapLain.Native.CoreAudio;

namespace SnapLain.Capture.Recording;

/// <summary>
/// Captures the microphone and/or what the speakers play (WASAPI loopback) as 48 kHz 16-bit stereo, and mixes
/// them into one track. Audio is produced against the recording clock rather than the devices', so it stays in
/// step with the video: silence where a device delivered nothing (loopback sends no data while nothing plays),
/// and anything a device delivers too much is dropped. Used from the recorder thread only.
/// </summary>
public sealed class AudioMixer : IDisposable
{
    public const int SampleRate = 48000, Channels = 2;
    // Devices deliver audio a little after it happens; mixing this far behind the clock leaves them time to.
    const int DelayFrames = SampleRate / 10;
    const int MaxBacklogFrames = SampleRate / 4 + DelayFrames; // more than this queued means the source has drifted; trim it

    readonly List<Source> _sources = new();
    readonly Source? _microphone, _systemSound;
    readonly short[] _mix = new short[SampleRate * Channels]; // up to a second per write
    long _framesWritten;

    /// <param name="problems">Why a requested source couldn't be opened, for telling the user.</param>
    /// <param name="microphoneId">The microphone to use; null (or one that's been unplugged) for the Windows default.</param>
    /// <param name="reduceNoise">Takes steady background noise out of the microphone (<see cref="NoiseReducer"/>).</param>
    public AudioMixer(bool microphone, bool systemSound, List<string> problems, string? microphoneId = null, bool reduceNoise = false)
    {
        if (microphone)
            _microphone = TryOpen(DataFlow.Capture, Role.Communications, 0, "microphone", problems, microphoneId);
        if (_microphone is not null && reduceNoise)
            _microphone.Cleaner = new NoiseReducer(Channels);
        if (systemSound)
            _systemSound = TryOpen(DataFlow.Render, Role.Console, AUDCLNT_STREAMFLAGS_LOOPBACK, "system sound", problems);
    }

    public bool HasSources => _sources.Count > 0;

    /// <summary>
    /// Peak level (0–1) of each source since the last call, or null for a source not open. Feeds level meters,
    /// e.g. a preview with <see cref="Discard"/> called on a timer.
    /// </summary>
    public (float? Microphone, float? SystemSound) TakeLevels() => (_microphone?.TakePeak(), _systemSound?.TakePeak());

    Source? TryOpen(DataFlow flow, Role role, uint flags, string name, List<string> problems, string? deviceId = null)
    {
        try
        {
            var source = Source.Open(flow, role, flags, deviceId);
            if (source is null)
                problems.Add($"no {name} device found");
            else
                _sources.Add(source);
            return source;
        }
        catch (COMException ex) when (ex.HResult == unchecked((int)0x80070005))
        {
            problems.Add($"{name}: access denied (Windows Settings › Privacy & security › Microphone › let desktop apps access it)");
        }
        catch (COMException ex)
        {
            problems.Add($"{name}: {ex.Message}");
        }
        return null;
    }

    public void Start()
    {
        foreach (var source in _sources)
            source.Start();
    }

    /// <summary>While paused: empty the devices so the paused time isn't recorded.</summary>
    public void Discard()
    {
        foreach (var source in _sources)
        {
            source.Read();
            source.Clear();
        }
    }

    /// <summary>
    /// Mixes the audio due by <paramref name="recordedTicks"/> of recording time (less a short delay, unless
    /// <paramref name="final"/>) and passes it to <paramref name="write"/> with its time and duration (100 ns units).
    /// </summary>
    public void Pump(long recordedTicks, bool final, Action<short[], int, long, long> write)
    {
        foreach (var source in _sources)
            source.Read();
        long due = recordedTicks * SampleRate / TimeSpan.TicksPerSecond - (final ? 0 : DelayFrames);
        while (due > _framesWritten)
            MixAndWrite((int)Math.Min(due - _framesWritten, _mix.Length / Channels), write);
    }

    void MixAndWrite(int frames, Action<short[], int, long, long> write)
    {
        Array.Clear(_mix, 0, frames * Channels);
        foreach (var source in _sources)
            source.MixInto(_mix, frames);
        foreach (var source in _sources)
            source.Trim(MaxBacklogFrames);

        long time = _framesWritten * TimeSpan.TicksPerSecond / SampleRate;
        _framesWritten += frames;
        long end = _framesWritten * TimeSpan.TicksPerSecond / SampleRate;
        write(_mix, frames * Channels, time, end - time);
    }

    public void Dispose()
    {
        foreach (var source in _sources)
            source.Dispose();
        _sources.Clear();
    }

    /// <summary>One capture device and the samples it has delivered but that haven't been mixed yet.</summary>
    sealed class Source : IDisposable
    {
        IntPtr _client, _capture;
        readonly Queue<short> _pending = new();
        bool _starved; // set when the mix wanted more than this source had
        int _peak;

        Source(IntPtr client, IntPtr capture) => (_client, _capture) = (client, capture);

        public static Source? Open(DataFlow flow, Role role, uint flags, string? deviceId)
        {
            IntPtr client = deviceId is null ? IntPtr.Zero : ActivateClient(deviceId);
            if (client == IntPtr.Zero)
                client = ActivateDefaultClient(flow, role);
            if (client == IntPtr.Zero)
                return null;
            try
            {
                // Windows converts from the device's own rate and channel layout to ours.
                Initialize(client, flags | AUDCLNT_STREAMFLAGS_AUTOCONVERTPCM | AUDCLNT_STREAMFLAGS_SRC_DEFAULT_QUALITY,
                    TimeSpan.TicksPerSecond, Pcm16(SampleRate, Channels));
                return new Source(client, GetCaptureClient(client));
            }
            catch
            {
                Native.MediaFoundation.Release(ref client);
                throw;
            }
        }

        public void Start() => Native.CoreAudio.Start(_client);

        /// <summary>Cleans what this source delivers before it's mixed; null to take it as it comes.</summary>
        public NoiseReducer? Cleaner { get; set; }

        public unsafe void Read()
        {
            while (true)
            {
                var (data, frames, flags) = GetBuffer(_capture);
                if (frames == 0)
                    return;
                int samples = frames * Channels;
                if (_starved)
                {
                    // The mix ran out of this source (loopback while nothing played): new audio is from now,
                    // so it goes the mixing delay behind, like everything else.
                    for (int i = 0; i < DelayFrames * Channels; i++)
                        _pending.Enqueue(0);
                    _starved = false;
                }
                if ((flags & AUDCLNT_BUFFERFLAGS_SILENT) != 0)
                {
                    if (Cleaner is not null)
                        Cleaner.ProcessSilence(samples, _pending);
                    else
                        for (int i = 0; i < samples; i++)
                            _pending.Enqueue(0);
                }
                else
                {
                    short* pcm = (short*)data;
                    for (int i = 0; i < samples; i++)
                        _peak = Math.Max(_peak, Math.Abs((int)pcm[i]));
                    if (Cleaner is not null)
                        Cleaner.Process(pcm, samples, _pending);
                    else
                        for (int i = 0; i < samples; i++)
                            _pending.Enqueue(pcm[i]);
                }
                ReleaseBuffer(_capture, frames);
            }
        }

        /// <summary>Adds up to <paramref name="frames"/> frames of this source; whatever it lacks stays silent.</summary>
        public void MixInto(short[] mix, int frames)
        {
            int samples = Math.Min(frames * Channels, _pending.Count);
            if (samples < frames * Channels)
                _starved = true;
            for (int i = 0; i < samples; i++)
                mix[i] = (short)Math.Clamp(mix[i] + _pending.Dequeue(), short.MinValue, short.MaxValue);
        }

        public void Trim(int maxFrames)
        {
            while (_pending.Count > maxFrames * Channels)
                _pending.Dequeue();
        }

        public float TakePeak()
        {
            float peak = _peak / 32768f;
            _peak = 0;
            return peak;
        }

        public void Clear()
        {
            _pending.Clear();
            _starved = true;
        }

        public void Dispose()
        {
            if (_client != IntPtr.Zero)
                Native.CoreAudio.Stop(_client);
            Native.MediaFoundation.Release(ref _capture);
            Native.MediaFoundation.Release(ref _client);
        }
    }
}
