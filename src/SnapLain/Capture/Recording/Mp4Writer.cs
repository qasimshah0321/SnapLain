using System.Runtime.InteropServices;
using static SnapLain.Native.MediaFoundation;

namespace SnapLain.Capture.Recording;

/// <summary>
/// Encodes 32-bit BGR frames into an H.264 MP4 file with the Media Foundation Sink Writer, which converts
/// the frames to the encoder's YUV format itself; optionally with an AAC track from 16-bit stereo PCM.
/// Times are in 100-nanosecond units. Not thread-safe.
/// </summary>
public sealed unsafe class Mp4Writer : IDisposable
{
    const int AacBytesPerSecond = 24000; // 192 kbit/s, the highest rate Windows' AAC encoder offers

    readonly int _width, _height, _audioRate, _audioChannels;
    readonly double _quality;
    IntPtr _writer;
    uint _videoStream, _audioStream;
    bool _finished;

    /// <param name="width">Frame width in pixels; must be even, as is <paramref name="height"/>. Both 0 for a
    /// sound-only file (an .m4a: AAC in an MP4 container), which then needs <paramref name="audioRate"/>.</param>
    /// <param name="audioRate">Sample rate of the audio track (44100 or 48000), or 0 for none.</param>
    /// <param name="quality">Multiplies the bit rate (see <see cref="QualityFactor"/>); 1 is the standard rate.</param>
    public Mp4Writer(string path, int width, int height, int framesPerSecond, int audioRate = 0, int audioChannels = 2, double quality = 1)
    {
        if (width % 2 != 0 || height % 2 != 0)
            throw new ArgumentException("H.264 frame sizes must be even.");
        if ((width == 0) != (height == 0) || width == 0 && audioRate <= 0)
            throw new ArgumentException("A file needs a picture, or sound when it has none.");
        _width = width;
        _height = height;
        _quality = quality;
        _audioRate = audioRate;
        _audioChannels = audioChannels;
        Startup();
        try
        {
            // A GPU encoder is much lighter on the CPU; not every driver takes system-memory RGB input, so fall back.
            try
            {
                Open(path, framesPerSecond, hardware: true);
            }
            catch (COMException)
            {
                Release(ref _writer);
                Open(path, framesPerSecond, hardware: false);
            }
        }
        catch
        {
            Release(ref _writer);
            Shutdown();
            throw;
        }
    }

    public bool HasAudio => _audioRate > 0;

    /// <summary>False for a sound-only file.</summary>
    public bool HasVideo => _width > 0;

    /// <summary>Bit rate for screen content: about 0.1 bit per pixel per frame, so 1080p at 30 fps is ~6 Mbit/s.</summary>
    /// <remarks>Each extra frame at 60 fps differs little from the last, so 60 fps gets 1.5×, not 2×, the bits of 30.</remarks>
    public static uint BitRate(int width, int height, int framesPerSecond, double quality = 1)
    {
        double perSecond = width * (double)height * Math.Min(framesPerSecond, 30) / 10;
        if (framesPerSecond > 30)
            perSecond *= 1 + 0.5 * (framesPerSecond - 30) / 30.0;
        return (uint)Math.Clamp(perSecond * quality, 1_000_000, 60_000_000);
    }

    /// <summary>The bit-rate multiplier for a quality choice.</summary>
    public static double QualityFactor(VideoQuality quality) => quality switch
    {
        VideoQuality.Smaller => 0.6,
        VideoQuality.High => 2,
        _ => 1,
    };

    void Open(string path, int fps, bool hardware)
    {
        IntPtr attributes = CreateAttributes(2);
        try
        {
            SetUInt32(attributes, MF_READWRITE_ENABLE_HARDWARE_TRANSFORMS, hardware ? 1u : 0u);
            // The container is set explicitly so the file can be written under a temporary name.
            SetGuid(attributes, MF_TRANSCODE_CONTAINERTYPE, MFTranscodeContainerType_MPEG4);
            _writer = CreateSinkWriter(path, attributes);
        }
        finally
        {
            Release(ref attributes);
        }

        // RGB32 without MF_MT_DEFAULT_STRIDE means bottom-up rows, the layout of a GDI DIB section.
        if (HasVideo)
            _videoStream = AddStream(
            output => { SetVideoFormat(output, fps, MFVideoFormat_H264); SetUInt32(output, MF_MT_AVG_BITRATE, BitRate(_width, _height, fps, _quality)); },
            input => SetVideoFormat(input, fps, MFVideoFormat_RGB32));

        if (HasAudio)
            _audioStream = AddStream(
                output => { SetAudioFormat(output, MFAudioFormat_AAC); SetUInt32(output, MF_MT_AUDIO_AVG_BYTES_PER_SECOND, AacBytesPerSecond); },
                input =>
                {
                    SetAudioFormat(input, MFAudioFormat_PCM);
                    SetUInt32(input, MF_MT_AUDIO_BLOCK_ALIGNMENT, (uint)(_audioChannels * 2));
                    SetUInt32(input, MF_MT_AUDIO_AVG_BYTES_PER_SECOND, (uint)(_audioRate * _audioChannels * 2));
                });

        BeginWriting(_writer);
    }

