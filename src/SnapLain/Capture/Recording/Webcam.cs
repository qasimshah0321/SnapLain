using System.Runtime.InteropServices;
using SnapLain.Native;
using static SnapLain.Native.MediaFoundation;

namespace SnapLain.Capture.Recording;

/// <summary>A camera Windows knows about; <see cref="Id"/> (its device path) stays the same between runs.</summary>
public sealed record CameraDevice(string Name, string Id);

/// <summary>Why a camera couldn't be used, worded for the user.</summary>
public sealed class WebcamException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// Reads a camera through the Media Foundation Source Reader on its own thread, keeping only the newest
/// frame (top-down BGRA, opaque). Readers take it with <see cref="TryGetFrame"/> at their own pace, so a
/// camera slower than the recording (dim light) never holds the recording up.
/// </summary>
public sealed class Webcam : ICameraFrames, IDisposable
{
    // Big enough for a sharp bubble, small enough to scale quickly; cameras offering it usually manage 30 fps.
    const int PreferredWidth = 1280, PreferredHeight = 720, MinimumRate = 24;

    readonly string? _id;
    readonly object _gate = new();
    readonly TaskCompletionSource _started = new(TaskCreationOptions.RunContinuationsAsynchronously);
    byte[] _latest = Array.Empty<byte>();
    int _width, _height;
    long _version;
    volatile bool _stopping;
    Thread? _thread;

    /// <param name="id">A <see cref="CameraDevice.Id"/>; null or unknown picks the first camera.</param>
    public Webcam(string? id) => _id = id;

    /// <summary>Completes with the first frame; faults with a <see cref="WebcamException"/> if the camera won't start.</summary>
    public Task Started => _started.Task;

    /// <summary>Set if the camera stopped after starting, for example when it was unplugged.</summary>
    public string? Failure { get; private set; }

    public string? Name { get; private set; }

    public static IReadOnlyList<CameraDevice> List()
    {
        var cameras = new List<CameraDevice>();
        try
        {
            Startup();
            try
            {
                foreach (var activate in EnumerateCameras())
                {
                    var a = activate;
                    try
                    {
                        string? id = GetString(a, MF_DEVSOURCE_ATTRIBUTE_SOURCE_TYPE_VIDCAP_SYMBOLIC_LINK);
                        if (id is not null)
                            cameras.Add(new CameraDevice(GetString(a, MF_DEVSOURCE_ATTRIBUTE_FRIENDLY_NAME) ?? "Camera", id));
                    }
                    finally
                    {
                        Release(ref a);
                    }
                }
            }
            finally
            {
                Shutdown();
            }
        }
        catch (COMException)
        {
            // No Media Foundation (Windows N without the Media Feature Pack): no cameras to offer.
        }
        return cameras;
    }

    public void Start()
    {
        _thread = new Thread(Run) { IsBackground = true, Name = "SnapLain camera" };
        _thread.SetApartmentState(ApartmentState.MTA);
        _thread.Start();
    }

