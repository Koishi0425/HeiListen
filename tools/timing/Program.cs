// Measures the amount of input needed for each partial result. These are
// not measurements of live A/V latency or the wall time of each word.
using System.Diagnostics;
using HeiListen.Speech;

foreach (int index in new[] { 0, 1 })
{
    var pcm = SpeechSamples.Read(index);
    Console.WriteLine($"Clip {index}.wav ({pcm.Length * 1000 / SpeechSamples.Rate} ms)");
    Array.Resize(ref pcm, pcm.Length + 2 * SpeechSamples.Rate); // Flush the final partial.
    foreach (int stepMs in new[] { 40, 10 }) Probe(pcm, stepMs);
}

static void Probe(float[] pcm, int stepMs)
{
    using var engine = new StreamingRecognizer(SpeechSamples.ModelPath);
    int clockMs = 0;
    List<int> times = [];
    List<double> durations = [];
    engine.TextChanged += (_, final) =>
    {
        if (!final) times.Add(clockMs);
    };
    int count = stepMs * SpeechSamples.Rate / 1000;
    for (int i = 0; i + count <= pcm.Length; i += count)
    {
        clockMs += stepMs;
        var block = pcm[i..(i + count)];
        int before = times.Count;
        long start = Stopwatch.GetTimestamp();
        engine.Accept(block);
        if (times.Count > before) durations.Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
    }

    if (times.Count < 2) throw new InvalidOperationException("Expected multiple partial results.");
    var intervals = times.Skip(1).Zip(times, (next, previous) => next - previous).Order().ToArray();
    durations.Sort();
    Console.WriteLine($"  {stepMs} ms packets, partials at [ms] {string.Join(',', times)}");
    Console.WriteLine($"  First partial {times[0]} ms, median interval {intervals[intervals.Length / 2]} ms, " +
                      $"median processing time per emitting packet {durations[durations.Count / 2]:F1} ms.");
}
