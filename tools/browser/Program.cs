using System.Diagnostics;
using System.Threading.Channels;
using System.Text;
using HeiListen.Desktop.Browser;

var browser = BrowserApp.Installed().First();
foreach (var mode in new[] { "sync", "off", "fallback", "unsupported" })
    await CheckAsync(browser, mode);

static async Task CheckAsync(BrowserApp browser, string mode)
{
    Console.WriteLine($"Testing {browser.Name}, scenario {mode}");
    var profile = Path.Combine(AppContext.BaseDirectory, ".cache", Guid.NewGuid().ToString("N"));
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(25));
    var sync = new TabSync(mode == "off" ? 0 : 600);
    var events = Channel.CreateUnbounded<string>();
    var connected = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var signal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    Process? child = null;
    void Open(string url)
    {
        var config = new ProcessStartInfo(browser.Exe)
        {
            UseShellExecute = false, CreateNoWindow = true,
            ArgumentList = { "--headless=new", "--user-data-dir=" + profile, "--no-first-run",
                "--disable-background-networking", "--disable-gpu", "--mute-audio",
                "--autoplay-policy=no-user-gesture-required", url.Replace("/#", "/?test=" + mode + "#") }
        };
        child = Process.Start(config)!;
    }

    async Task Expect(string expected)
    {
        string received = await events.Reader.ReadAsync(timeout.Token);
        if (received != expected) throw new Exception($"Expected {expected}, got {received}.");
    }

    int blocks = 0;
    void Receive(float[] samples)
    {
        if (samples.Length != 640) throw new InvalidDataException("Expected 40 ms at 16 kHz.");
        if (samples[0] * 32768 == 0x4548)
        {
            var bytes = new byte[1280];
            for (int i = 0; i < samples.Length; i++)
                BitConverter.TryWriteBytes(bytes.AsSpan(i * 2), (short)(samples[i] * 32768));
            if (bytes.AsSpan().StartsWith("HEITING-TEST "u8))
            {
                var message = Encoding.UTF8.GetString(bytes).TrimEnd('\0')[13..];
                Console.WriteLine(message);
                if (!message.StartsWith("NATIVE ")) events.Writer.TryWrite(message);
                return;
            }
        }
        // A fully delayed recognizer feed should not be able to pass the 600 ms test.
        if (++blocks > 14 && !signal.Task.IsCompleted)
            throw new InvalidOperationException("No prompt recognition signal after 560 ms.");
        double x = 0, y = 0;
        for (int i = 0; i < samples.Length; i++)
        {
            var (s, c) = Math.SinCos(2 * Math.PI * 700 * i / 16000);
            x += samples[i] * s;
            y += samples[i] * c;
        }
        if (Math.Sqrt(x * x + y * y) / 320 is > 0.08 and < 0.12 && blocks >= 6)
            signal.TrySetResult();
    }

    async Task Verify()
    {
        await Expect("SUPPRESS " + (mode is "sync" or "fallback" ? "true" : "false"));
        await connected.Task.WaitAsync(timeout.Token);
        var expected = mode switch
        {
            "sync" => PlaybackMode.Synchronized, "off" => PlaybackMode.Original, _ => PlaybackMode.Unsupported
        };
        if (sync.Mode != expected) throw new InvalidOperationException($"Wrong client status {sync.Mode}");
        await signal.Task.WaitAsync(timeout.Token);
        if (mode == "sync")
        {
            await Expect("STEREO 600");
            foreach (var ms in new[] { 350, 0, 600 })
            {
                sync.SetDelay(ms);
                await Expect("STEREO " + ms);
            }
        }
        if (events.Reader.TryRead(out var unexpected)) throw new Exception(unexpected);
    }

    var running = TabCapture.RunAsync(Open, () => connected.SetResult(), Receive, timeout.Token, sync);
    try
    {
        var completed = await Task.WhenAny(running, Verify());
        await completed;
        if (completed == running) throw new InvalidOperationException("Browser disconnected too early.");
        Console.WriteLine($"PASS {mode}, {blocks} PCM blocks, {sync.Mode}");
    }
    finally
    {
        timeout.Cancel();
        try { await running; }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested) { }
        finally
        {
            if (child != null)
            {
                if (!child.HasExited) child.Kill(entireProcessTree: true);
                await child.WaitForExitAsync();
                child.Dispose();
            }
        }
    }
}
