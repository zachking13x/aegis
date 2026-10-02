using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using Aegis.Core;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Aegis.App;

/// <summary>
/// TASK-19R: Kestrel hosted inside the WPF app. Phone (on the tailnet) hits POST
/// /command, which runs through the EXACT same router->brain pipeline as voice, via
/// ConversationController.RunRemoteTurnAsync. Bearer-token auth on every API call.
///
/// FIREWALL (this WILL bite): Windows blocks inbound 5800 by default. Scope the rule
/// to the Tailscale range, NOT "any":
///   New-NetFirewallRule -DisplayName "Marvin Remote" -Direction Inbound -Action Allow `
///     -Protocol TCP -LocalPort 5800 -RemoteAddress 100.64.0.0/10
/// If the phone times out after everything else looks right, it's this rule.
/// </summary>
public sealed class RemoteServer(ConversationController controller, string token, int port, Func<object?> status, string? tailnetIp = null, bool allowLan = false) : IAsyncDisposable
{
    private WebApplication? _app;

    // SEC5: lockout on repeated bad tokens so the door can't be hammered/brute-forced.
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, (int Fails, DateTime Until)> _bad = new();
    private const int MaxFails = 8;
    private static readonly TimeSpan LockFor = TimeSpan.FromMinutes(5);

    // Receipts for tool calls that CHANGED something, for the page's "Recent actions" and under each reply.
    // Readable cards instead of the raw tool-call feed the page used to show.
    private sealed record Recent(long Seq, ToolReceipt Receipt);
    private readonly List<Recent> _recent = new();
    private long _seq;
    private const int MaxRecent = 8;

    private void OnReceipt(ToolReceipt r)
    {
        lock (_recent)
        {
            _recent.Add(new Recent(++_seq, r));
            if (_recent.Count > MaxRecent) _recent.RemoveAt(0);
        }
    }

    private long CurrentSeq { get { lock (_recent) return _seq; } }

    private object[] ReceiptsAfter(long seq)
    {
        lock (_recent)
            return _recent.Where(x => x.Seq > seq)
                .Select(x => (object)new { seq = x.Seq, area = x.Receipt.Area, verb = x.Receipt.Verb, detail = x.Receipt.Detail, failed = x.Receipt.Failed })
                .ToArray();
    }

    public async Task StartAsync()
    {
        controller.Receipt += OnReceipt;
        // SEC5: by default bind to loopback + the Tailscale IP ONLY — never the LAN — so nothing on the local
        // network can even connect (the phone reaches us over the encrypted tailnet). allowLan opts into ALSO
        // serving the home network (bind all interfaces): the bearer token is still required on every call, but
        // now a device on the same Wi-Fi (e.g. a Fire tablet that can't run Tailscale) can reach it. Opt-in.
        var loopback = $"http://127.0.0.1:{port}";
        var wantTailnet = !string.IsNullOrWhiteSpace(tailnetIp) && tailnetIp.StartsWith("100.", StringComparison.Ordinal);

        if (allowLan)
        {
            _app = await ConfigureAndStartAsync($"http://0.0.0.0:{port}"); // all interfaces (loopback + tailnet + LAN)
            return;
        }

        try
        {
            _app = await ConfigureAndStartAsync(wantTailnet ? $"{loopback};http://{tailnetIp}:{port}" : loopback);
        }
        catch (Exception ex) when (wantTailnet && IsAddressUnavailable(ex))
        {
            // The Tailscale IP isn't bindable right now (Tailscale stopped, or the 100.x isn't on any
            // interface → WSAEADDRNOTAVAIL). Come up on LOOPBACK ONLY so local + a reconnecting phone still
            // work, instead of the whole server dying. The app's tailnet watch rebinds to the 100.x once
            // it's valid again.
            _app = await ConfigureAndStartAsync(loopback);
        }
    }

    // True when the failure is "requested address not valid in its context" (WSAEADDRNOTAVAIL) — i.e. we
    // tried to bind an IP that isn't currently assigned to a live interface.
    private static bool IsAddressUnavailable(Exception ex)
    {
        for (Exception? e = ex; e is not null; e = e.InnerException)
            if (e is System.Net.Sockets.SocketException se
                && se.SocketErrorCode == System.Net.Sockets.SocketError.AddressNotAvailable)
                return true;
        return false;
    }

