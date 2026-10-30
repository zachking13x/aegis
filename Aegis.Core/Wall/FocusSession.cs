namespace Aegis.Core.Wall;

/// <summary>
/// A focus block: one task, a countdown, and an honest tally of time spent drifting. The drift tally is the
/// point — a timer alone is a kitchen gadget; "you've been on Reddit 6 minutes of this 25" is a coach.
/// </summary>
public sealed record FocusSession(string Task, DateTime StartUtc, TimeSpan Length, TimeSpan Drift = default,
    string? DriftingOn = null, DateTime? DriftSinceUtc = null, bool Nudged = false)
{
    public DateTime EndUtc => StartUtc + Length;
    public TimeSpan Remaining(DateTime nowUtc) => EndUtc - nowUtc is var r && r > TimeSpan.Zero ? r : TimeSpan.Zero;
    public bool Done(DateTime nowUtc) => nowUtc >= EndUtc;

    /// <summary>Continuous drift long enough to say something once (per drift episode).</summary>
    public static readonly TimeSpan NudgeAfter = TimeSpan.FromMinutes(3);

    /// <summary>Advance by one tick. <paramref name="distraction"/> is what the foreground is, if it's a
    /// distraction. Returns the new session and a nudge to speak, if one is due.</summary>
    public (FocusSession Session, string? Nudge) Tick(DateTime nowUtc, TimeSpan dt, string? distraction)
    {
        if (distraction is null)
            return (this with { DriftingOn = null, DriftSinceUtc = null, Nudged = false }, null);

        var since = DriftingOn == distraction && DriftSinceUtc is { } s ? s : nowUtc;
        var next = this with { Drift = Drift + dt, DriftingOn = distraction, DriftSinceUtc = since };
        if (!Nudged && nowUtc - since >= NudgeAfter)
            return (next with { Nudged = true }, $"You've been on {distraction} for {(int)(nowUtc - since).TotalMinutes} minutes — back to {Task}?");
        return (next, null);
    }

    public string Summary(DateTime nowUtc)
    {
        var worked = (nowUtc < EndUtc ? nowUtc : EndUtc) - StartUtc;
        var drift = (int)Math.Round(Drift.TotalMinutes);
        return $"Focus block done — {(int)Math.Round(worked.TotalMinutes)} minutes on {Task}" +
               (drift > 0 ? $", {drift} of them drifting." : ", zero drift. Nice.");
    }
}

/// <summary>Is the foreground a distraction? Process names catch games/launchers; browser titles catch sites.</summary>
public static class FocusDrift
{
    private static readonly (string Needle, string Label)[] Sites =
    [
        ("youtube", "YouTube"), ("reddit", "Reddit"), ("twitter", "Twitter"), (" / x", "X"), ("tiktok", "TikTok"),
        ("instagram", "Instagram"), ("facebook", "Facebook"), ("twitch", "Twitch"), ("netflix", "Netflix"),
        ("hulu", "Hulu"), ("disney+", "Disney+"), ("prime video", "Prime Video"), ("9gag", "9GAG"),
    ];
    private static readonly Dictionary<string, string> Apps = new(StringComparer.OrdinalIgnoreCase)
    {
        ["steam"] = "Steam", ["steamwebhelper"] = "Steam", ["epicgameslauncher"] = "the Epic launcher",
        ["fortniteclient-win64-shipping"] = "Fortnite", ["valorant"] = "Valorant", ["valorant-win64-shipping"] = "Valorant",
        ["robloxplayerbeta"] = "Roblox", ["minecraft"] = "Minecraft", ["javaw"] = "Minecraft",
        ["leagueclient"] = "League", ["league of legends"] = "League", ["cs2"] = "Counter-Strike",
        ["rocketleague"] = "Rocket League", ["spotify"] = "Spotify",
    };
    private static readonly HashSet<string> Browsers = new(StringComparer.OrdinalIgnoreCase)
        { "msedge", "chrome", "firefox", "brave", "opera", "vivaldi", "arc" };

    public static string? Classify(string? process, string? title)
    {
        if (string.IsNullOrEmpty(process)) return null;
        if (Apps.TryGetValue(process, out var app)) return app;
        if (!Browsers.Contains(process) || string.IsNullOrEmpty(title)) return null;
        var t = title.ToLowerInvariant();
        foreach (var (needle, label) in Sites)
            if (t.Contains(needle)) return label;
        return null;
    }
}
