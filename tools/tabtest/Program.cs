// An in-process stand-in for app.js. No browser or external service is opened.
using System.Buffers.Binary;
using System.Net;
using System.Net.WebSockets;
using System.Threading.Channels;
using HeiListen.Desktop.Browser;

using var http = new HttpClient(new HttpClientHandler { UseProxy = false });
foreach (var mode in new[] { "stream", "cancel-http", "cancel-ws", "cancel-audio", "early", "short", "sync", "fallback" })
{
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
    var token = timeout.Token;
    using var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
    var page = new TaskCompletionSource<Uri>(TaskCreationOptions.RunContinuationsAsynchronously);
    var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var chunks = Channel.CreateUnbounded<float[]>();
    var sync = new TabSync(mode is "sync" or "fallback" ? 450 : 0);
    var server = TabCapture.RunAsync(s => page.SetResult(new Uri(s)), () => started.SetResult(),
        samples => chunks.Writer.TryWrite(samples), stop.Token, sync);
    try
    {
        if (await Task.WhenAny(page.Task, server) == server) await server;
        var url = await page.Task.WaitAsync(token);
        var origin = url.GetLeftPart(UriPartial.Authority);
        var protocol = "ht." + url.Fragment[1..];
        var endpoint = new UriBuilder(url) { Scheme = "ws", Fragment = "", Path = "/audio" }.Uri;
        Check(IPAddress.IsLoopback(IPAddress.Parse(url.Host)) && protocol.Length == 51, "session URL");
        if (mode == "cancel-http")
        {
            await Cancel();
            continue;
        }

        if (mode == "stream")
        {
            await Resource("/", "text/html", "app.js");
            await Resource("/app.js", "text/javascript", "getDisplayMedia");
            await Resource("/style.css", "text/css", "body");
            using var unknown = await http.GetAsync(origin + "/unknown", token);
            Check(unknown.StatusCode == HttpStatusCode.NotFound, "unknown resource");
            await Denied("http://localhost:1", protocol);
            await Denied(origin, protocol[..^1] + (protocol[^1] == 'A' ? 'B' : 'A'));
            Console.WriteLine("PASS resources, origin and token checks");
        }

        using var ws = Client(origin, protocol);
        await ws.ConnectAsync(endpoint, token);
        Check(ws.SubProtocol == protocol && !started.Task.IsCompleted, "WebSocket handshake");
        if (mode == "cancel-ws")
        {
            await Cancel();
            continue;
        }
        async Task CheckDelay(int expected)
        {
            var command = new byte[64];
            var frame = await ws.ReceiveAsync(command.AsMemory(), token);
            Check(frame.MessageType == WebSocketMessageType.Text && frame.EndOfMessage &&
                  System.Text.Encoding.UTF8.GetString(command, 0, frame.Count) == $"delay:{expected}", "delay update");
        }
        await CheckDelay(mode is "sync" or "fallback" ? 450 : 0);
        if (mode == "stream")
        {
            // The browser loads this worklet only after the user selects a tab.
            await Resource("/pcm.js", "text/javascript", "registerProcessor");
            await Denied(origin, protocol); // one browser per session
            Console.WriteLine("PASS post-handshake worklet and single active client");
        }
        if (mode != "early")
        {
            var message = mode switch { "sync" => "start:sync", "fallback" => "start:fallback", _ => "start" };
            await ws.SendAsync(System.Text.Encoding.UTF8.GetBytes(message).AsMemory(), WebSocketMessageType.Text, true, token);
            await started.Task.WaitAsync(token);
            Check(sync.Mode == (mode switch { "sync" => PlaybackMode.Synchronized, "fallback" => PlaybackMode.Unsupported, _ => PlaybackMode.Original }), "playback mode");
            if (mode == "sync")
            {
                foreach (var ms in new[] { 550, 350, 0, 450, 1500, 9000, -10 })
                {
                    sync.SetDelay(ms);
                    await CheckDelay(Math.Clamp(ms, 0, 1500));
                }
                Console.WriteLine("PASS initial and live delay updates, bounds");
            }
            if (mode == "fallback") Console.WriteLine("PASS no suppression, original audio retained");
        }
        if (mode == "cancel-audio")
        {
            await Cancel();
            continue;
        }

        byte[] pcm = new byte[1280];
        for (int i = 0; i < 640; i++)
            BinaryPrimitives.WriteInt16LittleEndian(pcm.AsSpan(i * 2), Value(i));
        if (mode is "early" or "short")
        {
            await ws.SendAsync(pcm.AsMemory(0, mode == "short" ? 1279 : 1280), WebSocketMessageType.Binary, true, token);
            try { await server.WaitAsync(token); throw new Exception("Unexpected PCM accepted"); }
            catch (InvalidDataException) { }
            Check(!chunks.Reader.TryRead(out _), "invalid PCM reached callback");
            Console.WriteLine($"PASS {mode} PCM rejected");
            continue;
        }
        await ws.SendAsync(pcm.AsMemory(0, 101), WebSocketMessageType.Binary, false, token);
        await ws.SendAsync(pcm.AsMemory(101), WebSocketMessageType.Binary, true, token);
        await ws.SendAsync(pcm.AsMemory(), WebSocketMessageType.Binary, true, token);
        for (int n = 0; n < 2; n++)
        {
            float[] samples = await chunks.Reader.ReadAsync(token);
            Check(samples.Length == 640, "40 ms block size");
            for (int i = 0; i < 640; i++)
                Check(samples[i] == Value(i) / 32768f, "little-endian mono PCM16 conversion");
        }
        await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "", token);
        await server.WaitAsync(token);
        Console.WriteLine("PASS start, fragmented and complete PCM frames, clean stop");

        async Task Resource(string path, string type, string marker)
        {
            using var response = await http.GetAsync(origin + path, token);
            response.EnsureSuccessStatusCode();
            var body = await response.Content.ReadAsStringAsync(token);
            Check(response.Content.Headers.ContentType?.MediaType == type && body.Contains(marker)
                && !body.Contains(url.Fragment[1..]), "resource " + path);
        }

        async Task Denied(string from, string key)
        {
            using var denied = Client(from, key);
            try { await denied.ConnectAsync(endpoint, token); }
            catch (WebSocketException) when (!token.IsCancellationRequested) { return; }
            throw new Exception("Unexpected connection accepted");
        }

        async Task Cancel()
        {
            stop.Cancel();
            try { await server.WaitAsync(TimeSpan.FromSeconds(2)); }
            catch (OperationCanceledException) when (server.IsCanceled) { }
            Check(server.IsCanceled, mode);
            Console.WriteLine($"PASS {mode}");
        }
    }
    finally
    {
        stop.Cancel();
    }
}

static ClientWebSocket Client(string origin, string protocol)
{
    var client = new ClientWebSocket();
    client.Options.Proxy = null;
    client.Options.SetRequestHeader("Origin", origin);
    client.Options.AddSubProtocol(protocol);
    return client;
}

static short Value(int index) => index switch { 0 => short.MinValue, 1 => short.MaxValue, _ => (short)(index - 320) };

static void Check(bool success, string message)
{
    if (!success) throw new Exception("Check failed: " + message);
}