    /// <summary>Adds a stream encoded as described by <paramref name="output"/>, fed as described by <paramref name="input"/>.</summary>
    uint AddStream(Action<IntPtr> output, Action<IntPtr> input)
    {
        IntPtr outputType = CreateMediaType(), inputType = IntPtr.Zero;
        try
        {
            output(outputType);
            uint stream = Native.MediaFoundation.AddStream(_writer, outputType);
            inputType = CreateMediaType();
            input(inputType);
            SetInputMediaType(_writer, stream, inputType);
            return stream;
        }
        finally
        {
            Release(ref inputType);
            Release(ref outputType);
        }
    }

    void SetVideoFormat(IntPtr mediaType, int fps, Guid subtype)
    {
        SetGuid(mediaType, MF_MT_MAJOR_TYPE, MFMediaType_Video);
        SetGuid(mediaType, MF_MT_SUBTYPE, subtype);
        SetUInt32(mediaType, MF_MT_INTERLACE_MODE, MFVideoInterlace_Progressive);
        SetPair(mediaType, MF_MT_FRAME_SIZE, (uint)_width, (uint)_height);
        SetPair(mediaType, MF_MT_FRAME_RATE, (uint)fps, 1);
        SetPair(mediaType, MF_MT_PIXEL_ASPECT_RATIO, 1, 1);
    }

    void SetAudioFormat(IntPtr mediaType, Guid subtype)
    {
        SetGuid(mediaType, MF_MT_MAJOR_TYPE, MFMediaType_Audio);
        SetGuid(mediaType, MF_MT_SUBTYPE, subtype);
        SetUInt32(mediaType, MF_MT_AUDIO_BITS_PER_SAMPLE, 16);
        SetUInt32(mediaType, MF_MT_AUDIO_SAMPLES_PER_SECOND, (uint)_audioRate);
        SetUInt32(mediaType, MF_MT_AUDIO_NUM_CHANNELS, (uint)_audioChannels);
    }

    /// <summary>Adds a frame of width × height 32-bit pixels, bottom row first.</summary>
    public void WriteFrame(IntPtr bottomUpPixels, long time, long duration)
    {
        if (!HasVideo)
            throw new InvalidOperationException("This file has no picture.");
        Write(_videoStream, (void*)bottomUpPixels, (uint)(_width * _height * 4), time, duration);
    }

    /// <summary>Adds <paramref name="count"/> interleaved 16-bit samples of audio.</summary>
    public void WriteAudio(short[] samples, int count, long time, long duration)
    {
        fixed (short* data = samples)
            Write(_audioStream, data, (uint)(count * 2), time, duration);
    }

    void Write(uint stream, void* source, uint length, long time, long duration)
    {
        IntPtr buffer = CreateMemoryBuffer(length), sample = IntPtr.Zero;
        try
        {
            byte* data = Lock(buffer);
            Buffer.MemoryCopy(source, data, length, length);
            Unlock(buffer);
            SetCurrentLength(buffer, length);

            sample = CreateSample();
            AddBuffer(sample, buffer);
            SetSampleTime(sample, time);
            SetSampleDuration(sample, duration);
            WriteSample(_writer, stream, sample); // blocks while the encoder catches up
        }
        finally
        {
            Release(ref sample);
            Release(ref buffer);
        }
    }

    /// <summary>Flushes the encoders and completes the file. Without this the MP4 has no index and won't play.</summary>
    public void Finish()
    {
        if (_finished)
            return;
        _finished = true;
        FinalizeWriting(_writer);
    }

    public void Dispose()
    {
        if (_writer == IntPtr.Zero)
            return;
        Release(ref _writer);
        Shutdown();
    }
}
