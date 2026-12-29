using System;
using System.Diagnostics;
using System.IO;
using System.Net.WebSockets;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using HeiListen.Desktop;
using HeiListen.Desktop.Browser;

internal static class Check
{
    private sealed class TestApplication : App
    {
        protected override void OnStartup(StartupEventArgs e) { }
    }
    [STAThread]
    static int Main(string[] args)
    {
        var root = Environment.CurrentDirectory;
        Environment.CurrentDirectory = AppContext.BaseDirectory;
        RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;
        var app = new TestApplication();
        app.InitializeComponent();
        var main = new MainWindow { ShowActivated = false, ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = -20000 };
        app.MainWindow = main;
        main.ContentRendered += async (_, _) =>
        {
            try
            {
                await Task.Delay(350);
                Memory("Idle");
                if (!main.SyncPanel.IsVisible || main.DelaySlider.Value != 450 || main.DelayReading.Text != "450 ms")
                    throw new InvalidOperationException("Expected default 450 ms in tab mode");
                Save(main, "desktop.png");
                if (args.Length == 0) await CheckAudio(main, root);
                main.WindowMode.IsChecked = true;
                if (main.SyncPanel.IsVisible) throw new InvalidOperationException("Unexpected sync panel for process audio");
                main.Windows.ItemsSource = new[] { new AudioWindow(0, -1, "播放器   ·   直播窗口测试") };
                main.Windows.SelectedIndex = 0;
                main.OpacitySlider.Value = 45;
                main.SizeSlider.Value = 36;
                main.BottomSlider.Value = 160;
                main.ShowCaptions.IsChecked = false;
                await Task.Delay(100);
                Save(main, "options.png");
                Console.WriteLine("Desktop passed.");
            }
            catch (Exception ex) { Console.Error.WriteLine(ex); Environment.ExitCode = 1; }
            finally { main.Close(); }
        };
        app.Run(main);
        return Environment.ExitCode;
    }

    static async Task CheckAudio(MainWindow main, string root)
    {
        var wav = File.ReadAllBytes(Path.Combine(root, "tools/speech/.cache/test_wavs/0.wav"));
        var dataStart = wav.AsSpan().IndexOf("data"u8) + 8;
        using var guard = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var token = guard.Token;
        var source = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var audio = new AudioSession();
        Stopwatch clock = new();
        double firstMs = 0;
        string text = "";
        audio.Listening += () => Console.WriteLine($"Recognizer ready at {clock.ElapsedMilliseconds} ms");
        audio.Caption += (s, final) =>
        {
            if (firstMs == 0) firstMs = clock.Elapsed.TotalMilliseconds;
            main.Dispatcher.BeginInvoke(() => main.Sample.Text = s);
            if (final) text += s;
        };
        var sync = new TabSync((int)main.DelaySlider.Value);
        var work = audio.RunAsync((push, t) => TabCapture.RunAsync(source.SetResult, () => {}, push, t, sync), token);
        var url = new Uri(await source.Task.WaitAsync(token));
        var host = url.GetLeftPart(UriPartial.Authority);
        using var socket = new ClientWebSocket();
        socket.Options.AddSubProtocol("ht." + url.Fragment[1..]);
        socket.Options.SetRequestHeader("Origin", host);
        await socket.ConnectAsync(new Uri("ws://" + url.Authority + "/audio"), token);
        var command = new byte[64];
        var message = await socket.ReceiveAsync(command.AsMemory(), token);
        if (System.Text.Encoding.UTF8.GetString(command, 0, message.Count) != "delay:450")
            throw new InvalidDataException("Wrong delay sent");
        // Simulate time spent selecting a tab while the model starts on another thread.
        await Task.Delay(2500, token);
        await socket.SendAsync("start:sync"u8.ToArray(), WebSocketMessageType.Text, true, token);
        Memory("Connected");
        clock.Start();
        int packets = 0;
        for (int i = 0; i < 2; i++)
        {
            for (int n = dataStart; n < wav.Length + 32000; n += 1280)
            {
                var packet = new byte[1280];
                if (n < wav.Length) Buffer.BlockCopy(wav, n, packet, 0, Math.Min(wav.Length - n, 1280));
                await socket.SendAsync(packet, WebSocketMessageType.Binary, true, token);
                int delay = (int)(++packets * 40 - clock.ElapsedMilliseconds);
                if (delay > 0) await Task.Delay(delay, token);
            }
            Memory("Streaming");
        }
        await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "", token);
        await work;
        Memory("Stopped");
        Console.WriteLine($"First partial {firstMs:F0} ms from capture. Final text {text}.");
        if (!text.Contains("研究感兴趣")) throw new InvalidDataException("Unexpected text");
    }

    static void Memory(string when)
    {
        using var p = Process.GetCurrentProcess();
        Console.WriteLine($"{when}: WS {p.WorkingSet64 / 1048576d:F1} MiB, Private {p.PrivateMemorySize64 / 1048576d:F1} MiB, peak WS {p.PeakWorkingSet64 / 1048576d:F1} MiB. CPU {p.TotalProcessorTime.TotalSeconds:F2} s");
    }

    static void Save(Window view, string name)
    {
        view.UpdateLayout();
        double scale = VisualTreeHelper.GetDpi(view).DpiScaleX;
        var bmp = new RenderTargetBitmap((int)(view.ActualWidth * scale), (int)(view.ActualHeight * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        bmp.Render(view);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bmp));
        using var dest = File.Create(name);
        encoder.Save(dest);
    }
}
