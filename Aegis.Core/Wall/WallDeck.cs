namespace Aegis.Core.Wall;

/// <summary>A line in the wall's live "what Marvin is doing" feed.</summary>
public sealed record WallActivity(DateTime At, string Text);

/// <summary>A scenery video search: candidate ids (some refuse to embed) and which one is playing.</summary>
public sealed record SceneryPlay(string Query, IReadOnlyList<string> Ids, int Index)
{
    public string? Current => Index < Ids.Count ? Ids[Index] : null;
}

/// <summary>A Twitch chat line for the Stream scene.</summary>
public sealed record WallChat(string Name, string? Color, string Text);

/// <summary>
/// The wall's state — which scene it's in, what card Marvin is showing, the running focus block or step-by-step,
/// the live feed. Pure state + rules (no WPF, no timers); the App ticks it once a second with the signals and
/// draws <see cref="Changed"/>. One owner so tools, router commands and the tick never disagree about what the
/// wall is showing.
/// </summary>
public sealed class WallDeck
{
    private readonly object _lock = new();
    private WallScene _auto = WallScene.Home;
    private WallScene? _pinned;
    private DateTime _pinnedUntilUtc;
    private readonly LinkedList<WallActivity> _activity = new();
    private readonly LinkedList<WallChat> _chat = new();

    /// <summary>A pinned scene lets go after this long, so "movie mode" at night isn't still up next morning.</summary>
    public static readonly TimeSpan PinFor = TimeSpan.FromHours(3);

    public event Action? Changed;

    public WallScene Scene { get { lock (_lock) return _pinned ?? _auto; } }
    public bool IsPinned { get { lock (_lock) return _pinned is not null; } }
    public WallCard? Card { get; private set; }
    public StepsSession? Steps { get; private set; }
    public FocusSession? Focus { get; private set; }
    public string? Heard { get; private set; }
    public string? Reply { get; private set; }
    public DateTime CaptionAtUtc { get; private set; }
    /// <summary>When the current stream went live (local time), or null when not streaming.</summary>
    public DateTime? LiveSince { get; private set; }

    public IReadOnlyList<WallActivity> Activity { get { lock (_lock) return _activity.ToList(); } }
    public IReadOnlyList<WallChat> Chat { get { lock (_lock) return _chat.ToList(); } }

    // ---- scenes ----
    /// <summary>Pin a scene (or null = back to automatic).</summary>
    public void SetScene(WallScene? scene, DateTime? nowUtc = null)
    {
        lock (_lock)
        {
            _pinned = scene;
            _pinnedUntilUtc = (nowUtc ?? DateTime.UtcNow) + PinFor;
        }
        Changed?.Invoke();
    }

    /// <summary>Redraw — for state that lives elsewhere (the board in SQLite, business numbers).</summary>
    public void Touch() => Changed?.Invoke();

    // ---- the card Marvin is showing ----
    public void ShowCard(WallCard card) { Card = card; Changed?.Invoke(); }
    public bool ClearCard() { var had = Card is not null; Card = null; if (had) Changed?.Invoke(); return had; }

    public WallItem? Item(int oneBased) =>
        Card is { } c && oneBased >= 1 && oneBased <= c.Items.Count ? c.Items[oneBased - 1] : null;

    // ---- step-by-step ----
    public StepsSession StartSteps(string title, IReadOnlyList<string> steps, WallScene scene)
    {
        var s = new StepsSession(title, steps, 0, scene);
        Steps = s;
        ResetReps();
        Changed?.Invoke();
        return s;
    }

    public StepsSession? MoveSteps(Func<StepsSession, StepsSession> move)
    {
        if (Steps is not { } s) return null;
        Steps = move(s);
        ResetReps();
        Changed?.Invoke();
        return Steps;
    }

    public bool StopSteps() { var had = Steps is not null; Steps = null; ResetReps(); if (had) Changed?.Invoke(); return had; }

    // ---- reps (workout steps the camera can count) ----
    /// <summary>The rep counter for the current workout step, or null when the step isn't countable.</summary>
    public RepCounter? Reps { get; private set; }
    public int? RepTarget { get; private set; }

    private void ResetReps()
    {
        var step = Steps is { Scene: WallScene.Workout } s ? s.Current : null;
        Reps = step is not null && RepCounter.ExerciseIn(step) is { } ex ? new RepCounter(ex) : null;
        RepTarget = Reps is null || step is null ? null : RepCounter.TargetIn(step);
    }

