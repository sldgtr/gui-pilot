using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Automation;

namespace GuiPilot;

internal sealed class Actions
{
    private readonly Settings settings;
    private readonly Windows windows;
    private readonly Automation automation;
    private readonly Pilot pilot;

    internal Actions(Settings settings, Windows windows, Automation automation, Pilot pilot)
    {
        this.settings = settings;
        this.windows = windows;
        this.automation = automation;
        this.pilot = pilot;
    }

    private void Check(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (pilot.Paused) throw new PilotException("paused_by_user", "GUI Pilot is paused by the user.");
    }

    internal sealed class Trace
    {
        internal Action? Validate;
        internal Action? OnSent;
        internal bool? Verified;
        internal volatile bool Sent;
        internal int InFlight;

        internal void Mark(CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Validate?.Invoke();
            token.ThrowIfCancellationRequested();
            if (Sent) return;
            OnSent?.Invoke();
            token.ThrowIfCancellationRequested();
            Sent = true;
        }

        internal void Dispatch(CancellationToken token, Action action)
        {
            Mark(token);
            Interlocked.Increment(ref InFlight);
            try { action(); }
            catch { throw new PilotException("outcome_unknown"); }
            finally { Interlocked.Decrement(ref InFlight); }
        }
    }

    private static void RequirePublic(AutomationElement node)
    {
        if (node.Current.IsPassword) throw new PilotException("password_field");
    }

    internal static void ValidateText(string text, bool multiline)
    {
        if (!multiline && (text.Contains('\r') || text.Contains('\n'))) throw new PilotException("newline_not_allowed");
    }

    private static string? ReadBack(Automation.Target target)
    {
        Automation.Check(target);
        var value = Automation.Get<ValuePattern>(target.Node, ValuePattern.Pattern);
        RequirePublic(target.Node);
        if (value != null) return value.Current.Value;
        var document = Automation.Get<TextPattern>(target.Node, TextPattern.Pattern);
        RequirePublic(target.Node);
        return document?.DocumentRange.GetText(-1);
    }

    internal static void ConfirmBackgroundRecipient(bool sameControl, IntPtr mapped, IntPtr threadFocus, IntPtr windowHwnd, IntPtr recipient)
    {
        if (!sameControl || mapped == IntPtr.Zero || mapped != recipient)
            throw new PilotException("submit_target_mismatch");
        if (threadFocus != mapped && threadFocus != windowHwnd)
            throw new PilotException("submit_target_mismatch");
    }

    private static void ConfirmBackground(Automation.Target target, IntPtr hwnd, IntPtr recipient)
    {
        var node = target.Node;
        RequirePublic(node);
        var mapped = new IntPtr(node.Current.NativeWindowHandle);
        var threadFocus = Native.FocusedChild(hwnd);
        var validChild = mapped != IntPtr.Zero && (mapped == hwnd || Native.IsChild(hwnd, mapped));
        var sameControl = validChild && mapped == recipient &&
            (threadFocus == mapped || AutomationElement.Equals(node, AutomationElement.FromHandle(recipient)));
        ConfirmBackgroundRecipient(sameControl, mapped, threadFocus, hwnd, recipient);
    }

    internal static bool MatchesWrite(string? expected, string? actual) =>
        expected != null && actual != null && expected.ReplaceLineEndings() == actual.ReplaceLineEndings();

