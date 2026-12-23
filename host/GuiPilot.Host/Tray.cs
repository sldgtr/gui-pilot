using System.Diagnostics;
using System.Runtime.InteropServices;

namespace GuiPilot;

internal sealed class Tray : ApplicationContext
{
    private readonly Pilot pilot;
    private readonly Settings settings;
    private readonly Receiver receiver;
    private readonly NotifyIcon notify;
    private readonly ToolStripMenuItem pause;
    private readonly Native.Hook keyboardHook, mouseHook;
    private IntPtr keyboard, mouse;
    private readonly System.Windows.Forms.Timer pulse = new() { Interval = 250 };
    private readonly System.Threading.Timer watchdog;
    private long heartbeat = -2000, renewed, lastHook, lastSystemInput;
    private void DisplaysChanged(object? sender, EventArgs e) => receiver.Post(() => overlay.Rebuild());
    private bool hooksFailed;
    private void Beat()
    {
        var now = Environment.TickCount64;
        var systemInput = now - Native.IdleMs();
        // Detect a change in system input time with no corresponding LL callback.
        if (pilot.ForegroundActive && systemInput > lastSystemInput + 20 && systemInput > lastHook + 100)
        {
            pilot.UserInput(now);
            renewed = now - 15000;
        }
        lastSystemInput = systemInput;
        if (now - renewed >= 15000)
        {
            var module = Native.GetModuleHandle(null);
            hooksFailed = false;
            void Renew(ref IntPtr hook, int type, Native.Hook callback)
            {
                var old = hook;
                var next = Native.SetWindowsHookEx(type, callback, module, 0);
                if (next == IntPtr.Zero) { hooksFailed = true; return; }
                hook = next;
                if (old != IntPtr.Zero) Native.UnhookWindowsHookEx(old);
            }
            Renew(ref keyboard, 13, keyboardHook);
            Renew(ref mouse, 14, mouseHook);
            renewed = hooksFailed ? now - 14000 : now;
        }
        if (!hooksFailed && keyboard != IntPtr.Zero && mouse != IntPtr.Zero && overlay.Healthy)
            Interlocked.Exchange(ref heartbeat, now);
        else { Interlocked.Exchange(ref heartbeat, -2000); pilot.Watch(false); }
    }
    private readonly Overlay overlay;
    private readonly DoubleEscape escape = new();
    private readonly Icon inactive = MakeIcon(Color.FromArgb(44, 137, 86));
    private readonly Icon active = MakeIcon(Color.FromArgb(51, 109, 207));
    private readonly Icon paused = MakeIcon(Color.FromArgb(187, 54, 67));

    internal Tray(Pilot pilot, Settings settings)
    {
        this.pilot = pilot;
        this.settings = settings;
        receiver = new Receiver(() => pilot.SetPaused(!pilot.Paused));
        pause = new ToolStripMenuItem("Pause", null, (_, _) => pilot.SetPaused(!pilot.Paused));
        var status = new ToolStripMenuItem("Workstation status", null, (_, _) => WorkstationStatus());
        var menu = new ContextMenuStrip();
        menu.Items.AddRange(new ToolStripItem[]
        {
            pause, new ToolStripMenuItem("Open logs", null, (_, _) => Open(settings.Logs)),
            new ToolStripMenuItem("Open screenshots", null, (_, _) => Open(settings.Shots)),
            status, new ToolStripSeparator(), new ToolStripMenuItem("Exit", null, (_, _) => ExitThread())
        });
        notify = new NotifyIcon { Icon = inactive, Text = "GUI Pilot · Idle", Visible = true, ContextMenuStrip = menu };
        overlay = new Overlay(pilot, settings.Logs);
        if (Native.GetCursorPos(out var point)) pilot.Motion.Moved(point, true, Environment.TickCount64);
        pilot.StateChanged += Refresh;
        pilot.ActionStarted += ShowOverlay;
        if (!Native.RegisterHotKey(receiver.Handle, 1, (uint)settings.Policy.HotkeyModifiers, (uint)settings.Policy.HotkeyKey) &&
            !settings.Sandbox)
            Program.Log(settings.Logs, new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error(), "Could not register pause hotkey"));

