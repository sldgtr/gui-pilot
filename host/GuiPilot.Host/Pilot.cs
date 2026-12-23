using System.Diagnostics;

namespace GuiPilot;

internal sealed class Pilot
{
    internal static readonly HashSet<string> Mutations = new(StringComparer.Ordinal)
    {
        "gui_click", "gui_type", "gui_keys", "gui_scroll", "gui_drag", "gui_hover", "gui_launch", "gui_window", "exec",
        "cdp_act", "workstation_start", "workstation_stop", "workstation_exec"
    };

    private readonly Settings settings;
    private readonly Windows windows;
    private readonly Automation automation = new();
    private readonly Capture capture;
    private readonly Actions actions;
    private readonly SemaphoreSlim workers = new(8);
    private readonly SemaphoreSlim actionQueue = new(1);
    private readonly object auditLock = new();
    private int paused, active;
    private readonly object pauseLock = new();
    private CancellationTokenSource pauseSignal = new();
    internal event Action? StateChanged;
    internal event Action<Notice>? ActionStarted;
    internal bool Paused => Volatile.Read(ref paused) != 0;
    internal bool Busy => Volatile.Read(ref active) != 0;
    internal readonly Takeover Input;
    internal readonly MotionFilter Motion = new();
    private long lastForeground = -4000;
    private string? activeCaller;
    internal string? ActiveCaller => Volatile.Read(ref activeCaller);
    internal long YieldUntilTick => Input.YieldUntilTick;
    internal int YieldRemainingMs => Input.Remaining(Environment.TickCount64);
    internal bool ForegroundActive => !Paused && Input.Active;
    internal volatile bool Healthy;
    internal string State => Paused ? "paused" : !Healthy ? "unavailable" : YieldRemainingMs > 0 ? "yielding" :
        ForegroundActive ? "foreground" : Busy ? "background" : "idle";
    internal object Release()
    {
        Input.Release();
        StateChanged?.Invoke();
        return new { state = State, released = true };
    }
    internal void Watch(bool healthy)
    {
        Healthy = healthy;
        if (!healthy && Input.Active) Release();
        if (Input.Expire(Environment.TickCount64)) StateChanged?.Invoke();
    }
    internal bool RecentlyForeground => Environment.TickCount64 - Interlocked.Read(ref lastForeground) <= 3000;

    private long inputSequence, switchSequence, backgroundBlockedUntil;
    internal long UserInputSequence => Interlocked.Read(ref inputSequence);
    internal long UserSwitchSequence => Interlocked.Read(ref switchSequence);

    internal void BackgroundAlert(IntPtr hwnd, string reason)
    {
        var now = Environment.TickCount64;
        Interlocked.Exchange(ref backgroundBlockedUntil, now + Math.Max(3000, settings.Policy.UserYieldCooldownMs));
        Input.Cooldown(now);
        StateChanged?.Invoke();
        ActionStarted?.Invoke(new Notice(hwnd, reason, "guard", ActiveCaller, false, "focus_alert"));
    }

    internal void UserInput(long now, bool switching = true)
    {
        if (switching) Interlocked.Increment(ref switchSequence);
        Interlocked.Increment(ref inputSequence);
        if (Input.UserInput(now)) { Interlocked.Exchange(ref lastForeground, now); StateChanged?.Invoke(); }
    }

    internal bool OverlayEnabled => settings.Policy.Overlay;
    internal bool PreviewBlocked => Paused || YieldRemainingMs > 0 || ForegroundActive || Input.Capturing;
    internal void Preview(string state, string? caller)
    {
        if (state != "hide" && ForegroundActive) throw new PilotException("preview_blocked_by_state");
        if (!settings.TestHooks || state is not ("foreground" or "background" or "yielding" or "paused" or "hide"))
            throw new PilotException("invalid_preview");
        ActionStarted?.Invoke(new Notice(Native.GetForegroundWindow(), "Preview", "gui_click",
            Takeover.Caller(caller), state == "foreground", state));
    }