    internal object Run(string tool, WindowInfo window, JsonNode args, CancellationToken token, Action begin, Action? onSent = null)
    {
        var trace = new Trace { OnSent = onSent };
        var intent = tool[4..];
        if (intent == "window")
        {
            if (args.Str("action") == "focus" && (!settings.Policy.Foreground || (args.Has("allowForeground") && !args.Flag("allowForeground"))))
                throw new PilotException("foreground_not_allowed");
            begin();
            return Window(window, args, token, trace);
        }
        var mode = args.Str("mode") ?? "auto";
        if (mode is not ("auto" or "input")) throw new PilotException("invalid_mode");
        if (mode == "input" && (!settings.Policy.AllowsInput(settings.Sandbox, args.Flag("allowForeground")) ||
            (args.Has("allowForeground") && !args.Flag("allowForeground"))))
            throw new PilotException("foreground_not_allowed", "Physical input requires explicit authorization.");
        var target = automation.Resolve(window, args, token, intent);
        Automation.Check(target);
        if (target is { Info.Enabled: false }) throw new PilotException("element_disabled");
        Point? point = args.Has("x") && args.Has("y")
            ? Coordinates.Screen(args.Num("x"), args.Num("y"), args.Str("space"), window.Rect)
            : target is { ScreenRect.Width: > 0 } ? Center(target.ScreenRect) : null;
        if (point is null && intent == "click" && args.Str("text") is { } text)
        {
            var (frame, region, _, _) = Capture.Frame(window, new JsonObject(), settings.Policy.BorderlessWgcConsent, token);
            using (frame)
            {
                var match = Capture.Recognize(frame, region.Location, args.Str("language"), token)
                    .FirstOrDefault(line => Capture.Contains(line.Text, text))
                    ?? throw new PilotException("text_not_found");
                var rect = match.Words.FirstOrDefault(word => word.Text.Contains(text, StringComparison.OrdinalIgnoreCase))?.Rect ?? match.Rect;
                point = new Point(window.Rect.X + Center(rect).X, window.Rect.Y + Center(rect).Y);
                Automation.Check(automation.AtPoint(window, point.Value, args, token));
            }
        }
        Check(token);
        begin();
        var method = mode == "input" ? Physical(intent, window, args, point, token, trace)
            : GuardedBackground();
        return new { method, window.Hwnd, window.DpiScale, trace.Verified };

        string GuardedBackground()
        {
            var guard = new BackgroundGuard(pilot, window, trace, token);
            return guard.Run(stop =>
            {
                trace.Validate = () =>
                {
                    Check(stop);
                    guard.Check();
                    if (!Native.IsWindowVisible(window.Handle) || Native.Cloaked(window.Handle))
                        throw new PilotException("window_not_found");
                };
                trace.Validate();
                try { return Background(intent, window, args, target, point, stop, trace); }
                catch (Exception ex) when (trace.Sent && ex is not (PilotException or OperationCanceledException))
                {
                    throw new PilotException("outcome_unknown");
                }
            });
        }
    }

    internal static bool PlainEdit(string name) =>
        name.Equals("Edit", StringComparison.OrdinalIgnoreCase) ||
        name.StartsWith("WindowsForms10.EDIT.", StringComparison.OrdinalIgnoreCase);

