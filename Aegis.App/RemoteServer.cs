using System.Text.Json;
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
///   New-NetFirewallRule -DisplayName "AEGIS Remote" -Direction Inbound -Action Allow `
///     -Protocol TCP -LocalPort 5800 -RemoteAddress 100.64.0.0/10
/// If the phone times out after everything else looks right, it's this rule.
/// </summary>
public sealed class RemoteServer(ConversationController controller, string token, int port, Func<object?> status) : IAsyncDisposable
{
    private WebApplication? _app;

    public async Task StartAsync()
    {
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders(); // no console; this is a tray app
        builder.WebHost.UseUrls($"http://0.0.0.0:{port}");
        var app = builder.Build();

        // GET / — the page itself carries no secrets; the token rides in the URL
        // fragment (client-only) and authorizes the API calls the page makes.
        app.MapGet("/", () => Results.Content(Page, "text/html"));

        // TASK-M1: read-only live vitals for the phone's pocket-cockpit panel. Bearer-auth'd
        // like /command; exposes sensor/state data only, never anything actionable.
        app.MapGet("/status", (HttpContext ctx) =>
        {
            if (!Authorized(ctx)) return Results.Unauthorized();
            ctx.Response.Headers.CacheControl = "no-store"; // mobile browsers cache GETs aggressively
            return Results.Json(status());
        });

        app.MapPost("/command", async (HttpContext ctx) =>
        {
            if (!Authorized(ctx)) return Results.Unauthorized();

            CommandRequest? req;
            try { req = await ctx.Request.ReadFromJsonAsync<CommandRequest>(); }
            catch { return Results.BadRequest(new { error = "bad json" }); }
            if (req is null || string.IsNullOrWhiteSpace(req.Text))
                return Results.BadRequest(new { error = "empty command" });

            var result = await controller.RunRemoteTurnAsync(req.Text.Trim(), req.Confirm);
            return Results.Json(new
            {
                reply = result.Reply,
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

        _app = app;
        await app.StartAsync();
    }

    private bool Authorized(HttpContext ctx)
    {
        var header = ctx.Request.Headers.Authorization.ToString();
        return header.StartsWith("Bearer ", StringComparison.Ordinal)
            && CryptographicEquals(header["Bearer ".Length..], token);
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
        if (_app is not null) await _app.DisposeAsync();
    }

    private sealed record CommandRequest(string Text, bool Confirm = false);

    private const string Page = """
        <!DOCTYPE html><html lang="en"><head>
        <meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1">
        <title>AEGIS</title>
        <style>
          :root { color-scheme: dark; }
          body { margin:0; background:#070B11; color:#CFE0EA;
                 font:15px ui-monospace, "SF Mono", Menlo, Consolas, monospace; }
          /* TASK-M1 pocket cockpit */
          #status { padding:14px 16px 6px; }
          .srow { display:flex; align-items:center; gap:12px; margin-bottom:14px; }
          .statering { width:46px; height:46px; flex:none; }
          .rbg { fill:none; stroke:#10222E; stroke-width:3; }
          .rfg { fill:none; stroke:#00D4FF; stroke-width:3; stroke-linecap:round;
                 transform-box:fill-box; transform-origin:center; transform:rotate(-90deg);
                 filter:drop-shadow(0 0 4px #00D4FF); transition:stroke-dashoffset .4s, stroke .3s; }
          .sname { font-size:13px; color:#7C8B98; }
          .sname b { color:#00D4FF; letter-spacing:1px; }
          .sclock { font-size:24px; color:#00D4FF; letter-spacing:2px; font-weight:700;
                    filter:drop-shadow(0 0 6px rgba(0,212,255,.5)); }
          .gauges { display:grid; grid-template-columns:1fr 1fr; gap:10px; }
          .gauge { position:relative; background:#0C141B; border:1px solid #13202C; border-radius:14px;
                   padding:10px 6px 8px; text-align:center; }
          .gauge svg { width:74px; height:74px; }
          .gbg { fill:none; stroke:#10222E; stroke-width:5; }
          .gfg { fill:none; stroke:#00D4FF; stroke-width:5; stroke-linecap:round;
                 transform-box:fill-box; transform-origin:center; transform:rotate(-90deg);
                 filter:drop-shadow(0 0 4px #00D4FF); transition:stroke-dashoffset .5s, stroke .3s; }
          .gt { fill:#E6EDF3; font-size:15px; font-weight:700; font-family:inherit; }
          .glabel { color:#6E7A88; font-size:11px; margin-top:2px; letter-spacing:1px; }
          .wx { margin:14px 0 4px; font-size:17px; color:#E6EDF3; }
          .wx .wxd { color:#7C8B98; font-size:13px; }
          .np { color:#9FB4C0; font-size:13px; margin:2px 0 10px; white-space:nowrap; overflow:hidden; text-overflow:ellipsis; }
          .feedwrap { border-top:1px solid #13202C; padding-top:8px; }
          .ftitle { color:#00D4FF; font-size:10.5px; letter-spacing:1px; opacity:.85; margin-bottom:4px; }
          .frow { color:#00D4FF; font-size:12px; opacity:.8; padding:1px 0; white-space:nowrap; overflow:hidden; text-overflow:ellipsis; }
          .clog { color:#6E7A88; font-size:10.5px; letter-spacing:1px; padding:6px 16px 0; border-top:1px solid #13202C; }
          #log { padding:8px 16px 12px; display:flex; flex-direction:column; gap:8px; }
          .msg { padding:9px 12px; border-radius:12px; max-width:85%; white-space:pre-wrap; word-wrap:break-word; }
          .you { background:#10263A; align-self:flex-end; }
          .ae  { background:#161B22; align-self:flex-start; }
          .bar { position:sticky; bottom:0; background:#07090C; padding:12px 16px;
                 border-top:1px solid #161B22; display:flex; gap:8px; }
          input { flex:1; background:#0D1117; border:1px solid #1F2937; border-radius:12px;
                  padding:12px; color:#E6EDF3; font-size:16px; }
          button { background:#00D4FF; color:#07090C; border:0; border-radius:12px;
                   padding:0 18px; font-weight:600; font-size:16px; }
          #confirm { display:none; background:#FF4757; color:#fff; margin:0 16px 12px;
                     width:calc(100% - 32px); padding:12px; border-radius:12px; }
          .payload { background:#0D1117; border:1px solid #2A3441; border-radius:12px; padding:10px 12px;
                     margin:4px 16px 4px 12px; font-size:14px; align-self:flex-start; max-width:92%; }
          .payload .f { color:#8B949E; } .payload .b { white-space:pre-wrap; margin-top:6px; color:#E6EDF3; }
          .hshint { display:none; margin:10px 16px; padding:10px 30px 10px 12px; background:#10263A;
                    border:1px solid #1B3A52; border-radius:12px; font-size:13px; color:#C9D6E2; position:relative; }
          .hshint .x { position:absolute; top:6px; right:10px; color:#8B949E; cursor:pointer; font-size:15px; }
          .note { margin:6px 16px 2px; font-size:12px; color:#6E7A88; }
        </style></head><body>
        <div id="status">
          <div class="srow">
            <svg class="statering" viewBox="0 0 46 46">
              <circle class="rbg" cx="23" cy="23" r="20"></circle>
              <circle id="rfg" class="rfg" cx="23" cy="23" r="20"></circle>
            </svg>
            <div>
              <div class="sname"><b id="state">—</b> · <span id="machine">AEGIS</span></div>
              <div class="sclock" id="clock">--:--:--</div>
            </div>
          </div>
          <div id="serr" style="display:none; font-size:12.5px; margin:-4px 0 10px;"></div>
          <div class="gauges">
            <div class="gauge"><svg viewBox="0 0 60 60"><circle class="gbg" cx="30" cy="30" r="25"></circle><circle id="g_cpu" class="gfg" cx="30" cy="30" r="25"></circle><text id="t_cpu" class="gt" x="30" y="35" text-anchor="middle">—</text></svg><div class="glabel">CPU</div></div>
            <div class="gauge"><svg viewBox="0 0 60 60"><circle class="gbg" cx="30" cy="30" r="25"></circle><circle id="g_gpu" class="gfg" cx="30" cy="30" r="25"></circle><text id="t_gpu" class="gt" x="30" y="35" text-anchor="middle">—</text></svg><div class="glabel">GPU</div></div>
            <div class="gauge"><svg viewBox="0 0 60 60"><circle class="gbg" cx="30" cy="30" r="25"></circle><circle id="g_ram" class="gfg" cx="30" cy="30" r="25"></circle><text id="t_ram" class="gt" x="30" y="35" text-anchor="middle">—</text></svg><div class="glabel">RAM</div></div>
            <div class="gauge"><svg viewBox="0 0 60 60"><circle class="gbg" cx="30" cy="30" r="25"></circle><circle id="g_disk" class="gfg" cx="30" cy="30" r="25"></circle><text id="t_disk" class="gt" x="30" y="35" text-anchor="middle">—</text></svg><div class="glabel">DISK</div></div>
          </div>
          <div class="wx"><span id="wx">— °F</span> &nbsp;<span class="wxd" id="wxd"></span></div>
          <div class="np" id="np">♪ —</div>
          <div class="feedwrap"><div class="ftitle">ACTIVITY</div><div id="feed"></div></div>
        </div>
        <div class="clog">CONVERSATION</div>
        <div class="note">If AEGIS ever asks you to re-scan, that's normal — just re-pair at home.</div>
        <div id="hshint" class="hshint">
          Add AEGIS to your home screen for everyday use —
          <b>iOS:</b> Share → Add to Home Screen · <b>Android:</b> ⋮ → Install.
          <span class="x" onclick="dismissHint()">✕</span>
        </div>
        <div id="log"></div>
        <button id="confirm">Confirm destructive action</button>
        <div class="bar">
          <input id="in" placeholder="Tell AEGIS… (tap mic on your keyboard to dictate)"
                 autocomplete="off" autocapitalize="sentences">
          <button onclick="send()">Send</button>
        </div>
        <script>
          // Token: URL fragment on first visit, then localStorage (personal tailnet).
          if (location.hash.length > 1) {
            localStorage.setItem('aegis_token', decodeURIComponent(location.hash.slice(1)));
            history.replaceState(null, '', location.pathname);
          }
          const token = localStorage.getItem('aegis_token') || '';
          const authH = { 'Authorization': 'Bearer ' + token };
          const log = document.getElementById('in');
          const logEl = document.getElementById('log');
          const confirmBtn = document.getElementById('confirm');
          let lastText = '';

          function add(text, cls) {
            const d = document.createElement('div');
            d.className = 'msg ' + cls; d.textContent = text;
            logEl.appendChild(d); window.scrollTo(0, document.body.scrollHeight);
          }

          async function post(text, confirm) {
            const r = await fetch('/command', {
              method: 'POST',
              headers: { 'Content-Type': 'application/json', 'Authorization': 'Bearer ' + token },
              body: JSON.stringify({ text, confirm })
            });
            if (r.status === 401) { add('Auth failed — re-scan the QR code.', 'ae'); return; }
            const data = await r.json();
            add(data.reply, 'ae');
            if (data.confirm_payload) renderPayload(data.confirm_payload);
            confirmBtn.style.display = data.confirm_required ? 'block' : 'none';
            maybeShowHomeScreenHint(); // after a successful exchange = paired
          }

          // One-time, after first successful pairing. Skipped if already installed to the
          // home screen, or once dismissed/shown. localStorage eviction is expected, not a bug.
          function maybeShowHomeScreenHint() {
            const standalone = window.matchMedia('(display-mode: standalone)').matches || window.navigator.standalone;
            if (standalone || localStorage.getItem('aegis_hs_hint')) return;
            localStorage.setItem('aegis_hs_hint', '1');
            document.getElementById('hshint').style.display = 'block';
          }
          function dismissHint() {
            document.getElementById('hshint').style.display = 'none';
          }

          function renderPayload(p) {
            const d = document.createElement('div');
            d.className = 'payload';
            let html = '<b>' + (p.title || 'Review action') + '</b>';
            (p.fields || []).forEach(f => {
              html += '<div><span class="f">' + f.name + ':</span> ' + escapeHtml(f.value) + '</div>';
            });
            if (p.body) html += '<div class="b">' + escapeHtml(p.body) + '</div>';
            d.innerHTML = html;
            logEl.appendChild(d); window.scrollTo(0, document.body.scrollHeight);
          }

          function escapeHtml(s) {
            return (s || '').replace(/[&<>"']/g, c =>
              ({ '&':'&amp;','<':'&lt;','>':'&gt;','"':'&quot;',"'":'&#39;' }[c]));
          }

          async function send() {
            const text = document.getElementById('in').value.trim();
            if (!text) return;
            document.getElementById('in').value = '';
            lastText = text; add(text, 'you');
            confirmBtn.style.display = 'none';
            try { await post(text, false); } catch (e) { add('Network error — is the PC on the tailnet?', 'ae'); }
          }

          confirmBtn.onclick = async () => {
            confirmBtn.style.display = 'none';
            add('(confirmed)', 'you');
            try { await post(lastText, true); } catch (e) { add('Network error.', 'ae'); }
          };

          document.getElementById('in').addEventListener('keydown', e => { if (e.key === 'Enter') send(); });

          // ---- TASK-M1: pocket cockpit — poll /status (read-only) while the page is visible ----
          function ring(id, r, frac, color) {
            const C = 2 * Math.PI * r;
            const el = document.getElementById(id);
            el.style.strokeDasharray = C;
            el.style.strokeDashoffset = C * (1 - Math.max(0, Math.min(1, frac || 0)));
            if (color) { el.style.stroke = color; el.style.filter = 'drop-shadow(0 0 4px ' + color + ')'; }
          }
          function txt(id, t) { document.getElementById(id).textContent = t; }
          function loadColor(l) { return l >= 90 ? '#FF4757' : l >= 75 ? '#FFB020' : '#00D4FF'; }

          function renderStatus(d) {
            const st = (d.state || 'idle');
            txt('state', st.toUpperCase());
            txt('machine', d.machine || '');
            txt('clock', d.clock || '--:--:--');
            const sc = st === 'listening' ? '#FF4757' : (st === 'thinking' || st === 'transcribing') ? '#FFB020' : '#00D4FF';
            ring('rfg', 20, st === 'idle' ? 1 : 0.72, sc);

            if (d.cpu) { ring('g_cpu', 25, (d.cpu.load || 0) / 100, loadColor(d.cpu.load)); txt('t_cpu', d.cpu.load != null ? Math.round(d.cpu.load) + '%' : '—'); }
            if (d.gpu) { ring('g_gpu', 25, (d.gpu.load || 0) / 100, loadColor(d.gpu.load)); txt('t_gpu', d.gpu.temp != null ? Math.round(d.gpu.temp) + '°' : (d.gpu.load != null ? Math.round(d.gpu.load) + '%' : '—')); }
            if (d.ram) { ring('g_ram', 25, (d.ram.load || 0) / 100, '#00D4FF'); txt('t_ram', d.ram.usedGb != null ? d.ram.usedGb.toFixed(1) + 'G' : '—'); }
            if (d.disk) { const free = d.disk.freePct || 0; ring('g_disk', 25, 1 - free / 100, free < 10 ? '#FF4757' : free < 20 ? '#FFB020' : '#00D4FF'); txt('t_disk', Math.round(free) + '%'); }

            txt('wx', d.weatherF != null ? Math.round(d.weatherF) + ' °F' : '— °F');
            txt('wxd', d.weatherDesc || '');
            txt('np', '♪ ' + (d.nowPlaying || '—'));
            const feed = document.getElementById('feed'); feed.innerHTML = '';
            (d.feed || []).forEach(f => { const x = document.createElement('div'); x.className = 'frow'; x.textContent = '> ' + f; feed.appendChild(x); });
          }

          let statusTimer = null;
          function setConn(msg, color) {
            const el = document.getElementById('serr');
            if (!msg) { el.style.display = 'none'; return; }
            el.style.display = 'block'; el.textContent = msg; el.style.color = color || '#FFB020';
          }
          async function pollStatus() {
            try {
              const r = await fetch('/status', { headers: authH, cache: 'no-store' });
              if (r.status === 401) { setConn('⚠ Token expired — re-scan the QR code (tray → Show phone QR).', '#FF4757'); return; }
              if (!r.ok) { setConn('⚠ Vitals unavailable (' + r.status + ')'); return; }
              setConn('');
              renderStatus(await r.json());
            } catch (e) {
              setConn('⚠ Offline — cannot reach the PC on the tailnet.');
            }
          }
          // Poll every 2.5s, but ONLY while the page is visible (battery/data discipline).
          function startPolling() { if (statusTimer) return; pollStatus(); statusTimer = setInterval(pollStatus, 2500); }
          function stopPolling() { if (statusTimer) { clearInterval(statusTimer); statusTimer = null; } }
          document.addEventListener('visibilitychange', () => { document.hidden ? stopPolling() : startPolling(); });
          startPolling();
        </script></body></html>
        """;
}