        keyboardHook = (code, value, data) => OnInput(code, value, data, 8, 0x10, false);
        mouseHook = (code, value, data) => OnInput(code, value, data, 12, 1, true);
        var module = Native.GetModuleHandle(null);
        renewed = Environment.TickCount64;
        keyboard = Native.SetWindowsHookEx(13, keyboardHook, module, 0);
        if (keyboard == IntPtr.Zero && !settings.Sandbox)
            Program.Log(settings.Logs, new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error(), "Could not install keyboard hook"));
        mouse = Native.SetWindowsHookEx(14, mouseHook, module, 0);
        if (mouse == IntPtr.Zero && !settings.Sandbox)
            Program.Log(settings.Logs, new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error(), "Could not install mouse hook"));
        Microsoft.Win32.SystemEvents.DisplaySettingsChanged += DisplaysChanged;
        Beat();
        pilot.Watch(heartbeat >= 0);
        pulse.Tick += (_, _) => Beat();
        pulse.Start();
        watchdog = new System.Threading.Timer(_ => pilot.Watch(Environment.TickCount64 - Interlocked.Read(ref heartbeat) < 1250), null, 0, 200);
    }

    private IntPtr OnInput(int code, IntPtr value, IntPtr data, int flagsOffset, int injected, bool isMouse)
    {
        if (code >= 0)
        {
            var now = Environment.TickCount64;
            lastHook = now;
            bool synthetic = (Marshal.ReadInt32(data, flagsOffset) & injected) != 0;
            var message = (uint)value.ToInt64();
            if (isMouse)
            {
                var pt = new Point(Marshal.ReadInt32(data), Marshal.ReadInt32(data, 4));
                if (!synthetic && message == Native.LeftDown && overlay.ContainsScreenPoint(pt))
                    return Native.CallNextHookEx(IntPtr.Zero, code, value, data);
                if (message == Native.MouseMove)
                {
                    if (pilot.Motion.Moved(pt, synthetic, now, strict: true))
                        pilot.UserInput(now, switching: false);
                }
                else if (!synthetic) pilot.UserInput(now, switching: message is 0x201 or 0x204 or 0x207 or 0x20B);
            }
            else if (!synthetic)
            {
                if (message is Native.KeyDown or Native.SysKeyDown or Native.KeyUp or Native.SysKeyUp &&
                    Marshal.ReadInt32(data) == 0x1B)
                {
                    bool plain = (Control.ModifierKeys & (Keys.Control | Keys.Alt)) == 0;
                    bool watching = plain && !pilot.Paused && (pilot.ForegroundActive || overlay.ForegroundVisible || pilot.RecentlyForeground);
                    if (escape.Feed(now, message is Native.KeyDown or Native.SysKeyDown, watching))
                        receiver.Post(() => pilot.SetPaused(true));
                }
                var key = Marshal.ReadInt32(data);
                pilot.UserInput(now, switching: message is Native.KeyDown or Native.SysKeyDown &&
                    (key is 0x5B or 0x5C || (key == 9 && (Control.ModifierKeys & Keys.Alt) != 0)));
            }
        }
        return Native.CallNextHookEx(IntPtr.Zero, code, value, data);
    }

    private void Refresh() => receiver.Post(() =>
    {
        notify.Icon = pilot.Paused ? paused : pilot.Busy || pilot.ForegroundActive ? active : inactive;
        notify.Text = "GUI Pilot · " + (pilot.Paused ? "Paused" : pilot.Busy ? "Busy" : pilot.ForegroundActive ? "Waiting" : "Idle");
        pause.Text = pilot.Paused ? "Resume" : "Pause";
        overlay.Refresh();
    });

    private void ShowOverlay(Notice notice)
    {
        if (notice.Preview == "focus_alert")
        {
            receiver.Post(() =>
            {
                try { overlay.FocusAlert(notice.Target, notice.Title); }
                catch (Exception ex)
                {
                    Program.Log(settings.Logs, ex);
                    notify.ShowBalloonTip(4000, "GUI Pilot", notice.Title == "background_cursor_changed"
                        ? "Background action moved the pointer" : "Background action changed focus", ToolTipIcon.Warning);
                }
            });
            return;
        }
        // Regular background actions stay silent. Explicit previews still use the overlay.
        if (!notice.Foreground && notice.Preview == null) return;
        if (settings.Sandbox && !pilot.OverlayEnabled && notice.Preview == null) return;
        if (notice.Preview != null)
        {
            if (receiver.InvokeRequired) receiver.InvokeAsyncBounded(() => overlay.Display(notice)).GetAwaiter().GetResult();
            else overlay.Display(notice);
            return;
        }
        RequireWarning(pilot, settings, receiver, overlay, notice);
    }

    internal static void RequireWarning(Pilot pilot, Settings settings, Receiver receiver, Overlay overlay, Notice notice)
    {
        // ActionStarted is synchronous on the action worker. Only dispatch short UI checks.
        void Check()
        {
            notice.Cancellation.ThrowIfCancellationRequested();
            pilot.Guard();
            if (pilot.Input.Interrupted) throw pilot.Input.Rejection(Environment.TickCount64);
            if (!pilot.OverlayEnabled || !pilot.Healthy || !pilot.ForegroundActive)
                throw new PilotException("unavailable", "Foreground action stopped: takeover notice unavailable.");
        }
        try
        {
            Check();
            if (!receiver.InvokeRequired) throw new PilotException("unavailable");
            void Verify(bool first, bool finish) => receiver.InvokeAsyncBounded(() =>
            {
                Check();
                if (first) overlay.Display(notice);
                else overlay.Verify(notice, finish);
            }, 1000).GetAwaiter().GetResult();
            Verify(true, false);
            // Let WPF commit its first layered-window hit test surface before timing the warning.
            Task.Delay(90, notice.Cancellation).GetAwaiter().GetResult();
            Verify(false, false);
            if (notice.Warn)
            {
                var clock = Stopwatch.StartNew();
                do
                {
                    Task.Delay(80, notice.Cancellation).GetAwaiter().GetResult();
                    Check();
                    var finish = clock.ElapsedMilliseconds >= 2000;
                    Verify(false, finish);
                    if (finish) break;
                } while (true);
            }
            Check();
        }
        catch (Exception ex)
        {
            pilot.Input.End();
            receiver.Post(() => overlay.Refresh());
            if (ex is PilotException || notice.Cancellation.IsCancellationRequested) throw;
            Program.Log(settings.Logs, ex);
            throw new PilotException("unavailable", "Control released: foreground border unavailable.");
        }
    }
    private static void Open(string path) => Process.Start(new ProcessStartInfo("explorer.exe", Native.Quote(path)) { UseShellExecute = true });
    private void WorkstationStatus()
    {
        var label = File.Exists(Path.Combine(Environment.SystemDirectory, "WindowsSandbox.exe"))
            ? "Windows Sandbox available" : "Windows Sandbox not installed";
        notify.ShowBalloonTip(2500, "GUI Pilot", settings.Sandbox ? "Host running in workstation mode" : label, ToolTipIcon.Info);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            watchdog.Dispose();
            Interlocked.Exchange(ref heartbeat, -2000);
            pilot.Watch(false);
            pulse.Dispose();
            Microsoft.Win32.SystemEvents.DisplaySettingsChanged -= DisplaysChanged;
            pilot.StateChanged -= Refresh;
            pilot.ActionStarted -= ShowOverlay;
            Native.UnregisterHotKey(receiver.Handle, 1);
            if (keyboard != IntPtr.Zero) Native.UnhookWindowsHookEx(keyboard);
            if (mouse != IntPtr.Zero) Native.UnhookWindowsHookEx(mouse);
            notify.Visible = false;
            notify.ContextMenuStrip?.Dispose();
            notify.Dispose();
            overlay.Dispose();
            receiver.Dispose();
            inactive.Dispose();
            active.Dispose();
            paused.Dispose();
        }
        base.Dispose(disposing);
    }

    [DllImport("user32")] private static extern bool DestroyIcon(IntPtr handle);
    private static Icon MakeIcon(Color color)
    {
        using var bitmap = new Bitmap(24, 24);
        using var graphics = Graphics.FromImage(bitmap);
        graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        using var brush = new SolidBrush(color);
        graphics.FillEllipse(brush, 2, 2, 20, 20);
        graphics.FillRectangle(Brushes.White, 9, 9, 6, 6);
        var handle = bitmap.GetHicon();
        try { using var icon = Icon.FromHandle(handle); return (Icon)icon.Clone(); }
        finally { DestroyIcon(handle); }
    }

    internal sealed class Receiver : Control
    {
        private readonly Action hotkey;
        internal Receiver(Action hotkey) { this.hotkey = hotkey; _ = Handle; }
        private readonly CancellationTokenSource shutdown = new();
        protected override void OnHandleDestroyed(EventArgs e)
        {
            shutdown.Cancel();
            base.OnHandleDestroyed(e);
        }
        internal bool Post(Action callback)
        {
            if (IsDisposed || !IsHandleCreated || shutdown.IsCancellationRequested) return false;
            try { BeginInvoke(callback); return true; }
            catch (InvalidOperationException) { return false; }
        }
        internal async Task<object> InvokeAsyncBounded(Action action, int timeoutMs = 3000)
        {
            var done = new TaskCompletionSource<object>(TaskCreationOptions.RunContinuationsAsynchronously);
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(shutdown.Token);
            limit.CancelAfter(timeoutMs);
            using var cancel = limit.Token.Register(() => done.TrySetCanceled());
            if (!Post(() =>
            {
                if (done.Task.IsCompleted) return;
                try { action(); done.TrySetResult(new { ok = true }); }
                catch (Exception e) { done.TrySetException(e); }
            })) done.TrySetCanceled();
            return await done.Task.ConfigureAwait(false);
        }
        protected override void WndProc(ref Message message)
        {
            if (message.Msg == 0x0312 && message.WParam == new IntPtr(1)) hotkey();
            base.WndProc(ref message);
        }
    }
}