    private string Background(string intent, WindowInfo window, JsonNode args, Automation.Target? target,
        Point? point, CancellationToken token, Trace trace)
    {
        var hwnd = window.Handle;
        T Read<T>(Func<T> read)
        {
            token.ThrowIfCancellationRequested();
            var result = read();
            token.ThrowIfCancellationRequested();
            return result;
        }
        void Post(IntPtr recipient, uint message, int value = 0, IntPtr packed = default)
        {
            ValidateRecipient(window, recipient);
            trace.Mark(token);
            Native.Post(recipient, message, value, packed);
        }
        var native = target == null ? IntPtr.Zero : Read(() => new IntPtr(target.Node.Current.NativeWindowHandle));
        var keyTarget = native == hwnd || Native.IsChild(hwnd, native) ? native : Native.FocusedChild(hwnd);
        if (keyTarget == hwnd && target is not null && point.HasValue) keyTarget = Native.DeepChild(hwnd, point.Value);
        var richNotepad = (intent is "type" or "keys") &&
            window.ProcessName.Equals("Notepad", StringComparison.OrdinalIgnoreCase) &&
            target?.Info.ControlType == "Document";
        if (richNotepad && !Native.Class(keyTarget).StartsWith("RichEditD2D", StringComparison.Ordinal))
        {
            Native.EnumChildWindows(hwnd, (child, _) =>
            {
                if (!Native.IsWindowVisible(child) || !Native.Class(child).StartsWith("RichEditD2D", StringComparison.Ordinal)) return true;
                keyTarget = child;
                return false;
            }, IntPtr.Zero);
        }
        // Modern Notepad's document provider activates its RichEdit window from SetValue and TextPattern.Select.
        // The document's HWND supports direct edit messages without activating it.
        var useNativeDocument = richNotepad && Native.Class(keyTarget).StartsWith("RichEditD2D", StringComparison.Ordinal);
        var plainEdit = native != IntPtr.Zero && native == keyTarget && PlainEdit(Native.Class(keyTarget));
        var edit = Native.Class(keyTarget).Contains("edit", StringComparison.OrdinalIgnoreCase);
        if (edit && (GetWindowLong(keyTarget, -16) & 0x20) != 0) throw new PilotException("password_field");
        switch (intent)
        {
            case "click":
            {
                var button = args.Str("button") ?? "left";
                var twice = args.Flag("double");
                var click = Mouse(button);
                if (button == "left" && !twice && target is not null)
                {
                    var invoked = Automation.Invoke(target, token, action => trace.Dispatch(token, action));
                    if (invoked != null) return invoked;
                }
                var screen = Require(point, window);
                var child = Native.DeepChild(hwnd, screen);
                var packed = Coordinates.Pack(Native.Client(child, screen));
                trace.Validate!.Invoke();
                if (button == "left" && !twice && target is not null &&
                    Automation.LegacyInvoke(child, screen, target.Info.Name, action => trace.Dispatch(token, action)))
                    return "legacy_iaccessible";
                Post(child, Native.MouseMove, packed: packed);
                trace.Validate!.Invoke();
                Post(child, click.Down, click.Mask, packed);
                Native.Post(child, click.Up, packed: packed);
                if (twice)
                {
                    trace.Validate!.Invoke();
                    Post(child, click.Double, click.Mask, packed);
                    Native.Post(child, click.Up, packed: packed);
                }
                return "post_message";
            }
            case "type":
            {
                var text = args.Str("text") ?? throw new PilotException("text_required");
                var behavior = args.Str("behavior") ?? (args.Flag("append") ? "append" : "replace");
                if (behavior is not ("append" or "replace")) throw new PilotException("invalid_type_behavior");
                if (target == null) throw new PilotException("element_not_found");
                if (text.Contains('\0')) throw new PilotException("invalid_text");
                ValidateText(text, edit && (GetWindowLong(keyTarget, -16) & 4) != 0);
                var before = behavior == "append" ? ReadBack(target) ?? throw new PilotException("input_unverified") : "";
                var replacement = before + text;
                void VerifyAndSubmit()
                {
                    for (int i = 0; i < 6; i++)
                    {
                        trace.Validate!.Invoke();
                        if (MatchesWrite(replacement, ReadBack(target)))
                        {
                            trace.Verified = true;
                            if (!args.Flag("submit")) return;
                            ConfirmBackground(target, hwnd, keyTarget);
                            PostKeys(window, keyTarget, new[] { 13 }, token, trace);
                            return;
                        }
                        token.WaitHandle.WaitOne(50);
                    }
                    throw new PilotException("outcome_unknown");
                }
                if (plainEdit)
                {
                    Read(() =>
                    {
                        RequirePublic(target!.Node);
                        if (!AutomationElement.Equals(target.Node, AutomationElement.FromHandle(keyTarget)))
                            throw new PilotException("input_target_mismatch");
                        if (behavior == "append" && (before == null || ReadBack(target) != before))
                            throw new PilotException("input_changed");
                        return true;
                    });
                    if (replacement.Contains('\0')) throw new PilotException("invalid_text");
                    trace.Validate!.Invoke();
                    ValidateRecipient(window, keyTarget);
                    if (!Native.IsChild(hwnd, keyTarget) || !PlainEdit(Native.Class(keyTarget)))
                        throw new PilotException("input_target_mismatch");
                    var style = GetWindowLong(keyTarget, -16);
                    if ((style & 0x20) != 0) throw new PilotException("password_field");
                    if ((style & (0x800 | 0x08000000)) != 0) throw new PilotException("element_disabled");
                    ValidateText(replacement, (style & 4) != 0);
                    trace.Mark(token);
                    // WM_SETTEXT bypasses the focus-taking Windows Forms ValuePattern provider.
                    if (Native.SendMessageTimeout(keyTarget, 0x000C, IntPtr.Zero, replacement.ReplaceLineEndings(),
                        2, 500, out var result) == IntPtr.Zero || result == IntPtr.Zero)
                        throw new PilotException("outcome_unknown");
                    VerifyAndSubmit();
                    return "wm_settext";
                }
                var written = !useNativeDocument && Read(() =>
                {
                    var value = Automation.Get<ValuePattern>(target!.Node, ValuePattern.Pattern);
                    if (value == null) return false;
                    if (value.Current.IsReadOnly) throw new PilotException("element_disabled");
                    RequirePublic(target.Node);
                    var previous = behavior == "append" ? value.Current.Value : "";
                    if (behavior == "append" && previous != before) throw new PilotException("input_changed");
                    RequirePublic(target.Node);
                    trace.Dispatch(token, () => value.SetValue(previous + text));
                    return true;
                });
                if (written)
                {
                    VerifyAndSubmit();
                    return "uia_value";
                }
                if (native != keyTarget)
                    Read(() =>
                    {
                        if (!AutomationElement.Equals(target!.Node, AutomationElement.FromHandle(keyTarget)))
                            throw new PilotException("input_target_mismatch");
                        return true;
                    });
                Read(() => { RequirePublic(target!.Node); return true; });
                ValidateText(text, edit && (GetWindowLong(keyTarget, -16) & 4) != 0);
                if (edit)
                {
                    var selectionStart = behavior == "replace" ? 0 : int.MaxValue;
                    var selectionEnd = behavior == "replace" ? -1 : int.MaxValue;
                    Post(keyTarget, Native.EditSetSelection, selectionStart, new IntPtr(selectionEnd));
                    if (text.Length == 0 && behavior == "replace")
                    {
                        ValidateRecipient(window, keyTarget);
                        trace.Mark(token);
                        if (Native.SendMessageTimeout(keyTarget, Native.EditReplaceSelection, new IntPtr(1), "", 2, 500, out _) == IntPtr.Zero)
                            throw new PilotException("outcome_unknown");
                    }
                }
                else if (behavior == "replace" && !SelectDocument(target, token, trace))
                    PostKeys(window, keyTarget, new[] { 17, 65 }, token, trace);
                foreach (var character in text.Replace("\r\n", "\n"))
                {
                    trace.Validate!.Invoke();
                    if (edit && (GetWindowLong(keyTarget, -16) & 0x20) != 0) throw new PilotException("password_field");
                    Post(keyTarget, Native.Char, character == '\n' ? '\r' : character, new IntPtr(1));
                }
                VerifyAndSubmit();
                return "post_message_char";
            }
            case "keys":
            {
                var keys = Keyboard.Parse(args.Str("keys") ?? throw new PilotException("keys_required"));
                if (keys.SequenceEqual(new[] { 17, 65 }))
                {
                    if (target is not null && !plainEdit && !useNativeDocument && SelectDocument(target, token, trace)) return "uia_text_selection";
                    if (edit)
                    {
                        Post(keyTarget, Native.EditSetSelection, 0, new IntPtr(-1));
                        return "post_message_edit_selection";
                    }
                }
                PostKeys(window, keyTarget, keys, token, trace);
                return "post_message_keys";
            }
            case "scroll":
            {
                var horizontal = args.Flag("horizontal");
                var delta = args.Num("delta", -120);
                if (delta == 0) return "no_change";
                if (target is not null && Read(() => Automation.Get<ScrollPattern>(target.Node, ScrollPattern.Pattern)) is { } scroll &&
                    Read(() => horizontal ? scroll.Current.HorizontallyScrollable : scroll.Current.VerticallyScrollable))
                {
                    var amount = (horizontal ? delta > 0 : delta < 0) ? ScrollAmount.SmallIncrement : ScrollAmount.SmallDecrement;
                    for (var i = 0; i < Math.Clamp((int)Math.Abs((long)delta / 120), 1, 20); i++)
                    {
                        trace.Dispatch(token, () => scroll.Scroll(horizontal ? amount : ScrollAmount.NoAmount,
                            horizontal ? ScrollAmount.NoAmount : amount));
                    }
                    return "uia_scroll";
                }
                var screen = Require(point ?? Center(window.Rect), window);
                Post(Native.DeepChild(hwnd, screen), horizontal ? Native.MouseHWheel : Native.MouseWheel,
                    unchecked((int)((uint)(ushort)Math.Clamp(delta, short.MinValue, short.MaxValue) << 16)), Coordinates.Pack(screen));
                return "post_message_wheel";
            }
            case "hover":
            case "drag":
            {
                var from = Require(point, window);
                var child = Native.DeepChild(hwnd, from);
                IntPtr Pos(Point p) => Coordinates.Pack(Native.Client(child, p));
                Post(child, Native.MouseMove, packed: Pos(from));
                if (intent == "hover") return "post_message";
                var to = DragEnd(window, args);
                Automation.Check(automation.AtPoint(window, to, args, token));
                var click = Mouse(args.Str("button") ?? "left");
                var last = from;
                Post(child, click.Down, click.Mask, Pos(from));
                try
                {
                    foreach (var move in Segment(from, to, args))
                    {
                        trace.Validate!.Invoke();
                        Post(child, Native.MouseMove, click.Mask, Pos(move));
                        last = move;
                        Thread.Sleep(12);
                    }
                }
                finally { Native.Post(child, click.Up, packed: Pos(last)); }
                return "post_message_drag";
            }
            default: throw new PilotException("unknown_action");
        }
    }