    /// <summary>
    /// Copies the newest frame into <paramref name="buffer"/> (resized as needed) if it is newer than
    /// <paramref name="version"/>, which is then updated. False if there's no newer frame.
    /// </summary>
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
        // ReadSample returns within a frame; don't hang the UI if a driver misbehaves.
        _thread?.Join(TimeSpan.FromSeconds(2));
    }

    unsafe void Run()
    {
        IntPtr[] activates = Array.Empty<IntPtr>();
        IntPtr source = IntPtr.Zero, reader = IntPtr.Zero, attributes = IntPtr.Zero;
        bool started = false;
        try
        {
            Startup();
            try
            {
                activates = EnumerateCameras();
                if (activates.Length == 0)
                    throw new WebcamException("No camera was found.");
                IntPtr chosen = activates.FirstOrDefault(a => _id is not null && GetString(a, MF_DEVSOURCE_ATTRIBUTE_SOURCE_TYPE_VIDCAP_SYMBOLIC_LINK) == _id);
                if (chosen == IntPtr.Zero)
                    chosen = activates[0];
                Name = GetString(chosen, MF_DEVSOURCE_ATTRIBUTE_FRIENDLY_NAME);

                source = ActivateMediaSource(chosen);
                attributes = CreateAttributes(1);
                SetUInt32(attributes, MF_SOURCE_READER_ENABLE_ADVANCED_VIDEO_PROCESSING, 1); // any camera format to RGB32
                reader = CreateSourceReader(source, attributes);
                SetStreamSelection(reader, MF_SOURCE_READER_ALL_STREAMS, false);
                SetStreamSelection(reader, MF_SOURCE_READER_FIRST_VIDEO_STREAM, true);
                var (width, height) = ChooseFormat(reader);
                int stride = OutputStride(reader, width);

                while (!_stopping)
                {
                    var (_, flags, _, sample) = ReadSample(reader, MF_SOURCE_READER_FIRST_VIDEO_STREAM);
                    if ((flags & (MF_SOURCE_READERF_ERROR | MF_SOURCE_READERF_ENDOFSTREAM)) != 0)
                        throw new WebcamException("The camera stopped.");
                    if (sample == IntPtr.Zero)
                        continue; // a gap in the stream
                    try
                    {
                        Keep(sample, width, height, stride);
                    }
                    finally
                    {
                        Release(ref sample);
                    }
                    if (!started)
                    {
                        started = true;
                        _started.TrySetResult();
                    }
                }
            }
            finally
            {
                Release(ref reader);
                Release(ref attributes);
                if (source != IntPtr.Zero)
                    ShutdownMediaSource(source);
                Release(ref source);
                foreach (var activate in activates)
                {
                    var a = activate;
                    ShutdownActivate(a);
                    Release(ref a);
                }
                Shutdown();
            }
        }
        catch (Exception ex) // on this thread anything uncaught would end the app; report it instead
        {
            var problem = ex as WebcamException ?? new WebcamException(Describe(ex), ex);
            if (started)
                Failure = problem.Message;
            else
                _started.TrySetException(problem);
        }
    }

    /// <summary>
    /// Picks the camera format closest to 1280 × 720 that keeps up at least 24 fps (or the fastest), then
    /// asks for it as RGB32 at that size. Returns the frame size.
    /// </summary>
    static (int Width, int Height) ChooseFormat(IntPtr reader)
    {
        IntPtr best = IntPtr.Zero;
        double bestScore = double.MaxValue;
        for (uint i = 0; ; i++)
        {
            IntPtr type = GetNativeMediaType(reader, MF_SOURCE_READER_FIRST_VIDEO_STREAM, i);
            if (type == IntPtr.Zero)
                break;
            ulong size = GetUInt64(type, MF_MT_FRAME_SIZE) ?? 0, rate = GetUInt64(type, MF_MT_FRAME_RATE) ?? 0;
            int w = (int)(size >> 32), h = (int)(uint)size;
            double fps = (uint)rate == 0 ? 0 : (double)(rate >> 32) / (uint)rate;
            double score = Math.Abs(w - PreferredWidth) + Math.Abs(h - PreferredHeight) + (fps < MinimumRate ? 5000 - fps : 0);
            if (w > 0 && h > 0 && score < bestScore)
            {
                Release(ref best);
                best = type;
                bestScore = score;
            }
            else
                Release(ref type);
        }
        try
        {
            if (best != IntPtr.Zero)
                SetCurrentMediaType(reader, MF_SOURCE_READER_FIRST_VIDEO_STREAM, best);
            ulong size = best == IntPtr.Zero ? 0 : GetUInt64(best, MF_MT_FRAME_SIZE) ?? 0;

            IntPtr rgb = CreateMediaType();
            try
            {
                SetGuid(rgb, MF_MT_MAJOR_TYPE, MFMediaType_Video);
                SetGuid(rgb, MF_MT_SUBTYPE, MFVideoFormat_RGB32);
                if (size != 0)
                    SetUInt64(rgb, MF_MT_FRAME_SIZE, size);
                SetCurrentMediaType(reader, MF_SOURCE_READER_FIRST_VIDEO_STREAM, rgb);
            }
            finally
            {
                Release(ref rgb);
            }

            IntPtr current = GetCurrentMediaType(reader, MF_SOURCE_READER_FIRST_VIDEO_STREAM);
            try
            {
                ulong actual = GetUInt64(current, MF_MT_FRAME_SIZE) ?? throw new WebcamException("The camera didn't report its picture size.");
                return ((int)(actual >> 32), (int)(uint)actual);
            }
            finally
            {
                Release(ref current);
            }
        }
        finally
        {
            Release(ref best);
        }
    }

    /// <summary>Bytes from one row to the next; negative for bottom-up rows. RGB32 from the reader is top-down unless it says otherwise.</summary>
    static int OutputStride(IntPtr reader, int width)
    {
        IntPtr current = GetCurrentMediaType(reader, MF_SOURCE_READER_FIRST_VIDEO_STREAM);
        try
        {
            return GetUInt32(current, MF_MT_DEFAULT_STRIDE) is uint stride ? (int)stride : width * 4;
        }
        finally
        {
            Release(ref current);
        }
    }

    unsafe void Keep(IntPtr sample, int width, int height, int stride)
    {
        IntPtr buffer = ConvertToContiguousBuffer(sample);
        try
        {
            byte* data = Lock(buffer, out uint length);
            try
            {
                int row = width * 4;
                if (length < (long)Math.Abs(stride) * (height - 1) + row)
                    return; // a short buffer: skip the frame rather than read past it
                lock (_gate)
                {
                    if (_latest.Length != row * height)
                        _latest = new byte[row * height];
                    fixed (byte* target = _latest)
                    {
                        byte* first = stride >= 0 ? data : data + (long)-stride * (height - 1);
                        for (int y = 0; y < height; y++)
                        {
                            uint* from = (uint*)(first + (long)stride * y);
                            uint* to = (uint*)(target + (long)row * y);
                            for (int x = 0; x < width; x++)
                                to[x] = from[x] | 0xFF000000; // RGB32's fourth byte is padding, not alpha
                        }
                    }
                    _width = width;
                    _height = height;
                    _version++;
                }
            }
            finally
            {
                Unlock(buffer);
            }
        }
        finally
        {
            Release(ref buffer);
        }
    }

    static string Describe(Exception ex) => ex.HResult switch
    {
        unchecked((int)0x80070005) => // E_ACCESSDENIED
            "Windows is blocking the camera. Turn on Settings › Privacy & security › Camera › Let desktop apps access your camera.",
        unchecked((int)0xC00D3E85) or unchecked((int)0xC00D3E86) or unchecked((int)0xC00D3704) or unchecked((int)0x800705AA) =>
            "The camera is in use by another app. Close it (Teams, Zoom or Camera) and try again.",
        unchecked((int)0x80070490) or unchecked((int)0xC00D36FA) =>
            "The camera was disconnected.",
        _ => $"The camera couldn't start ({ex.Message.TrimEnd('.')}).",
    };
}
