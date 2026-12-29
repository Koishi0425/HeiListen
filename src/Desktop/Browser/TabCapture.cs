using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace HeiListen.Desktop.Browser;

internal record BrowserApp(string Name, string Exe)
{
    public static IEnumerable<BrowserApp> Installed()
    {
        foreach (var (name, file, folder) in new[] {
            ("Microsoft Edge", "msedge.exe", @"Microsoft\Edge\Application"),
            ("Google Chrome", "chrome.exe", @"Google\Chrome\Application"),
            ("Brave", "brave.exe", @"BraveSoftware\Brave-Browser\Application")
        })
        {
            string key = @"\SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\" + file;
            var candidates = new[] {
                Registry.GetValue("HKEY_CURRENT_USER" + key, "", null) as string,
                Registry.GetValue("HKEY_LOCAL_MACHINE" + key, "", null) as string,
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), folder, file),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), folder, file),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), folder, file)
            };
            foreach (var path in candidates)
            {
                if (path is null || !File.Exists(path.Trim('"'))) continue;
                yield return new(name, path.Trim('"'));
                break;
            }
        }
    }

    public void Open(string url)
    {
        using var process = Process.Start(new ProcessStartInfo(Exe) { UseShellExecute = false, ArgumentList = { url } });
    }
}

internal enum PlaybackMode { Original, Synchronized, Unsupported }

// One instance per sharing session. Only the latest slider value matters.
internal sealed class TabSync
{
    private readonly Channel<int> _updates = Channel.CreateBounded<int>(new BoundedChannelOptions(1)
    {
        SingleReader = true, SingleWriter = true, FullMode = BoundedChannelFullMode.DropOldest
    });

    public TabSync(int initialMs) => SetDelay(initialMs);
    public PlaybackMode Mode { get; internal set; }
    public void SetDelay(int milliseconds) => _updates.Writer.TryWrite(Math.Clamp(milliseconds, 0, 1500));
    internal async Task SendAsync(WebSocket socket, CancellationToken token)
    {
        await foreach (var delay in _updates.Reader.ReadAllAsync(token))
        {
            if (socket.State != WebSocketState.Open) return;
            var data = Encoding.UTF8.GetBytes(FormattableString.Invariant($"delay:{delay}"));
            await socket.SendAsync(data, WebSocketMessageType.Text, true, token);
        }
    }
}

// The page receives a new capability in the URL fragment for each session.
// Never expose arbitrary files, accept remote clients, or send transcripts back.
internal static class TabCapture
{
    public static async Task RunAsync(Action<string> open, Action connected, Action<float[]> samples, CancellationToken token,
                                      TabSync? sync = null)
    {
        token.ThrowIfCancellationRequested();
        using var listener = new HttpListener();
        string origin;
        for (int i = 0; ; ++i)
        {
            origin = "http://127.0.0.1:" + RandomNumberGenerator.GetInt32(18000, 48000);
            listener.Prefixes.Add(origin + "/");
            try { listener.Start(); break; }
            catch (HttpListenerException) when (i < 5) { listener.Prefixes.Clear(); }
        }

        var secret = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
        open(origin + "/#" + secret);
        using var waiting = CancellationTokenSource.CreateLinkedTokenSource(token);
        waiting.CancelAfter(TimeSpan.FromMinutes(3));
        Task? streaming = null;
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(token);
        try
        {
            while (streaming is not { IsCompleted: true })
            {
                var next = listener.GetContextAsync();
                if (streaming is not null && await Task.WhenAny(streaming, next) == streaming) break;
                var ctx = await next.WaitAsync(streaming == null ? waiting.Token : token).ConfigureAwait(false);
                var r = ctx.Request;
                var res = ctx.Response;
                var path = r.Url?.AbsolutePath;
                if (r.HttpMethod != "GET" || r.Headers["Host"] != origin[7..] ||
                    r.RemoteEndPoint is not { Address: var ip } || !IPAddress.IsLoopback(ip))
                {
                    res.StatusCode = 403;
                }
                else if (streaming == null && path == "/audio" && r.IsWebSocketRequest && r.Headers["Origin"] == origin &&
                         r.Headers["Sec-WebSocket-Protocol"] == "ht." + secret)
                {
                    var socket = (await ctx.AcceptWebSocketAsync("ht." + secret).WaitAsync(waiting.Token)).WebSocket;
                    streaming = StreamAsync(socket, connected, samples, sync ?? new TabSync(0), lifetime.Token);
                    continue;
                }
                else if (path is "/" or "/app.js" or "/style.css" or "/pcm.js")
                {
                    var file = path == "/" ? "/index.html" : path;
                    res.ContentType = (Path.GetExtension(file) switch
                    {
                        ".js" => "text/javascript",
                        ".css" => "text/css",
                        _ => "text/html"
                    }) + "; charset=utf-8";
                    res.Headers["Cache-Control"] = "no-store";
                    res.Headers["X-Content-Type-Options"] = "nosniff";
                    res.Headers["Referrer-Policy"] = "no-referrer";
                    res.Headers["Permissions-Policy"] = "microphone=(), camera=()";
                    res.Headers["Content-Security-Policy"] = "default-src 'none'; style-src 'self'; script-src 'self'; worker-src 'self'; connect-src " + origin.Replace("http:", "ws:") + "; frame-ancestors 'none'; base-uri 'none'";
                    using var content = typeof(TabCapture).Assembly.GetManifestResourceStream("Web" + file)
                        ?? throw new InvalidOperationException("未找到本地页面，请重新安装黑听助手。");
                    res.ContentLength64 = content.Length;
                    await content.CopyToAsync(res.OutputStream, token);
                }
                else res.StatusCode = 404;
                res.Close();
            }
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested && streaming == null)
        {
            throw new TimeoutException("连接浏览器超时，请重试。");
        }

        finally
        {
            lifetime.Cancel();
            if (streaming != null)
            {
                try { await streaming; }
                catch (Exception) when (token.IsCancellationRequested) { }
            }
            token.ThrowIfCancellationRequested();
        }
    }