    [DllImport("user32", EntryPoint = "GetWindowLongW")] private static extern int GetWindowLong(IntPtr hwnd, int index);
    private static bool SelectDocument(Automation.Target target, CancellationToken token, Trace trace)
    {
        if (Automation.Get<TextPattern>(target.Node, TextPattern.Pattern) is not { } pattern ||
            pattern.SupportedTextSelection == SupportedTextSelection.None) return false;
        var range = pattern.DocumentRange;
        trace.Dispatch(token, range.Select);
        return true;
    }

    private static void ValidateRecipient(WindowInfo window, IntPtr recipient)
    {
        Native.GetWindowThreadProcessId(recipient, out var pid);
        if (pid != window.Pid || !Native.IsWindowVisible(recipient) ||
            (recipient != window.Handle && !Native.IsChild(window.Handle, recipient)))
            throw new PilotException("input_target_mismatch");
    }

    private void PostKeys(WindowInfo window, IntPtr hwnd, int[] keys, CancellationToken token, Trace trace)
    {
        var alt = false;
        var posted = new Stack<int>();
        void Key(int key, bool up)
        {
            var parameter = 1u | ((Native.MapVirtualKey((uint)key, 0) & 0xFF) << 16);
            if (Keyboard.Extended(key)) parameter |= 1u << 24;
            if (alt) parameter |= 1u << 29;
            if (up) parameter |= 3u << 30;
            var message = alt || key == 18 ? (up ? Native.SysKeyUp : Native.SysKeyDown) : (up ? Native.KeyUp : Native.KeyDown);
            Native.Post(hwnd, message, key, new IntPtr(unchecked((int)parameter)));
        }
        try
        {
            foreach (var key in keys)
            {
                token.ThrowIfCancellationRequested();
                ValidateRecipient(window, hwnd);
                trace.Mark(token);
                Key(key, false);
                posted.Push(key);
                alt |= key == 18;
            }
        }
        finally
        {
            while (posted.TryPop(out var key))
            {
                Key(key, true);
                if (key == 18) alt = false;
            }
        }
    }

