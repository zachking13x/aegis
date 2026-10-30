using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Aegis.Core.Wall;

namespace Aegis.App;

/// <summary>
/// The projector wall's App-side wiring: the hooks Core calls (turn the wall on, throw a window), the 1s tick that
/// drives auto-scenes and focus drift, and the feeds into the deck (live captions, what Marvin just did). The tick
/// runs whether or not the wall is up, so a focus block still keeps time and still says when it's done.
/// </summary>
public partial class App
{
    private WallWindows? _wallWindows;
    private System.Windows.Threading.DispatcherTimer? _wallTick;
    private DateTime _wallLastTick = DateTime.UtcNow;
    private readonly ObsLive _obsLive = new();
    private DateTime? _liveSince;
    private int _wallTickCount;
    private readonly StringBuilder _wallReply = new();

    private void WireWall()
    {
        if (_services is not { } s) return;
        var deck = s.Wall;
        _wallWindows = new WallWindows(ResolveWallMonitor,
            () => _wallWindow is null ? 0 : new System.Windows.Interop.WindowInteropHelper(_wallWindow).Handle,
            s.Resolver, line => Dispatcher.Invoke(() => WallSay(line)));

        s.WallPickerRequested = () => Dispatcher.Invoke(() => { ShowMainWindow(); _cockpitWindow?.ShowWallPicker(); });
        s.WallOnRequested = () => Dispatcher.Invoke(() => { if (_wallWindow is null) SetWallMode(true); });
        s.WallVisible = () => _wallWindow is not null;
        s.WallWindowRequested = on => Dispatcher.Invoke(() => on ? _wallWindows.Throw() : _wallWindows.Return());
        s.TwitchChannelChanged = c => Dispatcher.Invoke(() => _wallWindow?.SetTwitchChannel(c));
        s.ThrowAppRequested = (app, fresh) => Dispatcher.Invoke(() => { EnsureWallOn(); return _wallWindows.ThrowApp(app, fresh); });
        s.OpenServiceRequested = svc => Dispatcher.Invoke(() =>
        {
            EnsureWallOn();
            s.Wall.SetScene(WallScene.Movie);   // dim the wall behind it; the service window covers it anyway
            return _wallWindows.OpenService(svc);
        });
        // Ground truth about the projector, for the screen actor (so it can press things on the wall) and the brain's
        // context. _wallWindow is only null-checked here (a field read) — WallWindows.OnWallNow is plain Win32.
        var ww = _wallWindows;
        // The window on top of every screen (all of them on the projector), labelled by where it is.
        s.Actor.ExtraWindows = () => ScreenMap.Build(_wallWindow is null ? null : ResolveWallMonitor())
            .SelectMany(sc => (sc.IsWall ? sc.Windows : sc.Windows.Take(1))
                .Select(w => (w.Hwnd, sc.IsWall ? "on the wall" : $"on screen {sc.Number}")))
            .ToList();
        s.WallWindowTitles = () => ww.OnWallNow().Select(x => x.Title.Replace("​", "")).ToList();
        s.ScreensNow = () => ScreenMap.Describe(ScreenMap.Build(_wallWindow is null ? null : ResolveWallMonitor()));
        s.SceneryRequested = q =>
        {
            Dispatcher.Invoke(EnsureWallOn);
            _ = FindSceneryAsync(q);
            return $"Finding a {q} scene for the wall…";
        };

        // Live captions: what it heard, then what it's saying — readable from across the room.
        s.Controller.Heard += t => { _wallReply.Clear(); deck.SetCaption(t, null, DateTime.UtcNow); };
        s.Controller.UserText += t => { _wallReply.Clear(); deck.SetCaption(t.Replace("📱 ", ""), null, DateTime.UtcNow); };
        s.Controller.LocalReply += t => { _wallReply.Clear().Append(t); deck.SetCaption(null, t, DateTime.UtcNow); };
        s.Controller.AssistantDelta += t => { _wallReply.Append(t); deck.SetCaption(null, _wallReply.ToString().Trim(), DateTime.UtcNow); };

        // "What Marvin is doing" feed.
        // Receipts are chat-card shaped (AREA / VERB / detail); the wall wants a sentence: "Timer set · rice".
        s.Controller.Receipt += r => deck.AddActivity(
            $"{Title(r.Area)} {r.Verb.ToLowerInvariant()}{(string.IsNullOrWhiteSpace(r.Detail) ? "" : " · " + r.Detail)}" + (r.Failed ? " — failed" : ""));
        s.ScreenSession.Activity += a => { if (a.Kind is "start" or "act" or "done" or "stop") deck.AddActivity(a.Text); };
        s.BackgroundTasks.Started += j => deck.AddActivity($"Working on: {j.Goal}");
        s.BackgroundTasks.Completed += j => deck.AddActivity($"Finished: {j.Goal}");

        // At startup the wall came up (ShowWall) before _wallWindows existed — yield now that it does.
        if (_wallWindow is not null) _wallWindows.YieldToThrown();

        _wallTick = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _wallTick.Tick += (_, _) => WallTick();
        _wallTick.Start();
    }