    private static async Task StreamAsync(WebSocket socket, Action connected, Action<float[]> samples, TabSync sync, CancellationToken token)
    {
        using (socket)
        using (token.Register(socket.Abort))
        using (var sender = CancellationTokenSource.CreateLinkedTokenSource(token))
        {
            var outbound = sync.SendAsync(socket, sender.Token);
            var inbound = ReadAudioAsync(socket, connected, samples, sync, token);
            var done = await Task.WhenAny(outbound, inbound);
            if (done == outbound && outbound.IsFaulted) socket.Abort();
            sender.Cancel();
            try { await outbound; }
            catch (OperationCanceledException) when (sender.IsCancellationRequested) { }
            finally { await inbound; }
            if (socket.State == WebSocketState.CloseReceived)
                await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "", token);
        }
    }

    private static async Task ReadAudioAsync(WebSocket socket, Action connected, Action<float[]> samples, TabSync sync, CancellationToken token)
    {
        using (var picker = CancellationTokenSource.CreateLinkedTokenSource(token))
        {
            picker.CancelAfter(TimeSpan.FromMinutes(3));
            var buffer = new byte[4096];
            bool started = false;
            while (socket.State == WebSocketState.Open)
            {
                int size = 0;
                WebSocketReceiveResult msg;
                do
                {
                    try
                    {
                        msg = await socket.ReceiveAsync(new ArraySegment<byte>(buffer, size, buffer.Length - size), started ? token : picker.Token);
                    }
                    catch (OperationCanceledException) when (!token.IsCancellationRequested && picker.IsCancellationRequested)
                    {
                        throw new TimeoutException("等待选择标签页超时，请重新开始。");
                    }
                    if (msg.MessageType == WebSocketMessageType.Close) return;
                    size += msg.Count;
                    if (!msg.EndOfMessage && size == buffer.Length) throw InvalidFrame();
                }
                while (!msg.EndOfMessage);

                if (!started && msg.MessageType == WebSocketMessageType.Text)
                {
                    sync.Mode = Encoding.UTF8.GetString(buffer, 0, size) switch
                    {
                        "start" => PlaybackMode.Original,
                        "start:sync" => PlaybackMode.Synchronized,
                        "start:fallback" => PlaybackMode.Unsupported,
                        _ => throw InvalidFrame()
                    };
                    started = true;
                    connected();
                    continue;
                }
                if (!started || msg.MessageType != WebSocketMessageType.Binary || size != 1280) throw InvalidFrame();
                var pcm = new float[640];
                for (int i = 0; i < pcm.Length; ++i)
                    pcm[i] = BinaryPrimitives.ReadInt16LittleEndian(buffer.AsSpan(i * 2, 2)) / 32768f;
                samples(pcm);
            }
        }
    }

    private static InvalidDataException InvalidFrame() => new("音频数据异常，请重新选择标签页。");
}