    private string Physical(string intent, WindowInfo window, JsonNode args, Point? point, CancellationToken token, Trace trace)
    {
        var haveCursor = Native.GetCursorPos(out var cursor);
        var previous = Native.GetForegroundWindow();
        void Safe()
        {
            Check(token);
            if (pilot.Input.Interrupted) throw pilot.Input.Rejection(Environment.TickCount64);
            if (Native.GetForegroundWindow() != window.Handle) throw new PilotException("foreground_lost");
        }
        try
        {
            Check(token);
            if (pilot.Input.Interrupted) throw pilot.Input.Rejection(Environment.TickCount64);
            if (previous != window.Handle) trace.Mark(token);
            if (previous != window.Handle && !Native.FocusWindow(window.Handle, token, () => pilot.Input.Interrupted || pilot.Paused)) throw new PilotException("focus_denied");
            Safe();
            switch (intent)
            {
                case "click":
                case "hover":
                case "scroll":
                case "drag":
                {
                    var screen = Require(intent == "scroll" ? point ?? Center(window.Rect) : point, window);
                    if (Native.GetAncestor(Native.WindowFromPoint(screen), 2) != window.Handle)
                        throw new PilotException("point_occluded");
                    if (intent == "hover") { trace.Mark(token); Native.PhysicalMouse(screen, 0); break; }
                    if (intent == "scroll")
                    {
                        trace.Mark(token);
                        Native.PhysicalMouse(screen, args.Flag("horizontal") ? 0x1000u : 0x800, args.Num("delta", -120));
                        break;
                    }
                    var click = Mouse(args.Str("button") ?? "left");
                    var to = intent == "drag" ? DragEnd(window, args) : screen;
                    if (intent == "drag") Automation.Check(automation.AtPoint(window, to, args, token));
                    var repeat = intent == "click" && args.Flag("double") ? 2 : 1;
                    for (var i = 0; i < repeat; i++)
                    {
                        Safe();
                        trace.Mark(token);
                        Native.PhysicalMouse(screen, click.PhysicalDown);
                        var last = screen;
                        try
                        {
                            if (intent == "drag")
                                foreach (var move in Segment(screen, to, args))
                                {
                                    Safe();
                                    Native.PhysicalMouse(move, 0);
                                    last = move;
                                    Thread.Sleep(12);
                                }
                        }
                        finally
                        {
                            // Release the held button without moving the user's cursor back to the drag path.
                            if (pilot.Input.Interrupted || token.IsCancellationRequested || pilot.Paused)
                                Native.ReleaseMouse(click.PhysicalUp);
                            else Native.PhysicalMouse(last, click.PhysicalUp);
                        }
                    }
                    break;
                }
                case "keys":
                    Chord(Keyboard.Parse(args.Str("keys") ?? throw new PilotException("keys_required")));
                    break;
                case "type":
                    if (args.Str("behavior") != "append" && !args.Flag("append")) Chord(new[] { 17, 65 });
                    foreach (var character in args.Str("text") ?? throw new PilotException("text_required"))
                    {
                        Safe();
                        trace.Mark(token);
                        Native.PhysicalKey(character, false, true);
                        Native.PhysicalKey(character, true, true);
                    }
                    if (args.Flag("submit")) Chord(new[] { 13 });
                    break;
                default: throw new PilotException("unknown_action");
            }
            Check(token);
            if (pilot.Input.Interrupted) throw pilot.Input.Rejection(Environment.TickCount64);
            return "send_input";
        }
        finally
        {
            if (!pilot.Input.Interrupted && !pilot.Paused && !token.IsCancellationRequested)
            {
                if (haveCursor && Native.GetCursorPos(out var current) && current != cursor)
                {
                    pilot.Motion.ExpectRestore(cursor, Environment.TickCount64);
                    Native.SetCursorPos(cursor.X, cursor.Y);
                }
                if (!pilot.Input.Interrupted && previous != IntPtr.Zero && previous != window.Handle &&
                    Native.GetForegroundWindow() == window.Handle)
                    Native.SetForegroundWindow(previous);
            }
        }

        void Chord(IEnumerable<int> keys)
        {
            var pressed = new Stack<int>();
            try
            {
                foreach (var key in keys)
                {
                    Safe();
                    trace.Mark(token);
                    Native.PhysicalKey(key, false);
                    pressed.Push(key);
                }
            }
            finally { while (pressed.TryPop(out var key)) Native.PhysicalKey(key, true); }
        }
    }

