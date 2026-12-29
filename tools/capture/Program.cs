// Run with dotnet run -c Release --project tools/capture.
// Two quiet test tones are rendered by independent processes. Verify only the
// one from a child of the selected target is present. No recorded files.
using System.Diagnostics;
using System.Runtime.InteropServices;
using HeiListen.Capture;

const int selectedHz = 875, otherHz = 1325;
switch (args.FirstOrDefault())
{
    case "target":
        if (Console.ReadLine() == "play")
        {
            using var player = Start("play");
            player.WaitForExit();
            if (player.ExitCode != 0) return player.ExitCode;
        }
        Console.ReadLine();
        return 0;
    case "play":
        PlayProbe(selectedHz);
        return 0;
}

using var target = Start("target");
try
{
    using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(8));
    var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    int chunks = 0;
    double loudest = 0, other = 0, silent = 0;
    var capturing = ProcessLoopback.RunAsync(target.Id, samples =>
    {
        if (samples.Length != 640 || samples.Any(s => !float.IsFinite(s) || Math.Abs(s) > 1))
            throw new Exception("Wrong chunk size or invalid samples");
        loudest = Math.Max(loudest, Amplitude(samples, selectedHz));
        other = Math.Max(other, Amplitude(samples, otherHz));
        if (++chunks <= 5) silent = Math.Max(silent, samples.Max(s => Math.Abs(s)));
        if (chunks == 5) ready.SetResult();
    }, stop.Token);
    if (await Task.WhenAny(capturing, ready.Task) == capturing) await capturing;
    await target.StandardInput.WriteLineAsync("play");
    await Task.Delay(80);
    PlayProbe(otherHz);
    await Task.Delay(450);
    var stopwatch = Stopwatch.StartNew();
    stop.Cancel();
    try { await capturing; }
    catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
    stopwatch.Stop();

    Console.WriteLine($"chunks={chunks}, silence={silent:E2}, selected={loudest:E2}, " +
        $"other={other:E2}, cancel={stopwatch.ElapsedMilliseconds}ms");
    if (chunks < 20 || loudest < 0.00001 || silent > 0.00004 || other > loudest * 0.15 ||
        stopwatch.ElapsedMilliseconds > 500)
        throw new Exception("Process isolation, resampling or cancellation check failed.");

    for (int i = 0; i < 10; i++)
    {
        using var brief = new CancellationTokenSource();
        var restarting = ProcessLoopback.RunAsync(target.Id, _ => { }, brief.Token);
        brief.CancelAfter(i * 2);
        try { await restarting; }
        catch (OperationCanceledException) when (brief.IsCancellationRequested) { }
    }
    Console.WriteLine("Rapid stop/restart passed.");
    return 0;
}
finally
{
    target.StandardInput.Close();
    await target.WaitForExitAsync();
}

static Process Start(string command) => Process.Start(new ProcessStartInfo(Environment.ProcessPath!, command)
{
    UseShellExecute = false, RedirectStandardInput = true, CreateNoWindow = true
})!;

static double Amplitude(float[] samples, double hz)
{
    double sine = 0, cosine = 0;
    for (int i = 0; i < samples.Length; i++)
    {
        var (s, c) = Math.SinCos(2 * Math.PI * i * hz / 16000);
        sine += samples[i] * s;
        cosine += samples[i] * c;
    }
    return Math.Sqrt(sine * sine + cosine * cosine) * 2 / samples.Length;
}

[DllImport("winmm.dll", EntryPoint = "PlaySoundW", ExactSpelling = true)]
static extern bool PlaySound(byte[] data, nint module, uint flags);

static void PlayProbe(int hz)
{
    const int rate = 48_000, count = rate / 2, dataSize = count * 2;
    using var data = new MemoryStream();
    using var writer = new BinaryWriter(data);
    writer.Write("RIFF"u8);
    writer.Write(dataSize + 36);
    writer.Write("WAVEfmt "u8);
    writer.Write(16);
    writer.Write((ushort)1);
    writer.Write((ushort)1);
    writer.Write(rate);
    writer.Write(rate * 2);
    writer.Write((ushort)2);
    writer.Write((ushort)16);
    writer.Write("data"u8);
    writer.Write(dataSize);
    for (int i = 0; i < count; i++)
    {
        double fade = Math.Min(1, Math.Min(i, count - 1 - i) / 960.0);
        writer.Write((short)(40 * fade * Math.Sin(2 * Math.PI * i * hz / rate)));
    }
    if (!PlaySound(data.ToArray(), 0, 0x0004 | 0x0002)) // MEMORY | NODEFAULT
        throw new Exception("Cannot render test signal.");
}
