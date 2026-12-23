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
    private readonly W.Window pill, alert;
    private readonly DispatcherTimer alertTimer = new() { Interval = TimeSpan.FromSeconds(4) };
    private long warningStarted;
    private bool warning;
    private readonly List<W.Window> frames = new();
    internal string DisplayState => state;
    private static bool Shown(W.Window layer) => layer.IsVisible && layer.Opacity > 0 &&
        layer.WindowState != W.WindowState.Minimized && Native.IsWindowVisible(Handle(layer)) &&
        !Native.Cloaked(Handle(layer)) && (Native.GetWindowLong(Handle(layer), -20) & 8) != 0;
    private static bool Fits(W.Window layer, Rectangle area, bool exact = false) =>
        Native.GetWindowRect(Handle(layer), out var rect) &&
        (exact ? rect.ToRectangle() == area : area.Contains(rect.ToRectangle()));
    internal bool Healthy => !disposed && (state != "foreground" || (Environment.TickCount64 - warningStarted < 180 ? ForegroundVisible : ControlsVisible));
    private void ClearFrames()
    {
        foreach (var layer in frames) layer.Close();
        frames.Clear();
    }
    internal void Rebuild()
    {
        ClearFrames();
        Render(true);
    }
    private readonly C.TextBlock label = new() { Foreground = M.Brushes.White, FontSize = 14,
        TextTrimming = W.TextTrimming.CharacterEllipsis, VerticalAlignment = W.VerticalAlignment.Center };
    private readonly C.TextBlock badge = new() { Foreground = Ink("#A6DAF8"), FontSize = 12,
        MaxWidth = 118, TextTrimming = W.TextTrimming.CharacterEllipsis, VerticalAlignment = W.VerticalAlignment.Center };
    private readonly System.Windows.Shapes.Ellipse dot = new() { Width = 9, Height = 9, Margin = new W.Thickness(5,0,11,0) };
    private readonly C.Button stop, resume, hide, pause;
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(125) };
    private Notice? notice;
    private string state = "";
    private Rectangle work, bounds;
    private Point? offset, position;
    private long idleAt, previewUntil;
    private bool disposed, dismissed, wasPaused;
    internal bool Visible => !disposed && pill.IsVisible;
    internal bool ForegroundVisible => !disposed && state == "foreground" && Shown(pill) &&
        frames.Count > 0 && frames.All(Shown) && Fits(pill, work) &&
        Screen.AllScreens.All(screen => frames.Any(frame => Fits(frame, screen.Bounds, true)));

    private bool Receives(Point pt) => Native.GetAncestor(Native.WindowFromPoint(pt), 2) == Handle(pill);

    private bool Uncovered(W.FrameworkElement element)
    {
        if (!element.IsVisible || element.ActualWidth < 1 || element.ActualHeight < 1) return false;
        var pt = element.PointToScreen(new W.Point(element.ActualWidth / 2, element.ActualHeight / 2));
        var test = new Point((int)pt.X, (int)pt.Y);
        return Receives(test);
    }

    internal bool ControlsVisible => ForegroundVisible && Uncovered(stop) && Uncovered(label) && Uncovered(badge);

    internal void Verify(Notice expected, bool finish)
    {
        if (!ReferenceEquals(expected, notice) || warning != expected.Warn || !ForegroundVisible)
            throw new PilotException("unavailable", "Takeover notice or border no longer visible.");
        if (finish)
        {
            warning = false;
            Render(true);
        }
        pill.UpdateLayout();
        if (!ControlsVisible || !stop.IsVisible || stop.ActualWidth < 20 || label.ActualWidth < 80 ||
            badge.ActualWidth <= 0 || (Native.GetWindowLong(Handle(pill), -20) & 0x20) != 0)
            throw new PilotException("unavailable", "Takeover notice or cancel button unavailable.");
    }

    internal void FocusAlert(IntPtr target, string? reason = null)
    {
        if (disposed) return;
        var area = Screen.FromHandle(Native.IsWindow(target) ? target : Native.GetForegroundWindow()).WorkingArea;
        var monitor = Native.MonitorFromPoint(new Point(area.Left, area.Top), 2);
        var scale = Native.GetDpiForMonitor(monitor, 0, out var dpi, out _) == 0 ? dpi / 96d : 1;
        var width = Math.Min(area.Width, (int)(480 * scale));
        var height = Math.Min(area.Height, (int)(64 * scale));
        ((C.TextBlock)((C.Border)alert.Content).Child).Text = reason == "background_cursor_changed"
            ? "GUI Pilot stopped: background action moved the pointer"
            : "GUI Pilot stopped: unexpected focus change";
        alertTimer.Stop();
        Place(alert, new Rectangle(area.Left + (area.Width - width) / 2,
            Math.Max(area.Top, area.Bottom - height - 32), width, height));
        alertTimer.Start();
        if (!Shown(alert)) throw new PilotException("unavailable");
    }

    internal bool ContainsScreenPoint(Point point)
    {
        if (disposed || !pill.IsVisible) return false;
        var hwnd = Handle(pill);
        if (hwnd == IntPtr.Zero || !Native.GetWindowRect(hwnd, out var rect) || !rect.ToRectangle().Contains(point) || !Receives(point)) return false;
        // Only defer a physical press over a real button to the non-activating window.
        if (!pilot.ForegroundActive) return true;
        var local = pill.PointFromScreen(new W.Point(point.X, point.Y));
        return pill.InputHitTest(local) is W.DependencyObject hit &&
            (hit == stop || hit == pause || stop.IsAncestorOf(hit) || pause.IsAncestorOf(hit));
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
                Program.Log(logs, new System.ComponentModel.Win32Exception(System.Runtime.InteropServices.Marshal.GetLastWin32Error(), "Could not exclude overlay from capture"));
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
        alert = Layer(true, logs);
        alert.Content = new C.Border
        {
            Background = Ink("#A72032"), CornerRadius = new W.CornerRadius(16),
            BorderThickness = new W.Thickness(2), BorderBrush = Ink("#FFE19A"),
            Child = new C.TextBlock
            {
                Text = "GUI Pilot warning: unexpected focus change",
                FontSize = 18, FontWeight = W.FontWeights.Bold, Foreground = M.Brushes.White,
                TextAlignment = W.TextAlignment.Center, VerticalAlignment = W.VerticalAlignment.Center,
                TextWrapping = W.TextWrapping.Wrap
            }
        };
        alertTimer.Tick += (_, _) => { alertTimer.Stop(); alert.Hide(); };
        pill = Layer(false, logs);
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
        hide = Control("Hide", "#44546A", () => { dismissed = true; Clear(); });
        resume = Control("Resume", "#007969", () => { pilot.SetPaused(false); Clear(); });
        stop = Control("Stop", "#D6314A", () => { pilot.SetPaused(true); Refresh(); });
        pause = Control("Pause", "#385A80", () => pilot.SetPaused(true));
        stop.ToolTip = "Press Esc twice";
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
        foreach (var button in new[] { stop, resume, hide, pause })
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

    private void DrawFrame(Rectangle bounds)
    {
        var frame = Layer(true, logs);
        frames.Add(frame);
        var glow = new C.Grid();
        frame.Content = glow;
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
        var width = Math.Min(work.Width, (int)Math.Round((warning ? 620 : small ? 318 : state == "paused" ? 310 : 500) * scale));
        var height = Math.Min(work.Height, (int)Math.Round((warning ? 60 : small ? 38 : 46) * scale));
        var p = position ?? new Point(work.Left + (work.Width - width) / 2, work.Top + 12);
        p.X = Math.Clamp(p.X, work.Left, work.Right - width);
        p.Y = Math.Clamp(p.Y, work.Top, work.Bottom - height);
        if (position.HasValue) position = p;
        Place(pill, new Rectangle(p, new Size(width, height)));
    }

    internal void Display(Notice next)
    {
        if (disposed) return;
        if (next.Preview == "focus_alert") { FocusAlert(next.Target, next.Title); return; }
        if (next.Preview != null && pilot.PreviewBlocked)
        {
            Refresh();
            throw new PilotException("preview_blocked_by_state");
        }
        if (next.Preview == "hide") { Clear(); return; }
        if (!next.Foreground && next.Preview == null && pilot.ForegroundActive) return;
        notice = next;
        warning = next.Warn;
        warningStarted = Environment.TickCount64;
        if (warning) position = null;
        idleAt = Environment.TickCount64 + (next.Preview == null ? 1400 : 5000);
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
        Render(false);
    }

    private void Tick(object? sender, EventArgs e) => Render(false);

    private void Render(bool changed)
    {
        if (disposed || dismissed) return;
        if (notice?.Preview != null && pilot.PreviewBlocked)
        {
            Clear();
            if (pilot.ForegroundActive)
                notice = new Notice(Native.GetForegroundWindow(), "Foreground action", "", pilot.Input.Owner, true);
            changed = true;
        }
        var now = Environment.TickCount64;
        var preview = notice?.Preview;
        if (preview == null && !pilot.OverlayEnabled && !pilot.Paused && pilot.YieldRemainingMs == 0)
        {
            var pending = pilot.ForegroundActive && notice?.Foreground == true ? notice : null;
            if (state != "" || notice != null) Clear();
            notice = pending;
            return;
        }
        if (preview == null && notice?.Foreground == true && !pilot.ForegroundActive && !pilot.Paused && pilot.YieldRemainingMs == 0)
        { Clear(); return; }
        var remaining = preview == "yielding" ? previewUntil - now : pilot.YieldRemainingMs;
        var next = pilot.Paused || preview == "paused" ? "paused" :
            remaining > 0 ? "yielding" :
            notice == null || preview == "yielding" || (!changed && state == "yielding") ||
            (now >= idleAt && (preview != null || (!notice.Foreground && !pilot.Busy))) ? "" :
            notice.Foreground ? "foreground" : "background";
        if (next == "") { Clear(); return; }
        if (next == "yielding") label.Text = $"Your turn · retry in {(remaining + 999) / 1000}s";
        if (next != "foreground") warning = false;
        if (next == "foreground") label.Text = warning
            ? $"Control in {(now - warningStarted < 1000 ? 2 : 1)}s · Move mouse to cancel"
            : pilot.Input.Executing || preview != null ? "AI in control · " + notice?.Title : "Waiting";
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
        if (next != "foreground") ClearFrames();
        else if (frames.Count == 0)
            foreach (var display in Screen.AllScreens) DrawFrame(display.Bounds);
        pause.Visibility = next == "foreground" ? W.Visibility.Visible : W.Visibility.Collapsed;
        bool paused = next == "paused", small = next == "background";
        if (paused) label.Text = "AI control paused";
        if (small) label.Text = $"Background · ";
        badge.Text = next == "foreground" ? string.IsNullOrWhiteSpace(notice?.Caller) ? "Unknown caller" : $" [{notice.Caller}]" : "";
        label.FontSize = warning ? 18 : 14;
        label.Foreground = warning ? Ink("#FFDF83") : M.Brushes.White;
        label.FontWeight = warning ? W.FontWeights.Bold : W.FontWeights.Normal;
        ((C.Border)pill.Content).BorderBrush = Ink(warning ? "#FFB137" : "#8066CAFA");
        dot.Fill = Ink(next switch { "paused" => "#FF647B", "yielding" => "#FFC057", "background" => "#55E1B7", _ => "#41DFFF" });
        stop.Visibility = paused ? W.Visibility.Collapsed : W.Visibility.Visible;
        resume.Visibility = hide.Visibility = paused ? W.Visibility.Visible : W.Visibility.Collapsed;
        stop.FontSize = small ? 11 : 13;
        ((C.TextBlock)((C.Border)stop.Content).Child).Text = warning ? "Cancel" : small ? "Pause" : "Stop";
        if (transition) Pulse(dot, next == "foreground");
        if (changed || transition || moved || !Visible) PlacePill();
        var hwnd = Handle(pill);
        var style = Native.GetWindowLong(hwnd, -20);
        const int passThrough = 0x20;
        Native.SetWindowLong(hwnd, -20, style & ~passThrough);
        timer.IsEnabled = !paused;
    }

    private void Clear()
    {
        timer.Stop();
        if (pill.IsMouseCaptured) pill.ReleaseMouseCapture();
        if (pill.IsVisible) pill.Hide();
        ClearFrames();
        Pulse(dot, false);
        state = "";
        warning = false;
        notice = null;
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        timer.Tick -= Tick;
        Clear();
        pill.Close();
        alertTimer.Stop();
        alert.Close();
    }
}
