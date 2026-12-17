using W = System.Windows;
using C = System.Windows.Controls;
using M = System.Windows.Media;
using System.Windows.Interop;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace GuiPilot;

// Created and driven exclusively by the tray STA. Hook callbacks only post refreshes.
internal sealed class Overlay : IDisposable
{
    private readonly Pilot pilot;
    private readonly string? logs;
    private readonly W.Window frame, pill;
    private readonly C.Grid glow = new();
    private readonly C.TextBlock label = new() { Foreground = M.Brushes.White, FontSize = 14,
        TextTrimming = W.TextTrimming.CharacterEllipsis, VerticalAlignment = W.VerticalAlignment.Center };
    private readonly C.TextBlock badge = new() { Foreground = Ink("#A6DAF8"), FontSize = 12,
        MaxWidth = 118, TextTrimming = W.TextTrimming.CharacterEllipsis, VerticalAlignment = W.VerticalAlignment.Center };
    private readonly System.Windows.Shapes.Ellipse dot = new() { Width = 9, Height = 9, Margin = new W.Thickness(5,0,11,0) };
    private readonly C.Button stop, resume, hide;
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(125) };
    private Notice? notice;
    private string state = "";
    private Rectangle work, bounds;
    private Point? offset, position;
    private long idleAt, previewUntil;
    private bool disposed, dismissed, wasPaused;
    internal bool Visible => !disposed && pill.IsVisible;
    internal bool ForegroundVisible => !disposed && frame.IsVisible;

    internal bool ContainsScreenPoint(Point point)
    {
        if (disposed || !pill.IsVisible) return false;
        var hwnd = Handle(pill);
        return hwnd != IntPtr.Zero && Native.GetWindowRect(hwnd, out var rect) && rect.ToRectangle().Contains(point);
    }

    private static M.SolidColorBrush Ink(string hex) => new((M.Color)M.ColorConverter.ConvertFromString(hex));

    private static W.Window Layer(bool transparent, string? logs)
    {
        var window = new W.Window
        {
            WindowStyle = W.WindowStyle.None, AllowsTransparency = true, Background = M.Brushes.Transparent,
            Topmost = true, ShowInTaskbar = false, ShowActivated = false, Focusable = false,
            ResizeMode = W.ResizeMode.NoResize, Width = 1, Height = 1, UseLayoutRounding = true,
            IsHitTestVisible = !transparent
        };
        window.SourceInitialized += (_, _) =>
        {
            var hwnd = Handle(window);
            const int noActivate = 0x08000000, toolWindow = 0x80, topmost = 8, passThrough = 0x20;
            var style = Native.GetWindowLong(hwnd, -20) | noActivate | toolWindow | topmost;
            Native.SetWindowLong(hwnd, -20, transparent ? style | passThrough : style & ~passThrough);
            if (!Native.SetWindowDisplayAffinity(hwnd, 0x11) && logs is not null)
                Program.Log(logs, new System.ComponentModel.Win32Exception(System.Runtime.InteropServices.Marshal.GetLastWin32Error(), "无法设置叠加层截屏隔离"));
            HwndSource.FromHwnd(hwnd).AddHook(PreventActivation);
        };
        return window;
    }

    private static IntPtr PreventActivation(IntPtr hwnd, int msg, IntPtr w, IntPtr l, ref bool handled)
    {
        if (msg != 0x21) return IntPtr.Zero;
        handled = true;
        return new IntPtr(3); // WM_MOUSEACTIVATE -> MA_NOACTIVATE, still dispatch the click
    }

    private static IntPtr Handle(W.Window layer) => new WindowInteropHelper(layer).Handle;

    internal Overlay(Pilot pilot, string? logs = null)
    {
        this.pilot = pilot;
        this.logs = logs;
        frame = Layer(true, logs);
        pill = Layer(false, logs);
        frame.Content = glow;
        var row = new C.DockPanel();
        pill.Content = new C.Border
        {
            CornerRadius = new W.CornerRadius(32), BorderThickness = new W.Thickness(1),
            BorderBrush = Ink("#8066CAFA"), Padding = new W.Thickness(10,3,6,3),
            Background = new M.LinearGradientBrush(Ink("#F3293C53").Color, Ink("#F6101729").Color, 75),
            Child = row
        };
        C.Button Control(string title, string color, Action action)
        {
            var button = new C.Button
            {
                Content = new C.Border { CornerRadius = new W.CornerRadius(18), Background = Ink(color),
                    Padding = new W.Thickness(12,5,12,5), Child = new C.TextBlock { Text = title,
                        Foreground = M.Brushes.White, FontWeight = W.FontWeights.SemiBold } },
                Cursor = System.Windows.Input.Cursors.Hand, Focusable = false, Margin = new W.Thickness(7,0,0,0),
                Background = M.Brushes.Transparent, BorderThickness = new W.Thickness(0), Padding = new W.Thickness(0),
                ClickMode = C.ClickMode.Press, VerticalAlignment = W.VerticalAlignment.Center
            };
            button.Click += (_, _) => action();
            C.DockPanel.SetDock(button, C.Dock.Right);
            row.Children.Add(button);
            return button;
        }
        hide = Control("隐藏", "#44546A", () => { dismissed = true; Clear(); });
        resume = Control("恢复", "#007969", () => { pilot.SetPaused(false); Clear(); });
        stop = Control("停止接管", "#D6314A", () => { pilot.SetPaused(true); Refresh(); });
        stop.ToolTip = "连按两下 Esc";
        C.DockPanel.SetDock(badge, C.Dock.Right);
        row.Children.Add(badge);
        row.Children.Add(dot);
        row.Children.Add(label);
        // ButtonBase handles the bubbling down event before it reaches the window.
        pill.MouseLeftButtonDown += (_, e) =>
        {
            if (!Native.GetCursorPos(out var p)) return;
            var rect = Native.Bounds(Handle(pill));
            offset = new Point(p.X - rect.X, p.Y - rect.Y);
            pill.CaptureMouse();
            e.Handled = true;
        };
        pill.MouseMove += (_, e) =>
        {
            if (offset is not Point d || !pill.IsMouseCaptured || !Native.GetCursorPos(out var p)) return;
            if (e.LeftButton != System.Windows.Input.MouseButtonState.Pressed) { pill.ReleaseMouseCapture(); return; }
            position = new Point(p.X - d.X, p.Y - d.Y);
            PlacePill();
        };
        pill.MouseLeftButtonUp += (_, _) => pill.ReleaseMouseCapture();
        pill.LostMouseCapture += (_, _) => offset = null;
        pill.SourceInitialized += (_, _) => HwndSource.FromHwnd(Handle(pill)).AddHook(HandlePress);
        timer.Tick += Tick;
    }

    // A non-activating HWND may not obtain WPF mouse capture. Route the actual
    // down coordinates, without depending on Mouse.DirectlyOver or forcing focus.
    private IntPtr HandlePress(IntPtr hwnd, int msg, IntPtr w, IntPtr l, ref bool handled)
    {
        if (msg != Native.LeftDown || disposed) return IntPtr.Zero;
        var xy = l.ToInt64();
        var local = HwndSource.FromHwnd(hwnd).CompositionTarget.TransformFromDevice.Transform(
            new W.Point((short)xy, (short)(xy >> 16)));
        if (pill.InputHitTest(local) is not W.DependencyObject hit) return IntPtr.Zero;
        foreach (var button in new[] { stop, resume, hide })
        {
            if (hit != button && !button.IsAncestorOf(hit)) continue;
            handled = true;
            button.RaiseEvent(new W.RoutedEventArgs(C.Button.ClickEvent, button));
            break;
        }
        return IntPtr.Zero;
    }

    private static void Pulse(W.UIElement element, bool enabled)
    {
        element.BeginAnimation(W.UIElement.OpacityProperty, enabled ?
            new DoubleAnimation(.52, 1, TimeSpan.FromSeconds(1.25))
            {
                AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever,
                EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
            } : null);
    }

    private void DrawFrame()
    {
        Place(frame, bounds);
        var scale = Math.Max(1, Native.GetDpiForWindow(Handle(frame)) / 96d);
        glow.Children.Clear();
        // Keep the stroke and feather in physical pixels, even on mixed-DPI desktops.
        glow.UseLayoutRounding = false;
        glow.Children.Add(new C.Border
        {
            BorderBrush = new M.LinearGradientBrush(Ink("#36E6FF").Color, Ink("#318AFF").Color, 50),
            BorderThickness = new W.Thickness(5 / scale)
        });
        void Edge(W.HorizontalAlignment x, W.VerticalAlignment y, double angle)
        {
            var brush = new M.LinearGradientBrush(Ink("#9427B8FF").Color, Ink("#0027B8FF").Color, angle);
            brush.GradientStops.Add(new M.GradientStop(Ink("#3027B8FF").Color, .38));
            glow.Children.Add(new C.Border
            {
                HorizontalAlignment = x, VerticalAlignment = y, Background = brush,
                Margin = new W.Thickness(5 / scale),
                Width = x == W.HorizontalAlignment.Stretch ? double.NaN : 22 / scale,
                Height = y == W.VerticalAlignment.Stretch ? double.NaN : 22 / scale
            });
        }
        Edge(W.HorizontalAlignment.Left, W.VerticalAlignment.Stretch, 0);
        Edge(W.HorizontalAlignment.Right, W.VerticalAlignment.Stretch, 180);
        Edge(W.HorizontalAlignment.Stretch, W.VerticalAlignment.Top, 90);
        Edge(W.HorizontalAlignment.Stretch, W.VerticalAlignment.Bottom, 270);
        Pulse(glow, true);
    }

    private static void Place(W.Window layer, Rectangle r)
    {
        var hwnd = new WindowInteropHelper(layer).EnsureHandle();
        void Move() => Native.SetWindowPos(hwnd, Native.Topmost, r.X, r.Y, r.Width, r.Height, Native.NoActivate);
        Move();
        if (!layer.IsVisible) layer.Show();
        // WPF can apply a suggested rectangle during WM_DPICHANGED or first show.
        if (Native.Bounds(hwnd) != r) Move();
    }

    private void PlacePill()
    {
        var small = state == "background";
        var monitor = Native.MonitorFromPoint(new Point(work.Left, work.Top), 2);
        var scale = Native.GetDpiForMonitor(monitor, 0, out var dpi, out _) == 0 ? dpi / 96d : 1;
        var width = Math.Min(work.Width, (int)Math.Round((small ? 318 : state == "paused" ? 310 : 500) * scale));
        var height = Math.Min(work.Height, (int)Math.Round((small ? 38 : 46) * scale));
        var p = position ?? new Point(work.Left + (work.Width - width) / 2, work.Top + 12);
        p.X = Math.Clamp(p.X, work.Left, work.Right - width);
        p.Y = Math.Clamp(p.Y, work.Top, work.Bottom - height);
        if (position.HasValue) position = p;
        Place(pill, new Rectangle(p, new Size(width, height)));
    }

    internal void Display(Notice next)
    {
        if (disposed) return;
        if (next.Preview == "hide") { Clear(); return; }
        notice = next;
        idleAt = Environment.TickCount64 + (next.Foreground ? 1500 : 1400);
        previewUntil = Environment.TickCount64 + 5000;
        dismissed = false;
        Render(true);
    }

    internal void Refresh()
    {
        if (disposed) return;
        if (pilot.Paused != wasPaused)
        {
            wasPaused = pilot.Paused;
            dismissed = false;
            if (!wasPaused) { Clear(); return; }
        }
        if (!pilot.Busy && notice is { Preview: null })
            idleAt = Environment.TickCount64 + (notice.Foreground ? 1500 : 1400);
        Render(false);
    }

    private void Tick(object? sender, EventArgs e) => Render(false);

    private void Render(bool changed)
    {
        if (disposed || dismissed) return;
        var now = Environment.TickCount64;
        var preview = notice?.Preview;
        var remaining = preview == "yielding" ? previewUntil - now : pilot.YieldRemainingMs;
        var next = pilot.Paused || preview == "paused" ? "paused" :
            remaining > 0 ? "yielding" :
            notice == null || preview == "yielding" || (!changed && state == "yielding") ||
            (now >= idleAt && (!pilot.Busy || preview != null)) ? "" :
            notice.Foreground ? "foreground" : "background";
        if (next == "") { Clear(); return; }
        if (next == "yielding") label.Text = $"已让权给你 · {(remaining + 999) / 1000}s 后允许继续";
        if (!changed && state == next) return;
        var target = notice?.Target ?? Native.GetForegroundWindow();
        var screen = Native.IsWindow(target) ? Screen.FromHandle(target) : Screen.PrimaryScreen;
        if (screen == null) { Clear(); return; }
        var moved = bounds != screen.Bounds || work != screen.WorkingArea;
        if (moved) position = null;
        bounds = screen.Bounds;
        work = screen.WorkingArea;
        var transition = state != next;
        state = next;
        if (next != "foreground") { if (frame.IsVisible) frame.Hide(); Pulse(glow, false); }
        else if (moved || !frame.IsVisible) DrawFrame();
        bool paused = next == "paused", small = next == "background";
        if (next != "yielding") label.Text = paused ? "AI 接管已暂停" :
            small ? $"后台操作 · {notice?.Title}" : $"AI 正在操控 · {notice?.Title} ({notice?.Tool})";
        badge.Text = next == "foreground" && notice?.Caller is string caller ? $" [{caller}]" : "";
        dot.Fill = Ink(next switch { "paused" => "#FF647B", "yielding" => "#FFC057", "background" => "#55E1B7", _ => "#41DFFF" });
        stop.Visibility = paused ? W.Visibility.Collapsed : W.Visibility.Visible;
        resume.Visibility = hide.Visibility = paused ? W.Visibility.Visible : W.Visibility.Collapsed;
        stop.FontSize = small ? 11 : 13;
        ((C.TextBlock)((C.Border)stop.Content).Child).Text = small ? "暂停" : "停止接管";
        if (transition) Pulse(dot, next == "foreground");
        if (transition || moved || !Visible) PlacePill();
        timer.IsEnabled = !paused;
    }

    private void Clear()
    {
        timer.Stop();
        if (pill.IsMouseCaptured) pill.ReleaseMouseCapture();
        if (pill.IsVisible) pill.Hide();
        if (frame.IsVisible) frame.Hide();
        Pulse(dot, false);
        Pulse(glow, false);
        state = "";
        notice = null;
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        timer.Tick -= Tick;
        Clear();
        pill.Close();
        frame.Close();
    }
}
