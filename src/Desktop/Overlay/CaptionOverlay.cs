using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Threading;
using Screen = System.Windows.Forms.Screen;

namespace HeiListen.Desktop.Overlay;

/// <summary>Mouse-transparent, non-activating captions for a single display.</summary>
public sealed class CaptionOverlay : Window
{
    private const string Example = "欢迎来到直播间，我们马上开始";
    private const int DisplayMs = 4800;
    private const int PreviewMs = 3200;
    private const int RaiseMs = 1500;

    private readonly DispatcherTimer _timer = new();
    private readonly TextBlock _text = new()
    {
        FontFamily = new FontFamily("Microsoft YaHei UI, Microsoft YaHei, Segoe UI"),
        FontWeight = FontWeights.Bold,
        Foreground = Brushes.White,
        TextAlignment = TextAlignment.Center,
        TextWrapping = TextWrapping.Wrap,
        LineStackingStrategy = LineStackingStrategy.BlockLineHeight
    };
    private readonly Border _panel = new()
    {
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Bottom
    };
    private readonly Run _previousRun = new() { Foreground = new SolidColorBrush(Color.FromRgb(210, 216, 225)) };
    private readonly Run _currentRun = new();
    private nint _handle;
    private string? _monitor;
    private double _bottom;
    private string _previous = "", _current = "";
    private long _expires, _previewUntil, _raiseAt;
    private bool _final, _enabled = true;

    public CaptionOverlay()
    {
        Title = "黑听助手 · 字幕";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Width = Height = 1;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowActivated = ShowInTaskbar = Focusable = IsHitTestVisible = false;
        Topmost = true;

        _text.Inlines.Add(_previousRun);
        _text.Inlines.Add(_currentRun);
        _panel.Child = new LastTwoLines(_text);
        Content = _panel;
        _timer.Tick += (_, _) => Refresh();
        Loaded += (_, _) => Refresh();
        DpiChanged += (_, _) => QueuePosition();
        Configure(26, 72, 0.72, null);
    }

    public void Configure(double fontSize, double bottomDip, double backgroundOpacity, string? monitorDevice)
    {
        _monitor = monitorDevice;
        _bottom = Math.Max(0, bottomDip);
        _text.FontSize = Math.Clamp(fontSize, 12, 96);
        _text.LineHeight = Math.Ceiling(_text.FontSize * 1.48);
        double x = Math.Ceiling(_text.FontSize * 0.74), y = Math.Ceiling(_text.FontSize * 0.30);
        _panel.Padding = new Thickness(x, y, x, y);
        _panel.CornerRadius = new CornerRadius(Math.Round(_text.FontSize * 0.45));
        byte alpha = (byte)Math.Round(Math.Clamp(backgroundOpacity, 0, 1) * 255);
        _panel.Background = new SolidColorBrush(Color.FromArgb(alpha, 10, 15, 23));
        Position();
    }

    public void SetCaption(string text, bool isFinal)
    {
        long now = Environment.TickCount64;
        string next = text.Trim();
        if (next.Length == 0)
        {
            _expires = _previewUntil = 0;
            _previous = _current = "";
        }
        else
        {
            if (now >= _expires)
                _previous = "";
            else if (_final)
                _previous = _current + "\n";

            // Cap layout work even when a recognizer never emits a sentence boundary.
            const int chunk = 256;
            int cut = Math.Max(0, (next.Length - 1) / chunk - 1) * chunk;
            if (cut > 0 && char.IsLowSurrogate(next[cut])) ++cut;
            _current = next[cut..];
            _expires = now + DisplayMs;
        }
        _final = isFinal;
        Refresh();
    }

    public void SetEnabled(bool enabled)
    {
        _enabled = enabled;
        _previewUntil = 0;
        Refresh();
    }

    public void Preview()
    {
        _previewUntil = Environment.TickCount64 + PreviewMs;
        Refresh();
    }

