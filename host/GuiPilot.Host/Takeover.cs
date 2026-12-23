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

    internal bool Moved(Point point, bool injected, long now, bool strict = false)
    {
        lock (this)
        {
            bool expected = restore == point && now <= expires;
            if (expected || now > expires) restore = null;
            if (injected || expected || !anchor.HasValue) { anchor = point; return false; }
            long dx = (long)point.X - anchor.Value.X, dy = (long)point.Y - anchor.Value.Y;
            if (dx * dx + dy * dy <= (strict ? 0 : 9)) return false;
            anchor = point;
            return true;
        }
    }
}

internal sealed class Takeover
{
    private int duration;
    private long finishedAt;
    internal void Update(int cooldown, int lease, long now)
    {
        lock (this)
        {
            if (until > now) Interlocked.Exchange(ref until, until - duration + cooldown);
            duration = cooldown;
            if (active && !Executing) { expires = finishedAt + lease; Expire(now); }
        }
    }
    private long? lastUser;
    private bool interrupted, active;
    private long until, expires;
    internal string? Owner { get; private set; }
    internal bool Executing { get; private set; }
    internal void Finish(long now, int ms)
    {
        lock (this) { if (Executing) { Executing = false; finishedAt = now; expires = now + ms; } }
    }
    internal bool Expire(long now)
    {
        lock (this)
        {
            if (!active || Executing || now < expires) return false;
            End();
            return true;
        }
    }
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
            Expire(now);
            lastUser = now;
            if (!active || interrupted) return false;
            interrupted = true;
            Interlocked.Exchange(ref until, now + duration);
            return true;
        }
    }

    private long releaseGeneration, captureSequence;
    private CancellationTokenSource releaseSignal = new();
    private bool capturing;
    internal (long Generation, CancellationToken Signal) Ticket()
    {
        lock (this) return (releaseGeneration, releaseSignal.Token);
    }
    internal void Release()
    {
        CancellationTokenSource old;
        lock (this)
        {
            releaseGeneration++;
            old = releaseSignal;
            releaseSignal = new();
            End();
        }
        old.Cancel();
    }
    internal long Hide()
    {
        lock (this)
        {
            if (Executing || capturing) throw new PilotException("capture_busy");
            capturing = true;
            return ++captureSequence;
        }
    }
    internal bool Capturing { get { lock (this) return capturing; } }
    internal bool Hidden(long sequence)
    {
        lock (this) return capturing && sequence == captureSequence;
    }
    internal void Restored(long sequence)
    {
        lock (this) if (sequence == captureSequence) capturing = false;
    }
    private IntPtr leaseTarget;
    private int leasePid;
    // Only a completed, still-live lease for the same known caller and window may skip warning.
    internal bool StartAction(long now, uint? idle, string? caller, long generation, IntPtr target, int pid)
    {
        lock (this)
        {
            Expire(now);
            var reuse = Active && !Executing && caller != null && caller == Owner &&
                target != IntPtr.Zero && leaseTarget == target && pid == leasePid;
            Begin(now, idle, caller, generation);
            leaseTarget = target;
            leasePid = pid;
            return !reuse;
        }
    }

    internal void Cooldown(long now)
    {
        lock (this)
        {
            End();
            lastUser = now;
            Interlocked.Exchange(ref until, Math.Max(until, now + Math.Max(duration, 3000)));
        }
    }

    internal void Begin(long now, uint? systemIdleMs = null, string? owner = null, long? generation = null)
    {
        lock (this)
        {
            Expire(now);
            if (generation.HasValue && generation != releaseGeneration) throw new PilotException("released");
            if (capturing) throw new PilotException("unavailable");
            if (Remaining(now) > 0) throw Rejection(now);
            if ((lastUser.HasValue && now - lastUser.Value < 300) || (!Active && systemIdleMs is < 300))
            {
                Interlocked.Exchange(ref until, now + duration);
                throw Rejection(now);
            }
            interrupted = false;
            Owner = owner;
            Executing = active = true;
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
        new("user_yielding", $"User has control. Retry in {Remaining(now)} ms.");
    internal void End() { lock (this) { interrupted |= active; active = Executing = false; Owner = null; leaseTarget = IntPtr.Zero; leasePid = 0; } }
}

internal sealed record Notice(IntPtr Target, string Title, string Tool, string? Caller, bool Foreground, string? Preview = null,
    bool Warn = false, CancellationToken Cancellation = default);