    internal Pilot(Settings settings)
    {
        this.settings = settings;
        windows = new Windows(settings.Policy);
        Input = new Takeover(settings.Policy.UserYieldCooldownMs);
        actions = new Actions(settings, windows, automation, this);
        capture = new Capture(settings);
    }

    internal void SetPaused(bool value)
    {
        CancellationTokenSource? toCancel = null;
        lock (pauseLock)
        {
            if (Paused == value) return;
            Interlocked.Exchange(ref paused, value ? 1 : 0);
            if (value) { Input.End(); toCancel = pauseSignal; }
            else
            {
                pauseSignal = new CancellationTokenSource();
                Input.ClearYield();
            }
        }
        if (toCancel is not null) Task.Run(() => { try { toCancel.Cancel(); } catch (ObjectDisposedException) { } });
        StateChanged?.Invoke();
    }

    internal void Guard()
    {
        if (Paused) throw new PilotException("paused_by_user", "GUI Pilot is paused by the user.");
    }

    internal async Task<object> Call(string tool, JsonNode args, CancellationToken abort, string? caller = null)
    {
        if (tool == "gui_release") return Release();
        var foregroundRequest = Takeover.IsForeground(tool, args);
        var ticket = foregroundRequest ? Input.Ticket() : default;
        int sent = 0;
        caller = Takeover.Caller(caller);
        var mutation = Mutations.Contains(tool);
        var clock = Stopwatch.StartNew();
        WindowInfo? target = null;
        string result = "ok";
        string? method = null;
        var timeout = Math.Clamp(args.Num("timeoutMs", tool == "gui_wait" ? 10000 : settings.Policy.Timeout), 100, 60000);
        CancellationToken suspension;
        lock (pauseLock) suspension = mutation ? pauseSignal.Token : CancellationToken.None;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(abort, suspension, ticket.Signal);
        deadline.CancelAfter(timeout);
        var token = deadline.Token;
        var locked = false;
        try
        {
            if (mutation)
            {
                Guard();
                if (Takeover.IsForeground(tool, args) && YieldRemainingMs > 0)
                    throw Input.Rejection(Environment.TickCount64);
                await actionQueue.WaitAsync(token);
                locked = true;
                Guard();
                if (Environment.TickCount64 < Interlocked.Read(ref backgroundBlockedUntil))
                    throw new PilotException("background_cooldown");
            }
            await workers.WaitAsync(token);
            var done = new TaskCompletionSource<object>(TaskCreationOptions.RunContinuationsAsynchronously);
            var worker = new Thread(() =>
            {
                try
                {
                    token.ThrowIfCancellationRequested();
                    if (mutation)
                    {
                        Guard();
                        Volatile.Write(ref activeCaller, caller);
                        Interlocked.Increment(ref active);
                        StateChanged?.Invoke();
                    }
                    try
                    {
                        using var release = foregroundRequest ? token.Register(Input.End) : default;
                        done.TrySetResult(Execute(tool, args, value => target = value, token,
                            ticket.Generation, () => Interlocked.Exchange(ref sent, 1)));
                    }
                    catch
                    {
                        if (foregroundRequest) Input.End();
                        throw;
                    }
                    finally
                    {
                        if (mutation)
                        {
                            var wasForeground = Input.Executing;
                            if (wasForeground) Input.Finish(Environment.TickCount64, 28000);
                            if (wasForeground) Interlocked.Exchange(ref lastForeground, Environment.TickCount64);
                            Interlocked.Decrement(ref active);
                            Volatile.Write(ref activeCaller, null);
                            StateChanged?.Invoke();
                        }
                    }
                }
                catch (Exception ex) { done.TrySetException(ex); }
                finally
                {
                    workers.Release();
                    if (mutation) actionQueue.Release();
                }
            })
            { IsBackground = true, Name = "GuiPilot MTA " + tool };
            worker.SetApartmentState(ApartmentState.MTA);
            worker.Start();
            locked = false;
            var payload = await done.Task.WaitAsync(token);
            method = payload.GetType().GetProperty("method")?.GetValue(payload)?.ToString();
            return payload;
        }
        catch (OperationCanceledException)
        {
            if (Volatile.Read(ref sent) != 0) throw new PilotException(result = "outcome_unknown");
            if (ticket.Signal.IsCancellationRequested) throw new PilotException(result = "released");
            result = suspension.IsCancellationRequested ? "paused_by_user" : abort.IsCancellationRequested ? "cancelled" : "timeout";
            if (result == "paused_by_user") throw new PilotException(result, "GUI Pilot is paused by the user.");
            throw new PilotException(result, "GUI operation timed out or was cancelled.");
        }
        catch (PilotException ex) { result = ex.Code; throw; }
        catch { result = "host_error"; throw; }
        finally
        {
            if (locked) actionQueue.Release();
            if (mutation) Audit(tool, target?.ProcessName ?? args.Str("executable"), target?.Title, method, result, clock.ElapsedMilliseconds, caller, foregroundRequest, target?.Hwnd);
        }
    }

