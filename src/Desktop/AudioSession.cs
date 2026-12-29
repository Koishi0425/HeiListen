using System;
using System.IO;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using HeiListen.Speech;

namespace HeiListen.Desktop;

internal sealed class AudioSession
{
    public event Action? Listening;
    public event Action<string, bool>? Caption;
    private long _lastSound;
    public bool HasSignal => _lastSound != 0 && Environment.TickCount64 - Interlocked.Read(ref _lastSound) < 1600;

    public async Task RunAsync(Func<Action<float[]>, CancellationToken, Task> produce, CancellationToken cancellation)
    {
        // Allow 3 s (188 KiB) at cold start while the model loads. Once caught up,
        // shed old packets if the machine falls more than a second behind.
        var queue = Channel.CreateBounded<float[]>(new BoundedChannelOptions(75)
        {
            SingleWriter = true,
            SingleReader = true,
            FullMode = BoundedChannelFullMode.DropOldest
        });
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        var token = lifetime.Token;
        var decode = Task.Factory.StartNew(() =>
        {
            // The user has explicitly started a session. Load in parallel with
            // the browser picker or WASAPI activation, never on app startup.
            token.ThrowIfCancellationRequested();
            using var engine = new StreamingRecognizer(Path.Combine(AppContext.BaseDirectory, "models", "zh-14m"));
            engine.TextChanged += (text, final) => Caption?.Invoke(text, final);
            if (!queue.Reader.WaitToReadAsync(token).AsTask().GetAwaiter().GetResult()) return;
            Listening?.Invoke();
            bool caughtUp = false;
            while (queue.Reader.WaitToReadAsync(token).AsTask().GetAwaiter().GetResult())
            {
                while (queue.Reader.TryRead(out var packet))
                {
                    token.ThrowIfCancellationRequested();
                    if (caughtUp && queue.Reader.Count >= 25) continue;
                    engine.Accept(packet);
                }
                caughtUp = true;
            }
            engine.Finish();
        }, token, TaskCreationOptions.LongRunning, TaskScheduler.Default);

        void Push(float[] samples)
        {
            foreach (var sample in samples)
            {
                if (Math.Abs(sample) > 0.0005f)
                {
                    Interlocked.Exchange(ref _lastSound, Environment.TickCount64);
                    break;
                }
            }
            queue.Writer.TryWrite(samples);
        }

        Task capture;
        try { capture = produce(Push, token); }
        catch (Exception ex) { capture = Task.FromException(ex); }
        var ended = await Task.WhenAny(capture, decode).ConfigureAwait(false);
        if (ended == decode) lifetime.Cancel();
        queue.Writer.TryComplete();
        try { await Task.WhenAll(decode, capture).ConfigureAwait(false); }
        catch (Exception) when (cancellation.IsCancellationRequested) { throw new OperationCanceledException(cancellation); }
    }
}
