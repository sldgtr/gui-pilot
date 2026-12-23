using System.Collections.Concurrent;
using System.Diagnostics;

namespace GuiPilot;

internal sealed record WindowInfo(string WindowRef, long Hwnd, int Pid, string ProcessName, string Title,
    Rectangle Rect, bool Minimized, bool Foreground, double DpiScale)
{
    internal IntPtr Handle => new(Hwnd);
}

internal sealed class Windows
{
    private readonly Policy policy;
    private readonly ConcurrentDictionary<(long, int), string> references = new();
    private int nextReference;

    internal Windows(Policy policy) => this.policy = policy;

    internal WindowInfo? Describe(IntPtr hwnd, bool requireVisible = true)
    {
        if (!Native.IsWindow(hwnd) || (requireVisible && (!Native.IsWindowVisible(hwnd) || Native.Cloaked(hwnd)))) return null;
        var title = Native.Title(hwnd);
        if (requireVisible && string.IsNullOrEmpty(title)) return null;
        Native.GetWindowThreadProcessId(hwnd, out var pid);
        var process = ProcessName(pid);
        if (process.Equals("ApplicationFrameHost", StringComparison.OrdinalIgnoreCase))
        {
            Native.EnumChildWindows(hwnd, (child, _) =>
            {
                Native.GetWindowThreadProcessId(child, out var childPid);
                if (childPid == 0 || childPid == pid || Native.Class(child) != "Windows.UI.Core.CoreWindow") return true;
                pid = childPid;
                process = ProcessName(pid);
                return false;
            }, IntPtr.Zero);
        }
        if (!Native.GetWindowRect(hwnd, out var rect)) return null;
        var dpi = Native.GetDpiForWindow(hwnd);
        var reference = references.GetOrAdd((hwnd.ToInt64(), pid), _ => "w" + Interlocked.Increment(ref nextReference));
        return new WindowInfo(reference, hwnd.ToInt64(), pid, process, title, rect.ToRectangle(),
            Native.IsIconic(hwnd), Native.GetForegroundWindow() == hwnd, dpi == 0 ? 1 : dpi / 96d);
    }

    private static string ProcessName(int pid)
    {
        try { using var proc = Process.GetProcessById(pid); return proc.ProcessName; }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) { return ""; }
    }

    internal IReadOnlyList<WindowInfo> List()
    {
        var result = new List<WindowInfo>();
        Native.EnumWindows((hwnd, _) =>
        {
            if (Describe(hwnd) is { } window) result.Add(window);
            return true;
        }, IntPtr.Zero);
        return result;
    }

    internal WindowInfo? Match(JsonNode args)
    {
        var target = args["target"] ?? args;
        IEnumerable<WindowInfo> candidates = List();
        if (target.Str("hwnd") is { } handle)
        {
            if (!long.TryParse(handle, out var hwnd)) throw new PilotException("invalid_hwnd");
            var exact = Describe(new IntPtr(hwnd), false);
            candidates = exact is null ? Array.Empty<WindowInfo>() : new[] { exact };
        }
        candidates = candidates.Where(window =>
            (target.Str("windowRef") is not { } reference || window.WindowRef == reference) &&
            (target.Str("processName") is not { } process || window.ProcessName.Equals(
                process.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? process[..^4] : process,
                StringComparison.OrdinalIgnoreCase)) &&
            (target.Str("titleContains") is not { } title || window.Title.Contains(title, StringComparison.OrdinalIgnoreCase)));
        return HasTarget(args) ? candidates.FirstOrDefault() : candidates.FirstOrDefault(window => window.Foreground);
    }

    internal static bool HasTarget(JsonNode args)
    {
        var t = args["target"] ?? args;
        return new[] { "hwnd", "processName", "titleContains", "windowRef" }.Any(t.Has);
    }

    internal WindowInfo Need(JsonNode args)
    {
        var window = !HasTarget(args) && args.Str("space") == "screen" && args.Has("x") && args.Has("y")
            ? Describe(Native.GetAncestor(Native.WindowFromPoint(new Point(args.Num("x"), args.Num("y"))), 2), false)
            : Match(args);
        if (window is null) throw new PilotException("window_not_found", "Target window not found.");
        Check(window);
        return window;
    }

    internal void Check(WindowInfo window)
    {
        if (policy.Blocked(window.ProcessName, window.Title))
            throw new PilotException("blocked_target", "Target blocked by process or title policy.");
    }

    internal static bool Restore(WindowInfo window, CancellationToken token)
    {
        if (!window.Minimized) return false;
        var hwnd = window.Handle;
        Position(hwnd, Native.Bottom, NoGeometry);
        if (!Native.ShowWindowAsync(hwnd, 4)) throw new PilotException("restore_failed");
        for (var i = 0; i < 20 && Native.IsIconic(hwnd); i++)
        {
            token.ThrowIfCancellationRequested();
            Thread.Sleep(30);
        }
        if (Native.IsIconic(hwnd)) throw new PilotException("restore_failed");
        Position(hwnd, Native.Bottom, NoGeometry);
        return true;
    }

    internal const uint NoGeometry = Native.NoMove | Native.NoSize;
    internal static void Position(IntPtr hwnd, IntPtr order, uint flags, int x = 0, int y = 0, int width = 0, int height = 0)
    {
        if (!Native.SetWindowPos(hwnd, order, x, y, width, height, flags | Native.NoActivate))
            throw new PilotException("window_position_failed");
    }

    internal static object[] Displays() => Screen.AllScreens.Select((screen, index) =>
    {
        var dpi = Native.GetDpiForMonitor(Native.MonitorFromPoint(screen.Bounds.Location, 2), 0, out var x, out _) == 0 ? x : 96;
        return (object)new { index, name = screen.DeviceName, rect = screen.Bounds, screen.Primary, dpiScale = dpi / 96d };
    }).ToArray();
}