    private async Task<WebApplication> ConfigureAndStartAsync(string urls)
    {
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders(); // no console; this is a tray app
        builder.WebHost.UseUrls(urls);
        var app = builder.Build();

        // GET / — the page itself carries no secrets; the token rides in the URL
        // fragment (client-only) and authorizes the API calls the page makes. no-store so the phone
        // never serves a STALE cached page (that's what left it on the old cyan UI showing wrong vitals).
        app.MapGet("/", (HttpContext ctx) =>
        {
            ctx.Response.Headers.CacheControl = "no-store, no-cache, must-revalidate";
            return Results.Content(EmbeddedAssets.Read("remote.html"), "text/html");
        });

        // The deck's orb page, embedded by the remote page (same origin, so the page can drive its energy).
        // Static, no secrets, no API — like "/".
        app.MapGet("/orb", () => Results.Content(EmbeddedAssets.Read("orb.html"), "text/html"));

        // TASK-M1: read-only live vitals for the phone's pocket-cockpit panel. Bearer-auth'd
        // like /command; exposes sensor/state data only, never anything actionable.
        app.MapGet("/status", (HttpContext ctx) =>
        {
            var gate = Gate(ctx);
            if (gate is not null) return gate;
            ctx.Response.Headers.CacheControl = "no-store"; // mobile browsers cache GETs aggressively
            var body = JsonSerializer.SerializeToNode(status()) as JsonObject ?? new JsonObject();
            body["receipts"] = JsonSerializer.SerializeToNode(ReceiptsAfter(0));
            return Results.Json(body);
        });

        app.MapPost("/command", async (HttpContext ctx) =>
        {
            if (Gate(ctx) is { } denied) return denied;

            CommandRequest? req;
            try { req = await ctx.Request.ReadFromJsonAsync<CommandRequest>(); }
            catch { return Results.BadRequest(new { error = "bad json" }); }
            if (req is null || string.IsNullOrWhiteSpace(req.Text))
                return Results.BadRequest(new { error = "empty command" });

            var before = CurrentSeq;
            var result = await controller.RunRemoteTurnAsync(req.Text.Trim(), req.Confirm);
            return Results.Json(new
            {
                reply = result.Reply,
                receipts = ReceiptsAfter(before), // what this turn changed, shown under the reply
                confirm_required = result.ConfirmRequired,
                action = result.Action,
                // TASK-43: the FULL payload for review on the phone — never a summary.
                confirm_payload = result.Payload is null ? null : new
                {
                    title = result.Payload.Title,
                    fields = result.Payload.Fields.Select(f => new { name = f.Name, value = f.Value }),
                    body = result.Payload.Body,
                },
            });
        });

        // TASK-IMG1: a picture of a schedule from the phone (screenshot of a rota, an itinerary, a booking).
        // The image is saved locally and handed to the SAME brain turn a typed command would run, so the
        // reply, the receipts and the confirm tap all behave exactly as they already do.
        app.MapPost("/image", async (HttpContext ctx) =>
        {
            if (Gate(ctx) is { } denied) return denied;

            ImageRequest? req;
            try { req = await ctx.Request.ReadFromJsonAsync<ImageRequest>(); }
            catch { return Results.BadRequest(new { error = "bad json" }); }
            if (req is null || string.IsNullOrWhiteSpace(req.Data)) return Results.BadRequest(new { error = "no image" });

            string path;
            try { path = SaveUpload(req); }
            catch (Exception ex) { return Results.BadRequest(new { error = ex.Message }); }

            var text = $"Import the schedule from the image at {path}";
            var before = CurrentSeq;
            var result = await controller.RunRemoteTurnAsync(text, req.Confirm);
            return Results.Json(new
            {
                text, // the page keeps this so a Confirm tap re-runs the same turn
                reply = result.Reply,
                receipts = ReceiptsAfter(before),
                confirm_required = result.ConfirmRequired,
                action = result.Action,
                confirm_payload = result.Payload is null ? null : new
                {
                    title = result.Payload.Title,
                    fields = result.Payload.Fields.Select(f => new { name = f.Name, value = f.Value }),
                    body = result.Payload.Body,
                },
            });
        });

        // Barge-in from the phone: cut off whatever Marvin is saying on the PC. Auth'd like the rest.
        app.MapPost("/stop", (HttpContext ctx) =>
        {
            if (Gate(ctx) is { } denied) return denied;
            controller.CancelAll();
            return Results.Json(new { ok = true });
        });

        await app.StartAsync();
        return app;
    }

