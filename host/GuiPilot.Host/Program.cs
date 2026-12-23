using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace GuiPilot;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        string? logs = null;
        try
        {
            var settings = Settings.Parse(args);
            logs = settings.Logs;
            var mutexName = settings.Sandbox ? "Local\\GuiPilotHost-Sandbox-" + settings.Port : "Local\\GuiPilotHost";
            using var instance = new Mutex(true, mutexName, out var acquired);
            if (!acquired) return;
            Directory.CreateDirectory(settings.Data);
            Directory.CreateDirectory(settings.Logs);
            Directory.CreateDirectory(settings.Shots);
            var token = Token(settings.TokenFile);
            var hash = SHA256.HashData(Encoding.UTF8.GetBytes("Bearer " + token));
            System.Windows.Forms.Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
            System.Windows.Forms.Application.EnableVisualStyles();
            System.Windows.Forms.Application.SetCompatibleTextRenderingDefault(false);

            var pilot = new Pilot(settings);
            var builder = WebApplication.CreateBuilder();
            builder.Logging.ClearProviders();
            builder.WebHost.ConfigureKestrel(server =>
            {
                server.Limits.MaxRequestBodySize = 1024 * 1024;
                server.Limits.RequestHeadersTimeout = TimeSpan.FromSeconds(10);
                server.Listen(settings.Bind, settings.Port);
            });
            var app = builder.Build();
            app.Use(async (context, next) =>
            {
                var offered = SHA256.HashData(Encoding.UTF8.GetBytes(context.Request.Headers.Authorization.ToString()));
                if (!CryptographicOperations.FixedTimeEquals(hash, offered))
                {
                    context.Response.StatusCode = 401;
                    await context.Response.WriteAsJsonAsync(new { error = "unauthorized", message = "A valid Bearer token is required." });
                    return;
                }
                try { await next(); }
                catch (PilotException ex)
                {
                    context.Response.StatusCode = ex.Code == "paused_by_user" ? 423 : 400;
                    if (ex.Code == "user_yielding")
                        await context.Response.WriteAsJsonAsync(new { error = ex.Code, message = ex.Message, yieldRemainingMs = pilot.YieldRemainingMs });
                    else await context.Response.WriteAsJsonAsync(new { error = ex.Code, message = ex.Message });
                }
                catch (Exception ex)
                {
                    if (ex is not (JsonException or ArgumentException or InvalidOperationException))
                        Log(settings.Logs, ex);
                    context.Response.StatusCode = 400;
                    await context.Response.WriteAsJsonAsync(new
                    {
                        error = ex is JsonException ? "invalid_json" : "host_error",
                        message = ex is JsonException ? "Invalid JSON request." : "Host operation failed. Check the request and local logs."
                    });
                }
            });
            static string? Caller(HttpContext context) => Takeover.Caller(context.Request.Headers["X-GuiPilot-Caller"].FirstOrDefault());
            app.MapGet("/health", () =>
            {
                var remaining = pilot.YieldRemainingMs;
                return new
                {
                    ok = true, host = "gui-pilot", pid = Environment.ProcessId, paused = pilot.Paused,
                    overlayEnabled = settings.Policy.Overlay, foregroundActive = pilot.ForegroundActive,
                    yielding = remaining > 0, yieldRemainingMs = remaining, state = pilot.State, activeCaller = pilot.ForegroundActive ? pilot.Input.Owner : pilot.ActiveCaller
                };
            });
            app.MapPost("/api/{tool}", async (string tool, HttpContext context) =>
            {
                if (!tool.StartsWith("gui_", StringComparison.Ordinal)) throw new PilotException("unknown_tool");
                var args = (await JsonSerializer.DeserializeAsync<JsonNode>(context.Request.Body, cancellationToken: context.RequestAborted)).Obj();
                return Results.Json(await pilot.Call(tool, args, context.RequestAborted, Caller(context)), Json.Options);
            });
            app.MapPost("/guard", () => { pilot.Guard(); return new { ok = true }; });
            app.MapPost("/audit", async (HttpContext context) =>
            {
                var note = (await JsonSerializer.DeserializeAsync<JsonNode>(context.Request.Body, cancellationToken: context.RequestAborted)).Obj();
                var tool = note.Str("tool") ?? "";
                if (!(tool.StartsWith("cdp_", StringComparison.Ordinal) || tool.StartsWith("workstation_", StringComparison.Ordinal)))
                    throw new PilotException("invalid_audit_tool");
                pilot.Audit(tool, note.Str("process"), note.Str("title"), note.Str("method"), note.Str("result") ?? "unknown", note.Num("elapsedMs"), Caller(context));
                return Results.Ok();
            });
            if (settings.Sandbox)
                app.MapPost("/exec", async (HttpContext context) =>
                {
                    var args = (await JsonSerializer.DeserializeAsync<JsonNode>(context.Request.Body, cancellationToken: context.RequestAborted)).Obj();
                    return Results.Json(await pilot.Call("exec", args, context.RequestAborted, Caller(context)), Json.Options);
                });
            if (settings.TestHooks)
            {
                app.MapPost("/test/pause", () => { pilot.SetPaused(true); return new { paused = true }; });
                app.MapPost("/test/overlay", async (HttpContext context) =>
                {
                    var body = (await JsonSerializer.DeserializeAsync<JsonNode>(context.Request.Body, cancellationToken: context.RequestAborted)).Obj();
                    var state = body.Str("state") ?? body.Str("mode") ?? "";
                    pilot.Preview(state, Caller(context));
                    return Results.Json(new { state, overlayEnabled = settings.Policy.Overlay });
                });
            }

            using var tray = new Tray(pilot, settings);
            using var cleanup = new System.Threading.Timer(_ => pilot.Cleanup(), null, TimeSpan.Zero, TimeSpan.FromMinutes(20));
            app.StartAsync().GetAwaiter().GetResult();
            try
            {
                if (settings.Announce is not null) Announce(settings);
                System.Windows.Forms.Application.Run(tray);
            }
            finally
            {
                pilot.SetPaused(true);
                using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                app.StopAsync(stop.Token).GetAwaiter().GetResult();
                app.DisposeAsync().AsTask().GetAwaiter().GetResult();
            }
        }
        catch (Exception ex)
        {
            Log(logs ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GuiPilot", "logs"), ex);
            Environment.ExitCode = 1;
        }
    }

    private static string Token(string file)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        if (!File.Exists(file))
        {
            var secret = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
            using var stream = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
            using var writer = new StreamWriter(stream);
            writer.WriteLine(secret);
        }
        var token = File.ReadAllText(file).Trim();
        if (token.Length < 32 || token.Any(char.IsWhiteSpace)) throw new ArgumentException("Invalid token file");
        return token;
    }

    private static void Announce(Settings settings)
    {
        var ip = settings.Bind;
        if (ip.Equals(IPAddress.Any))
            ip = NetworkInterface.GetAllNetworkInterfaces().Where(adapter => adapter.OperationalStatus == OperationalStatus.Up)
                .SelectMany(adapter => adapter.GetIPProperties().UnicastAddresses)
                .Select(item => item.Address).FirstOrDefault(addr => addr.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(addr))
                ?? throw new PilotException("guest_ip_unavailable");
        var endpoint = new UriBuilder("http", ip.ToString(), settings.Port).Uri.ToString();
        var path = Path.GetFullPath(settings.Announce!);
        File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(new { url = endpoint, port = settings.Port, pid = Environment.ProcessId }));
        File.Move(path + ".tmp", path, true);
    }

    internal static void Log(string logs, Exception error)
    {
        try
        {
            Directory.CreateDirectory(logs);
            File.AppendAllText(Path.Combine(logs, "host-errors.log"),
                $"{DateTimeOffset.UtcNow:o} {error}{Environment.NewLine}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