    private static Point Center(Rectangle rect) => new(rect.X + rect.Width / 2, rect.Y + rect.Height / 2);
    private static Point Require(Point? point, WindowInfo window) =>
        point.HasValue && window.Rect.Contains(point.Value) ? point.Value : throw new PilotException("point_outside_window");

    private static Point DragEnd(WindowInfo window, JsonNode args)
    {
        if (!args.Has("toX") || !args.Has("toY")) throw new PilotException("drag_end_required");
        return Require(Coordinates.Screen(args.Num("toX"), args.Num("toY"), args.Str("space"), window.Rect), window);
    }

    private static IEnumerable<Point> Segment(Point a, Point b, JsonNode args)
    {
        var steps = Math.Clamp(args.Num("steps", 12), 2, 60);
        for (var step = 1; step <= steps; step++)
            yield return new Point(a.X + (b.X - a.X) * step / steps, a.Y + (b.Y - a.Y) * step / steps);
    }

    private static (uint Down, uint Up, uint Double, int Mask, uint PhysicalDown, uint PhysicalUp) Mouse(string button) =>
        button switch
        {
            "left" => (Native.LeftDown, Native.LeftUp, Native.LeftDouble, 1, 2, 4),
            "right" => (Native.RightDown, Native.RightUp, Native.RightDouble, 2, 8, 16),
            "middle" => (Native.MiddleDown, Native.MiddleUp, Native.MiddleDouble, 16, 32, 64),
            _ => throw new PilotException("invalid_mouse_button")
        };

