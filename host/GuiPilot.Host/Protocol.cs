using System.Net;
using System.Text.RegularExpressions;

namespace GuiPilot;

internal sealed class PilotException : Exception
{
    internal string Code { get; }
    internal PilotException(string code, string? message = null) : base(message ?? code) => Code = code;
}

internal static class Json
{
    internal static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);
    internal static JsonObject Obj(this JsonNode? value) => value as JsonObject ?? new JsonObject();
    internal static string? Str(this JsonNode? value, string key) => value?[key]?.ToString();
    internal static bool Flag(this JsonNode? value, string key, bool fallback = false) =>
        bool.TryParse(value.Str(key), out var result) ? result : fallback;
    internal static int Num(this JsonNode? value, string key, int fallback = 0) =>
        int.TryParse(value.Str(key), out var result) ? result : fallback;
    internal static bool Has(this JsonNode? value, string key) => value?[key] is not null;
    internal static string[] Strings(this JsonNode? node) =>
        node is JsonArray array ? array.Select(item => item?.GetValue<string>() ?? "").ToArray() : Array.Empty<string>();
    internal static JsonNode? ParseFile(string path) => File.Exists(path) ? JsonNode.Parse(File.ReadAllText(path)) : null;
}

internal sealed class Policy
{
    private static readonly string[] DefaultProcesses =
        { "KeePass*", "1Password*", "Bitwarden*", "CredentialUIBroker", "consent", "LogonUI" };
    private static readonly string[] DefaultTitles = { "*支付*", "*付款*", "*密码*", "*网上银行*", "*Windows Security*" };
    private readonly string[] processes;
    private readonly string[] titles;
    internal bool Foreground { get; }
    internal bool Overlay { get; }
    internal int UserYieldCooldownMs { get; }
    internal bool BorderlessWgcConsent { get; }
    internal int Timeout { get; }
    internal int HotkeyModifiers { get; }
    internal int HotkeyKey { get; }

    internal Policy(JsonNode? config)
    {
        var policy = config?["policy"];
        processes = DefaultProcesses.Concat(policy?["blockedProcesses"].Strings() ?? Array.Empty<string>()).ToArray();
        titles = DefaultTitles.Concat(policy?["blockedTitles"].Strings() ?? Array.Empty<string>()).ToArray();
        Foreground = policy.Flag("allowForegroundInput", true);
        Overlay = config.Flag("showOverlay", true);
        UserYieldCooldownMs = Math.Clamp(policy.Num("userYieldCooldownMs", 5000), 0, 60000);
        BorderlessWgcConsent = config?["capture"].Flag("wgcBorderlessConsent") == true;
        Timeout = Math.Clamp(config.Num("uiaTimeoutMs", 8000), 100, 60000);
        var hotkey = Keyboard.Parse(config.Str("pauseHotkey") ?? "ctrl+alt+esc");
        HotkeyKey = hotkey[^1];
        HotkeyModifiers = 0x4000;
        foreach (var key in hotkey.SkipLast(1))
            HotkeyModifiers |= key switch { 0x11 => 2, 0x12 => 1, 0x10 => 4, _ => 0 };
    }

    internal bool Blocked(string process, string title) =>
        processes.Any(pattern => Match(process, pattern)) || titles.Any(pattern => Match(title, pattern));

