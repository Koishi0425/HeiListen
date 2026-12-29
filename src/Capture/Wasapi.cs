using System.Runtime.InteropServices;

namespace HeiListen.Capture;

// The COM methods are in Windows SDK vtable order. The runtime converts failed
// HRESULTs to exceptions, except for methods where we inspect the result.
internal static class Wasapi
{
    internal const string ProcessDevice = @"VAD\Process_Loopback";
    internal const uint Loopback = 0x00020000, EventCallback = 0x00040000,
        AutoConvertPcm = 0x80000000, SrcDefaultQuality = 0x08000000;
    internal const uint Silent = 0x2;
    internal const int BufferEmpty = 0x08890001;

    [StructLayout(LayoutKind.Sequential, Pack = 2)]
    internal struct WaveFormat
    {
        internal ushort FormatTag, Channels;
        internal uint SamplesPerSecond, AverageBytesPerSecond;
        internal ushort BlockAlign, BitsPerSample, ExtraSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct ActivationParams
    {
        internal int Type, ProcessId, Mode;
    }

    [StructLayout(LayoutKind.Explicit, Size = 24)]
    internal struct PropVariantBlob
    {
        [FieldOffset(0)] internal ushort Type;
        [FieldOffset(8)] internal int Length;
        [FieldOffset(16)] internal nint Data;
    }

    [DllImport("Mmdevapi.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    internal static extern int ActivateAudioInterfaceAsync(
        string device, in Guid iid, in PropVariantBlob parameters,
        [MarshalAs(UnmanagedType.Interface)] IActivationHandler completion,
        out IActivationOperation operation);

    [ComVisible(true), Guid("41D949AB-9862-444A-80F6-C261334DA5EB"),
     InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IActivationHandler
    {
        [PreserveSig] int ActivateCompleted(nint operation);
    }

    [ComImport, Guid("72A22D78-CDE4-431D-B8CC-843A71199B6D"),
     InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IActivationOperation
    {
        void GetActivateResult(out int result, [MarshalAs(UnmanagedType.IUnknown)] out object client);
    }

    [ComImport, Guid("1CB9AD4C-DBFA-4C32-B178-C2F568A703B2"),
     InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IAudioClient
    {
        void Initialize(int shareMode, uint flags, long duration, long period,
            in WaveFormat format, nint sessionGuid);
        void GetBufferSize(out int frames);
        void GetStreamLatency(out long latency);
        void GetCurrentPadding(out int frames);
        void IsFormatSupported(int mode, nint format, nint closestMatch);
        void GetMixFormat(out nint format);
        void GetDevicePeriod(out long defaultPeriod, out long minimumPeriod);
        void Start();
        [PreserveSig] int Stop();
        void Reset();
        void SetEventHandle(nint handle);
        void GetService(in Guid iid, [MarshalAs(UnmanagedType.Interface)] out IAudioCaptureClient capture);
    }

    [ComImport, Guid("C8ADBD64-E71E-48A0-A4DE-185C395CD317"),
     InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IAudioCaptureClient
    {
        [PreserveSig] int GetBuffer(out nint data, out int frames, out uint flags,
            nint devicePosition, nint qpcPosition);
        void ReleaseBuffer(int frames);
        void GetNextPacketSize(out int frames);
    }
}
