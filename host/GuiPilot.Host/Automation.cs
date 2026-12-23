using Accessibility;
using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Windows.Automation;

namespace GuiPilot;

internal sealed record ElementInfo(string Ref, string ControlType, string Name, string AutomationId, string? Value,
    Rectangle Rect, string[] Patterns, bool IsPassword, bool Enabled);

internal sealed class Automation
{
    private sealed record Element(AutomationElement Node, ElementInfo Info, Rectangle ScreenRect, int[] Id);
    private sealed record Snapshot(int Pid, IReadOnlyDictionary<string, int[]> IDs);
    private readonly ConcurrentDictionary<long, Snapshot> snapshots = new();

    private static readonly HashSet<string> Interactive = new(StringComparer.OrdinalIgnoreCase)
    {
        "Button", "Edit", "ComboBox", "ListItem", "MenuItem", "TabItem", "CheckBox", "RadioButton",
        "Hyperlink", "TreeItem", "DataItem", "Slider", "Document", "Spinner", "SplitButton", "ScrollBar"
    };
    private static readonly HashSet<string> ActionPatterns = new()
        { "Invoke", "Value", "Toggle", "SelectionItem", "ExpandCollapse", "Scroll" };

    internal sealed record Target(AutomationElement Node, ElementInfo Info, Rectangle ScreenRect);
    private static Target AsTarget(Element entry) => new(entry.Node, entry.Info, entry.ScreenRect);

    internal ElementInfo[] SnapshotElements(WindowInfo window, JsonNode args, CancellationToken token)
    {
        var entries = Scan(window, args, token, interactive: true);
        snapshots[window.Hwnd] = new Snapshot(window.Pid, entries.ToDictionary(entry => entry.Info.Ref, entry => entry.Id));
        return entries.Select(entry => entry.Info).ToArray();
    }

    internal ElementInfo[] Find(WindowInfo window, JsonNode args, CancellationToken token)
    {
        var selector = args["selector"] ?? args;
        if (!selector.Has("name") && args.Str("text") is { } name)
        {
            selector = JsonNode.Parse(selector.ToJsonString())!.Obj();
            selector["name"] = name;
        }
        return Scan(window, args, token, interactive: false)
            .Where(entry => Matches(entry.Info, selector)).Select(entry => entry.Info).ToArray();
    }