    private object Execute(string tool, JsonNode args, Action<WindowInfo> audited, CancellationToken token, long generation, Action onSent)
    {
        WindowInfo Target()
        {
            var window = windows.Need(args);
            audited(window);

            return window;
        }

        switch (tool)
        {
            case "gui_status":
                var remaining = YieldRemainingMs;
                return new
                {
                    online = true, version = "1.3.0", takeoverWarningMs = 2000, backgroundGuard = true, state = State, mode = settings.Sandbox ? "sandbox" : "local",
                    paused = Paused, busy = Busy, pid = Environment.ProcessId, sessionId = Process.GetCurrentProcess().SessionId,
                    hasConsole = Native.GetConsoleWindow() != IntPtr.Zero, displays = Windows.Displays(), ocrLanguages = Capture.Languages(),
                    overlayEnabled = settings.Policy.Overlay, foregroundActive = ForegroundActive,
                    yielding = remaining > 0, yieldRemainingMs = remaining, activeCaller = ForegroundActive ? Input.Owner : ActiveCaller,
                    testHooks = settings.TestHooks, windowCount = windows.List().Count
                };
            case "gui_windows":
            {
                var query = args.Str("query");

                var result = Windows.HasTarget(args)
                    ? windows.Match(args) is { } window ? new[] { window } : Array.Empty<WindowInfo>()
                    : windows.List();
                return new { windows = result.Where(item => query is null ||
                    item.Title.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                    item.ProcessName.Contains(query, StringComparison.OrdinalIgnoreCase)).Select(item => new
                    {
                        item.WindowRef, item.Hwnd, item.Pid, item.ProcessName, item.Title, item.Rect,
                        bounds = item.Rect, item.Minimized, item.Foreground, item.DpiScale
                    }).ToArray() };
            }
            case "gui_snapshot":
            case "gui_screenshot":
            {
                var window = tool == "gui_snapshot" || Windows.HasTarget(args) ? Target() : null;
                if (window is null && windows.List().Any(item => !item.Minimized && settings.Policy.Blocked(item.ProcessName, item.Title)))
                    throw new PilotException("blocked_capture", "Protected window visible. Specify a safe target.");
                var restored = window is not null && Windows.Restore(window, token);
                if (restored) window = Target();
                var elements = tool == "gui_snapshot" && window is not null ? automation.SnapshotElements(window, args, token) : null;
                var (image, region, method, dpi) = Capture.Frame(window, args, settings.Policy.BorderlessWgcConsent, token);
                using (image)
                {
                    var ocr = args.Flag("ocr") ? Capture.Recognize(image, region.Location, args.Str("language"), token) : null;
                    token.ThrowIfCancellationRequested();
                    var shot = capture.Save(image, region, method, dpi, restored, args.Flag("includeImage", true), elements);
                    return new { shot.Path, shot.RawPath, shot.Width, shot.Height, shot.DpiScale, shot.Method, shot.RestoredFromMinimized,
                        shot.MarkCount, shot.ImageBase64, shot.Region, elements, ocr, window };
                }
            }
            case "gui_find":
            {
                var window = Target();
                var elements = args.Flag("ocrOnly") ? Array.Empty<ElementInfo>() : automation.Find(window, args, token);
                var query = args.Str("text") ?? (args["selector"] ?? args).Str("name");
                var ocr = (args.Flag("ocrOnly") || (elements.Length == 0 && args.Flag("ocr", true))) && query is not null
                    ? ReadOcr(window, args, token).Where(line => Capture.Contains(line.Text, query)).ToArray()
                    : Array.Empty<Capture.Line>();
                return new { elements, ocr, found = elements.Length != 0 || ocr.Length != 0, window.DpiScale };
            }
            case "gui_read":
            {
                var window = Target();
                if (args.Has("region") || args.Flag("ocr")) return new { ocr = ReadOcr(window, args, token), window.DpiScale };
                var target = automation.Resolve(window, args, token, "read") ?? throw new PilotException("element_not_found");
                return new { result = Automation.Read(target, Math.Clamp(args.Num("maxChars", 20000), 1, 100000)), window.DpiScale };
            }
            case "gui_wait": return Wait(args, token);
            case "gui_launch":
                ActionStarted?.Invoke(new Notice(IntPtr.Zero, Path.GetFileName(args.Str("executable")) ?? "Application", tool, ActiveCaller, false));
                return actions.Launch(args, token);
            case "gui_window":
            case "gui_click":
            case "gui_type":
            case "gui_keys":
            case "gui_scroll":
            case "gui_drag":
            case "gui_hover":
            {
                var window = Target();
                var foreground = Takeover.IsForeground(tool, args);
                return actions.Run(tool, window, args, token, () =>
                {
                    token.ThrowIfCancellationRequested();
                    Guard();
                    windows.Check(window);
                    if (!foreground)
                    {
                        ActionStarted?.Invoke(new Notice(window.Handle, window.Title, tool, ActiveCaller, false));
                        return;
                    }
                    if (!settings.Policy.Foreground) throw new PilotException("foreground_not_allowed");
                    var notify = ActionStarted;
                    if (!Healthy || (!settings.Sandbox && (!OverlayEnabled || notify == null)))
                        throw new PilotException("unavailable", "Foreground action blocked: takeover notice unavailable.");
                    var warn = Input.StartAction(Environment.TickCount64, settings.Sandbox ? null : Native.IdleMs(),
                        ActiveCaller, generation, window.Handle, window.Pid);
                    try
                    {
                        Interlocked.Exchange(ref lastForeground, Environment.TickCount64);
                        notify?.Invoke(new Notice(window.Handle, window.Title, tool, ActiveCaller, true,
                            Warn: warn && !settings.Sandbox, Cancellation: token));
                        token.ThrowIfCancellationRequested();
                        Guard();
                        if (!Healthy || (!settings.Sandbox && !OverlayEnabled)) throw new PilotException("unavailable");
                        if (!Input.Active) throw Input.Rejection(Environment.TickCount64);
                        windows.Check(window);
                    }
                    catch
                    {
                        Input.End();
                        StateChanged?.Invoke();
                        throw;
                    }
                }, onSent);
            }
            case "exec":
                if (!settings.Sandbox) throw new PilotException("sandbox_only");
                return Exec(args, token);
            default: throw new PilotException("unknown_tool");
        }
    }