    private object Window(WindowInfo window, JsonNode args, CancellationToken token, Trace trace)
    {
        var hwnd = window.Handle;
        var action = args.Str("action");
        Check(token);
        switch (action)
        {
            case "restore":
                trace.Mark(token);
                if (window.Minimized) Windows.Restore(window, token);
                else if (Native.IsZoomed(hwnd)) Native.ShowWindowAsync(hwnd, 4);
                break;
            case "minimize":
                if (Native.GetForegroundWindow() == hwnd && pilot.YieldRemainingMs > 0)
                    throw pilot.Input.Rejection(Environment.TickCount64);
                trace.Mark(token);
                Native.ShowWindowAsync(hwnd, 7);
                break;
            case "maximize":
            {
                var area = Screen.FromHandle(hwnd).WorkingArea;
                trace.Mark(token);
                if (window.Minimized) Windows.Restore(window, token);
                trace.Mark(token);
                Windows.Position(hwnd, IntPtr.Zero, Native.NoZOrder, area.X, area.Y, area.Width, area.Height);
                return new { action, method = "set_window_pos_work_area", window.Hwnd, window.DpiScale };
            }
            case "move":
                if (!args.Has("x") || !args.Has("y")) throw new PilotException("coordinates_required");
                trace.Mark(token);
                Windows.Position(hwnd, IntPtr.Zero, Native.NoZOrder | Native.NoSize, args.Num("x"), args.Num("y"));
                break;
            case "resize":
                if (args.Num("width") <= 0 || args.Num("height") <= 0) throw new PilotException("invalid_window_size");
                trace.Mark(token);
                Windows.Position(hwnd, IntPtr.Zero, Native.NoZOrder | Native.NoMove, width: args.Num("width"), height: args.Num("height"));
                break;
            case "bottom": trace.Mark(token); Windows.Position(hwnd, Native.Bottom, Windows.NoGeometry); break;
            case "topmost": trace.Mark(token); Windows.Position(hwnd, args.Flag("enabled", true) ? Native.Topmost : Native.NotTopmost, Windows.NoGeometry); break;
            case "close":
                if (Native.GetForegroundWindow() == hwnd && pilot.YieldRemainingMs > 0)
                    throw pilot.Input.Rejection(Environment.TickCount64);
                trace.Mark(token);
                Native.Post(hwnd, Native.Close);
                break;
            case "focus":
                if (pilot.Input.Interrupted) throw pilot.Input.Rejection(Environment.TickCount64);
                trace.Mark(token);
                var focused = Native.FocusWindow(hwnd, token, () => pilot.Input.Interrupted || pilot.Paused);
                Check(token);
                if (pilot.Input.Interrupted) throw pilot.Input.Rejection(Environment.TickCount64);
                if (!focused) throw new PilotException("focus_denied");
                break;
            default: throw new PilotException("unknown_window_action");
        }
        return new { action, method = action is "focus" ? "set_foreground_window" : action == "close" ? "post_message" : "win32",
            window.Hwnd, window.DpiScale };
    }

    internal object Launch(JsonNode args, CancellationToken token)
    {
        var file = args.Str("executable") ?? args.Str("program") ?? throw new PilotException("executable_required");
        var name = Path.GetFileNameWithoutExtension(file);
        if (settings.Policy.Blocked(name, "")) throw new PilotException("blocked_target");
        var arguments = args["args"].Strings();
        var cdp = args.Num("cdpPort");
        if (cdp is < 0 or > 65535) throw new PilotException("invalid_cdp_port");
        if (cdp > 0) arguments = arguments.Concat(new[] { "--remote-debugging-port=" + cdp, "--remote-debugging-address=127.0.0.1" }).ToArray();
        var prior = windows.List().Select(window => window.Hwnd).ToHashSet();
        Check(token);
        var pid = Native.Start(file, arguments, args.Str("cwd"));
        if (!args.Flag("waitForWindow", true)) return new { pid, method = "create_process_no_activate" };
        var clock = Stopwatch.StartNew();
        var limit = Math.Clamp(args.Num("waitMs", 5000), 100, 55000);
        var desired = args.Str("processName") ?? (name.Equals("calc", StringComparison.OrdinalIgnoreCase) ? "CalculatorApp" : name);
        do
        {
            Check(token);
            var window = windows.List().FirstOrDefault(w => !prior.Contains(w.Hwnd) &&
                (w.Pid == pid || w.ProcessName.Equals(desired, StringComparison.OrdinalIgnoreCase)));
            if (window is not null)
            {
                windows.Check(window);
                return new { pid, window, window.Hwnd, window.DpiScale, method = "create_process_no_activate" };
            }
            Thread.Sleep(75);
        } while (clock.ElapsedMilliseconds < limit);
        return new { pid, window = (WindowInfo?)null, method = "create_process_no_activate" };
    }
}
