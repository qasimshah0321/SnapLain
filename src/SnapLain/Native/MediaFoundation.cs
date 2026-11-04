using System.Runtime.InteropServices;

namespace SnapLain.Native;

/// <summary>
/// The Media Foundation calls SnapLain needs to write H.264 MP4 files with the Sink Writer, and read them back
/// with the Source Reader to edit them. COM methods are
/// called through their vtable slots, numbered as declared in mfobjects.h and mfreadwrite.h, so only the
/// handful in use need declaring rather than every interface in full.
/// </summary>
internal static unsafe class MediaFoundation
{
    const uint MF_VERSION = 0x00020070, MFSTARTUP_FULL = 0;

    public static readonly Guid MF_MT_MAJOR_TYPE = new("48eba18e-f8c9-4687-bf11-0a74c9f96a8f");
    public static readonly Guid MF_MT_SUBTYPE = new("f7e34c9a-42e8-4714-b74b-cb29d72c35e5");
    public static readonly Guid MF_MT_AVG_BITRATE = new("20332624-fb0d-4d9e-bd0d-cbf6786c102e");
    public static readonly Guid MF_MT_INTERLACE_MODE = new("e2724bb8-e676-4806-b4b2-a8d6efb44ccd");
    public static readonly Guid MF_MT_FRAME_SIZE = new("1652c33d-d6b2-4012-b834-72030849a37d");
    public static readonly Guid MF_MT_FRAME_RATE = new("c459a2e8-3d2c-4e44-b132-fee5156c7bb0");
    public static readonly Guid MF_MT_PIXEL_ASPECT_RATIO = new("c6376a1e-8d0a-4027-be45-6d9a0ad39bb6");
    public static readonly Guid MFMediaType_Video = new("73646976-0000-0010-8000-00aa00389b71");
    public static readonly Guid MFVideoFormat_H264 = new("34363248-0000-0010-8000-00aa00389b71");
    public static readonly Guid MFVideoFormat_RGB32 = new("00000016-0000-0010-8000-00aa00389b71");
    public static readonly Guid MF_READWRITE_ENABLE_HARDWARE_TRANSFORMS = new("a634a91c-822b-41b9-a494-4de4643612b0");
    public static readonly Guid MF_TRANSCODE_CONTAINERTYPE = new("150ff23f-4abc-478b-ac4f-e1916fba1cca");
    public static readonly Guid MFTranscodeContainerType_MPEG4 = new("dc6cd05d-b9d0-40ef-bd35-fa622c1ab28a");
    public const uint MFVideoInterlace_Progressive = 2;

    public static readonly Guid MFMediaType_Audio = new("73647561-0000-0010-8000-00aa00389b71");
    public static readonly Guid MFAudioFormat_AAC = new("00001610-0000-0010-8000-00aa00389b71");
    public static readonly Guid MFAudioFormat_PCM = new("00000001-0000-0010-8000-00aa00389b71");
    public static readonly Guid MF_MT_AUDIO_NUM_CHANNELS = new("37e48bf5-645e-4c5b-89de-ada9e29b696a");
    public static readonly Guid MF_MT_AUDIO_SAMPLES_PER_SECOND = new("5faeeae7-0290-4c31-9e8a-c534f68d9dba");
    public static readonly Guid MF_MT_AUDIO_AVG_BYTES_PER_SECOND = new("1aab75c8-cfef-451c-ab95-ac034b8e1731");
    public static readonly Guid MF_MT_AUDIO_BLOCK_ALIGNMENT = new("322de230-9eeb-43bd-ab7a-ff412251541d");
    public static readonly Guid MF_MT_AUDIO_BITS_PER_SAMPLE = new("f2deb57f-40fa-4764-aa33-ed4f2d1ff669");