    private void Refresh()
    {
        if (_handle == 0) return;
        _timer.Stop();
        long now = Environment.TickCount64;
        bool preview = now < _previewUntil;
        if (!preview && (!_enabled || now >= _expires))
        {
            if (IsVisible) Hide();
            if (_currentRun.Text.Length != 0) _previousRun.Text = _currentRun.Text = "";
            return;
        }

        string previous = preview ? "" : _previous;
        string current = preview ? Example : _current;
        if (_previousRun.Text != previous) _previousRun.Text = previous;
        if (_currentRun.Text != current) _currentRun.Text = current;
        if (!IsVisible)
        {
            Position();
            Show();
        }

        // Full-screen borderless apps may raise themselves above other TOPMOST windows.
        // Reassert only while there is text, without moving focus or injecting into apps.
        if (now >= _raiseAt)
        {
            SetWindowPos(_handle, TopmostHandle, 0, 0, 0, 0, NoActivate | NoMove | NoSize);
            _raiseAt = now + RaiseMs;
        }
        long next = Math.Min(_raiseAt, preview ? _previewUntil : _expires);
        _timer.Interval = TimeSpan.FromMilliseconds(Math.Max(1, next - now));
        _timer.Start();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _handle = new WindowInteropHelper(this).Handle;
        int style = GetWindowLong(_handle, ExtendedStyle);
        SetWindowLong(_handle, ExtendedStyle, style | Transparent | NoActivation | ToolWindow);
        HwndSource.FromHwnd(_handle)?.AddHook(MonitorMessages);
        Position();
    }

    private nint MonitorMessages(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (message == DisplayChanged) QueuePosition();
        return 0;
    }

    private void QueuePosition() => Dispatcher.BeginInvoke(DispatcherPriority.Loaded, Position);

    private void Position()
    {
        if (_handle == 0) return;
        Screen? screen = Screen.AllScreens.FirstOrDefault(s => s.DeviceName == _monitor) ?? Screen.PrimaryScreen;
        if (screen == null) return;
        var bounds = screen.Bounds;

        // Screen.Bounds is in virtual desktop pixels. The DPI change callback performs
        // a second placement with the destination DPI after crossing monitor boundaries.
        double scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        int width = (int)Math.Min(bounds.Width * 0.88, Math.Ceiling(34 * _text.FontSize * scale));
        int height = (int)Math.Ceiling((2 * _text.LineHeight + 2 * _panel.Padding.Top) * scale);
        int margin = (int)Math.Clamp(_bottom * scale, 0, Math.Max(0, bounds.Height - height));
        SetWindowPos(_handle, TopmostHandle, bounds.X + (bounds.Width - width) / 2,
                     bounds.Bottom - margin - height, width, height, NoActivate);
    }

    protected override void OnClosed(EventArgs e)
    {
        _timer.Stop();
        _handle = 0;
        base.OnClosed(e);
    }

    // Let WPF handle Chinese line breaking and mixed text. Anchor new text to
    // the bottom and clip only complete lines; no scrollbars or scroll animations.
    private sealed class LastTwoLines : Decorator
    {
        private readonly TextBlock _block;

        internal LastTwoLines(TextBlock block)
        {
            Child = _block = block;
            ClipToBounds = true;
            Effect = new DropShadowEffect
            {
                Color = Colors.Black, Opacity = 0.92, BlurRadius = 3, ShadowDepth = 1, Direction = 270
            };
        }

        protected override Size MeasureOverride(Size constraint)
        {
            _block.Measure(new Size(constraint.Width, double.PositiveInfinity));
            return new Size(_block.DesiredSize.Width, Math.Min(2 * _block.LineHeight, _block.DesiredSize.Height));
        }

        protected override Size ArrangeOverride(Size size)
        {
            double height = _block.DesiredSize.Height;
            _block.Arrange(new Rect(0, size.Height - height, size.Width, height));
            return size;
        }
    }

    private static readonly nint TopmostHandle = new(-1);
    private const int ExtendedStyle = -20, Transparent = 0x20, NoActivation = 0x08000000, ToolWindow = 0x80;
    private const int NoActivate = 0x10, NoMove = 0x02, NoSize = 0x01, DisplayChanged = 0x007e;

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    private static extern int GetWindowLong(nint hwnd, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongW")]
    private static extern int SetWindowLong(nint hwnd, int index, int value);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(nint hwnd, nint after, int x, int y, int width, int height, int flags);
}
