using System.Diagnostics;
using System.Runtime.InteropServices;
using static HeiListen.Capture.Wasapi;

namespace HeiListen.Capture;

/// <summary>Only the specified process and its children. No device-wide fallback.</summary>
public sealed class ProcessLoopback
{
    private const int SampleRate = 16_000, ChunkMs = 40;
    private const int ChunkSize = SampleRate * ChunkMs / 1000;
    private ProcessLoopback() { }

    /// <summary>
    /// Delivers owned 40 ms arrays of mono 16 kHz floats. The callback runs on the
    /// capture thread and should enqueue each chunk without blocking.
    /// </summary>
    public static Task RunAsync(int processId, Action<float[]> onSamples, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(processId);
        ArgumentNullException.ThrowIfNull(onSamples);
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 20348) || !Environment.Is64BitProcess)
            throw new PlatformNotSupportedException("按应用采集需要 64 位 Windows 11 或 Windows 10 内部版本 20348 及以上。");

        // Keep the entire WASAPI lifetime on a dedicated MTA thread. In particular,
        // GetService and release of IAudioCaptureClient must use the same thread.
        return Task.Factory.StartNew(() => Capture(processId, onSamples, cancellationToken),
            cancellationToken, TaskCreationOptions.LongRunning, TaskScheduler.Default);
    }

    [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
    private sealed class Activation : IActivationHandler
    {
        private readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
        // Windows keeps the handler alive until completion, including when the
        // caller has stopped waiting. Pin the small nested blob for that lifetime.
        private readonly ActivationParams[] _args = GC.AllocateArray<ActivationParams>(1, pinned: true);

        public int ActivateCompleted(nint operation)
        {
            _ready.TrySetResult();
            return 0;
        }

        public IAudioClient Open(int processId, CancellationToken token)
        {
            _args[0] = new ActivationParams { Type = 1, ProcessId = processId, Mode = 0 }; // INCLUDE_TARGET_PROCESS_TREE
            var blob = new PropVariantBlob
            {
                Type = 65, // VT_BLOB
                Length = Marshal.SizeOf<ActivationParams>(),
                Data = Marshal.UnsafeAddrOfPinnedArrayElement(_args, 0)
            };
            IActivationOperation? operation = null;
            try
            {
                Marshal.ThrowExceptionForHR(ActivateAudioInterfaceAsync(
                    ProcessDevice, typeof(IAudioClient).GUID, blob, this, out operation));
                if (!_ready.Task.Wait(TimeSpan.FromSeconds(8), token))
                    throw new TimeoutException("Windows 音频服务响应超时，请重新选择窗口。");
                operation.GetActivateResult(out int result, out object client);
                Marshal.ThrowExceptionForHR(result);
                return (IAudioClient)client;
            }
            finally
            {
                if (operation is not null) Marshal.ReleaseComObject(operation);
            }
        }
    }

    private static void Capture(int processId, Action<float[]> send, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var ready = new AutoResetEvent(false);
        var client = new Activation().Open(processId, token);
        IAudioCaptureClient? reader = null;
        try
        {
            token.ThrowIfCancellationRequested();
            var format = new WaveFormat
            {
                FormatTag = 1, Channels = 1, SamplesPerSecond = SampleRate,
                AverageBytesPerSecond = SampleRate * 2, BlockAlign = 2, BitsPerSample = 16
            };
            client.Initialize(0, Loopback | EventCallback | AutoConvertPcm | SrcDefaultQuality, 0, 0, format, 0);
            client.GetBufferSize(out int frames);
            client.GetService(typeof(IAudioCaptureClient).GUID, out reader);
            client.SetEventHandle(ready.SafeWaitHandle.DangerousGetHandle());
            client.Start();
            try
            {
                Pump(reader, new short[frames], ready, send, token);
            }
            finally
            {
                client.Stop();
            }
        }
        finally
        {
            if (reader is not null) Marshal.ReleaseComObject(reader);
            Marshal.ReleaseComObject(client);
        }
    }

    private static void Pump(IAudioCaptureClient reader, short[] scratch, AutoResetEvent ready,
        Action<float[]> send, CancellationToken token)
    {
        WaitHandle[] signals = [token.WaitHandle, ready];
        float[] chunk = new float[ChunkSize];
        int fill = 0;
        long lastPacket = Stopwatch.GetTimestamp();
        while (true)
        {
            WaitHandle.WaitAny(signals, ChunkMs);
            token.ThrowIfCancellationRequested();
            while (true)
            {
                reader.GetNextPacketSize(out int available);
                if (available == 0) break;
                int result = reader.GetBuffer(out nint data, out int frames, out uint flags, 0, 0);
                if (result == BufferEmpty) break;
                Marshal.ThrowExceptionForHR(result);
                try
                {
                    if ((flags & Silent) != 0) Array.Clear(scratch, 0, frames);
                    else Marshal.Copy(data, scratch, 0, frames);
                }
                finally
                {
                    reader.ReleaseBuffer(frames);
                }
                lastPacket = Stopwatch.GetTimestamp();
                for (int i = 0; i < frames; i++)
                {
                    chunk[fill++] = scratch[i] / 32768f;
                    if (fill != ChunkSize) continue;
                    token.ThrowIfCancellationRequested();
                    send(chunk);
                    chunk = new float[ChunkSize];
                    fill = 0;
                }
            }
            // Paused applications can stop producing packets entirely. Keep
            // endpointing alive and flush any remaining partial frame.
            if (Stopwatch.GetElapsedTime(lastPacket).TotalMilliseconds >= ChunkMs)
            {
                send(chunk);
                chunk = new float[ChunkSize];
                fill = 0;
                lastPacket = Stopwatch.GetTimestamp();
            }
        }
    }
}