    public static readonly Guid MF_MT_DEFAULT_STRIDE = new("644b4e48-1e02-4516-b0eb-c01ca9d49ac6");
    public static readonly Guid MF_PD_DURATION = new("6c990d33-bb8e-477a-8598-0d5d96fcd88a");
    public static readonly Guid MF_SOURCE_READER_ENABLE_ADVANCED_VIDEO_PROCESSING = new("0f81da2c-b537-4672-a8b2-a681b17307a3");
    public const uint MF_SOURCE_READER_FIRST_VIDEO_STREAM = 0xFFFFFFFC, MF_SOURCE_READER_FIRST_AUDIO_STREAM = 0xFFFFFFFD;
    public const uint MF_SOURCE_READER_ANY_STREAM = 0xFFFFFFFE, MF_SOURCE_READER_ALL_STREAMS = 0xFFFFFFFE;
    public const uint MF_SOURCE_READER_MEDIASOURCE = 0xFFFFFFFF;
    public const uint MF_SOURCE_READERF_ERROR = 0x1, MF_SOURCE_READERF_ENDOFSTREAM = 0x2;
    const int MF_E_ATTRIBUTENOTFOUND = unchecked((int)0xC00D36E6);
    const int MF_E_NO_MORE_TYPES = unchecked((int)0xC00D36B9);

    // Cameras (mfidl.h).
    public static readonly Guid MF_DEVSOURCE_ATTRIBUTE_SOURCE_TYPE = new("c60ac5fe-252a-478f-a0ef-bc8fa5f7cad3");
    public static readonly Guid MF_DEVSOURCE_ATTRIBUTE_SOURCE_TYPE_VIDCAP_GUID = new("8ac3587a-4ae7-42d8-99e0-0a6013eef90f");
    public static readonly Guid MF_DEVSOURCE_ATTRIBUTE_FRIENDLY_NAME = new("60d0e559-52f8-4fa2-bbce-acdb34a8ec01");
    public static readonly Guid MF_DEVSOURCE_ATTRIBUTE_SOURCE_TYPE_VIDCAP_SYMBOLIC_LINK = new("58f0aad8-22bf-4f8a-bb3d-d2c4978c6e2f");
    static readonly Guid IID_IMFMediaSource = new("279a808d-aec7-40c8-9c6b-a6b492c78a66");

    [DllImport("mfplat.dll")] static extern int MFStartup(uint version, uint flags);
    [DllImport("mfplat.dll")] static extern int MFShutdown();
    [DllImport("mfplat.dll")] static extern int MFCreateAttributes(out IntPtr attributes, uint initialSize);
    [DllImport("mfplat.dll")] static extern int MFCreateMediaType(out IntPtr mediaType);
    [DllImport("mfplat.dll")] static extern int MFCreateSample(out IntPtr sample);
    [DllImport("mfplat.dll")] static extern int MFCreateMemoryBuffer(uint maxLength, out IntPtr buffer);

    [DllImport("mfreadwrite.dll", CharSet = CharSet.Unicode)]
    static extern int MFCreateSinkWriterFromURL(string url, IntPtr byteStream, IntPtr attributes, out IntPtr sinkWriter);

    [DllImport("mfreadwrite.dll", CharSet = CharSet.Unicode)]
    static extern int MFCreateSourceReaderFromURL(string url, IntPtr attributes, out IntPtr sourceReader);

    [DllImport("mf.dll")] static extern int MFEnumDeviceSources(IntPtr attributes, out IntPtr activates, out uint count);

    [DllImport("mfreadwrite.dll")]
    static extern int MFCreateSourceReaderFromMediaSource(IntPtr mediaSource, IntPtr attributes, out IntPtr sourceReader);

    public static void Startup() => Check(MFStartup(MF_VERSION, MFSTARTUP_FULL));
    public static void Shutdown() => MFShutdown();

    public static IntPtr CreateAttributes(uint size) { Check(MFCreateAttributes(out var a, size)); return a; }
    public static IntPtr CreateMediaType() { Check(MFCreateMediaType(out var t)); return t; }
    public static IntPtr CreateSample() { Check(MFCreateSample(out var s)); return s; }
    public static IntPtr CreateMemoryBuffer(uint length) { Check(MFCreateMemoryBuffer(length, out var b)); return b; }