    /// <summary>Feed one camera pose. Returns something to say when the target's hit.</summary>
    public string? FeedPose(PoseFrame frame)
    {
        if (Reps is not { } r || !r.Feed(frame)) return null;
        Changed?.Invoke();
        if (RepTarget is { } t && r.Count == t)
            return Steps is { AtEnd: false } ? $"That's {t}. Say next when you're ready." : $"That's {t} — workout done. Nice.";
        return null;
    }

    // ---- scenery (a YouTube scene playing full-bleed) ----
    public SceneryPlay? Scenery { get; private set; }

    public void SetScenery(string query, IReadOnlyList<string> ids, DateTime? nowUtc = null)
    {
        Scenery = new SceneryPlay(query, ids, 0);
        SetScene(WallScene.Scenery, nowUtc);
    }

    /// <summary>"Different one" — or the page reporting a video that won't embed. False when out of candidates.</summary>
    public bool NextScenery()
    {
        if (Scenery is not { } s || s.Index + 1 >= s.Ids.Count) return false;
        Scenery = s with { Index = s.Index + 1 };
        Changed?.Invoke();
        return true;
    }

    public bool StopScenery()
    {
        if (Scenery is null) return false;
        Scenery = null;
        if (Scene == WallScene.Scenery) SetScene(null); else Changed?.Invoke();
        return true;
    }

    /// <summary>Brightness boost on scenery (1 = as filmed). Projectors wash out dim footage, so it starts lifted.</summary>
    public const double DefaultBrightness = 1.3, MinBrightness = 0.7, MaxBrightness = 2.0;
    public double SceneryBrightness { get; private set; } = DefaultBrightness;
    public double SetSceneryBrightness(double b)
    {
        SceneryBrightness = Math.Round(Math.Clamp(b, MinBrightness, MaxBrightness), 2);
        Changed?.Invoke();
        return SceneryBrightness;
    }

    /// <summary>Scenery plays silently (so his music isn't fighting the video's sound). Sticky across scenes.</summary>
    public bool SceneryMuted { get; private set; }
    public void SetSceneryMuted(bool muted) { if (SceneryMuted == muted) return; SceneryMuted = muted; Changed?.Invoke(); }

    // ---- ambient art style ----
    public string AmbientStyle { get; private set; } = AmbientStyles.All[0];
    private DateTime _ambientSinceUtc = DateTime.UtcNow;
    private WallScene? _tickScene;
    public HashSet<string> AmbientLiked { get; } = new(StringComparer.OrdinalIgnoreCase);
    public HashSet<string> AmbientDisliked { get; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>The art changes on its own this often while it's up, so the wall doesn't go stale.</summary>
    public static readonly TimeSpan AmbientRotate = TimeSpan.FromMinutes(15);

    public void SetAmbientStyle(string style, DateTime? nowUtc = null)
    {
        AmbientStyle = style;
        _ambientSinceUtc = nowUtc ?? DateTime.UtcNow;
        Changed?.Invoke();
    }

    /// <summary>Move to another style: never a disliked one, and a liked one most of the time when he has any.</summary>
    public string NextAmbient(DateTime? nowUtc = null, Random? rng = null)
    {
        rng ??= Random.Shared;
        var pool = AmbientStyles.All.Where(s => !AmbientDisliked.Contains(s) && s != AmbientStyle).ToList();
        if (pool.Count == 0) pool = AmbientStyles.All.Where(s => !AmbientDisliked.Contains(s)).ToList();
        if (pool.Count == 0) pool = [.. AmbientStyles.All];   // he disliked everything — still show something
        var liked = pool.Where(AmbientLiked.Contains).ToList();
        var pick = liked.Count > 0 && rng.NextDouble() < 0.7 ? liked[rng.Next(liked.Count)] : pool[rng.Next(pool.Count)];
        SetAmbientStyle(pick, nowUtc);
        return pick;
    }

    // ---- presence (the wall's camera) ----
    /// <summary>Someone in front of the camera; null when the camera isn't watching.</summary>
    public bool? Present { get; private set; }
    private DateTime _absentSinceUtc;

    public void SetPresence(bool? present, DateTime nowUtc)
    {
        if (present == Present) return;
        if (present == true && Present == false && nowUtc - _absentSinceUtc >= WallAutoScene.AwayAfter)
            AddActivity("Welcome back");
        if (present == false) _absentSinceUtc = nowUtc;
        Present = present;
        Changed?.Invoke();
    }

    // ---- focus ----
    public FocusSession StartFocus(string task, TimeSpan length, DateTime nowUtc)
    {
        Focus = new FocusSession(task, nowUtc, length);
        Changed?.Invoke();
        return Focus;
    }

    /// <summary>End the focus block early; returns its summary (null if none was running).</summary>
    public string? StopFocus(DateTime nowUtc)
    {
        if (Focus is not { } f) return null;
        Focus = null;
        Changed?.Invoke();
        return f.Summary(nowUtc);
    }

    // ---- feed + captions + chat ----
    public void AddActivity(string text, DateTime? at = null)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        lock (_lock)
        {
            _activity.AddFirst(new WallActivity(at ?? DateTime.Now, text.Trim()));
            while (_activity.Count > 8) _activity.RemoveLast();
        }
        Changed?.Invoke();
    }

