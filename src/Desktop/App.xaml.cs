using System;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace HeiListen.Desktop;

public partial class App : Application
{
    private EventWaitHandle? _show;
    private RegisteredWaitHandle? _registration;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        // A small mostly static surface does not need a dedicated Direct3D device.
        RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;
        Environment.CurrentDirectory = AppContext.BaseDirectory;
        if (e.Args is ["--self-test"])
        {
            // Exercise the packaged native libraries and model without opening
            // a window, acquiring audio or interacting with a running instance.
            try
            {
                using var recognizer = new HeiListen.Speech.StreamingRecognizer(
                    Path.Combine(AppContext.BaseDirectory, "models", "zh-14m"));
                recognizer.Accept(new float[16000]);
                recognizer.Finish();
                Shutdown(0);
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine(ex);
                Shutdown(1);
            }
            return;
        }
        _show = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\Heiting.Ui.6BBF9F00", out bool first);
        if (!first)
        {
            _show.Set();
            Shutdown();
            return;
        }
        var window = new MainWindow();
        MainWindow = window;
        window.Show();
        _registration = ThreadPool.RegisterWaitForSingleObject(_show,
            (_, _) => Dispatcher.BeginInvoke(window.RestoreWindow), null, Timeout.Infinite, false);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _registration?.Unregister(null);
        _show?.Dispose();
        base.OnExit(e);
    }
}
