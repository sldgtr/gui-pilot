using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace GuiPilot;

internal static class Native
{
    internal const uint NoSize = 1, NoMove = 2, NoZOrder = 4, NoActivate = 0x10;
    internal static readonly IntPtr Bottom = new(1), Topmost = new(-1), NotTopmost = new(-2);
    internal const uint MouseMove = 0x200, LeftDown = 0x201, LeftUp = 0x202, LeftDouble = 0x203;
    internal const uint RightDown = 0x204, RightUp = 0x205, RightDouble = 0x206;
    internal const uint MiddleDown = 0x207, MiddleUp = 0x208, MiddleDouble = 0x209;
    internal const uint MouseWheel = 0x20A, MouseHWheel = 0x20E;
    internal const uint KeyDown = 0x100, KeyUp = 0x101, Char = 0x102, SysKeyDown = 0x104, SysKeyUp = 0x105;
    internal const uint Close = 0x10, EditSetSelection = 0xB1, EditReplaceSelection = 0xC2;

    [StructLayout(LayoutKind.Sequential)] internal struct Rect
    {
        internal int Left, Top, Right, Bottom;
        internal Rectangle ToRectangle() => Rectangle.FromLTRB(Left, Top, Right, Bottom);
    }
    [StructLayout(LayoutKind.Sequential)] private struct LastInput { internal uint Size, Time; }
    [StructLayout(LayoutKind.Sequential)] private struct GuiThread
    {
        internal uint Size, Flags;
        internal IntPtr Active, Focus, Capture, MenuOwner, MoveSize, Caret;
        internal Rect CaretRect;
    }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] private struct Startup
    {
        internal int Size;
        internal string? Reserved, Desktop, Title;
        internal int X, Y, XSize, YSize, XChars, YChars, Fill, Flags;
        internal short Show, ReservedCount;
        internal IntPtr ReservedBytes, Input, Output, Error;
    }
    [StructLayout(LayoutKind.Sequential)] private struct Created { internal IntPtr Process, Thread; internal int Pid, Tid; }
    [StructLayout(LayoutKind.Sequential)] private struct MouseInput
    {
        internal int X, Y;
        internal uint Data, Flags, Time;
        internal UIntPtr Extra;
    }
    [StructLayout(LayoutKind.Sequential)] private struct KeyInput
    {
        internal ushort Virtual, Scan;
        internal uint Flags, Time;
        internal UIntPtr Extra;
    }
    [StructLayout(LayoutKind.Explicit)] private struct InputUnion
    {
        [FieldOffset(0)] internal MouseInput Mouse;
        [FieldOffset(0)] internal KeyInput Key;
    }
    [StructLayout(LayoutKind.Sequential)] private struct Input { internal uint Type; internal InputUnion Data; }
    [DllImport("user32")] internal static extern bool SetWindowDisplayAffinity(IntPtr hwnd, uint affinity);
    [DllImport("user32", EntryPoint = "GetWindowLongW")] internal static extern int GetWindowLong(IntPtr hwnd, int index);
    [DllImport("user32", EntryPoint = "SetWindowLongW")] internal static extern int SetWindowLong(IntPtr hwnd, int index, int value);
    internal delegate bool Enumerate(IntPtr hwnd, IntPtr extra);
    internal delegate IntPtr Hook(int code, IntPtr value, IntPtr data);

    [DllImport("user32")] internal static extern bool EnumWindows(Enumerate callback, IntPtr extra);
    [DllImport("user32")] internal static extern bool EnumChildWindows(IntPtr hwnd, Enumerate callback, IntPtr extra);
    [DllImport("user32")] internal static extern bool IsWindow(IntPtr hwnd);
    [DllImport("user32")] internal static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32")] internal static extern bool IsIconic(IntPtr hwnd);
    [DllImport("user32")] internal static extern bool IsZoomed(IntPtr hwnd);
    [DllImport("user32")] internal static extern IntPtr GetForegroundWindow();
    [DllImport("user32")] internal static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);
    [DllImport("user32")] internal static extern bool IsChild(IntPtr parent, IntPtr child);
    [DllImport("user32")] internal static extern IntPtr WindowFromPoint(Point point);
    [DllImport("user32")] internal static extern bool GetCursorPos(out Point point);
    [DllImport("user32")] internal static extern bool SetCursorPos(int x, int y);
    [DllImport("user32")] internal static extern bool SetForegroundWindow(IntPtr hwnd);
    [DllImport("user32")] internal static extern bool BringWindowToTop(IntPtr hwnd);
    [DllImport("user32")] private static extern bool AttachThreadInput(uint source, uint target, bool attach);
    [DllImport("kernel32")] private static extern uint GetCurrentThreadId();
    [DllImport("user32")] internal static extern bool ShowWindowAsync(IntPtr hwnd, int cmd);
    [DllImport("user32")] internal static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int w, int h, uint flags);
    [DllImport("user32")] internal static extern bool GetWindowRect(IntPtr hwnd, out Rect rect);
    [DllImport("user32")] internal static extern bool ScreenToClient(IntPtr hwnd, ref Point point);
    [DllImport("user32")] internal static extern IntPtr ChildWindowFromPointEx(IntPtr hwnd, Point client, uint flags);
    [DllImport("user32")] internal static extern uint GetDpiForWindow(IntPtr hwnd);
    [DllImport("user32")] internal static extern int GetDpiForSystem();
    [DllImport("user32")] internal static extern IntPtr MonitorFromPoint(Point point, uint flags);
    [DllImport("shcore")] internal static extern int GetDpiForMonitor(IntPtr monitor, int type, out uint x, out uint y);
    [DllImport("user32")] internal static extern uint GetWindowThreadProcessId(IntPtr hwnd, out int pid);
    [DllImport("user32")] private static extern bool GetGUIThreadInfo(uint tid, ref GuiThread value);
    [DllImport("user32", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr hwnd, StringBuilder text, int size);
    [DllImport("user32", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr hwnd, StringBuilder text, int size);
    [DllImport("user32", EntryPoint = "PostMessageW", SetLastError = true)] internal static extern bool PostMessage(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32", SetLastError = true, CharSet = CharSet.Unicode)] internal static extern IntPtr SendMessageTimeout(
        IntPtr hwnd, uint message, IntPtr wParam, string lParam, uint flags, uint timeout, out IntPtr result);
    [DllImport("user32")] internal static extern uint MapVirtualKey(uint key, uint type);
    [DllImport("user32", SetLastError = true)] internal static extern bool PrintWindow(IntPtr hwnd, IntPtr dc, uint flags);
    [DllImport("dwmapi")] private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out int value, int size);
    [DllImport("user32")] internal static extern bool RegisterHotKey(IntPtr hwnd, int id, uint modifiers, uint key);
    [DllImport("user32")] internal static extern bool UnregisterHotKey(IntPtr hwnd, int id);
    [DllImport("user32", SetLastError = true)] internal static extern IntPtr SetWindowsHookEx(int id, Hook proc, IntPtr module, uint thread);
    [DllImport("user32")] internal static extern bool UnhookWindowsHookEx(IntPtr hook);
    [DllImport("user32")] internal static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr value, IntPtr data);
    [DllImport("user32")] private static extern bool GetLastInputInfo(ref LastInput state);
    [DllImport("user32", SetLastError = true)] private static extern uint SendInput(uint count, Input[] input, int size);
    [DllImport("kernel32", CharSet = CharSet.Unicode)] internal static extern IntPtr GetModuleHandle(string? name);
    [DllImport("kernel32")] internal static extern IntPtr GetConsoleWindow();
    [DllImport("kernel32")] private static extern bool CloseHandle(IntPtr handle);
    [DllImport("kernel32", SetLastError = true, CharSet = CharSet.Unicode)] private static extern bool CreateProcess(
        string? app, StringBuilder command, IntPtr processSecurity, IntPtr threadSecurity, bool inherit, uint flags,
        IntPtr env, string? cwd, ref Startup startup, out Created created);

    internal static string Title(IntPtr hwnd)
    {
        var buffer = new StringBuilder(1024);
        GetWindowText(hwnd, buffer, buffer.Capacity);
        return buffer.ToString();
    }

    internal static string Class(IntPtr hwnd)
    {
        var buffer = new StringBuilder(256);
        GetClassName(hwnd, buffer, buffer.Capacity);
        return buffer.ToString();
    }

    internal static bool Cloaked(IntPtr hwnd) => DwmGetWindowAttribute(hwnd, 14, out var value, sizeof(int)) == 0 && value != 0;
    internal static Rectangle Bounds(IntPtr hwnd)
    {
        if (!GetWindowRect(hwnd, out var rect)) throw new PilotException("window_not_found");
        return rect.ToRectangle();
    }

    internal static Point Client(IntPtr hwnd, Point point)
    {
        if (!ScreenToClient(hwnd, ref point)) throw new PilotException("invalid_window");
        return point;
    }

    internal static IntPtr DeepChild(IntPtr hwnd, Point point)
    {
        while (true)
        {
            var child = ChildWindowFromPointEx(hwnd, Client(hwnd, point), 7);
            if (child == IntPtr.Zero || child == hwnd) return hwnd;
            hwnd = child;
        }
    }

    internal static IntPtr FocusedChild(IntPtr hwnd)
    {
        var thread = GetWindowThreadProcessId(hwnd, out _);
        var info = new GuiThread { Size = (uint)Marshal.SizeOf<GuiThread>() };
        return GetGUIThreadInfo(thread, ref info) && IsChild(hwnd, info.Focus) ? info.Focus : hwnd;
    }

    internal static bool FocusWindow(IntPtr hwnd, CancellationToken token = default, Func<bool>? cancelled = null)
    {
        void Guard()
        {
            token.ThrowIfCancellationRequested();
            if (cancelled?.Invoke() == true) throw new OperationCanceledException(token);
        }
        Guard();
        if (GetForegroundWindow() == hwnd) return true;
        Guard();
        if (SetForegroundWindow(hwnd)) return true;
        Guard();
        var current = GetCurrentThreadId();
        var active = GetWindowThreadProcessId(GetForegroundWindow(), out _);
        Guard();
        var attached = active != 0 && active != current && AttachThreadInput(current, active, true);
        try
        {
            Guard();
            BringWindowToTop(hwnd);
            Guard();
            SetForegroundWindow(hwnd);
            return GetForegroundWindow() == hwnd;
        }
        finally
        {
            if (attached) AttachThreadInput(current, active, false);
        }
    }

    internal static void Post(IntPtr hwnd, uint message, int value = 0, IntPtr packed = default)
    {
        if (!PostMessage(hwnd, message, new IntPtr(value), packed))
            throw new PilotException("post_message_failed", new Win32Exception().Message);
    }

    internal static uint IdleMs()
    {
        var input = new LastInput { Size = (uint)Marshal.SizeOf<LastInput>() };
        return GetLastInputInfo(ref input) ? unchecked((uint)Environment.TickCount - input.Time) : 0;
    }

    internal static int Start(string executable, string[] args, string? cwd)
    {
        var command = new StringBuilder(string.Join(" ", new[] { executable }.Concat(args).Select(Quote)));
        var startup = new Startup { Size = Marshal.SizeOf<Startup>(), Flags = 1, Show = 4 };
        if (!CreateProcess(null, command, IntPtr.Zero, IntPtr.Zero, false, 0x08000000, IntPtr.Zero, cwd, ref startup, out var created))
            throw new PilotException("launch_failed", new Win32Exception().Message);
        CloseHandle(created.Process);
        CloseHandle(created.Thread);
        return created.Pid;
    }

    internal static string Quote(string value)
    {
        var buffer = new StringBuilder("\"");
        var slashes = 0;
        foreach (var character in value)
        {
            if (character == '\\') { slashes++; continue; }
            buffer.Append('\\', character == '"' ? slashes * 2 + 1 : slashes).Append(character);
            slashes = 0;
        }
        return buffer.Append('\\', slashes * 2).Append('"').ToString();
    }

    internal static void PhysicalKey(int key, bool up, bool unicode = false)
    {
        var keyboard = new KeyInput
        {
            Virtual = unicode ? (ushort)0 : (ushort)key, Scan = unicode ? (ushort)key : (ushort)0,
            Flags = (unicode ? 4u : Keyboard.Extended(key) ? 1u : 0u) | (up ? 2u : 0u)
        };
        Send(new Input { Type = 1, Data = new InputUnion { Key = keyboard } });
    }

    internal static void ReleaseMouse(uint flags) =>
        Send(new Input { Data = new InputUnion { Mouse = new MouseInput { Flags = flags } } });

    internal static void PhysicalMouse(Point point, uint flags, int data = 0)
    {
        var bounds = SystemInformation.VirtualScreen;
        var mouse = new MouseInput
        {
            X = (int)Math.Clamp(((long)point.X - bounds.X) * 65535 / Math.Max(1, bounds.Width - 1), 0, 65535),
            Y = (int)Math.Clamp(((long)point.Y - bounds.Y) * 65535 / Math.Max(1, bounds.Height - 1), 0, 65535),
            Flags = flags | 0xC001, Data = unchecked((uint)data)
        };
        Send(new Input { Data = new InputUnion { Mouse = mouse } });
    }

    private static void Send(Input input)
    {
        if (SendInput(1, new[] { input }, Marshal.SizeOf<Input>()) != 1)
            throw new PilotException("send_input_failed", new Win32Exception().Message);
    }
}