    private Capture.Line[] ReadOcr(WindowInfo window, JsonNode args, CancellationToken token)
    {
        if (Windows.Restore(window, token)) window = window with { Rect = Native.Bounds(window.Handle), Minimized = false };
        var (image, region, _, _) = Capture.Frame(window, args, settings.Policy.BorderlessWgcConsent, token);
        using (image) return Capture.Recognize(image, region.Location, args.Str("language"), token);
    }

    private object Wait(JsonNode args, CancellationToken token)
    {
        var condition = args.Str("condition") ?? "window";
        byte[]? baseline = null;
        var clock = Stopwatch.StartNew();
        while (true)
        {
            token.ThrowIfCancellationRequested();
            var window = windows.Match(args);
            if (window is not null)
            {
                windows.Check(window);
                switch (condition)
                {
                    case "window": return new { matched = true, window, elapsedMs = clock.ElapsedMilliseconds };
                    case "element":
                        var elements = automation.Find(window, args, token);
                        if (elements.Length > 0) return new { matched = true, elements, window, elapsedMs = clock.ElapsedMilliseconds };
                        break;
                    case "text":
                        var text = args.Str("text") ?? throw new PilotException("text_required");
                        var found = ReadOcr(window, args, token).Where(row => Capture.Contains(row.Text, text)).ToArray();
                        if (found.Length > 0) return new { matched = true, ocr = found, window, elapsedMs = clock.ElapsedMilliseconds };
                        break;
                    case "change":
                        var (image, _, _, _) = Capture.Frame(window, args, settings.Policy.BorderlessWgcConsent, token);
                        using (image)
                        using (var sample = new Bitmap(image, new Size(36, 36)))
                        {
                            var current = Enumerable.Range(0, 36 * 36).Select(i =>
                            {
                                var color = sample.GetPixel(i % 36, i / 36);
                                return (byte)((color.R + color.G + color.B) / 3);
                            }).ToArray();
                            if (baseline is not null)
                            {
                                var difference = current.Zip(baseline, (a, b) => Math.Abs(a - b)).Average() / 255;
                                var ratio = double.TryParse(args.Str("threshold"), System.Globalization.NumberStyles.Float,
                                    System.Globalization.CultureInfo.InvariantCulture, out var limit) ? Math.Clamp(limit, 0.001, 1) : 0.025;
                                if (difference >= ratio) return new { matched = true, difference, window, elapsedMs = clock.ElapsedMilliseconds };
                            }
                            baseline ??= current;
                        }
                        break;
                    default: throw new PilotException("unknown_wait_condition");
                }
            }
            token.WaitHandle.WaitOne(Math.Clamp(args.Num("pollMs", 200), 50, 5000));
        }
    }

