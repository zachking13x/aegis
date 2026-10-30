using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using Aegis.Core;
using Aegis.Core.Audio;
using Aegis.Core.Memory;
using Aegis.Core.Wall;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace Aegis.App;

/// <summary>
/// WALL MODE — the projector as a second surface Marvin USES, not a bigger cockpit. One fullscreen WebView2 page
/// (<c>Assets/wall/wall.html</c>) with scenes (home, morning, focus, stream, kitchen/workout steps, movie, ambient,
/// command center, board) plus the numbered card Marvin is showing. This window is only the bridge: it turns the
/// <see cref="WallDeck"/> + live sources (weather, agenda, timers, chat, board, business, audio bands) into JSON
/// and posts it on change. All rules live in Core; all look lives in the page.
///
/// One WebView2 instead of WPF + an orb WebView2: no airspace fights, and the orb is just an iframe the page only
/// creates on the Home scene (it's heavy WebGL).
/// </summary>
public sealed class WallModeWindow : Window
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    private readonly AegisServices _s;
    private readonly Func<(bool Presence, bool Hands, bool Busy)> _vision;
    private readonly Action<int> _pick;
    private readonly Action<string> _say;
    private readonly WallDeck _deck;
    private readonly WebView2 _web = new();
    private readonly DispatcherTimer _coalesce, _minute;
    private readonly LoopbackBands _bands = new();
    private readonly TwitchChat _twitch = new();
    private bool _ready;
    private CockpitSnapshot? _metrics;
    private string? _lastWeather, _lastPlaying;
    private BusinessSnapshot? _business;
    private DateTime _businessAt = DateTime.MinValue;
    private bool _businessLoading;

    public WallModeWindow(AegisServices services, Func<(bool Presence, bool Hands, bool Busy)> vision, Action<int> pick, Action<string> say)
    {
        _s = services;
        _vision = vision; _pick = pick; _say = say;
        _deck = services.Wall;

        Title = "Marvin — Wall";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Background = new SolidColorBrush(Color.FromRgb(0x05, 0x09, 0x0A));
        _web.DefaultBackgroundColor = System.Drawing.Color.FromArgb(0x05, 0x09, 0x0A);
        Content = _web;

        // Many sources change at once (a delta stream of reply text, a tick + a chat line): post once per beat.
        _coalesce = new DispatcherTimer(TimeSpan.FromMilliseconds(120), DispatcherPriority.Background, (_, _) => { _coalesce!.Stop(); Push(); }, Dispatcher);
        _coalesce.Stop();
        // The agenda's "next" and the business numbers age on their own.
        _minute = new DispatcherTimer(TimeSpan.FromSeconds(60), DispatcherPriority.Background, (_, _) => Schedule(), Dispatcher);

        _deck.Changed += Schedule;
        _s.Cockpit.Updated += OnMetrics;
        _s.Controller.StateChanged += OnVoice;
        _s.Controller.MicLevel += OnLevel;
        _s.Controller.TtsAmplitude += OnLevel;
        _bands.Bands += OnBands;
        _twitch.Message += OnChat;
        if (_s.Memory.GetPreferenceValue(WallCommands.TwitchPref) is { Length: > 0 } ch) _twitch.Start(ch);
        if (_s.Cockpit.Last is { } last) _metrics = last;

        Loaded += async (_, _) => await InitAsync();
        Closed += (_, _) =>
        {
            _deck.Changed -= Schedule;
            _s.Cockpit.Updated -= OnMetrics;
            _s.Controller.StateChanged -= OnVoice;
            _s.Controller.MicLevel -= OnLevel;
            _s.Controller.TtsAmplitude -= OnLevel;
            _coalesce.Stop(); _minute.Stop();
            _bands.Dispose(); _twitch.Dispose();
            try { _web.Dispose(); } catch { }
        };
    }

    public void SetTwitchChannel(string channel) => _twitch.Start(channel);

    private async System.Threading.Tasks.Task InitAsync()
    {
        try
        {
            var opts = new CoreWebView2EnvironmentOptions
            {
                // The wall is usually NOT the focused window (you're working on the main screen): don't let Chromium
                // throttle its clock/countdowns/art when it's in the background.
                AdditionalBrowserArguments = "--disable-background-timer-throttling --disable-renderer-backgrounding " +
                                             "--disable-backgrounding-occluded-windows --autoplay-policy=no-user-gesture-required",
            };
            var env = await CoreWebView2Environment.CreateAsync(null, Path.Combine(AegisPaths.DataDir, "webview2-wall"), opts);
            await _web.EnsureCoreWebView2Async(env);
            var core = _web.CoreWebView2;
            var st = core.Settings;
            st.AreDefaultContextMenusEnabled = false; st.IsStatusBarEnabled = false;
            st.AreDevToolsEnabled = false; st.IsZoomControlEnabled = false;

            // Mapped at Assets/ (not Assets/wall) so the page can reuse hand mode's local MediaPipe bundle in ../gesture.
            core.SetVirtualHostNameToFolderMapping("aegis-wall", Path.Combine(AppContext.BaseDirectory, "Assets"),
                CoreWebView2HostResourceAccessKind.Allow);
            // The orb ships embedded (the cockpit loads it by string); serve the same bytes to the wall's iframe,
            // read-only — the orb's look stays Claude Design's. Its OWN host: a folder-mapped host never raises
            // WebResourceRequested, so a filter on aegis-wall/orb.html is silently skipped (→ error page).
            core.AddWebResourceRequestedFilter("https://aegis-orb/*", CoreWebView2WebResourceContext.All);
            core.WebResourceRequested += (_, e) =>
            {
                if (!e.Request.Uri.Equals("https://aegis-orb/orb.html", StringComparison.OrdinalIgnoreCase))
                { e.Response = core.Environment.CreateWebResourceResponse(null, 404, "Not Found", ""); return; }
                var bytes = System.Text.Encoding.UTF8.GetBytes(EmbeddedAssets.Read("orb.html"));
                e.Response = core.Environment.CreateWebResourceResponse(new MemoryStream(bytes), 200, "OK", "Content-Type: text/html; charset=utf-8");
            };
            // Links on the wall open through Marvin ("open 3"), never inside the wall page itself.
            core.NewWindowRequested += (_, e) => e.Handled = true;
            core.NavigationStarting += (_, e) => { if (!e.Uri.StartsWith("https://aegis-wall/", StringComparison.Ordinal)) e.Cancel = true; };
            // Frames: the orb and the scenery player (plus whatever the player nests). https only. Frames can't reach
            // the host bridge — WebMessageReceived only hears the top document — so a frame is display, not control.
            core.FrameNavigationStarting += (_, e) => { if (!e.Uri.StartsWith("https://", StringComparison.Ordinal)) e.Cancel = true; };
            core.WebMessageReceived += OnMessage;
            // The wall's camera (presence / reps / wall hands) — frames are processed in the page and never leave it.
            core.PermissionRequested += (_, e) =>
            {
                // Only OUR page — never an embedded frame (the scenery player) asking for the camera.
                e.State = e.PermissionKind == CoreWebView2PermissionKind.Camera && e.Uri.StartsWith("https://aegis-wall/", StringComparison.Ordinal)
                    ? CoreWebView2PermissionState.Allow : CoreWebView2PermissionState.Deny;
            };
            core.Navigate("https://aegis-wall/wall/wall.html");
            _minute.Start();
        }
        catch (Exception ex) { Log("wall init failed: " + ex.Message); }
    }

    private void OnMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        // Only the wall page itself talks to the host (belt-and-braces: frames already can't reach this event).
        if (!e.Source.StartsWith("https://aegis-wall/", StringComparison.Ordinal)) return;
        try
        {
            using var doc = JsonDocument.Parse(e.TryGetWebMessageAsString());
            var type = doc.RootElement.GetProperty("type").GetString();
            var root = doc.RootElement;
            if (type == "ready") { _ready = true; Push(); OnVoice(AssistantState.Idle); }
            else if (type == "log") Log(root.GetProperty("text").GetString() ?? "");
            else if (type == "presence")
            {
                var here = root.GetProperty("present").GetBoolean();
                Log("presence: " + (here ? "someone's here" : "nobody"));
                _deck.SetPresence(here, DateTime.UtcNow);
            }
            else if (type == "pick" && root.GetProperty("n").TryGetInt32(out var n)) _pick(n);
            else if (type == "pose") OnPose(root.GetProperty("lm"));
            else if (type == "sceneryError")
            {
                // That video refuses to embed (or died): try the next candidate before giving up.
                Log("scenery embed failed: " + root.GetProperty("id").GetString());
                if (_deck.Scenery?.Current == root.GetProperty("id").GetString() && !_deck.NextScenery())
                    _say("None of those scenes would play on the wall — try asking for a different one.");
            }
        }
        catch { }
    }

    // ---- sources ----
    private void Schedule() => Dispatcher.BeginInvoke(() => { if (!_coalesce.IsEnabled) _coalesce.Start(); });

    private void OnMetrics(CockpitSnapshot s)
    {
        _metrics = s;
        // Metrics tick every second; only weather / now-playing changes are worth a redraw.
        var w = $"{s.WeatherTempC}|{s.WeatherDesc}";
        if (w == _lastWeather && s.NowPlaying == _lastPlaying) return;
        _lastWeather = w; _lastPlaying = s.NowPlaying;
        Schedule();
    }

    // Loudness for the wall's listening/speaking glow. The mic reports levels all the time (the wake word listens),
    // so only forward while Marvin is actually listening or talking, and at most ~16×/s.
    private volatile int _voiceState;
    private long _lastLevelTicks;
    private void OnLevel(float v)
    {
        if (_voiceState is not ((int)AssistantState.Listening or (int)AssistantState.Speaking)) return;
        var now = Environment.TickCount64;
        if (now - Interlocked.Read(ref _lastLevelTicks) < 60) return;
        Interlocked.Exchange(ref _lastLevelTicks, now);
        Dispatcher.BeginInvoke(() =>
        {
            if (_ready) try { _web.CoreWebView2?.PostWebMessageAsJson($"{{\"type\":\"level\",\"v\":{Math.Clamp(v, 0, 1).ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)}}}"); } catch { }
        });
    }

    private void OnVoice(AssistantState st) => Dispatcher.BeginInvoke(() =>
    {
        _voiceState = (int)st;
        if (_ready) try { _web.CoreWebView2?.PostWebMessageAsJson(JsonSerializer.Serialize(new { type = "voice", state = st.ToString() })); } catch { }
    });

    private void OnBands(float[] b) => Dispatcher.BeginInvoke(() =>
    {
        if (_ready) try { _web.CoreWebView2?.PostWebMessageAsJson(JsonSerializer.Serialize(new { type = "bands", b })); } catch { }
    });

    private void OnChat(WallChat m) => _deck.AddChat(m);

    /// <summary>What the page's camera loop should run. Reps only on a countable workout step; nothing while hand mode
    /// owns the webcam.</summary>
    private object Vision(WallScene scene)
    {
        var (presence, hands, busy) = _vision();
        var pose = scene == WallScene.Workout && _deck.Reps is not null;
        return new { presence = presence && !busy, hands = hands && !busy, pose = pose && !busy, busy };
    }

    private void OnPose(JsonElement lm)
    {
        if (lm.GetArrayLength() < 33) return;
        var pts = lm.EnumerateArray().Select(p => (p[0].GetSingle(), p[1].GetSingle(), p[2].GetSingle())).ToList();
        if (_deck.FeedPose(new PoseFrame(pts)) is { } line) _say(line);
    }

    // ---- the state the page draws ----
    private void Push()
    {
        var scene = _deck.Scene;
        // Audio capture only while the art is on screen.
        if (scene == WallScene.Ambient && !_bands.Running) _bands.Start();
        else if (scene != WallScene.Ambient && _bands.Running) _bands.Stop();
        if (scene == WallScene.Business) RefreshBusiness();
        if (!_ready || _web.CoreWebView2 is null) return;
        try { _web.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(Snapshot(scene), Json)); }
        catch (Exception ex) { Log("push failed: " + ex.Message); }
    }

    private object Snapshot(WallScene scene)
    {
        var now = DateTimeOffset.Now;
        var m = _metrics;
        var steps = _deck.Steps;
        var focus = _deck.Focus;
        var board = _s.Memory.BoardCards();
        return new
        {
            type = "state",
            scene = scene.ToString(),
            pinned = _deck.IsPinned,
            orb = true,
            wakePhrase = Aegis.Core.Activation.OpenWakeWordModels.Phrase,
            weather = new { tempF = m?.WeatherTempC is { } c ? c * 9 / 5 + 32 : (double?)null, desc = m is null || m.WeatherDesc == "—" ? "" : m.WeatherDesc },
            nowPlaying = m is null || m.NowPlaying is "—" or "" ? null : m.NowPlaying,
            agenda = Agenda(now),
            timers = _s.Timers.Active().Take(4).Select(t => new { label = t.Label, dueMs = new DateTimeOffset(DateTime.SpecifyKind(t.DueUtc, DateTimeKind.Utc)).ToUnixTimeMilliseconds() }),
            card = _deck.Card is { } card ? new
            {
                title = card.Title, kind = card.Kind, diagram = card.Diagram, imageUrl = card.ImageUrl,
                items = card.Items.Select(i => new { text = i.Text, detail = i.Detail, url = i.Url, value = i.Value }),
            } : null,
            steps = steps is null ? null : new
            {
                title = steps.Title, index = steps.Index, count = steps.Steps.Count, current = steps.Current,
                next = steps.AtEnd ? null : steps.Steps[steps.Index + 1],
                timerHint = StepsSession.DurationIn(steps.Current) is { } d ? Pretty(d) : null,
            },
            focus = focus is null ? null : new
            {
                task = focus.Task, lengthMs = (long)focus.Length.TotalMilliseconds,
                endsAtMs = new DateTimeOffset(DateTime.SpecifyKind(focus.EndUtc, DateTimeKind.Utc)).ToUnixTimeMilliseconds(),
                driftMin = (int)focus.Drift.TotalMinutes, driftingOn = focus.DriftingOn,
            },
            captions = new { heard = _deck.Heard, reply = _deck.Reply, atMs = _deck.CaptionAtUtc == default ? 0 : new DateTimeOffset(DateTime.SpecifyKind(_deck.CaptionAtUtc, DateTimeKind.Utc)).ToUnixTimeMilliseconds() },
            activity = _deck.Activity.Select(a => new { at = a.At.ToString("h:mm"), text = a.Text }),
            chat = _deck.Chat.Select(c => new { name = c.Name, color = c.Color, text = c.Text }),
            twitch = _twitch.Channel,
            vision = Vision(scene),
            reps = _deck.Reps is { } reps ? new { count = reps.Count, target = _deck.RepTarget, exercise = reps.Exercise.ToString() } : null,
            scenery = _deck.Scenery is { Current: { } vid } sc ? new { id = vid, query = sc.Query } : null,
            sceneryMuted = _deck.SceneryMuted,
            sceneryBrightness = _deck.SceneryBrightness,
            ambientStyle = _deck.AmbientStyle,
            live = _deck.LiveSince is not null,
            streamSinceMs = _deck.LiveSince is { } since ? new DateTimeOffset(since).ToUnixTimeMilliseconds() : (long?)null,
            board = new
            {
                todo = board.Where(b => b.Column == "todo").Select(b => b.Text),
                doing = board.Where(b => b.Column == "doing").Select(b => b.Text),
                done = board.Where(b => b.Column == "done").Select(b => b.Text),
            },
            business = _business is { } bz ? new
            {
                repos = bz.Repos.Select(r => new { name = r.Name, branch = r.Branch, dirty = r.Dirty, ahead = r.Ahead, behind = r.Behind, last = r.LastSubject, lastAt = r.LastAt?.ToString("o") }),
                store = bz.Store, storeNote = bz.StoreNote,
                telemetry = bz.Telemetry is { } t ? new { sessions = t.Sessions, users = t.Users, exceptions = t.Exceptions } : null,
                telemetryNote = bz.TelemetryNote,
            } : null,
        };
    }

    private IEnumerable<object> Agenda(DateTimeOffset now)
    {
        var events = _s.Memory.GetScheduleEvents(DateTime.Today.ToString("yyyy-MM-dd"));
        var nowMin = now.Hour * 60 + now.Minute;
        var next = events.FirstOrDefault(e => e.Minutes >= nowMin);
        return events.Take(7).Select(e => new
        {
            time = e.Time.Length > 0 ? e.Time.Split('–')[0].Trim() : "—",
            text = e.Description,
            next = e == next,
            past = (e.EndMinutes ?? e.Minutes) < nowMin,
            atMs = new DateTimeOffset(DateTime.Today.AddMinutes(e.Minutes)).ToUnixTimeMilliseconds(),
        }).ToList();
    }

    private static string Pretty(TimeSpan d) =>
        d.TotalHours >= 1 ? $"{d.TotalHours:0.#}-hour" : d.TotalMinutes >= 1 ? $"{d.TotalMinutes:0}-minute" : $"{d.TotalSeconds:0}-second";

    private void RefreshBusiness()
    {
        if (_businessLoading || DateTime.Now - _businessAt < TimeSpan.FromMinutes(5)) return;
        _businessLoading = true;
        _ = System.Threading.Tasks.Task.Run(async () =>
        {
            try { _business = await BusinessPulse.TakeAsync(); _businessAt = DateTime.Now; }
            catch (Exception ex) { Log("business pulse failed: " + ex.Message); _businessAt = DateTime.Now; }
            finally { _businessLoading = false; Schedule(); }
        });
    }

    private static void Log(string line)
    {
        try { File.AppendAllText(Path.Combine(AegisPaths.DataDir, "wall.log"), $"{DateTime.Now:HH:mm:ss} {line}\n"); } catch { }
    }
}
