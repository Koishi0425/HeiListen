using System.Diagnostics;
using HeiListen.Speech;

const int SampleRate = SpeechSamples.Rate;
const int BlockSize = 640;
var clips = new[] { SpeechSamples.Read(0), SpeechSamples.Read(1) };
using var process = Process.GetCurrentProcess();
long initialMemory = process.WorkingSet64;
var watch = Stopwatch.StartNew();
using var engine = new StreamingRecognizer(SpeechSamples.ModelPath);
Console.WriteLine($"Loaded in {watch.ElapsedMilliseconds} ms.");

int samples = 0, first = 0, seconds = 0, partials = 0;
var finalTexts = new List<string>();
engine.TextChanged += (text, final) =>
{
    if (first == 0) first = samples;
    if (final) finalTexts.Add(text);
    else ++partials;
    if (samples < 25 * SampleRate)
        Console.WriteLine($"{samples / (double)SampleRate:F2}s {(final ? "final" : "partial")} {text}");
};

watch.Restart();
void Feed(float[] block)
{
    samples += block.Length;
    engine.Accept(block);
}
void Play(float[] clip)
{
    for (int n = 0; n < clip.Length; n += BlockSize)
        Feed(clip[n..Math.Min(n + BlockSize, clip.Length)]);
}
var quiet = new float[BlockSize];
Array.Fill(quiet, 1f / 32768);
void Pause()
{
    for (int i = 0; i < 4 * SampleRate / BlockSize; ++i) Feed(quiet);
}
Play(clips[0]);
if (partials == 0) throw new InvalidOperationException("No incremental results during speech");
Pause();
int firstFinalCount = finalTexts.Count;
if (!string.Concat(finalTexts).Contains("研究感兴趣"))
    throw new InvalidOperationException("Missing expected Chinese phrase in first clip");
Pause();
if (finalTexts.Count != firstFinalCount) throw new InvalidOperationException("Silence produced text");
Play(clips[1]);
Pause();
if (!string.Concat(finalTexts.Skip(firstFinalCount)).Contains("三个问题"))
    throw new InvalidOperationException("Did not resume after silence");

int loops = args.Length > 0 ? int.Parse(args[0]) : 6;
int beforeLoops = finalTexts.Count;
for (int i = 0; i < loops; ++i)
{
    Play(clips[i % 2]);
    if (samples / SampleRate / 60 > seconds / 60)
    {
        seconds = samples / SampleRate;
        process.Refresh();
        Console.WriteLine($"{seconds}s private {process.PrivateMemorySize64 / 1048576.0:F1} MiB, WS {process.WorkingSet64 / 1048576.0:F1} MiB");
    }
}
engine.Finish();
int eventCount = finalTexts.Count;
engine.Finish();
if (eventCount != finalTexts.Count) throw new InvalidOperationException("Duplicated final on second Finish");
if (loops >= 6 && eventCount < beforeLoops + 2) throw new InvalidOperationException("Long input not segmented");
watch.Stop();
process.Refresh();
Console.WriteLine($"First text at {first / (double)SampleRate:F2}s input. {eventCount} finals.");
Console.WriteLine($"{samples / (double)SampleRate:F2}s input took {watch.Elapsed.TotalSeconds:F2}s. RTF = {watch.Elapsed.TotalSeconds * SampleRate / samples:F3}");
Console.WriteLine($"Working set {process.WorkingSet64 / 1048576.0:F1} MiB (+{(process.WorkingSet64 - initialMemory) / 1048576.0:F1}), peak {process.PeakWorkingSet64 / 1048576.0:F1} MiB.");
