using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using HeiListen.Desktop.Overlay;
using Screen = System.Windows.Forms.Screen;

internal static class Program
{
    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    private static extern int GetWindowLong(nint hwnd, int index);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(nint hwnd, out NativeRect rect);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left, Top, Right, Bottom;
    }

    [DllImport("user32.dll")]
    private static extern nint WindowFromPoint(System.Drawing.Point point);

    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();

    [STAThread]
    private static void Main()
    {
        var app = new Application();
        var overlay = new CaptionOverlay();
        overlay.Show();
        app.Dispatcher.Invoke(() => {}, DispatcherPriority.ApplicationIdle);
        if (overlay.IsVisible) throw new InvalidOperationException("Expected no visible captions");
        overlay.Preview();
        SaveImage(overlay, "preview");
        nint hwnd = new WindowInteropHelper(overlay).Handle;
        int flags = GetWindowLong(hwnd, -20);
        if ((flags & 0x080800a8) != 0x080800a8 || GetForegroundWindow() == hwnd)
            throw new InvalidOperationException($"Activation or transparency flags: {flags:x8}");
        overlay.SetEnabled(false);
        if (overlay.IsVisible) throw new InvalidOperationException("Hide");
        overlay.SetCaption("欢迎来到今天的直播间", true);
        overlay.SetCaption("我们先从大家最关心的问题说起", false);
        if (overlay.IsVisible) throw new InvalidOperationException("Hidden while disabled");
        overlay.SetEnabled(true);
        SaveImage(overlay, "context");
        foreach (var screen in Screen.AllScreens)
        {
            overlay.Configure(34, 90, 0.80, screen.DeviceName);
            overlay.SetCaption("现在是一段测试内容，跨越三行后保留最后两行。当大家在 Windows 上开着全屏的游戏时，同样可以看到浏览器里正在直播的内容，我们来看看今天的天气怎么样，最后一行也要显示完整。", false);
            SaveImage(overlay, "long");
            GetWindowRect(hwnd, out var rect);
            double scale = VisualTreeHelper.GetDpi(overlay).DpiScaleX;
            Console.WriteLine($"{screen.DeviceName} DPI {96 * scale} bounds {screen.Bounds} overlay {rect.Left},{rect.Top} - {rect.Right},{rect.Bottom}");
            if (Math.Abs(rect.Left + rect.Right - screen.Bounds.Left - screen.Bounds.Right) > 1 ||
                Math.Abs(rect.Bottom + 90 * scale - screen.Bounds.Bottom) > 1)
                throw new InvalidOperationException("Caption not centered at the requested position");
            if (WindowFromPoint(new((rect.Left + rect.Right) / 2, (rect.Top + rect.Bottom) / 2)) == hwnd)
                throw new InvalidOperationException("Caption intercepts mouse hit tests");
        }
        overlay.SetCaption("", false);
        if (overlay.IsVisible) throw new InvalidOperationException("Clear");
        overlay.Close();
        Console.WriteLine("Overlay passed");
    }

    private static void SaveImage(CaptionOverlay overlay, string name)
    {
        overlay.Dispatcher.Invoke(() => {}, DispatcherPriority.ApplicationIdle);
        if (!overlay.IsVisible) throw new InvalidOperationException(name);
        var dpi = VisualTreeHelper.GetDpi(overlay);
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(overlay.ActualWidth * dpi.DpiScaleX),
            (int)Math.Ceiling(overlay.ActualHeight * dpi.DpiScaleY), 96 * dpi.DpiScaleX, 96 * dpi.DpiScaleY, PixelFormats.Pbgra32);
        bitmap.Render(overlay);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(Path.Combine(AppContext.BaseDirectory, name + ".png"));
        encoder.Save(stream);
    }
}