    /// <summary>Auth + lockout. Returns null when authorized; an IResult (401/429) to deny.</summary>
    private IResult? Gate(HttpContext ctx)
    {
        var ip = ctx.Connection.RemoteIpAddress?.ToString() ?? "?";

        if (_bad.TryGetValue(ip, out var s) && DateTime.UtcNow < s.Until)
            return Results.StatusCode(429); // locked out — stop the hammering

        var header = ctx.Request.Headers.Authorization.ToString();
        var ok = header.StartsWith("Bearer ", StringComparison.Ordinal)
            && CryptographicEquals(header["Bearer ".Length..], token);

        if (ok) { _bad.TryRemove(ip, out _); return null; }

        // count the failure; lock this IP after too many
        var fails = (_bad.TryGetValue(ip, out var prev) ? prev.Fails : 0) + 1;
        _bad[ip] = (fails, fails >= MaxFails ? DateTime.UtcNow + LockFor : DateTime.MinValue);
        return Results.Unauthorized();
    }

    // Constant-time compare so the token can't be guessed by timing.
    private static bool CryptographicEquals(string a, string b)
    {
        if (a.Length != b.Length) return false;
        var diff = 0;
        for (var i = 0; i < a.Length; i++) diff |= a[i] ^ b[i];
        return diff == 0;
    }

    public async ValueTask DisposeAsync()
    {
        controller.Receipt -= OnReceipt;
        if (_app is not null) await _app.DisposeAsync();
    }

    private sealed record CommandRequest(string Text, bool Confirm = false);

    private sealed record ImageRequest(string Data, string? Name = null, bool Confirm = false);

    private const int MaxImageBytes = 5 * 1024 * 1024; // matches the vision API's per-image ceiling

    /// <summary>Write an uploaded image into AegisData/uploads under a name WE choose (never the client's), and
    /// only for real image types — the phone can hand us bytes, not a path on this PC.</summary>
    private static string SaveUpload(ImageRequest req)
    {
        var data = req.Data;
        var comma = data.IndexOf(',');
        if (data.StartsWith("data:", StringComparison.Ordinal) && comma > 0) data = data[(comma + 1)..]; // data: URL
        var bytes = Convert.FromBase64String(data);
        if (bytes.Length == 0) throw new InvalidOperationException("empty image");
        if (bytes.Length > MaxImageBytes) throw new InvalidOperationException("image too big (over 5 MB)");

        var ext = Sniff(bytes) ?? throw new InvalidOperationException("not a png/jpg/webp/gif image");
        var dir = Path.Combine(Aegis.Core.AegisPaths.DataDir, "uploads");
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, $"{DateTime.Now:yyyyMMdd-HHmmss}-phone{ext}");
        File.WriteAllBytes(path, bytes);
        return path;
    }

    /// <summary>The image type from its magic bytes — the extension a phone sends is a hint, not a fact.</summary>
    private static string? Sniff(byte[] b) =>
        b.Length > 12 && b[0] == 0x89 && b[1] == 0x50 ? ".png"
        : b.Length > 3 && b[0] == 0xFF && b[1] == 0xD8 ? ".jpg"
        : b.Length > 12 && b[0] == 0x52 && b[1] == 0x49 && b[8] == 0x57 && b[9] == 0x45 ? ".webp"
        : b.Length > 6 && b[0] == 0x47 && b[1] == 0x49 && b[2] == 0x46 ? ".gif"
        : null;
}