    private static bool Match(string text, string pattern) => Regex.IsMatch(text,
        "^" + Regex.Escape(pattern).Replace("\\*", ".*").Replace("\\?", ".") + "$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

    internal bool AllowsInput(bool sandbox, bool explicitlyAllowed = true) => sandbox || Foreground;
}

internal sealed record Settings(bool Sandbox, IPAddress Bind, int Port, string Data, string TokenFile,
    string? Announce, bool TestHooks, Policy Policy)
{
    internal string Shots => Path.Combine(Data, "shots");
    internal string Logs => Path.Combine(Data, "logs");

    internal static Settings Parse(string[] args)
    {
        var options = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var i = 0; i < args.Length; i++)
        {
            var option = args[i];
            if (option == "--test-hooks") { options[option] = "true"; continue; }
            if (option is not ("--mode" or "--bind" or "--port" or "--token-file" or "--announce") || i + 1 == args.Length)
                throw new ArgumentException("Invalid startup option: " + option);
            options[option] = args[++i];
        }

        var mode = options.GetValueOrDefault("--mode", "local");
        if (mode is not ("local" or "sandbox")) throw new ArgumentException("Invalid host mode");
        var sandbox = mode == "sandbox";
        var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GuiPilot");
        var tokenFile = Path.GetFullPath(options.GetValueOrDefault("--token-file", Path.Combine(root, "token")));
        var announce = options.GetValueOrDefault("--announce");
        var data = sandbox ? Path.GetDirectoryName(Path.GetFullPath(announce ?? tokenFile))! : root;
        var bind = IPAddress.Parse(options.GetValueOrDefault("--bind", "127.0.0.1"));
        var port = int.Parse(options.GetValueOrDefault("--port", "38420"));
        if (!sandbox && (!bind.Equals(IPAddress.Loopback) || port != 38420))
            throw new ArgumentException("Main desktop must listen on 127.0.0.1:38420");
        return new Settings(sandbox, bind, port, data, tokenFile, announce, options.ContainsKey("--test-hooks"),
            new Policy(Json.ParseFile(Path.Combine(root, "config.json"))));
    }
}

internal static class Coordinates
{
    internal static Point Screen(int x, int y, string? space, Rectangle window) => space switch
    {
        null or "window" => new Point(checked(x + window.X), checked(y + window.Y)),
        "screen" => new Point(x, y),
        _ => throw new PilotException("invalid_coordinate_space")
    };

    internal static Rectangle Relative(Rectangle rect, Point origin) =>
        new(rect.X - origin.X, rect.Y - origin.Y, rect.Width, rect.Height);

    internal static IntPtr Pack(Point point) => new(unchecked((int)((uint)(ushort)point.Y << 16) | (ushort)point.X));
}

internal static class Keyboard
{
    private static readonly Dictionary<string, int> Named = new(StringComparer.OrdinalIgnoreCase)
    {
        ["ctrl"] = 0x11, ["control"] = 0x11, ["alt"] = 0x12, ["shift"] = 0x10,
        ["enter"] = 0x0D, ["return"] = 0x0D, ["esc"] = 0x1B, ["escape"] = 0x1B,
        ["tab"] = 9, ["backspace"] = 8, ["space"] = 32, ["delete"] = 0x2E,
        ["insert"] = 0x2D, ["home"] = 0x24, ["end"] = 0x23, ["pageup"] = 0x21,
        ["pagedown"] = 0x22, ["left"] = 0x25, ["up"] = 0x26, ["right"] = 0x27, ["down"] = 0x28
    };

    internal static int[] Parse(string chord)
    {
        int Key(string part)
        {
            if (Named.TryGetValue(part, out var named)) return named;
            if (part.Length == 1 && (part[0] is >= 'A' and <= 'Z' or >= 'a' and <= 'z' or >= '0' and <= '9')) return char.ToUpperInvariant(part[0]);
            if (part.StartsWith("f", StringComparison.OrdinalIgnoreCase) && int.TryParse(part[1..], out var number) &&
                number is >= 1 and <= 24) return 0x6F + number;
            throw new PilotException("invalid_keys", "Unknown key: " + part);
        }

        var keys = chord.Split('+', StringSplitOptions.TrimEntries).Select(Key).ToArray();
        if (keys.Length > 4 || keys.Distinct().Count() != keys.Length ||
            keys.SkipLast(1).Any(key => key is not (0x10 or 0x11 or 0x12)))
            throw new PilotException("invalid_keys", "Use modifiers with one regular key.");
        return keys;
    }

    internal static bool Extended(int key) => key is >= 0x21 and <= 0x28 or 0x2D or 0x2E;
}
