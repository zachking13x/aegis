using System.Globalization;
using System.Windows.Threading;
using Aegis.Core;
using Aegis.Core.Memory;
using Aegis.Core.Reminders;

namespace Aegis.App;

/// <summary>
/// Proactive daily rhythm — Marvin reaches out on its own (all local, PC-must-be-on):
///  • a MORNING BRIEF (weather now + today's high, today's schedule, reminders due) pushed to the phone,
///    and spoken at the desk if you're free;
///  • HEADS-UP ALERTS a set lead time before each timed schedule event;
///  • an EVENING RECAP (tomorrow's schedule + an early-start warning).
/// Times fire "at or after" so a brief still lands when the PC wakes late. Guards persist so a midday
/// restart doesn't repeat the morning brief.
/// </summary>
public sealed class DayRhythm : IDisposable
{
    private readonly Settings _settings;
    private readonly MemoryStore _memory;
    private readonly ReminderStore _reminders;
    private readonly Action<string, string?> _push;    // (message, title) → phone
    private readonly Action<string, string> _balloon;  // (title, message) → tray
    private readonly Func<string, Task> _speak;        // speak text (best-effort)
    private readonly Func<bool> _freeToSpeak;
    private readonly Action _saveSettings;

    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(30) };
    private readonly HashSet<string> _alerted = new();
    private DateTime _alertDay = DateTime.MinValue;

    public DayRhythm(Settings settings, MemoryStore memory, ReminderStore reminders,
        Action<string, string?> push, Action<string, string> balloon, Func<string, Task> speak,
        Func<bool> freeToSpeak, Action saveSettings)
    {
        _settings = settings; _memory = memory; _reminders = reminders;
        _push = push; _balloon = balloon; _speak = speak; _freeToSpeak = freeToSpeak; _saveSettings = saveSettings;
    }

    public void Start() { _timer.Tick += async (_, _) => await Tick(); _timer.Start(); }

    private async Task Tick()
    {
        if (!_settings.DayRhythmEnabled) return;
        var now = DateTime.Now;
        if (_alertDay.Date != now.Date) { _alerted.Clear(); _alertDay = now; }

        try
        {
            if (_settings.LastMorningBrief.Date != now.Date && PastTime(now, _settings.MorningBriefTime, "07:00"))
            {
                _settings.LastMorningBrief = now; _saveSettings();
                await MorningBriefAsync(now);
            }

            if (_settings.LastEveningRecap.Date != now.Date && PastTime(now, _settings.EveningRecapTime, "20:00"))
            {
                _settings.LastEveningRecap = now; _saveSettings();
                EveningRecap(now);
            }

            EventAlerts(now);
        }
        catch { /* a rhythm hiccup must never crash the tray app */ }
    }

    // ---- morning brief ----

    private async Task MorningBriefAsync(DateTime now)
    {
        var parts = new List<string> { Greeting(now) };

        var weather = await WeatherLineAsync();
        if (weather.Length > 0) parts.Add(weather);

        var today = now.ToString("yyyy-MM-dd");
        var sched = ScheduleLine(_memory.GetSchedule(today));
        parts.Add(sched.Length > 0 ? $"Today: {sched}." : "Nothing on your schedule today.");

        var due = RemindersDue(now);
        if (due.Length > 0) parts.Add($"Reminders: {due}.");

        var text = string.Join(" ", parts);
        _push(text, "Marvin — good morning");
        _balloon("Marvin — good morning", text);
        if (_freeToSpeak()) { try { await _speak(text); } catch { } }
    }

    // ---- evening recap ----

    private void EveningRecap(DateTime now)
    {
        var tomorrow = now.Date.AddDays(1);
        var events = _memory.GetScheduleTimed(tomorrow.ToString("yyyy-MM-dd"));
        var body = events.Count == 0
            ? "Nothing on the calendar tomorrow — rest up."
            : $"Tomorrow: {ScheduleLine(events.Select(e => (e.Time, e.Description)).ToList())}.";

        // Early-start warning: first timed event before 8am.
        var firstTimed = events.Where(e => e.Minutes < 24 * 60).OrderBy(e => e.Minutes).FirstOrDefault();
        if (firstTimed.Time is { Length: > 0 } && firstTimed.Minutes < 8 * 60)
            body += $" Heads up — early start, {firstTimed.Description} at {firstTimed.Time}.";

        var text = $"Winding down. {body}";
        _push(text, "Marvin — evening recap");
        _balloon("Marvin — evening recap", text);
    }

    // ---- upcoming-event heads-ups ----

    private void EventAlerts(DateTime now)
    {
        var lead = Math.Max(1, _settings.EventAlertLeadMinutes);
        var nowMin = now.Hour * 60 + now.Minute;
        var today = now.ToString("yyyy-MM-dd");

        foreach (var (minutes, time, desc) in _memory.GetScheduleTimed(today))
        {
            if (minutes >= 24 * 60) continue;                 // untimed — nothing to count down to
            var delta = minutes - nowMin;
            if (delta < 0 || delta > lead) continue;          // not inside the lead window

            var key = $"{today}|{minutes}|{desc}";
            if (!_alerted.Add(key)) continue;                 // already alerted this event

            var mins = Math.Max(1, delta);
            var when = mins <= 1 ? "now" : $"in {mins} minutes";
            var text = $"Heads up: {desc}{(time.Length > 0 ? $" at {time}" : "")} — {when}.";
            _push(text, "Marvin — coming up");
            _balloon("Marvin — coming up", text);
        }
    }

    // ---- helpers ----

    private static string Greeting(DateTime now)
    {
        var h = now.Hour;
        return (h < 12 ? "Good morning." : h < 17 ? "Good afternoon." : "Good evening.");
    }

    private static async Task<string> WeatherLineAsync()
    {
        try
        {
            var w = await new WeatherService().GetAsync();
            if (w is { } x)
            {
                var cur = (int)Math.Round(x.TempC * 9 / 5 + 32);
                var hi = x.HighC is { } h ? $", high of {(int)Math.Round(h * 9 / 5 + 32)}" : "";
                var city = string.IsNullOrWhiteSpace(x.City) ? "" : $" in {x.City}";
                return $"It's {cur} and {x.Description.ToLowerInvariant()}{hi}{city}.";
            }
        }
        catch { }
        return "";
    }

    private static string ScheduleLine(IReadOnlyList<(string Time, string Description)> events) =>
        string.Join(", ", events.Select(e => e.Time.Length > 0 ? $"{e.Description} at {e.Time}" : e.Description));

    private string RemindersDue(DateTime now) =>
        string.Join("; ", _reminders.Pending()
            .Where(r => r.DueUtc.ToLocalTime().Date <= now.Date)
            .Select(r => r.Text));

    // Parse "HH:mm" → today's time; true once now is at or past it. Falls back to a default on bad input.
    private static bool PastTime(DateTime now, string hhmm, string fallback)
    {
        if (!TimeSpan.TryParseExact(hhmm, "hh\\:mm", CultureInfo.InvariantCulture, out var t)
            && !TimeSpan.TryParseExact(fallback, "hh\\:mm", CultureInfo.InvariantCulture, out t))
            return false;
        return now.TimeOfDay >= t;
    }

    public void Dispose() => _timer.Stop();
}
