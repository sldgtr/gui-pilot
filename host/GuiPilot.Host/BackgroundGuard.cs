namespace GuiPilot;

// Observe independently: the UIA provider may still be inside a synchronous COM call
// after the caller's bounded wait has elapsed. Never reposition the physical pointer.
internal sealed class BackgroundGuard
{
    private readonly Pilot pilot;
    private readonly WindowInfo window;
    private readonly Actions.Trace trace;
    private readonly CancellationTokenSource stop;
    private readonly IntPtr original;
    private readonly int originalPid;
    private readonly long input, switches;
    private readonly HashSet<IntPtr> visible = new();
    private readonly object gate = new();
    private Point? cursor;
    private long cursorSequence;
    private long lastMovementInput = long.MinValue;
    private bool leftOriginal;
    private volatile string? failure;
    private long finished;

    internal BackgroundGuard(Pilot pilot, WindowInfo window, Actions.Trace trace, CancellationToken token)
    {
        this.pilot = pilot;
        this.window = window;
        this.trace = trace;
        input = cursorSequence = pilot.UserInputSequence;
        switches = pilot.UserSwitchSequence;
        original = Native.GetForegroundWindow();
        Native.GetWindowThreadProcessId(original, out originalPid);
        if (Native.GetCursorPos(out var p)) cursor = p;
        Native.EnumWindows((h, _) => { if (Native.IsWindowVisible(h)) visible.Add(h); return true; }, IntPtr.Zero);
        stop = CancellationTokenSource.CreateLinkedTokenSource(token);
    }

    internal static bool IsActivation(IntPtr original, IntPtr foreground, IntPtr target,
        bool owned, bool sameProcess, bool previouslyVisible) =>
        foreground != IntPtr.Zero && foreground != original &&
        (foreground == target || owned || (sameProcess && !previouslyVisible));

    internal static bool RestoreAllowed(bool inputChanged, bool leftOriginal, bool sameForeground, bool originalValid) =>
        !inputChanged && !leftOriginal && sameForeground && originalValid;

    internal static bool CursorChanged(Point? previous, Point current, long priorSequence, long sequence) =>
        previous.HasValue && previous.Value != current && priorSequence == sequence;

    private void Sample()
    {
        lock (gate)
        {
            if (failure != null) return;
            var foreground = Native.GetForegroundWindow();
            if (foreground != original && foreground != IntPtr.Zero)
            {
                Native.GetWindowThreadProcessId(foreground, out var pid);
                if (IsActivation(original, foreground, window.Handle,
                    Native.GetAncestor(foreground, 3) == window.Handle, pid == window.Pid, visible.Contains(foreground)))
                {
                    var userSwitch = !trace.Sent || pilot.UserSwitchSequence != switches;
                    var valid = originalPid != 0 && Native.GetWindowThreadProcessId(original, out var currentPid) != 0 &&
                        currentPid == originalPid && Native.IsWindowVisible(original) && !Native.IsIconic(original) &&
                        !Native.Cloaked(original);
                    if (RestoreAllowed(pilot.UserInputSequence != input || userSwitch, leftOriginal,
                        Native.GetForegroundWindow() == foreground, valid))
                        Native.SetForegroundWindow(original);
                    Trip(userSwitch ? "background_user_switch" : "background_focus_changed");
                    return;
                }
                leftOriginal = true;
            }
            if (Native.GetCursorPos(out var now))
            {
                var sequence = pilot.UserInputSequence;
                // A low-level hook can run just before GetCursorPos sees the physical move.
                var tick = Environment.TickCount64;
                if (sequence != cursorSequence) lastMovementInput = tick;
                if (trace.Sent && tick > lastMovementInput + 35 && CursorChanged(cursor, now, cursorSequence, sequence))
                    Trip("background_cursor_changed");
                cursor = now;
                cursorSequence = sequence;
            }
        }
    }

    private void Trip(string reason)
    {
        failure = reason;
        try { if (reason != "background_user_switch") pilot.BackgroundAlert(window.Handle, reason); }
        finally { stop.Cancel(); }
    }

    internal void Check()
    {
        Sample();
        if (failure is { } code) throw new PilotException(code);
    }

    internal string Run(Func<CancellationToken, string> action)
    {
        var token = stop.Token;
        var monitor = Task.Factory.StartNew(Observe, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        try { return action(token); }
        finally
        {
            Interlocked.Exchange(ref finished, Environment.TickCount64);
            // Pilot.Call has its own cancellable wait. Retain the worker's mutation slot
            // through the bounded observation tail so a stale guard cannot undo a new action.
            try { monitor.GetAwaiter().GetResult(); }
            finally { stop.Dispose(); }
            if (failure is { } code) throw new PilotException(code);
        }
    }

    private void Observe()
    {
        long quietSince = 0, cancelledAt = 0;
        while (failure == null)
        {
            // A blocked COM provider can outlive the caller. Never keep restoring
            // the caller's old foreground window indefinitely after timeout.
            if (stop.IsCancellationRequested)
            {
                if (cancelledAt == 0) cancelledAt = Environment.TickCount64;
                if (!trace.Sent || Environment.TickCount64 - cancelledAt >= 5000) break;
            }
            Sample();
            var end = Interlocked.Read(ref finished);
            if (end != 0)
            {
                var now = Environment.TickCount64;
                if (!trace.Sent || now - end >= 5000) break;
                if (Volatile.Read(ref trace.InFlight) == 0)
                {
                    if (quietSince == 0) quietSince = now;
                    if (now - quietSince >= 150) break;
                }
            }
            Thread.Sleep(8);
        }
    }
}