    private void EnsureWallOn() { if (_wallWindow is null) SetWallMode(true); }

    // No cookies: once YouTube has set a visitor cookie it starts inserting promoted videos into results.
    private static readonly System.Net.Http.HttpClient SceneryHttp =
        new(new System.Net.Http.HttpClientHandler { UseCookies = false }) { Timeout = TimeSpan.FromSeconds(15) };

    // YouTube's public results page, no API key. Only video ids are lifted out of it (see Scenery.VideoIds).
    /// <summary>Scenery candidates for a description — banned ones already removed. Shared by voice and the cockpit
    /// picker (which uses the first id's thumbnail as the tile preview).</summary>
    internal async Task<IReadOnlyList<string>> SearchSceneryAsync(string ask, bool rank = true)
    {
        using var req = new System.Net.Http.HttpRequestMessage(System.Net.Http.HttpMethod.Get, Scenery.SearchUrl(Scenery.Query(ask)));
        req.Headers.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/130.0 Safari/537.36");
        req.Headers.AcceptLanguage.ParseAdd("en-US,en;q=0.9");
        using var resp = await SceneryHttp.SendAsync(req);
        var never = _services?.Memory.WallDislikes("scene") ?? [];   // ones he said never to show again
        var ids = Scenery.VideoIds(await resp.Content.ReadAsStringAsync(), max: 12).Where(id => !never.Contains(id)).Take(8).ToList();
        // Projectors wash out dim footage: look at each candidate's thumbnail and play the bright ones first. Skipped
        // for picker previews (only the play order needs it — and 25 previews × 8 thumbnails got throttled).
        if (!rank) return ids;
        var lum = await Task.WhenAll(ids.Select(async id => (id, l: await ThumbLuminanceAsync(id))));
        return Scenery.PreferBright(ids, lum.Where(x => x.l is not null).ToDictionary(x => x.id, x => x.l!.Value), ask);
    }

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, double> ThumbLum = new();

    /// <summary>Mean luminance (0..1) of a video's small thumbnail, or null if it couldn't be read.</summary>
    private static async Task<double?> ThumbLuminanceAsync(string id)
    {
        if (ThumbLum.TryGetValue(id, out var cached)) return cached;
        try
        {
            var bytes = await SceneryHttp.GetByteArrayAsync($"https://i.ytimg.com/vi/{id}/mqdefault.jpg");
            var l = await Task.Run(() =>
            {
                using var ms = new System.IO.MemoryStream(bytes);
                var frame = System.Windows.Media.Imaging.BitmapDecoder.Create(ms,
                    System.Windows.Media.Imaging.BitmapCreateOptions.None, System.Windows.Media.Imaging.BitmapCacheOption.OnLoad).Frames[0];
                var bgra = new System.Windows.Media.Imaging.FormatConvertedBitmap(frame, System.Windows.Media.PixelFormats.Bgra32, null, 0);
                int w = bgra.PixelWidth, h = bgra.PixelHeight;
                var px = new byte[w * h * 4];
                bgra.CopyPixels(px, w * 4, 0);
                double sum = 0;
                // Skip the letterbox bands most thumbnails carry — black bars aren't a dark scene.
                int y0 = h / 8, y1 = h - h / 8, n = 0;
                for (var y = y0; y < y1; y++)
                    for (var x = 0; x < w; x += 2)
                    {
                        var i = (y * w + x) * 4;
                        sum += 0.0722 * px[i] + 0.7152 * px[i + 1] + 0.2126 * px[i + 2];
                        n++;
                    }
                return sum / (n * 255.0);
            });
            ThumbLum[id] = l;
            return l;
        }
        catch { return null; }
    }

    private async Task FindSceneryAsync(string ask)
    {
        try
        {
            var ids = await SearchSceneryAsync(ask);
            await Dispatcher.InvokeAsync(() =>
            {
                if (ids.Count == 0) { WallSay($"I couldn't find a {ask} scene."); return; }
                _services?.Wall.SetScenery(ask, ids);
            });
        }
        catch (Exception ex) { await Dispatcher.InvokeAsync(() => WallSay($"Couldn't search for scenery ({ex.Message.Trim()}).")); }
    }

