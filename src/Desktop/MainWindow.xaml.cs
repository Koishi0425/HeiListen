using System;
using System.ComponentModel;
using System.Linq;
using System.Net;
using System.Net.WebSockets;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using HeiListen.Desktop.Browser;
using HeiListen.Desktop.Overlay;
using Forms = System.Windows.Forms;

namespace HeiListen.Desktop;

public partial class MainWindow : Window
{
    private const string PreviewText = "欢迎来到直播间，我们马上开始";
    private readonly CaptionOverlay _overlay;
    private readonly DispatcherTimer _pulse = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private readonly Forms.NotifyIcon _tray;
    private readonly Forms.ToolStripMenuItem _toggle, _stop;
    private readonly System.Drawing.Icon _icon;
    private bool _ready, _listening, _closed, _hotkey;
    private long _lastText;
    private CancellationTokenSource? _stopSource;
    private AudioSession? _session;
    private TabSync? _sync;
    private bool IsTab => TabMode.IsChecked == true;
    private record MonitorChoice(string Name, string Device);

    public MainWindow()
    {
        InitializeComponent();
        Height = Math.Min(Height, SystemParameters.WorkArea.Height - 12);
        _overlay = new CaptionOverlay();
        var options = Preferences.Load();
        SizeSlider.Value = options.Size;
        BottomSlider.Value = options.Bottom;
        OpacitySlider.Value = options.Opacity;
        DelaySlider.Value = options.DelayMs;
        PopulateMonitors(options.Screen);
        var apps = BrowserApp.Installed().ToList();
        Browsers.ItemsSource = apps;
        Browsers.SelectedItem = apps.Find(a => a.Name == options.Browser) ?? apps.FirstOrDefault();
        if (options.UseWindow || apps.Count == 0) WindowMode.IsChecked = true;
        else TabMode.IsChecked = true;

        using var resource = Application.GetResourceStream(new Uri("App.ico", UriKind.Relative))!.Stream;
        _icon = new System.Drawing.Icon(resource, 32, 32);
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("打开黑听助手", null, (_, _) => RestoreWindow());
        _toggle = new Forms.ToolStripMenuItem("显示悬浮字幕", null, (_, _) => Toggle()) { Checked = true };
        menu.Items.Add(_toggle);
        _stop = new Forms.ToolStripMenuItem("停止转写", null, (_, _) => Stop()) { Enabled = false };
        menu.Items.Add(_stop);
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("退出", null, (_, _) => Close());
        _tray = new Forms.NotifyIcon { Text = "黑听助手", Icon = _icon, ContextMenuStrip = menu, Visible = true };
        _tray.MouseClick += (_, e) => { if (e.Button == Forms.MouseButtons.Left) RestoreWindow(); };

        _ready = true;
        ConfigureSource();
        ApplyStyle();
        _pulse.Tick += (_, _) => UpdateSignal();
        Loaded += (_, _) => _overlay.Show();
        StateChanged += (_, _) => { if (WindowState == WindowState.Minimized) Hide(); };
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var handle = new WindowInteropHelper(this).Handle;
        HwndSource.FromHwnd(handle)?.AddHook(WindowMessage);
        foreach (var key in new[] { 'H', 'J', 'Y' })
        {
            if (!RegisterHotKey(handle, 1, 0x4003, key)) continue; // Ctrl + Alt, MOD_NOREPEAT
            _hotkey = true;
            Shortcut.Text = $"Ctrl + Alt + {key}   显示 / 隐藏字幕";
            break;
        }
        if (!_hotkey) Shortcut.Text = "快捷键被占用，可从托盘切换字幕";
        int corners = 2;
        DwmSetWindowAttribute(handle, 33, ref corners, 4);
    }

    private nint WindowMessage(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (message == 0x0312 && wParam == 1)
        {
            Toggle();
            handled = true;
        }
        if (message == 0x007e)
            Dispatcher.BeginInvoke(() => PopulateMonitors((Monitors.SelectedItem as MonitorChoice)?.Device));
        return 0;
    }

    private void PopulateMonitors(string? selected)
    {
        var screens = Forms.Screen.AllScreens
            .Select((s, index) => new MonitorChoice(
                (s.Primary ? "主显示器" : $"显示器 {index + 1}") + $"   ·   {s.Bounds.Width} × {s.Bounds.Height}", s.DeviceName))
            .ToArray();
        Monitors.ItemsSource = screens;
        Monitors.SelectedItem = screens.FirstOrDefault(s => s.Device == selected)
            ?? screens.FirstOrDefault(s => s.Device == Forms.Screen.PrimaryScreen?.DeviceName);
    }

    internal void RestoreWindow()
    {
        if (_closed) return;
        Show();
        WindowState = WindowState.Normal;
        Activate();
    }

    private void Toggle() => ShowCaptions.IsChecked = ShowCaptions.IsChecked != true;
    private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void Close_Click(object sender, RoutedEventArgs e) => Close();
    private void Preview_Click(object sender, RoutedEventArgs e) => _overlay.Preview();