    public static IntPtr CreateSinkWriter(string path, IntPtr attributes)
    {
        Check(MFCreateSinkWriterFromURL(path, IntPtr.Zero, attributes, out var writer));
        return writer;
    }

    public static IntPtr CreateSourceReader(string path, IntPtr attributes)
    {
        Check(MFCreateSourceReaderFromURL(path, attributes, out var reader));
        return reader;
    }

    /// <summary>The cameras' IMFActivate objects (each a reference to release); empty if there are none.</summary>
    public static IntPtr[] EnumerateCameras()
    {
        IntPtr attributes = CreateAttributes(1);
        try
        {
            SetGuid(attributes, MF_DEVSOURCE_ATTRIBUTE_SOURCE_TYPE, MF_DEVSOURCE_ATTRIBUTE_SOURCE_TYPE_VIDCAP_GUID);
            Check(MFEnumDeviceSources(attributes, out var array, out uint count));
            var activates = new IntPtr[count];
            if (array != IntPtr.Zero)
            {
                Marshal.Copy(array, activates, 0, (int)count);
                Marshal.FreeCoTaskMem(array);
            }
            return activates;
        }
        finally
        {
            Release(ref attributes);
        }
    }

    /// <summary>IMFActivate::ActivateObject for the camera's IMFMediaSource (a reference to release).</summary>
    public static IntPtr ActivateMediaSource(IntPtr activate)
    {
        IntPtr source;
        Guid iid = IID_IMFMediaSource;
        Check(((delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int>)Slot(activate, 33))(activate, &iid, &source));
        return source;
    }