    internal Target? Resolve(WindowInfo window, JsonNode args, CancellationToken token, string? intent = null)
    {
        if (args.Str("ref") is { } reference)
        {
            if (!snapshots.TryGetValue(window.Hwnd, out var snapshot) || snapshot.Pid != window.Pid ||
                !snapshot.IDs.TryGetValue(reference, out var runtimeId))
                throw new PilotException("stale_ref", "Take a fresh window snapshot.");
            return Scan(window, args, token, interactive: false).Where(entry => entry.Id.SequenceEqual(runtimeId))
                .Select(AsTarget).FirstOrDefault() ?? throw new PilotException("stale_ref", "Control removed from the window.");
        }

        if (args["selector"] is { } selector)
            return Scan(window, args, token, interactive: false).Where(entry => Matches(entry.Info, selector))
                .Select(AsTarget).FirstOrDefault() ?? throw new PilotException("element_not_found");

        if (intent == "click" && args.Str("text") is { } text)
        {
            return Scan(window, args, token, interactive: true)
                .Where(entry => entry.Info.Enabled && entry.Info.Name.Contains(text, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(entry => entry.Info.Name.Equals(text, StringComparison.OrdinalIgnoreCase))
                .Select(AsTarget).FirstOrDefault();
        }

        if (args.Has("x") && args.Has("y"))
            return AtPoint(window, Coordinates.Screen(args.Num("x"), args.Num("y"), args.Str("space"), window.Rect), args, token);

        if (intent is "type" or "read" or "keys" or "scroll")
        {
            var entries = Scan(window, args, token, interactive: false);
            bool Editable(Element entry) => entry.Info.ControlType is "Edit" or "Document";
            var focused = entries.FirstOrDefault(entry => Focused(entry.Node));
            if (intent is "type" or "keys")
            {
                if (focused is not null && (focused.Info.IsPassword || Editable(focused))) return AsTarget(focused);
                var edits = entries.Where(entry => Editable(entry) && entry.Info.Enabled).ToArray();
                // Prefer a document over a toolbar's edit box when the app never received focus.
                var editable = edits.FirstOrDefault(entry => entry.Info.ControlType == "Document") ?? edits.FirstOrDefault();
                return editable is not null ? AsTarget(editable) : focused is not null ? AsTarget(focused) : null;
            }
            var match = intent == "read"
                ? entries.FirstOrDefault(entry => entry.Info.ControlType == "Document") ?? entries.FirstOrDefault(Editable)
                : entries.FirstOrDefault(entry => entry.Info.Patterns.Contains("Scroll"));
            return match is not null ? AsTarget(match) : focused is not null ? AsTarget(focused) : null;
        }
        return null;
    }

    internal Target? AtPoint(WindowInfo window, Point screen, JsonNode args, CancellationToken token) =>
        Scan(window, args, token, interactive: false).Where(entry => !entry.ScreenRect.IsEmpty && entry.ScreenRect.Contains(screen))
            .OrderByDescending(entry => entry.Info.IsPassword).ThenBy(entry => (long)entry.ScreenRect.Width * entry.ScreenRect.Height)
            .Select(AsTarget).FirstOrDefault();

    private static bool Focused(AutomationElement node)
    {
        try { return node.Current.HasKeyboardFocus; }
        catch (ElementNotAvailableException) { return false; }
    }

    private static bool Matches(ElementInfo entry, JsonNode selector)
    {
        var name = selector.Str("name");
        var regex = selector.Str("nameRegex");
        return (name is null || entry.Name.Contains(name, StringComparison.OrdinalIgnoreCase)) &&
            (regex is null || Regex.IsMatch(entry.Name, regex, RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(100))) &&
            (selector.Str("automationId") is not { } id || entry.AutomationId.Equals(id, StringComparison.OrdinalIgnoreCase)) &&
            (selector.Str("controlType") is not { } type || entry.ControlType.Equals(type, StringComparison.OrdinalIgnoreCase));
    }

    private static List<Element> Scan(WindowInfo window, JsonNode args, CancellationToken token, bool interactive)
    {
        var maxDepth = Math.Clamp(args.Num("maxDepth", 24), 1, 40);
        var maxElements = Math.Clamp(args.Num("maxElements", 250), 1, 450);
        var result = new List<Element>();
        var walker = TreeWalker.ControlViewWalker;
        var nodes = new Stack<(AutomationElement Node, int Depth)>();
        nodes.Push((AutomationElement.FromHandle(window.Handle), 0));
        var visited = 0;
        while (nodes.Count != 0 && result.Count < maxElements && visited++ < 1800)
        {
            token.ThrowIfCancellationRequested();
            var (node, depth) = nodes.Pop();
            try
            {
                var current = node.Current;
                var type = current.ControlType?.ProgrammaticName.Split('.').Last() ?? "";
                var rect = current.BoundingRectangle;
                var inside = rect.IsEmpty ? Rectangle.Empty : Rectangle.Intersect(
                    Rectangle.FromLTRB((int)Math.Floor(rect.Left), (int)Math.Floor(rect.Top),
                        (int)Math.Ceiling(rect.Right), (int)Math.Ceiling(rect.Bottom)), window.Rect);
                var patterns = node.GetSupportedPatterns().Select(pattern =>
                    pattern.ProgrammaticName.Split('.').Last().Replace("Pattern", "")).ToArray();
                if (!interactive || (inside.Width > 0 && inside.Height > 0 && !current.IsOffscreen &&
                    (Interactive.Contains(type) || patterns.Any(ActionPatterns.Contains))))
                {
                    var password = current.IsPassword;
                    var value = password ? null : Get<ValuePattern>(node, ValuePattern.Pattern)?.Current.Value;
                    var data = new ElementInfo("e" + (result.Count + 1), type, current.Name ?? "", current.AutomationId ?? "",
                        value is { Length: > 180 } ? value[..180] : value, Coordinates.Relative(inside, window.Rect.Location),
                        patterns, password, current.IsEnabled);
                    result.Add(new Element(node, data, inside, node.GetRuntimeId()));
                }

                if (depth >= maxDepth) continue;
                var children = new List<AutomationElement>();
                for (var child = walker.GetFirstChild(node); child is not null && children.Count < 450;
                    child = walker.GetNextSibling(child))
                {
                    token.ThrowIfCancellationRequested();
                    children.Add(child);
                }
                for (var i = children.Count - 1; i >= 0; i--) nodes.Push((children[i], depth + 1));
            }
            catch (Exception ex) when (ex is ElementNotAvailableException or COMException) { }
        }
        return result;
    }

    internal static T? Get<T>(AutomationElement node, AutomationPattern pattern) where T : class =>
        node.TryGetCurrentPattern(pattern, out var value) ? value as T : null;

    internal static void Check(Target? target)
    {
        if (target?.Info.IsPassword == true) throw new PilotException("password_field", "The target is a password field.");
    }

    internal static object Read(Target target, int maxChars)
    {
        Check(target);
        var node = target.Node;
        var value = Get<ValuePattern>(node, ValuePattern.Pattern)?.Current.Value;
        var document = Get<TextPattern>(node, TextPattern.Pattern);
        var text = document?.DocumentRange.GetText(maxChars);
        var textSelection = document is { SupportedTextSelection: not SupportedTextSelection.None }
            ? document.GetSelection().Select(range => range.GetText(maxChars)).ToArray() : null;
        var toggle = Get<TogglePattern>(node, TogglePattern.Pattern)?.Current.ToggleState.ToString();
        var selected = Get<SelectionItemPattern>(node, SelectionItemPattern.Pattern)?.Current.IsSelected;
        var selection = Get<SelectionPattern>(node, SelectionPattern.Pattern)?.Current.GetSelection()
            .Select(item => item.Current.Name).ToArray();
        return new { element = target.Info, target.Info.Name, value, text, textSelection, toggle, selected, selection };
    }

    internal static string? Invoke(Target target, CancellationToken token, Action<Action> send)
    {
        var node = target.Node;
        token.ThrowIfCancellationRequested();
        if (Get<InvokePattern>(node, InvokePattern.Pattern) is { } invoke) { send(invoke.Invoke); return "uia_invoke"; }
        if (Get<TogglePattern>(node, TogglePattern.Pattern) is { } toggle) { send(toggle.Toggle); return "uia_toggle"; }
        if (Get<SelectionItemPattern>(node, SelectionItemPattern.Pattern) is { } select)
        { send(select.Select); return "uia_selection"; }
        if (Get<ExpandCollapsePattern>(node, ExpandCollapsePattern.Pattern) is { } expand)
        {
            if (expand.Current.ExpandCollapseState == ExpandCollapseState.Expanded) send(expand.Collapse);
            else send(expand.Expand);
            return "uia_expand_collapse";
        }
        return null;
    }

    [DllImport("oleacc")] private static extern int AccessibleObjectFromWindow(IntPtr hwnd, uint objectId,
        ref Guid iid, [MarshalAs(UnmanagedType.Interface)] out IAccessible accessible);

    internal static bool LegacyInvoke(IntPtr hwnd, Point screen, string name, Action<Action> send)
    {
        var iid = typeof(IAccessible).GUID;
        try
        {
            if (name.Length == 0 || AccessibleObjectFromWindow(hwnd, 0xFFFFFFFC, ref iid, out var access) != 0)
                return false;
            var hit = access.accHitTest(screen.X, screen.Y);
            if (hit is IAccessible child) { access = child; hit = 0; }
            if (hit is not int id || id < 0 || !string.Equals(access.get_accName(id), name, StringComparison.OrdinalIgnoreCase) ||
                string.IsNullOrWhiteSpace(access.get_accDefaultAction(id))) return false;
            send(() => access.accDoDefaultAction(id));
            return true;
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException or ArgumentException) { return false; }
    }
}
