using System.Security.Cryptography;
using SherpaOnnx;

namespace HeiListen.Speech;

/// <summary>One worker owns a recognizer and feeds 16 kHz mono PCM in playback order.</summary>
public sealed class StreamingRecognizer : IDisposable
{
    private const int Rate = 16_000;
    private const int MaxSilence = Rate * 2;
    private static readonly float[] Tail = new float[Rate * 4 / 5];
    private readonly OnlineRecognizer _recognizer;
    private readonly OnlineStream _stream;
    private int _silentSamples;
    private string _lastText = "";
    private bool _finished;
    private bool _disposed;

    /// <summary>Current utterance so far. A final event closes it, even if the text is unchanged.</summary>
    public event Action<string, bool>? TextChanged;

    public StreamingRecognizer(string modelDirectory)
    {
        var config = new OnlineRecognizerConfig
        {
            DecodingMethod = "greedy_search",
            EnableEndpoint = 1,
            Rule1MinTrailingSilence = 1.5f,
            Rule2MinTrailingSilence = 0.72f,
            Rule3MinUtteranceLength = 12f,
        };
        config.ModelConfig.Provider = "cpu";
        config.ModelConfig.NumThreads = 1;
        config.ModelConfig.ModelType = "zipformer";
        config.ModelConfig.Transducer.Encoder = ModelFile("encoder-epoch-99-avg-1.int8.onnx",
            "1C556EA57CEC304E55EC4B72E52C1CC098BB01476ED7D90F3DE939FE126487B1");
        config.ModelConfig.Transducer.Decoder = ModelFile("decoder-epoch-99-avg-1.int8.onnx",
            "22F123BB8CBA9B38974B3DF18A3F45E7081F4985EBB2E075D9F21F618C468BBF");
        config.ModelConfig.Transducer.Joiner = ModelFile("joiner-epoch-99-avg-1.int8.onnx",
            "A7CF9D82757BDCF786059454495A9CA95E4BD7347F72473FC08D794475C36169");
        config.ModelConfig.Tokens = ModelFile("tokens.txt",
            "8B294DB9045D6E5F94647F4C1EEC1AF4DA143A75053C399611444B378FF966AC");

        _recognizer = new OnlineRecognizer(config);
        try
        {
            _stream = _recognizer.CreateStream();
            if (_stream.Handle == IntPtr.Zero)
            {
                _stream.Dispose();
                throw new InvalidOperationException("无法加载语音模型。请从黑听助手所在目录启动程序。");
            }
        }
        catch
        {
            _recognizer.Dispose();
            throw;
        }

        string ModelFile(string name, string sha256)
        {
            // Check truncated/corrupted files before handing them to native code.
            string path = Path.GetFullPath(Path.Combine(modelDirectory, name));
            if (!File.Exists(path))
                throw new FileNotFoundException($"缺少语音模型文件 {name}，请重新解压完整程序。", path);
            using var file = File.OpenRead(path);
            if (Convert.ToHexString(SHA256.HashData(file)) != sha256)
                throw new InvalidDataException($"语音模型文件 {name} 校验失败，请重新解压完整程序。");

            // Keep the path ASCII for the ANSI marshaller even under a Chinese install directory.
            return Path.GetRelativePath(Environment.CurrentDirectory, path);
        }
    }

    public void Accept(float[] samples)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_finished) throw new InvalidOperationException("本次转写已结束。");
        if (samples.Length == 0) return;

        // Feed pauses through endpoint detection first, then skip idle capture packets.
        if (IsSilent(samples))
        {
            if (_silentSamples >= MaxSilence && _lastText.Length == 0) return;
            _silentSamples = Math.Min(MaxSilence, _silentSamples + samples.Length);
        }
        else
        {
            _silentSamples = 0;
        }
        _stream.AcceptWaveform(Rate, samples);
        DecodeReady();
    }

    private static bool IsSilent(float[] samples)
    {
        foreach (float sample in samples)
            if (Math.Abs(sample) > 0.0001f) return false;
        return true;
    }

    private void DecodeReady()
    {
        while (_recognizer.IsReady(_stream))
        {
            _recognizer.Decode(_stream);
            string text = _recognizer.GetResult(_stream).Text.Trim();
            if (_recognizer.IsEndpoint(_stream))
            {
                FinalizeText(text);
                _recognizer.Reset(_stream);
            }
            else if (text.Length > 0 && text != _lastText)
            {
                _lastText = text;
                TextChanged?.Invoke(text, false);
            }
        }
    }

    private void FinalizeText(string text)
    {
        if (text.Length > 0) TextChanged?.Invoke(text, true);
        _lastText = "";
    }

    /// <summary>Drain the last partial encoder block and close this session.</summary>
    public void Finish()
    {
        if (_finished || _disposed) return;
        _finished = true;
        _stream.AcceptWaveform(Rate, Tail);
        _stream.InputFinished();
        DecodeReady();
        FinalizeText(_lastText);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _stream.Dispose();
        _recognizer.Dispose();
    }
}
