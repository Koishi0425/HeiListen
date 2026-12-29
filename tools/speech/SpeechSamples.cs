// Only the two 16 kHz mono PCM16 fixtures from the pinned release are used.
internal static class SpeechSamples
{
    public const int Rate = 16_000;
    public const string ModelPath = "models/zh-14m";

    public static float[] Read(int index)
    {
        var path = $"tools/speech/.cache/test_wavs/{index}.wav";
        if (!File.Exists(path))
            throw new FileNotFoundException($"Missing {path}. Run tools/speech/Get-Model.ps1 from the project root first.");

        var data = File.ReadAllBytes(path);
        int offset = data.AsSpan().IndexOf("data"u8);
        if (offset < 36 || offset + 8 > data.Length || !data.AsSpan(0, 4).SequenceEqual("RIFF"u8) ||
            !data.AsSpan(8, 4).SequenceEqual("WAVE"u8) || BitConverter.ToUInt16(data, 20) != 1 ||
            BitConverter.ToUInt16(data, 22) != 1 || BitConverter.ToInt32(data, 24) != Rate ||
            BitConverter.ToUInt16(data, 34) != 16)
            throw new InvalidDataException($"Expected 16 kHz mono PCM16 in {path}.");

        int bytes = BitConverter.ToInt32(data, offset + 4);
        if (bytes <= 0 || bytes % 2 != 0 || bytes > data.Length - offset - 8)
            throw new InvalidDataException($"Invalid audio length in {path}.");
        var pcm = new float[bytes / 2];
        for (int i = 0; i < pcm.Length; i++)
            pcm[i] = BitConverter.ToInt16(data, offset + 8 + 2 * i) / 32768f;
        return pcm;
    }
}