    /// <summary>Hand mode flung a grabbed window toward the projector. True if it went up (wall mode is on).</summary>
    internal bool FlingToWall(nint hwnd)
    {
        if (_wallWindow is null || _wallWindows is null) return false;
        _services?.Wall.AddActivity(_wallWindows.Throw(hwnd));
        return true;
    }

    /// <summary>Which way the projector is from the main screen: -1 left, +1 right, 0 = no wall up.</summary>
    internal int WallSide()
    {
        if (_wallWindow is null) return 0;
        var w = ResolveWallMonitor();
        if (w.IsPrimary) return 0;
        var p = Monitors.All().FirstOrDefault(m => m.IsPrimary);
        if (p is null) return 0;
        return (w.Bounds.Left + w.Bounds.Right) / 2 >= (p.Bounds.Left + p.Bounds.Right) / 2 ? 1 : -1;
    }

    /// <summary>Wall camera switches (presence / hands); persisted, applied to the live wall at once.</summary>
    private void SetWallVision(bool? presence = null, bool? hands = null)
    {
        if (presence is { } p) _settings.WallPresence = p;
        if (hands is { } h) _settings.WallHands = h;
        _settings.Save();
        if (!_settings.WallPresence) _services?.Wall.SetPresence(null, DateTime.UtcNow); // not watching → no claim either way
        _services?.Wall.Touch();
    }

    /// <summary>What the wall's camera should do right now. Hand mode owns the webcam while it's on — two pipelines
    /// fighting over one camera is how a device ends up "in use" for both.</summary>
    internal (bool Presence, bool Hands, bool Busy) WallVision() =>
        (_settings.WallPresence, _settings.WallHands, _stageWindow is not null);

    /// <summary>A dwell-pick on the wall: same path as saying "open N", so a linked item opens; otherwise Marvin
    /// reads the item out (the wall can't hand the brain a gesture as a question).</summary>
    internal void WallPick(int n)
    {
        if (_services is not { } s) return;
        if (s.Router.TryMatch($"open {n}", out var reply)) { s.Wall.AddActivity(reply); return; }
        if (s.Wall.Item(n) is { } item && !s.Controller.IsDnd)
            _ = s.Tts.SpeakAsync(OneLine(item.Detail is { Length: > 0 } d ? $"{item.Text}. {d}" : item.Text), System.Threading.CancellationToken.None);
    }

    internal void WallSay(string line)
    {
        if (_services is not { } s) return;
        s.Wall.AddActivity(line);
        if (!s.Controller.IsDnd) _ = s.Tts.SpeakAsync(OneLine(line), System.Threading.CancellationToken.None);
    }

    private void WallTick()
    {
        if (_services is not { } s) return;
        var now = DateTime.UtcNow;
        var dt = now - _wallLastTick;
        _wallLastTick = now;
        // OBS being OPEN isn't streaming (it idles for hours) — only its log's Start/Stop markers are. Checked every 5s,
        // and only while OBS runs: a crashed OBS never writes Stop, so its old log would otherwise read as live.
        if (_wallTickCount++ % 5 == 0)
            _liveSince = IsRunning("obs64") ? _obsLive.LiveSince() : null;
        var (proc, title) = Foreground();
        var say = s.Wall.Tick(now, dt, _liveSince, UserActivity.IdleTime(), DateTime.Now, proc, title);
        foreach (var line in say)
        {
            s.Wall.AddActivity(line);
            if (!s.Controller.IsDnd) _ = s.Tts.SpeakAsync(OneLine(line), System.Threading.CancellationToken.None);
        }
    }

    private static string Title(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..].ToLowerInvariant();

    private static bool IsRunning(string name)
    {
        var ps = Process.GetProcessesByName(name);
        foreach (var p in ps) p.Dispose();
        return ps.Length > 0;
    }

    private static (string? Proc, string? Title) Foreground()
    {
        try
        {
            var h = GetForegroundWindow();
            if (h == 0) return (null, null);
            var sb = new StringBuilder(512);
            GetWindowText(h, sb, sb.Capacity);
            GetWindowThreadProcessId(h, out var pid);
            using var p = Process.GetProcessById((int)pid);
            return (p.ProcessName, sb.ToString());
        }
        catch { return (null, null); }
    }

    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(nint h, StringBuilder s, int n);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint h, out uint pid);
}
