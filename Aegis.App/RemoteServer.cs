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
public sealed class RemoteServer(ConversationController controller, string token, int port, Func<object?> status, string? tailnetIp = null, bool allowLan = false) : IAsyncDisposable
{
    private WebApplication? _app;

    // SEC5: lockout on repeated bad tokens so the door can't be hammered/brute-forced.
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, (int Fails, DateTime Until)> _bad = new();
    private const int MaxFails = 8;
    private static readonly TimeSpan LockFor = TimeSpan.FromMinutes(5);

    public async Task StartAsync()
    {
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
            return Results.Content(Page, "text/html");
        });

        // TASK-M1: read-only live vitals for the phone's pocket-cockpit panel. Bearer-auth'd
        // like /command; exposes sensor/state data only, never anything actionable.
        app.MapGet("/status", (HttpContext ctx) =>
        {
            var gate = Gate(ctx);
            if (gate is not null) return gate;
            ctx.Response.Headers.CacheControl = "no-store"; // mobile browsers cache GETs aggressively
            return Results.Json(status());
        });

        app.MapPost("/command", async (HttpContext ctx) =>
        {
            if (Gate(ctx) is { } denied) return denied;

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

        // Barge-in from the phone: cut off whatever AEGIS is saying on the PC. Auth'd like the rest.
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
        if (_app is not null) await _app.DisposeAsync();
    }

    private sealed record CommandRequest(string Text, bool Confirm = false);

    private const string Page = """
        <!DOCTYPE html><html lang="en"><head>
        <meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1">
        <title>AEGIS</title>
        <style>
          /* Command Deck palette (green-black); JS also sets --accent/--glow from /status.theme. */
          :root { color-scheme: dark;
                  --bg:#05090B; --surface:#0A100D; --panel:#0C130F; --text:#DCF1E1; --dim:#6E8B77;
                  --accent:#43E07A; --warn:#E8A54B; --crit:#FF5A5A; --glow:#43E07A; --line:#15281C; }
          body { margin:0; background:var(--bg); color:var(--text); transition:background .35s;
                 font:15px -apple-system, "Segoe UI", system-ui, Roboto, sans-serif; }
          /* TASK-M1 pocket cockpit */
          #status { padding:14px 16px 6px; }
          .srow { display:flex; align-items:center; gap:12px; margin-bottom:14px; }
          .stopbtn { display:none; margin-left:auto; background:var(--crit); color:#fff;
                     padding:9px 16px; font-size:14px; border-radius:10px; }
          .statering { width:46px; height:46px; flex:none; }
          .rbg { fill:none; stroke:#12281C; stroke-width:3; }
          .rfg { fill:none; stroke:var(--accent); stroke-width:3; stroke-linecap:round;
                 transform-box:fill-box; transform-origin:center; transform:rotate(-90deg);
                 filter:drop-shadow(0 0 4px var(--glow)); transition:stroke-dashoffset .4s, stroke .3s; }
          .sname { font-size:13px; color:var(--dim); }
          .sname b { color:var(--accent); letter-spacing:1px; }
          .sclock { font-size:24px; color:var(--accent); letter-spacing:2px; font-weight:700;
                    filter:drop-shadow(0 0 6px var(--glow)); }
          .gauges { display:grid; grid-template-columns:1fr 1fr; gap:10px; }
          .gauge { position:relative; background:var(--surface); border:1px solid var(--line); border-radius:14px;
                   padding:10px 6px 8px; text-align:center; }
          .gauge svg { width:74px; height:74px; }
          .gbg { fill:none; stroke:#12281C; stroke-width:5; }
          .gfg { fill:none; stroke:var(--accent); stroke-width:5; stroke-linecap:round;
                 transform-box:fill-box; transform-origin:center; transform:rotate(-90deg);
                 filter:drop-shadow(0 0 4px var(--glow)); transition:stroke-dashoffset .5s, stroke .3s; }
          .gt { fill:var(--text); font-size:15px; font-weight:700; font-family:inherit; }
          .glabel { color:var(--dim); font-size:11px; margin-top:2px; letter-spacing:1px; }
          .wx { margin:14px 0 4px; font-size:17px; color:var(--text); }
          .wx .wxd { color:var(--dim); font-size:13px; }
          .np { color:var(--dim); font-size:13px; margin:2px 0 10px; white-space:nowrap; overflow:hidden; text-overflow:ellipsis; }
          .feedwrap { border-top:1px solid var(--line); padding-top:8px; }
          .ftitle { color:var(--accent); font-size:10.5px; letter-spacing:1px; opacity:.85; margin-bottom:4px; }
          .frow { color:var(--accent); font-size:12px; opacity:.8; padding:1px 0; white-space:nowrap; overflow:hidden; text-overflow:ellipsis; }
          .clog { color:var(--dim); font-size:10.5px; letter-spacing:1px; padding:6px 16px 0; border-top:1px solid var(--line); }
          #log { padding:8px 16px 12px; display:flex; flex-direction:column; gap:8px; }
          .msg { padding:9px 12px; border-radius:12px; max-width:85%; white-space:pre-wrap; word-wrap:break-word; }
          .you { background:#13351F; align-self:flex-end; }
          .ae  { background:var(--panel); align-self:flex-start; }
          .bar { position:sticky; bottom:0; background:var(--bg); padding:12px 16px;
                 border-top:1px solid var(--line); display:flex; gap:8px; }
          input { flex:1; background:var(--panel); border:1px solid #1C3326; border-radius:12px;
                  padding:12px; color:var(--text); font-size:16px; }
          button { background:var(--accent); color:var(--bg); border:0; border-radius:12px;
                   padding:0 18px; font-weight:600; font-size:16px; }
          .iconbtn { padding:0 14px; font-size:20px; line-height:1; background:var(--panel);
                     border:1px solid #1C3326; color:var(--text); }
          .iconbtn.on { background:var(--accent); color:var(--bg); }
          #mic.live { background:var(--crit); color:#fff; animation:pulse 1s ease-in-out infinite; }
          @keyframes pulse { 0%,100%{opacity:1} 50%{opacity:.55} }
          #confirm { display:none; background:var(--crit); color:#fff; margin:0 16px 12px;
                     width:calc(100% - 32px); padding:12px; border-radius:12px; }
          .payload { background:var(--panel); border:1px solid #223322; border-radius:12px; padding:10px 12px;
                     margin:4px 16px 4px 12px; font-size:14px; align-self:flex-start; max-width:92%; }
          .payload .f { color:var(--dim); } .payload .b { white-space:pre-wrap; margin-top:6px; color:var(--text); }
          .hshint { display:none; margin:10px 16px; padding:10px 30px 10px 12px; background:#13351F;
                    border:1px solid #1F3A28; border-radius:12px; font-size:13px; color:var(--text); position:relative; }
          .hshint .x { position:absolute; top:6px; right:10px; color:var(--dim); cursor:pointer; font-size:15px; }
          .note { margin:6px 16px 2px; font-size:12px; color:var(--dim); }
          .deckhead { display:flex; align-items:center; gap:8px; padding:12px 16px 2px; }
          .deckhead b { color:var(--text); letter-spacing:1px; font-size:15px; }
          .deckhead .sub { color:var(--dim); font-size:11px; letter-spacing:1px; }
          .deckhead .online { margin-left:auto; color:var(--dim); font-size:11px; display:flex; align-items:center; gap:5px; }
          .deckhead .online i { width:7px; height:7px; border-radius:50%; background:var(--accent); display:inline-block;
                                box-shadow:0 0 6px var(--glow); }
          #orb { width:100%; height:148px; display:block; margin-top:-6px; }
        </style></head><body>
        <div class="deckhead">
          <svg width="20" height="18" viewBox="0 0 24 22"><path d="M12 2 L22 20 L2 20 Z" fill="#1543E07A" stroke="var(--accent)" stroke-width="1.6"/></svg>
          <b>AEGIS</b><span class="sub">// COMMAND DECK</span>
          <span class="online"><i></i>online</span>
        </div>
        <canvas id="orb"></canvas>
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
            <button id="stopbtn" class="stopbtn" onclick="stopSpeaking()">⏹ Stop</button>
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
          <button id="mic" class="iconbtn" onclick="toggleMic()" title="Hold-to-talk">🎤</button>
          <input id="in" placeholder="Tell AEGIS…  (or tap 🎤)"
                 autocomplete="off" autocapitalize="sentences">
          <button id="spk" class="iconbtn" onclick="toggleSpeak()" title="Speak replies aloud">🔊</button>
          <button onclick="send()">Send</button>
        </div>
        <script>
          // Token: rides the URL fragment. We DON'T strip it from the URL — that's what lets
          // "Add to Home Screen" capture it, so the home-screen app (which gets its OWN storage,
          // separate from the browser) still has the token on every launch. Prefer the hash token,
          // fall back to localStorage for plain browser revisits.
          const hashTok = location.hash.length > 1 ? decodeURIComponent(location.hash.slice(1)) : '';
          if (hashTok) localStorage.setItem('aegis_token', hashTok);
          const token = hashTok || localStorage.getItem('aegis_token') || '';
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
            if (r.status === 401) { add('AEGIS may have just restarted — give it a few seconds and try again. (If it keeps failing, re-scan the QR.)', 'ae'); return; }
            const data = await r.json();
            add(data.reply, 'ae');
            speak(data.reply); // LIFE1: speak AEGIS's reply aloud on the phone (if enabled)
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

          // ---- LIFE1: speak AEGIS's replies aloud on the phone (on-device TTS, no server, no cost) ----
          let speakOn = localStorage.getItem('aegis_speak') !== '0'; // default ON
          function updateSpk() {
            const b = document.getElementById('spk');
            b.textContent = speakOn ? '🔊' : '🔇';
            b.classList.toggle('on', speakOn);
          }
          function toggleSpeak() {
            speakOn = !speakOn;
            localStorage.setItem('aegis_speak', speakOn ? '1' : '0');
            if (!speakOn) { try { speechSynthesis.cancel(); } catch (e) {} }
            updateSpk();
          }
          function speak(text) {
            if (!speakOn || !text) return;
            try { speechSynthesis.cancel(); speechSynthesis.speak(new SpeechSynthesisUtterance(text)); } catch (e) {}
          }
          updateSpk();

          // Barge-in from the phone: stop the phone's own speak-back instantly AND tell the PC to cut its
          // TTS. Works whether you're listening through the phone or hearing AEGIS across the room at the PC.
          function stopSpeaking() {
            try { speechSynthesis.cancel(); } catch (e) {}
            fetch('/stop', { method: 'POST', headers: authH }).catch(() => {});
          }

          // ---- LIFE1: hold-to-talk. On-device speech recognition where the browser allows it (needs a
          // SECURE CONTEXT — https). Over plain http the browser blocks the mic, so we fall back to the
          // keyboard's dictation mic and say so plainly rather than silently failing. ----
          const SR = window.SpeechRecognition || window.webkitSpeechRecognition;
          let rec = null, recing = false, micNoted = false;
          function micUsable() { return !!SR && window.isSecureContext; }
          function setMicLive(on) {
            const b = document.getElementById('mic');
            b.classList.toggle('live', on);
            b.textContent = on ? '⏺' : '🎤';
          }
          function toggleMic() {
            if (!micUsable()) {
              if (!micNoted) {
                micNoted = true;
                add(window.isSecureContext
                  ? 'This browser can\'t do hold-to-talk. Tap the 🎤 on your keyboard to dictate into the box, then Send.'
                  : 'Hold-to-talk needs the secure https address — a one-time PC setup (enable HTTPS in Tailscale; tray → "Phone voice setup"). For now, tap the 🎤 on your phone keyboard to dictate, then Send. Replies still speak back. 🔊',
                  'ae');
              }
              document.getElementById('in').focus();
              return;
            }
            if (recing) { try { rec.stop(); } catch (e) {} return; }
            rec = new SR(); rec.lang = 'en-US'; rec.interimResults = false; rec.maxAlternatives = 1;
            recing = true; setMicLive(true);
            rec.onresult = e => { document.getElementById('in').value = e.results[0][0].transcript; };
            rec.onerror = e => { add('Mic error: ' + e.error, 'ae'); };
            rec.onend = () => {
              recing = false; setMicLive(false);
              const t = document.getElementById('in').value.trim();
              if (t) send(); // auto-send what it heard
            };
            try { rec.start(); } catch (e) { recing = false; setMicLive(false); }
          }

          // ---- TASK-M1: pocket cockpit — poll /status (read-only) while the page is visible ----
          function ring(id, r, frac, color) {
            const C = 2 * Math.PI * r;
            const el = document.getElementById(id);
            el.style.strokeDasharray = C;
            el.style.strokeDashoffset = C * (1 - Math.max(0, Math.min(1, frac || 0)));
            if (color) { el.style.stroke = color; el.style.filter = 'drop-shadow(0 0 4px ' + color + ')'; }
          }
          function txt(id, t) { document.getElementById(id).textContent = t; }
          // TASK-THEME0: live theme colours (defaults until /status delivers d.theme).
          var TH = { accent:'#43E07A', warn:'#E8A54B', crit:'#FF5A5A', glow:'#43E07A' };
          function applyTheme(t) {
            if (!t) return;
            TH.accent = t.accent; TH.warn = t.warn; TH.crit = t.crit; TH.glow = t.glow || t.accent;
            var r = document.documentElement.style;
            r.setProperty('--accent', t.accent); r.setProperty('--glow', t.glow || t.accent);
            r.setProperty('--warn', t.warn); r.setProperty('--crit', t.crit);
            if (t.bg) r.setProperty('--bg', t.bg);
            if (t.surface) r.setProperty('--surface', t.surface);
            if (t.text) r.setProperty('--text', t.text);
            if (t.dim) r.setProperty('--dim', t.dim);
          }
          function loadColor(l) { return l >= 90 ? TH.crit : l >= 75 ? TH.warn : TH.accent; }

          function renderStatus(d) {
            applyTheme(d.theme);
            const st = (d.state || 'idle');
            txt('state', st.toUpperCase());
            document.getElementById('stopbtn').style.display = (st === 'speaking') ? 'inline-block' : 'none';
            txt('machine', d.machine || '');
            txt('clock', d.clock || '--:--:--');
            const sc = st === 'listening' ? TH.crit : (st === 'thinking' || st === 'transcribing') ? TH.warn : TH.accent;
            ring('rfg', 20, st === 'idle' ? 1 : 0.72, sc);

            if (d.cpu) { ring('g_cpu', 25, (d.cpu.load || 0) / 100, loadColor(d.cpu.load)); txt('t_cpu', d.cpu.load != null ? Math.round(d.cpu.load) + '%' : '—'); }
            if (d.gpu) { ring('g_gpu', 25, (d.gpu.load || 0) / 100, loadColor(d.gpu.load)); txt('t_gpu', d.gpu.temp != null ? Math.round(d.gpu.temp) + '°' : (d.gpu.load != null ? Math.round(d.gpu.load) + '%' : '—')); }
            if (d.ram) { ring('g_ram', 25, (d.ram.load || 0) / 100, TH.accent); txt('t_ram', d.ram.usedGb != null ? d.ram.usedGb.toFixed(1) + 'G' : '—'); }
            if (d.disk) { const free = d.disk.freePct || 0; ring('g_disk', 25, 1 - free / 100, free < 10 ? TH.crit : free < 20 ? TH.warn : TH.accent); txt('t_disk', Math.round(free) + '%'); }

            txt('wx', d.weatherF != null ? Math.round(d.weatherF) + ' °F' : '— °F');
            txt('wxd', d.weatherDesc || '');
            txt('np', '♪ ' + (d.nowPlaying || '—'));
            const feed = document.getElementById('feed'); feed.innerHTML = '';
            (d.feed || []).forEach(f => { const x = document.createElement('div'); x.className = 'frow'; x.textContent = '> ' + f; feed.appendChild(x); });

            // HAND1: a reply handed off from the desk — show it in the conversation and speak it,
            // once. _lastHandoff persists so a refresh/extra poll never replays the same one.
            if (d.handoff && d.handoff.text) {
              if (window._lastHandoff === undefined)
                window._lastHandoff = parseInt(localStorage.getItem('aegis_handoff') || '0', 10);
              if (d.handoff.id > window._lastHandoff) {
                window._lastHandoff = d.handoff.id;
                localStorage.setItem('aegis_handoff', String(d.handoff.id));
                add(d.handoff.text, 'ae');
                speak(d.handoff.text);
              }
            }
          }

          let statusTimer = null;
          function setConn(msg, color) {
            const el = document.getElementById('serr');
            if (!msg) { el.style.display = 'none'; return; }
            el.style.display = 'block'; el.textContent = msg; el.style.color = color || '#E8A54B';
          }
          // A 401 right after the PC reboots is almost always TRANSIENT — the server self-heals to the
          // paired token within a few seconds. So don't cry "re-scan" immediately; retry quietly for ~45s
          // first. Only a 401 that PERSISTS past that is a genuinely changed token worth re-scanning.
          let firstAuthFail = 0;
          async function pollStatus() {
            try {
              const r = await fetch('/status', { headers: authH, cache: 'no-store' });
              if (r.status === 401) {
                if (!firstAuthFail) firstAuthFail = Date.now();
                if ((Date.now() - firstAuthFail) < 45000)
                  setConn('… reconnecting (AEGIS may have just restarted)', '#E8A54B');
                else
                  setConn('⚠ Token expired — re-scan the QR code (tray → Show phone QR).', '#FF5A5A');
                return;
              }
              firstAuthFail = 0;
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
          // ---- Command Deck orb (compact, additive-bloom canvas — matches the PC deck) ----
          (function(){
            var cv=document.getElementById('orb'); if(!cv) return;
            var ctx=cv.getContext('2d'), os=document.createElement('canvas'), oc=os.getContext('2d');
            var G=[67,224,122], A=[232,165,75], W=0,H=0, DPR=Math.min(2,window.devicePixelRatio||1);
            function rs(){ W=cv.clientWidth; H=cv.clientHeight; [cv,os].forEach(function(q){q.width=W*DPR|0;q.height=H*DPR|0;}); oc.setTransform(DPR,0,0,DPR,0,0); }
            var Np=90, GA=Math.PI*(3-Math.sqrt(5)), P=[];
            for(var i=0;i<Np;i++){var y=1-i/(Np-1)*2, r=Math.sqrt(Math.max(0,1-y*y)), th=i*GA; P.push([Math.cos(th)*r,y,Math.sin(th)*r]);}
            var Ed=[], seen={};
            for(var i2=0;i2<Np;i2++){var d=[];for(var j=0;j<Np;j++){if(i2==j)continue;var a=P[i2],b=P[j];d.push([(a[0]-b[0])*(a[0]-b[0])+(a[1]-b[1])*(a[1]-b[1])+(a[2]-b[2])*(a[2]-b[2]),j]);}d.sort(function(x,y){return x[0]-y[0];});for(var k=0;k<3;k++){var jj=d[k][1],key=i2<jj?i2*1000+jj:jj*1000+i2;if(!seen[key]){seen[key]=1;Ed.push([i2,jj]);}}}
            var rings=[{R:2.0,e:[1.2,0.2,0],c:G,s:0.006,n:G},{R:2.0,e:[0.4,1.1,0.4],c:G,s:-0.004,n:A},{R:1.8,e:[1.4,0.8,1.0],c:A,s:0.005,n:A}];
            function rot(p,ax,ay,az){var x=p[0],y=p[1],z=p[2];var cy=Math.cos(ay),sy=Math.sin(ay);var x1=x*cy-z*sy,z1=x*sy+z*cy;var cx=Math.cos(ax),sx=Math.sin(ax);var y1=y*cx-z1*sx,z2=y*sx+z1*cx;var cz=Math.cos(az),sz=Math.sin(az);return[x1*cz-y1*sz,x1*sz+y1*cz,z2];}
            function col(c,al){return 'rgba('+c[0]+','+c[1]+','+c[2]+','+al+')';}
            var t=0,lw=0,lh=0;
            function fr(){ t++; if(cv.clientWidth!=lw||cv.clientHeight!=lh){lw=cv.clientWidth;lh=cv.clientHeight;rs();}
              var cx=W/2, cy=H/2, S=Math.min(W,H)*0.30, ay=t*0.004;
              oc.clearRect(0,0,W,H); oc.globalCompositeOperation='lighter';
              var R=P.map(function(p){return rot(p,0.42,ay,0);});
              oc.lineWidth=0.7; for(var e2=0;e2<Ed.length;e2++){var a=R[Ed[e2][0]],b=R[Ed[e2][1]];var mz=(a[2]+b[2])/2;oc.strokeStyle=col(G,0.05+0.2*((mz+1)/2));oc.beginPath();oc.moveTo(cx+a[0]*S,cy+a[1]*S);oc.lineTo(cx+b[0]*S,cy+b[1]*S);oc.stroke();}
              for(var p2=0;p2<R.length;p2++){var a2=R[p2];oc.fillStyle=col(G,0.1+0.5*((a2[2]+1)/2));oc.beginPath();oc.arc(cx+a2[0]*S,cy+a2[1]*S,0.6+((a2[2]+1)/2),0,7);oc.fill();}
              var pr=S*(0.6+0.05*Math.sin(t*0.05)), cg=oc.createRadialGradient(cx,cy,0,cx,cy,pr);
              cg.addColorStop(0,'rgba(235,255,244,0.95)');cg.addColorStop(0.3,col(G,0.5));cg.addColorStop(1,col(G,0));oc.fillStyle=cg;oc.beginPath();oc.arc(cx,cy,pr,0,7);oc.fill();
              for(var rgi=0;rgi<rings.length;rgi++){var rg=rings[rgi],RR=S*rg.R,pv=null;for(var kk=0;kk<=72;kk++){var th2=kk/72*6.283+t*rg.s;var q=rot([Math.cos(th2),Math.sin(th2),0],rg.e[0],rg.e[1]+ay*0.3,rg.e[2]);var sx=cx+q[0]*RR,sy=cy+q[1]*RR;if(pv){oc.strokeStyle=col(rg.c,0.08+0.32*((q[2]+1)/2));oc.lineWidth=1;oc.beginPath();oc.moveTo(pv[0],pv[1]);oc.lineTo(sx,sy);oc.stroke();}pv=[sx,sy];}
                var nth=t*rg.s*2,nq=rot([Math.cos(nth),Math.sin(nth),0],rg.e[0],rg.e[1]+ay*0.3,rg.e[2]);oc.fillStyle=col(rg.n,0.9);oc.beginPath();oc.arc(cx+nq[0]*RR,cy+nq[1]*RR,2.4,0,7);oc.fill();}
              ctx.setTransform(1,0,0,1,0,0); ctx.clearRect(0,0,cv.width,cv.height); ctx.globalCompositeOperation='source-over'; ctx.drawImage(os,0,0);
              ctx.globalCompositeOperation='lighter'; ctx.globalAlpha=0.5; ctx.filter='blur(3px)'; ctx.drawImage(os,0,0); ctx.globalAlpha=0.4; ctx.filter='blur(9px)'; ctx.drawImage(os,0,0);
              ctx.filter='none'; ctx.globalAlpha=1; ctx.globalCompositeOperation='source-over';
              requestAnimationFrame(fr);
            }
            rs(); requestAnimationFrame(fr);
          })();
        </script></body></html>
        """;
}