    private void VisibilityChanged(object sender, RoutedEventArgs e)
    {
        if (!_ready) return;
        bool enabled = ShowCaptions.IsChecked == true;
        _overlay.SetEnabled(enabled);
        _toggle.Checked = enabled;
    }

    private void StyleChanged(object sender, RoutedEventArgs e)
    {
        if (_ready) ApplyStyle();
    }

    private void ApplyStyle()
    {
        double size = SizeSlider.Value, bottom = BottomSlider.Value, opacity = OpacitySlider.Value;
        SizeReading.Text = $"{size:0}";
        BottomReading.Text = $"{bottom:0} px";
        OpacityReading.Text = $"{opacity:0}%";
        Sample.FontSize = Math.Round(18 * size / 26);
        SampleBorder.Margin = new Thickness(12, 0, 12, 9 + bottom * 0.12);
        SampleBorder.Background = new SolidColorBrush(Color.FromArgb((byte)Math.Round(2.55 * opacity), 10, 15, 23));
        _overlay.Configure(size, bottom, opacity / 100, (Monitors.SelectedItem as MonitorChoice)?.Device);
    }

    private void ModeChanged(object sender, RoutedEventArgs e)
    {
        if (_ready) ConfigureSource();
    }

    private void DelayChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_ready) return;
        if (_sync?.Mode == PlaybackMode.Synchronized) _sync.SetDelay((int)e.NewValue);
        RefreshSync();
    }

    private void RefreshSync()
    {
        SyncPanel.Visibility = IsTab ? Visibility.Visible : Visibility.Collapsed;
        DelaySlider.IsEnabled = _sync == null || _sync.Mode == PlaybackMode.Synchronized;
        DelaySlider.Opacity = DelaySlider.IsEnabled ? 1 : .55;
        DelayReading.Text = _sync?.Mode == PlaybackMode.Unsupported ? "原声" : $"{DelaySlider.Value:0} ms";
        SyncHint.Text = _sync?.Mode switch
        {
            PlaybackMode.Unsupported => "浏览器未启用声音补偿，当前保留原声，字幕仍可使用。",
            PlaybackMode.Original when _listening => "正在使用原声。如需补偿，请停止后调大数值并重新共享。",
            _ when DelaySlider.Value == 0 && _sync == null => "使用浏览器原声。若字幕比声音慢，请调大数值后再共享。",
            _ => "字幕比声音慢就调大，字幕抢先就调小。仅影响所选标签页。"
        };
    }

    private void ConfigureSource()
    {
        Browsers.Visibility = IsTab ? Visibility.Visible : Visibility.Collapsed;
        Windows.Visibility = RefreshButton.Visibility = IsTab ? Visibility.Collapsed : Visibility.Visible;
        if (!IsTab) RefreshWindows();
        else Windows.ItemsSource = null;
        Idle();
    }

    private void Refresh_Click(object sender, RoutedEventArgs e)
    {
        RefreshWindows();
        Idle();
    }

    private void RefreshWindows()
    {
        var previous = Windows.SelectedItem as AudioWindow;
        var items = AudioWindow.Enumerate();
        Windows.ItemsSource = items;
        Windows.SelectedItem = items.FirstOrDefault(w => w.Handle == previous?.Handle && w.ProcessId == previous.ProcessId)
                               ?? items.FirstOrDefault(w => w.Label.StartsWith("Edge")) ?? items.FirstOrDefault();
    }

    private void WindowSelected(object sender, SelectionChangedEventArgs e)
    {
        if (_ready && !IsTab && _session == null) ActionButton.IsEnabled = Windows.SelectedItem is AudioWindow;
    }

    private void SetState(string label, string color)
    {
        StateLabel.Text = label;
        Dot.Fill = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color)!);
        _tray.Text = "黑听助手 · " + label;
    }

    private void Idle(string? error = null)
    {
        _sync = null;
        RefreshSync();
        _pulse.Stop();
        _listening = false;
        _stop.Enabled = false;
        _overlay.SetCaption("", true);
        Status.Text = "字幕预览";
        Sample.Text = PreviewText;
        Modes.IsEnabled = RefreshButton.IsEnabled = Windows.IsEnabled = Browsers.IsEnabled = true;
        ActionLabel.Text = IsTab ? "选择标签页" : "开始转写";
        ActionIcon.Text = IsTab ? "\uE8A7" : "\uE768";
        ActionButton.Background = (Brush)FindResource("Accent");
        ActionButton.Foreground = Brushes.White;
        ActionButton.IsEnabled = IsTab ? Browsers.SelectedItem is BrowserApp : Windows.SelectedItem is AudioWindow;
        SetState(error == null ? "未开始" : "连接中断", error == null ? "#A6ADC1" : "#D44353");
        Tip.Foreground = error == null ? (Brush)FindResource("Muted") : Brushes.Firebrick;
        Tip.Text = error ?? (IsTab
            ? (ActionButton.IsEnabled ? "只听选中的标签页。请在浏览器弹窗中勾选「共享标签页音频」。" : "未找到支持的浏览器，请用「应用窗口」模式。")
            : (ActionButton.IsEnabled ? "采集所选应用的声音。同一浏览器的多个标签页可能会混音。" : "没有可用窗口。请打开播放器或直播窗口后点击刷新。"));
    }

    private void UpdateSignal()
    {
        if (!_listening || _session == null) return;
        bool signal = _session.HasSignal;
        string label = signal ? "转写中" : "等待声音";
        if (StateLabel.Text != label) SetState(label, signal ? "#17AA79" : "#E6A43C");
        if (Environment.TickCount64 - _lastText > 4800)
            Sample.Text = signal ? "正在聆听…" : "等待播放声音…";
    }

    private void Stop()
    {
        if (_stopSource == null) return;
        ActionButton.IsEnabled = _stop.Enabled = false;
        _stopSource.Cancel();
    }

    private async void Action_Click(object sender, RoutedEventArgs e)
    {
        if (_session != null) { Stop(); return; }
        var browser = Browsers.SelectedItem as BrowserApp;
        var window = Windows.SelectedItem as AudioWindow;
        if (IsTab ? browser == null : window == null) return;

        var current = _session = new AudioSession();
        using var cancel = _stopSource = new CancellationTokenSource();
        Modes.IsEnabled = Windows.IsEnabled = Browsers.IsEnabled = RefreshButton.IsEnabled = false;
        _stop.Enabled = true;
        _overlay.SetCaption("", true);
        ActionLabel.Text = IsTab ? "取消" : "停止转写";
        ActionIcon.Text = "\uE71A";
        ActionButton.Background = new SolidColorBrush(Color.FromRgb(255, 237, 239));
        ActionButton.Foreground = new SolidColorBrush(Color.FromRgb(181, 49, 66));
        Tip.Foreground = (Brush)FindResource("Muted");
        Tip.Text = IsTab ? "请在浏览器中选择目标标签页，并共享该标签页的音频。" : "采集所选应用的声音。同一浏览器的多个标签页可能会混音。";
        Status.Text = "实时字幕";
        Sample.Text = IsTab ? "等待选择标签页…" : "正在启动…";
        SetState(IsTab ? "等待共享" : "正在启动", "#E6A43C");

        void Post(Action action) => Dispatcher.BeginInvoke(() =>
        {
            if (!_closed && _session == current && !cancel.IsCancellationRequested) action();
        });

        current.Listening += () => Post(() =>
        {
            _listening = true;
            _lastText = 0;
            if (IsTab)
            {
                Tip.Text = "请保留共享页面。最小化黑听助手后，可在系统托盘中控制转写。";
                RefreshSync();
            }
            _pulse.Start();
            UpdateSignal();
        });
        current.Caption += (text, final) => Post(() =>
        {
            _lastText = Environment.TickCount64;
            _overlay.SetCaption(text, final);
            int limit = Math.Clamp((int)(390 / Sample.FontSize), 8, 32);
            Sample.Text = text.Length <= limit ? text : "…" + text[^(limit - 1)..];
        });

        string? error = null;
        try
        {
            if (IsTab)
            {
                _sync = new TabSync((int)DelaySlider.Value);
                RefreshSync();
                await current.RunAsync((push, token) => TabCapture.RunAsync(browser!.Open,
                    () => Post(() =>
                    {
                        Sample.Text = "正在启动…";
                        ActionLabel.Text = "停止转写";
                        RefreshSync();
                        SetState("正在启动", "#E6A43C");
                    }), push, token, _sync), cancel.Token);
            }
            else await current.RunAsync(window!.CaptureAsync, cancel.Token);
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
        catch (Exception ex)
        {
            error = ex switch
            {
                HttpListenerException => "无法建立本机连接，请重试或改用「应用窗口」。",
                WebSocketException => "浏览器已断开，请重新选择标签页。",
                COMException => "无法采集此应用的声音，请刷新窗口列表或尝试标签页模式。",
                DllNotFoundException => "缺少语音识别运行库，请重新解压完整程序。",
                Win32Exception => "无法打开浏览器或访问目标窗口，请重新选择。",
                _ => ex.Message
            };
        }
        finally
        {
            _session = null;
            _stopSource = null;
            if (!_closed) Idle(error);
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        _closed = true;
        _pulse.Stop();
        Stop();
        _overlay.Close();
        _tray.Visible = false;
        _tray.ContextMenuStrip?.Dispose();
        _tray.Dispose();
        _icon.Dispose();
        if (_hotkey) UnregisterHotKey(new WindowInteropHelper(this).Handle, 1);
        new Preferences
        {
            Size = SizeSlider.Value, Bottom = BottomSlider.Value, Opacity = OpacitySlider.Value,
            DelayMs = (int)DelaySlider.Value,
            Screen = (Monitors.SelectedItem as MonitorChoice)?.Device, UseWindow = !IsTab,
            Browser = (Browsers.SelectedItem as BrowserApp)?.Name
        }.Save();
        base.OnClosed(e);
    }

    [DllImport("user32.dll")] private static extern bool RegisterHotKey(nint hwnd, int id, uint modifiers, uint key);
    [DllImport("user32.dll")] private static extern bool UnregisterHotKey(nint hwnd, int id);
    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(nint hwnd, int attribute, ref int value, int length);
}
