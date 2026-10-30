using System.Runtime.InteropServices;

namespace Pixora.Native;

/// <summary>
/// The Media Foundation calls Pixora needs to write H.264 MP4 files with the Sink Writer. COM methods are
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

    [DllImport("mfplat.dll")] static extern int MFStartup(uint version, uint flags);
    [DllImport("mfplat.dll")] static extern int MFShutdown();
    [DllImport("mfplat.dll")] static extern int MFCreateAttributes(out IntPtr attributes, uint initialSize);
    [DllImport("mfplat.dll")] static extern int MFCreateMediaType(out IntPtr mediaType);
    [DllImport("mfplat.dll")] static extern int MFCreateSample(out IntPtr sample);
    [DllImport("mfplat.dll")] static extern int MFCreateMemoryBuffer(uint maxLength, out IntPtr buffer);

    [DllImport("mfreadwrite.dll", CharSet = CharSet.Unicode)]
    static extern int MFCreateSinkWriterFromURL(string url, IntPtr byteStream, IntPtr attributes, out IntPtr sinkWriter);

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

    /// <summary>Two 32-bit values packed the way MFSetAttributeSize / MFSetAttributeRatio do.</summary>
    public static void SetPair(IntPtr attributes, Guid key, uint high, uint low) =>
        SetUInt64(attributes, key, ((ulong)high << 32) | low);

    // ---- IMFSample ----

    public static void SetSampleTime(IntPtr sample, long time) =>
        Check(((delegate* unmanaged[Stdcall]<IntPtr, long, int>)Slot(sample, 36))(sample, time));

    public static void SetSampleDuration(IntPtr sample, long duration) =>
        Check(((delegate* unmanaged[Stdcall]<IntPtr, long, int>)Slot(sample, 38))(sample, duration));

    public static void AddBuffer(IntPtr sample, IntPtr buffer) =>
        Check(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int>)Slot(sample, 42))(sample, buffer));

    // ---- IMFMediaBuffer ----

    public static byte* Lock(IntPtr buffer)
    {
        byte* data;
        uint max, current;
        Check(((delegate* unmanaged[Stdcall]<IntPtr, byte**, uint*, uint*, int>)Slot(buffer, 3))(buffer, &data, &max, &current));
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

    static void* Slot(IntPtr unknown, int index) => (*(void***)unknown)[index];

    static void Check(int hr) => Marshal.ThrowExceptionForHR(hr);
}
