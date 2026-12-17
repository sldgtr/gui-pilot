namespace GuiPilot;

internal sealed class DoubleEscape
{
    private long? first;
    private bool held;

    internal bool Feed(long now, bool down, bool active, bool injected = false)
    {
        if (injected) return false;
        if (!active) first = null;
        if (!down) { held = false; return false; }
        if (held) return false;
        held = true;
        if (!active) return false;
        if (first is long previous && now - previous is >= 0 and <= 900)
        {
            first = null;
            return true;
        }
        first = now;
        return false;
    }
}

// All coordinates here are physical screen pixels. The hook never records typed text.
internal sealed class MotionFilter
{
    private Point? anchor;
    private Point? restore;
    private long expires;

    internal void ExpectRestore(Point point, long now)
    {
        lock (this) { restore = point; expires = now + 150; }
    }

    internal bool Moved(Point point, bool injected, long now)
    {
        lock (this)
        {
            bool expected = restore == point && now <= expires;
            if (expected || now > expires) restore = null;
            if (injected || expected || !anchor.HasValue) { anchor = point; return false; }
            long dx = (long)point.X - anchor.Value.X, dy = (long)point.Y - anchor.Value.Y;
            if (dx * dx + dy * dy <= 9) return false;
            anchor = point;
            return true;
        }
    }
}

internal sealed class Takeover
{
    private readonly int duration;
    private long? lastUser;
    private bool interrupted, active;
    private long until;
    internal Takeover(int duration) => this.duration = Math.Clamp(duration, 0, 60000);
    internal long YieldUntilTick => Interlocked.Read(ref until);
    internal int Remaining(long now) => (int)Math.Clamp(YieldUntilTick - now, 0, 60000);
    internal bool Active { get { lock (this) return active && !interrupted; } }
    internal bool Interrupted { get { lock (this) return interrupted; } }

    internal static bool IsForeground(string tool, JsonNode args) => tool switch
    {
        "gui_window" => args.Str("action") == "focus",
        "gui_click" or "gui_type" or "gui_keys" or "gui_scroll" or "gui_drag" or "gui_hover"
            => args.Str("mode") == "input",
        _ => false
    };

    internal static string? Caller(string? raw)
    {
        if (raw is null) return null;
        var label = new string(raw.Where(c => c is >= ' ' and <= '~' && c != '[' && c != ']').Take(40).ToArray()).Trim();
        return label.Length == 0 ? null : label;
    }

    internal bool UserInput(long now)
    {
        lock (this)
        {
            lastUser = now;
            if (!active || interrupted) return false;
            interrupted = true;
            Interlocked.Exchange(ref until, now + duration);
            return true;
        }
    }

    internal void Begin(long now, uint? systemIdleMs = null)
    {
        lock (this)
        {
            if (Remaining(now) > 0) throw Rejection(now);
            if ((lastUser.HasValue && now - lastUser.Value < 300) || systemIdleMs is < 300)
            {
                Interlocked.Exchange(ref until, now + duration);
                throw Rejection(now);
            }
            interrupted = false;
            active = true;
        }
    }

    internal void ClearYield()
    {
        lock (this)
        {
            lastUser = null;
            interrupted = false;
            Interlocked.Exchange(ref until, 0);
        }
    }

    internal PilotException Rejection(long now) =>
        new("user_yielding", $"已让权给用户，剩余 {Remaining(now)} ms");
    internal void End() { lock (this) active = false; }
}

internal sealed record Notice(IntPtr Target, string Title, string Tool, string? Caller, bool Foreground, string? Preview = null);