    /// <summary>IMFActivate::ShutdownObject: lets go of the device the activation opened.</summary>
    public static void ShutdownActivate(IntPtr activate) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, int>)Slot(activate, 34))(activate);

    /// <summary>IMFMediaSource::Shutdown (after IUnknown, four IMFMediaEventGenerator and five IMFMediaSource methods).</summary>
    public static void ShutdownMediaSource(IntPtr source) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, int>)Slot(source, 12))(source);

    public static IntPtr CreateSourceReader(IntPtr mediaSource, IntPtr attributes)
    {
        Check(MFCreateSourceReaderFromMediaSource(mediaSource, attributes, out var reader));
        return reader;
    }

    public static void Release(ref IntPtr unknown)
    {
        if (unknown != IntPtr.Zero)
            Marshal.Release(unknown);
        unknown = IntPtr.Zero;
    }

    // ---- IMFAttributes (also the base of IMFMediaType and IMFSample) ----

    public static void SetUInt32(IntPtr attributes, Guid key, uint value) =>
        Check(((delegate* unmanaged[Stdcall]<IntPtr, Guid*, uint, int>)Slot(attributes, 21))(attributes, &key, value));

    public static void SetUInt64(IntPtr attributes, Guid key, ulong value) =>
        Check(((delegate* unmanaged[Stdcall]<IntPtr, Guid*, ulong, int>)Slot(attributes, 22))(attributes, &key, value));

    public static void SetGuid(IntPtr attributes, Guid key, Guid value) =>
        Check(((delegate* unmanaged[Stdcall]<IntPtr, Guid*, Guid*, int>)Slot(attributes, 24))(attributes, &key, &value));

    /// <summary>The value, or null if the attribute isn't set.</summary>
    public static uint? GetUInt32(IntPtr attributes, Guid key)
    {
        uint value;
        int hr = ((delegate* unmanaged[Stdcall]<IntPtr, Guid*, uint*, int>)Slot(attributes, 7))(attributes, &key, &value);
        return hr == MF_E_ATTRIBUTENOTFOUND ? null : Checked(hr, value);
    }

    public static ulong? GetUInt64(IntPtr attributes, Guid key)
    {
        ulong value;
        int hr = ((delegate* unmanaged[Stdcall]<IntPtr, Guid*, ulong*, int>)Slot(attributes, 8))(attributes, &key, &value);
        return hr == MF_E_ATTRIBUTENOTFOUND ? null : Checked(hr, value);
    }

    public static Guid? GetGuid(IntPtr attributes, Guid key)
    {
        Guid value;
        int hr = ((delegate* unmanaged[Stdcall]<IntPtr, Guid*, Guid*, int>)Slot(attributes, 10))(attributes, &key, &value);
        return hr == MF_E_ATTRIBUTENOTFOUND ? null : Checked(hr, value);
    }

    /// <summary>A string attribute (IMFAttributes::GetAllocatedString), or null if it isn't set.</summary>
    public static string? GetString(IntPtr attributes, Guid key)
    {
        char* text;
        uint length;
        int hr = ((delegate* unmanaged[Stdcall]<IntPtr, Guid*, char**, uint*, int>)Slot(attributes, 13))(attributes, &key, &text, &length);
        if (hr == MF_E_ATTRIBUTENOTFOUND)
            return null;
        Check(hr);
        try
        {
            return new string(text, 0, (int)length);
        }
        finally
        {
            Marshal.FreeCoTaskMem((IntPtr)text);
        }
    }

    /// <summary>Two 32-bit values packed the way MFSetAttributeSize / MFSetAttributeRatio do.</summary>
    public static void SetPair(IntPtr attributes, Guid key, uint high, uint low) =>
        SetUInt64(attributes, key, ((ulong)high << 32) | low);

    // ---- IMFSample ----

    public static void SetSampleTime(IntPtr sample, long time) =>
        Check(((delegate* unmanaged[Stdcall]<IntPtr, long, int>)Slot(sample, 36))(sample, time));

    public static void SetSampleDuration(IntPtr sample, long duration) =>
        Check(((delegate* unmanaged[Stdcall]<IntPtr, long, int>)Slot(sample, 38))(sample, duration));

    public static long GetSampleTime(IntPtr sample)
    {
        long time;
        Check(((delegate* unmanaged[Stdcall]<IntPtr, long*, int>)Slot(sample, 35))(sample, &time));
        return time;
    }

    public static long GetSampleDuration(IntPtr sample)
    {
        long duration;
        Check(((delegate* unmanaged[Stdcall]<IntPtr, long*, int>)Slot(sample, 37))(sample, &duration));
        return duration;
    }

    /// <summary>The sample's data as one buffer (a new reference to release).</summary>
    public static IntPtr ConvertToContiguousBuffer(IntPtr sample)
    {
        IntPtr buffer;
        Check(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)Slot(sample, 41))(sample, &buffer));
        return buffer;
    }

    public static void AddBuffer(IntPtr sample, IntPtr buffer) =>
        Check(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int>)Slot(sample, 42))(sample, buffer));

    // ---- IMFMediaBuffer ----

    public static byte* Lock(IntPtr buffer) => Lock(buffer, out _);

    public static byte* Lock(IntPtr buffer, out uint length)
    {
        byte* data;
        uint max, current;
        Check(((delegate* unmanaged[Stdcall]<IntPtr, byte**, uint*, uint*, int>)Slot(buffer, 3))(buffer, &data, &max, &current));
        length = current;
        return data;
    }

    public static void Unlock(IntPtr buffer) =>
        Check(((delegate* unmanaged[Stdcall]<IntPtr, int>)Slot(buffer, 4))(buffer));

    public static void SetCurrentLength(IntPtr buffer, uint length) =>
        Check(((delegate* unmanaged[Stdcall]<IntPtr, uint, int>)Slot(buffer, 6))(buffer, length));

    // ---- IMFSinkWriter ----

    public static uint AddStream(IntPtr writer, IntPtr mediaType)
    {
        uint stream;
        Check(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint*, int>)Slot(writer, 3))(writer, mediaType, &stream));
        return stream;
    }

    public static void SetInputMediaType(IntPtr writer, uint stream, IntPtr mediaType) =>
        Check(((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr, IntPtr, int>)Slot(writer, 4))(writer, stream, mediaType, IntPtr.Zero));

    public static void BeginWriting(IntPtr writer) =>
        Check(((delegate* unmanaged[Stdcall]<IntPtr, int>)Slot(writer, 5))(writer));

    public static void WriteSample(IntPtr writer, uint stream, IntPtr sample) =>
        Check(((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr, int>)Slot(writer, 6))(writer, stream, sample));

    /// <summary>IMFSinkWriter::Finalize: flushes the encoder and writes the MP4 index.</summary>
    public static void FinalizeWriting(IntPtr writer) =>
        Check(((delegate* unmanaged[Stdcall]<IntPtr, int>)Slot(writer, 11))(writer));

    // ---- IMFSourceReader ----

    public static void SetStreamSelection(IntPtr reader, uint stream, bool selected) =>
        Check(((delegate* unmanaged[Stdcall]<IntPtr, uint, int, int>)Slot(reader, 4))(reader, stream, selected ? 1 : 0));

    /// <summary>The stream's type as stored in the file (a new reference to release).</summary>
    public static IntPtr GetNativeMediaType(IntPtr reader, uint stream)
    {
        IntPtr type;
        Check(((delegate* unmanaged[Stdcall]<IntPtr, uint, uint, IntPtr*, int>)Slot(reader, 5))(reader, stream, 0, &type));
        return type;
    }

    /// <summary>One of the formats the stream offers, or zero past the last (a new reference to release).</summary>
    public static IntPtr GetNativeMediaType(IntPtr reader, uint stream, uint index)
    {
        IntPtr type;
        int hr = ((delegate* unmanaged[Stdcall]<IntPtr, uint, uint, IntPtr*, int>)Slot(reader, 5))(reader, stream, index, &type);
        return hr == MF_E_NO_MORE_TYPES ? IntPtr.Zero : Checked(hr, type);
    }

    /// <summary>The type the stream is decoded to (a new reference to release).</summary>
    public static IntPtr GetCurrentMediaType(IntPtr reader, uint stream)
    {
        IntPtr type;
        Check(((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)Slot(reader, 6))(reader, stream, &type));
        return type;
    }

    public static void SetCurrentMediaType(IntPtr reader, uint stream, IntPtr mediaType) =>
        Check(((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr, IntPtr, int>)Slot(reader, 7))(reader, stream, IntPtr.Zero, mediaType));

    /// <summary>
    /// The next decoded sample of any selected stream. The sample is null at a gap or the end of a stream;
    /// release it when not null.
    /// </summary>
    public static (uint Stream, uint Flags, long Time, IntPtr Sample) ReadSample(IntPtr reader, uint stream)
    {
        uint actual, flags;
        long time;
        IntPtr sample;
        Check(((delegate* unmanaged[Stdcall]<IntPtr, uint, uint, uint*, uint*, long*, IntPtr*, int>)Slot(reader, 9))(
            reader, stream, 0, &actual, &flags, &time, &sample));
        return (actual, flags, time, sample);
    }

    /// <summary>The file's length in 100-nanosecond units, or 0 if unknown.</summary>
    public static long GetDuration(IntPtr reader)
    {
        // PROPVARIANT: a 2-byte type tag, padding, then the value at offset 8; VT_UI8 = 21.
        byte* variant = stackalloc byte[24];
        new Span<byte>(variant, 24).Clear();
        Guid key = MF_PD_DURATION;
        int hr = ((delegate* unmanaged[Stdcall]<IntPtr, uint, Guid*, byte*, int>)Slot(reader, 12))(reader, MF_SOURCE_READER_MEDIASOURCE, &key, variant);
        return hr >= 0 && *(ushort*)variant == 21 ? *(long*)(variant + 8) : 0;
    }

    static void* Slot(IntPtr unknown, int index) => (*(void***)unknown)[index];

    static void Check(int hr) => Marshal.ThrowExceptionForHR(hr);

    static T Checked<T>(int hr, T value)
    {
        Check(hr);
        return value;
    }
}
