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
    private readonly IntPtr keyboard, mouse;
    private readonly Overlay? overlay;
    private readonly Icon inactive = MakeIcon(Color.FromArgb(44, 137, 86));
    private readonly Icon active = MakeIcon(Color.FromArgb(51, 109, 207));
    private readonly Icon paused = MakeIcon(Color.FromArgb(187, 54, 67));

    internal Tray(Pilot pilot, Settings settings)
    {
        this.pilot = pilot;
        this.settings = settings;
        receiver = new Receiver(() => pilot.SetPaused(!pilot.Paused));
        pause = new ToolStripMenuItem("暂停", null, (_, _) => pilot.SetPaused(!pilot.Paused));
        var status = new ToolStripMenuItem("工位状态", null, (_, _) => WorkstationStatus());
        var menu = new ContextMenuStrip();
        menu.Items.AddRange(new ToolStripItem[]
        {
            pause, new ToolStripMenuItem("打开日志", null, (_, _) => Open(settings.Logs)),
            new ToolStripMenuItem("打开截图目录", null, (_, _) => Open(settings.Shots)),
            status, new ToolStripSeparator(), new ToolStripMenuItem("退出", null, (_, _) => ExitThread())
        });
        notify = new NotifyIcon { Icon = inactive, Text = "T3 GUI Pilot · 空闲", Visible = true, ContextMenuStrip = menu };
        if (settings.Policy.Overlay) overlay = new Overlay();
        pilot.StateChanged += Refresh;
        pilot.ActionStarted += ShowOverlay;
        if (!Native.RegisterHotKey(receiver.Handle, 1, (uint)settings.Policy.HotkeyModifiers, (uint)settings.Policy.HotkeyKey) &&
            !settings.Sandbox)
            Program.Log(settings.Logs, new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error(), "无法注册暂停热键"));

        keyboardHook = (code, value, data) => OnInput(code, value, data, 8, 0x10);
        mouseHook = (code, value, data) => OnInput(code, value, data, 12, 1);
        var module = Native.GetModuleHandle(null);
        keyboard = Native.SetWindowsHookEx(13, keyboardHook, module, 0);
        mouse = Native.SetWindowsHookEx(14, mouseHook, module, 0);
    }

    private IntPtr OnInput(int code, IntPtr value, IntPtr data, int flagsOffset, int injected)
    {
        if (code >= 0 && (Marshal.ReadInt32(data, flagsOffset) & injected) == 0)
            Interlocked.Exchange(ref pilot.LastUserInput, Environment.TickCount64);
        return Native.CallNextHookEx(IntPtr.Zero, code, value, data);
    }

    private void Refresh() => receiver.Post(() =>
    {
        notify.Icon = pilot.Paused ? paused : pilot.Busy ? active : inactive;
        notify.Text = "T3 GUI Pilot · " + (pilot.Paused ? "已暂停" : pilot.Busy ? "执行中" : "空闲");
        pause.Text = pilot.Paused ? "恢复" : "暂停";
        if (pilot.Paused) overlay?.Hide();
    });

    private void ShowOverlay(string title) => receiver.Post(() => { if (!pilot.Paused) overlay?.Display(title); });
    private static void Open(string path) => Process.Start(new ProcessStartInfo("explorer.exe", Native.Quote(path)) { UseShellExecute = true });
    private void WorkstationStatus()
    {
        var label = File.Exists(Path.Combine(Environment.SystemDirectory, "WindowsSandbox.exe"))
            ? "Windows Sandbox 可用" : "Windows Sandbox 未安装";
        notify.ShowBalloonTip(2500, "T3 GUI Pilot", settings.Sandbox ? "当前宿主运行在工位模式" : label, ToolTipIcon.Info);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            pilot.StateChanged -= Refresh;
            pilot.ActionStarted -= ShowOverlay;
            Native.UnregisterHotKey(receiver.Handle, 1);
            if (keyboard != IntPtr.Zero) Native.UnhookWindowsHookEx(keyboard);
            if (mouse != IntPtr.Zero) Native.UnhookWindowsHookEx(mouse);
            notify.Visible = false;
            notify.ContextMenuStrip?.Dispose();
            notify.Dispose();
            overlay?.Dispose();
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

    private sealed class Receiver : Control
    {
        private readonly Action hotkey;
        internal Receiver(Action hotkey) { this.hotkey = hotkey; _ = Handle; }
        internal void Post(Action callback)
        {
            if (!IsDisposed && IsHandleCreated)
                try { BeginInvoke(callback); }
                catch (InvalidOperationException) { }
        }
        protected override void WndProc(ref Message message)
        {
            if (message.Msg == 0x0312 && message.WParam == new IntPtr(1)) hotkey();
            base.WndProc(ref message);
        }
    }

    private sealed class Overlay : Form
    {
        private readonly Label label = new() { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter };
        private readonly System.Windows.Forms.Timer timer = new() { Interval = 1400 };
        internal Overlay()
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            Size = new Size(340, 36);
            BackColor = Color.FromArgb(32, 49, 68);
            ForeColor = Color.White;
            Controls.Add(label);
            timer.Tick += (_, _) => { timer.Stop(); Hide(); };
        }
        protected override bool ShowWithoutActivation => true;
        protected override CreateParams CreateParams
        {
            get
            {
                var value = base.CreateParams;
                value.ExStyle |= 0x08000000 | 0x20 | 0x80 | 8;
                return value;
            }
        }
        internal void Display(string title)
        {
            var area = Screen.PrimaryScreen!.WorkingArea;
            Location = new Point(area.Right - Width - 14, area.Top + 14);
            label.Text = "AI 正在操作 " + (title.Length > 30 ? title[..30] + "…" : title);
            Show();
            timer.Stop();
            timer.Start();
        }
        protected override void Dispose(bool disposing)
        {
            if (disposing) timer.Dispose();
            base.Dispose(disposing);
        }
    }
}
