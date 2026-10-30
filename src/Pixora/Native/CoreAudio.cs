using System.Runtime.InteropServices;

namespace Pixora.Native;

/// <summary>
/// The WASAPI calls Pixora needs to capture the microphone and, in loopback, what the speakers play. Like
/// <see cref="MediaFoundation"/>, COM methods are called through their vtable slots (mmdeviceapi.h, audioclient.h).
/// </summary>
internal static unsafe class CoreAudio
{
    public enum DataFlow { Render = 0, Capture = 1 }
    public enum Role { Console = 0, Multimedia = 1, Communications = 2 }

    public const uint AUDCLNT_STREAMFLAGS_LOOPBACK = 0x00020000;
    public const uint AUDCLNT_STREAMFLAGS_SRC_DEFAULT_QUALITY = 0x08000000;
    public const uint AUDCLNT_STREAMFLAGS_AUTOCONVERTPCM = 0x80000000;
    public const uint AUDCLNT_BUFFERFLAGS_SILENT = 0x2;
    const int AUDCLNT_SHAREMODE_SHARED = 0;
    const uint CLSCTX_ALL = 0x17;
    const int E_NOTFOUND = unchecked((int)0x80070490);

    static readonly Guid CLSID_MMDeviceEnumerator = new("bcde0395-e52f-467c-8e3d-c4579291692e");
    static readonly Guid IID_IMMDeviceEnumerator = new("a95664d2-9614-4f35-a746-de8db63617e6");
    static readonly Guid IID_IAudioClient = new("1cb9ad4c-dbfa-4c32-b178-c2f568a703b2");
    static readonly Guid IID_IAudioCaptureClient = new("c8adbd64-e71e-48a0-a4de-185c395cd317");

    [StructLayout(LayoutKind.Sequential, Pack = 2)]
    public struct WAVEFORMATEX
    {
        public ushort FormatTag, Channels;
        public uint SamplesPerSec, AvgBytesPerSec;
        public ushort BlockAlign, BitsPerSample, Size;
    }

    public static WAVEFORMATEX Pcm16(uint rate, ushort channels) => new()
    {
        FormatTag = 1, // WAVE_FORMAT_PCM
        Channels = channels,
        SamplesPerSec = rate,
        BitsPerSample = 16,
        BlockAlign = (ushort)(channels * 2),
        AvgBytesPerSec = rate * channels * 2u,
    };

    [DllImport("ole32.dll")]
    static extern int CoCreateInstance(in Guid clsid, IntPtr outer, uint context, in Guid iid, out IntPtr instance);

    /// <summary>The default endpoint's IAudioClient, or zero if there is no such device.</summary>
    public static IntPtr ActivateDefaultClient(DataFlow flow, Role role)
    {
        Check(CoCreateInstance(CLSID_MMDeviceEnumerator, IntPtr.Zero, CLSCTX_ALL, IID_IMMDeviceEnumerator, out var enumerator));
        IntPtr device = IntPtr.Zero;
        try
        {
            int hr = ((delegate* unmanaged[Stdcall]<IntPtr, int, int, IntPtr*, int>)Slot(enumerator, 4))(enumerator, (int)flow, (int)role, &device);
            if (hr == E_NOTFOUND)
                return IntPtr.Zero;
            Check(hr);
            IntPtr client;
            Guid iid = IID_IAudioClient;
            Check(((delegate* unmanaged[Stdcall]<IntPtr, Guid*, uint, IntPtr, IntPtr*, int>)Slot(device, 3))(device, &iid, CLSCTX_ALL, IntPtr.Zero, &client));
            return client;
        }
        finally
        {
            MediaFoundation.Release(ref device);
            MediaFoundation.Release(ref enumerator);
        }
    }

    // ---- IAudioClient ----

    public static void Initialize(IntPtr client, uint flags, long bufferDuration, WAVEFORMATEX format) =>
        Check(((delegate* unmanaged[Stdcall]<IntPtr, int, uint, long, long, WAVEFORMATEX*, Guid*, int>)Slot(client, 3))(
            client, AUDCLNT_SHAREMODE_SHARED, flags, bufferDuration, 0, &format, null));

    public static void Start(IntPtr client) => Check(((delegate* unmanaged[Stdcall]<IntPtr, int>)Slot(client, 10))(client));
    public static void Stop(IntPtr client) => ((delegate* unmanaged[Stdcall]<IntPtr, int>)Slot(client, 11))(client);

    public static IntPtr GetCaptureClient(IntPtr client)
    {
        IntPtr capture;
        Guid iid = IID_IAudioCaptureClient;
        Check(((delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int>)Slot(client, 14))(client, &iid, &capture));
        return capture;
    }

    // ---- IAudioCaptureClient ----

    /// <summary>The next packet, or zero frames when none is waiting.</summary>
    public static (IntPtr Data, int Frames, uint Flags) GetBuffer(IntPtr capture)
    {
        byte* data;
        uint frames, flags;
        ulong devicePosition, qpcPosition;
        int hr = ((delegate* unmanaged[Stdcall]<IntPtr, byte**, uint*, uint*, ulong*, ulong*, int>)Slot(capture, 3))(
            capture, &data, &frames, &flags, &devicePosition, &qpcPosition);
        Check(hr);
        return hr == 0 ? ((IntPtr)data, (int)frames, flags) : (IntPtr.Zero, 0, 0); // AUDCLNT_S_BUFFER_EMPTY
    }

    public static void ReleaseBuffer(IntPtr capture, int frames) =>
        Check(((delegate* unmanaged[Stdcall]<IntPtr, uint, int>)Slot(capture, 4))(capture, (uint)frames));

    static void* Slot(IntPtr unknown, int index) => (*(void***)unknown)[index];

    static void Check(int hr) => Marshal.ThrowExceptionForHR(hr);
}