    private object Exec(JsonNode args, CancellationToken token)
    {
        Guard();
        var executable = args.Str("executable") ?? (args.Has("command") ? "cmd.exe" : throw new PilotException("executable_required"));
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
            WorkingDirectory = args.Str("cwd") ?? Environment.CurrentDirectory
        };
        if (args.Str("command") is { } command)
        {
            if (args.Has("executable")) throw new PilotException("conflicting_exec_parameters");
            start.Arguments = "/d /s /c \"" + command + "\"";
        }
        else foreach (var item in args["args"].Strings()) start.ArgumentList.Add(item);
        using var process = Process.Start(start) ?? throw new PilotException("exec_failed");
        using var cancellation = token.Register(() =>
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        });
        var stdout = Drain(process.StandardOutput);
        var stderr = Drain(process.StandardError);
        process.WaitForExitAsync(token).GetAwaiter().GetResult();
        Task.WhenAll(stdout, stderr).WaitAsync(token).GetAwaiter().GetResult();
        return new { process.Id, process.ExitCode, stdout = stdout.Result, stderr = stderr.Result, method = "sandbox_process" };
    }

    private static async Task<string> Drain(StreamReader reader)
    {
        var value = new System.Text.StringBuilder();
        var buffer = new char[4096];
        while (await reader.ReadAsync(buffer.AsMemory()) is var count && count > 0)
            value.Append(buffer, 0, Math.Min(count, 65536 - value.Length));
        return value.ToString();
    }

    internal void Audit(string tool, string? process, string? title, string? method, string result, long elapsedMs, string? caller = null, bool? foregroundRequested = null, long? hwnd = null)
    {
        try
        {
            lock (auditLock)
            {
                Directory.CreateDirectory(settings.Logs);
                var time = DateTimeOffset.UtcNow;
                var line = JsonSerializer.Serialize(new { time, tool, process, title, method, result, elapsedMs, foregroundRequested, hwnd, caller = Takeover.Caller(caller) }, Json.Options);
                File.AppendAllText(Path.Combine(settings.Logs, $"audit-{time:yyyyMMdd}.jsonl"), line + Environment.NewLine);
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    internal void Cleanup() => capture.Cleanup();
}
