namespace Aegis.Core.Proactive;

/// <summary>
/// Anticipation from Marvin's OWN data (not FocusLens): which app does Zach usually open around THIS time of
/// day? Mines the launch history (from action_log) for an app whose launches cluster in the current hour
/// across several distinct days, so at that time Marvin can offer it — "you usually open X around now, want it?"
///
/// Deliberately conservative and fact-based, to match the codebase's offer-only proactive posture:
/// - Support is counted as DISTINCT DAYS an app was launched within ±<see cref="_hourWindow"/> of now, so a
///   one-off burst on a single day never qualifies — it must be a real habit (≥ <see cref="_minDays"/> days).
/// - Apps already launched today are excluded (no point offering what he already opened).
/// - Pure and deterministic (takes the history + "now" + today's launches), so it's fully unit-testable; the
///   watcher supplies real data and the opt-in/DND/cooldown gating.
/// </summary>
public sealed class TimePatternAnticipator(int hourWindow = 1, int minDays = 3)
{
    private readonly int _hourWindow = Math.Clamp(hourWindow, 0, 6);
    private readonly int _minDays = Math.Max(2, minDays);

    public sealed record Launch(string App, DateTime WhenLocal);

    /// <summary>
    /// The app worth offering at <paramref name="nowLocal"/>, or null. An app qualifies when it was launched
    /// within ±hourWindow of now's hour on at least minDays distinct days, and hasn't been launched today.
    /// Ties break toward the strongest habit (most days, then most in-window launches).
    /// </summary>
    public string? Predict(IReadOnlyList<Launch> history, DateTime nowLocal, ISet<string> alreadyToday)
    {
        var best = history
            .Where(l => !alreadyToday.Contains(l.App) && InWindow(l.WhenLocal.Hour, nowLocal.Hour))
            .GroupBy(l => l.App)
            .Select(g => new
            {
                App = g.Key,
                Days = g.Select(l => l.WhenLocal.Date).Distinct().Count(),
                Hits = g.Count(),
            })
            .Where(x => x.Days >= _minDays)
            .OrderByDescending(x => x.Days).ThenByDescending(x => x.Hits)
            .FirstOrDefault();
        return best?.App;
    }

    // Circular distance between two hours (0..23) so a window around 23:00 also covers 0:00.
    private bool InWindow(int hour, int nowHour)
    {
        var d = Math.Abs(hour - nowHour);
        return Math.Min(d, 24 - d) <= _hourWindow;
    }
}
