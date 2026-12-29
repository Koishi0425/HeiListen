using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using HeiListen.Capture;

namespace HeiListen.Desktop;

internal record AudioWindow(nint Handle, int ProcessId, string Label)
{
    public static List<AudioWindow> Enumerate()
    {
        var items = new List<AudioWindow>();
        var title = new StringBuilder(512);
        EnumWindows((hwnd, _) =>
        {
            if (!IsWindowVisible(hwnd) || GetWindow(hwnd, 4) != 0 || (GetWindowLong(hwnd, -20) & 0x80) != 0) return true;
            if (DwmGetWindowAttribute(hwnd, 14, out int cloaked, 4) == 0 && cloaked != 0) return true;
            GetWindowThreadProcessId(hwnd, out int pid);
            if (pid == Environment.ProcessId || pid < 1 || GetWindowText(hwnd, title, title.Capacity) == 0) return true;
            try
            {
                using var process = Process.GetProcessById(pid);
                string name = process.ProcessName;
                if (name is "ShellExperienceHost" or "TextInputHost" or "ShellHost" or "StartMenuExperienceHost"
                    || title.ToString() == "Program Manager") return true;
                var pretty = name switch { "msedge" => "Edge", "chrome" => "Chrome", "firefox" => "Firefox", _ => name };
                items.Add(new(hwnd, pid, pretty + "   ·   " + title));
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or ArgumentException or InvalidOperationException) { }
            return true;
        }, 0);
        return items;
    }

    public async Task CaptureAsync(Action<float[]> onSamples, CancellationToken cancellation)
    {
        using var watch = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        bool Valid() => GetWindowThreadProcessId(Handle, out int pid) != 0 && pid == ProcessId;
        if (!Valid()) throw new InvalidOperationException("所选窗口已关闭，请刷新后重新选择。");
        var capture = ProcessLoopback.RunAsync(ProcessId, onSamples, watch.Token);
        while (!capture.IsCompleted)
        {
            if (await Task.WhenAny(capture, Task.Delay(750, watch.Token)).ConfigureAwait(false) == capture) break;
            if (watch.IsCancellationRequested || !Valid())
            {
                watch.Cancel();
                break;
            }
        }
        try { await capture.ConfigureAwait(false); }
        catch (OperationCanceledException) when (!cancellation.IsCancellationRequested && watch.IsCancellationRequested) { }
    }

    private delegate bool EnumProc(nint handle, nint context);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumProc callback, nint data);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint handle);
    [DllImport("user32.dll")] private static extern nint GetWindow(nint handle, int command);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint handle, out int pid);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(nint handle, StringBuilder buffer, int max);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] private static extern int GetWindowLong(nint handle, int index);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(nint handle, int attribute, out int value, int length);
}