    public void SetCaption(string? heard, string? reply, DateTime nowUtc)
    {
        if (heard is not null) { Heard = heard; Reply = null; }
        if (reply is not null) Reply = reply;
        CaptionAtUtc = nowUtc;
        Changed?.Invoke();
    }

    public void AddChat(WallChat line)
    {
        lock (_lock)
        {
            _chat.AddLast(line);
            while (_chat.Count > 14) _chat.RemoveFirst();
        }
        Changed?.Invoke();
    }

    // ---- the 1s tick ----
    /// <summary>
    /// Advance one tick: expire a stale pin, pick the auto scene, run focus drift. Returns anything worth
    /// saying out loud (a drift nudge, a finished focus block).
    /// </summary>
    public IReadOnlyList<string> Tick(DateTime nowUtc, TimeSpan dt, DateTime? liveSince, TimeSpan idle, DateTime localNow,
        string? foregroundProcess, string? foregroundTitle)
    {
        var say = new List<string>();
        var changed = false;

        if (Focus is { } f)
        {
            if (f.Done(nowUtc))
            {
                say.Add(f.Summary(nowUtc));
                Focus = null;
                changed = true;
            }
            else
            {
                var (next, nudge) = f.Tick(nowUtc, dt, FocusDrift.Classify(foregroundProcess, foregroundTitle));
                // Redraw only when drift state flips, not every second of the countdown (the page counts down itself).
                changed |= next.DriftingOn != f.DriftingOn || (int)next.Drift.TotalMinutes != (int)f.Drift.TotalMinutes;
                Focus = next;
                if (nudge is not null) say.Add(nudge);
            }
        }

        lock (_lock)
        {
            if (_pinned is not null && nowUtc >= _pinnedUntilUtc) { _pinned = null; changed = true; }
            if (liveSince != LiveSince) { LiveSince = liveSince; changed = true; }
            // The keyboard going quiet isn't "away" if the camera can see you on the couch watching the wall.
            var away = Present == true ? TimeSpan.Zero : idle;
            var auto = WallAutoScene.Pick(new WallSignals(localNow, liveSince is not null, Focus is not null, Steps?.Scene, away));
            if (auto != _auto) { _auto = auto; changed |= _pinned is null; }
        }

        var scene = Scene;
        if (scene == WallScene.Ambient && _tickScene != WallScene.Ambient) _ambientSinceUtc = nowUtc;   // clock starts on entry
        _tickScene = scene;
        if (scene == WallScene.Ambient && nowUtc - _ambientSinceUtc >= AmbientRotate) { NextAmbient(nowUtc); changed = false; }

        if (changed) Changed?.Invoke();
        return say;
    }

    /// <summary>One line for the brain's per-turn context: what's on the wall, numbered, so "open the second
    /// one" and "more on 3" resolve without asking.</summary>
    public string? Describe()
    {
        var parts = new List<string> { $"scene={WallScenes.Label(Scene)}{(IsPinned ? " (pinned)" : "")}" };
        if (Card is { } c) parts.Add("showing " + c.Describe());
        if (Steps is { } s) parts.Add($"steps '{s.Title}' at {s.Index + 1}/{s.Steps.Count}");
        if (Focus is { } f) parts.Add($"focus on '{f.Task}'");
        return string.Join("; ", parts);
    }
}
