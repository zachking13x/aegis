using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Aegis.Core.Memory;
using Aegis.Core.Tools;

namespace Aegis.Core.Schedule;

/// <summary>Day/time parsing + the spoken "today" line, shared by the tool and the morning brief.</summary>
public static class ScheduleHelper
{
    private const int NoTime = 24 * 60; // sorts after any real time; shown without a clock

    /// <summary>Resolve "today" / "tomorrow" / a weekday (next occurrence, today counts) / a date → yyyy-MM-dd.</summary>
    public static string? ResolveDate(string s)
    {
        s = s.Trim().ToLowerInvariant();
        if (s is "today") return DateTime.Today.ToString("yyyy-MM-dd");
        if (s is "tomorrow") return DateTime.Today.AddDays(1).ToString("yyyy-MM-dd");

        if (Enum.TryParse<DayOfWeek>(s.TrimEnd('s'), ignoreCase: true, out var dow))
        {
            var d = DateTime.Today;
            for (var i = 0; i < 7; i++) { if (d.DayOfWeek == dow) return d.ToString("yyyy-MM-dd"); d = d.AddDays(1); }
        }
        if (DateTime.TryParse(s, out var dt)) return dt.ToString("yyyy-MM-dd");
        return null;
    }

    /// <summary>Parse "2pm" / "2:30 pm" / "14:00" / "9am" / "noon" / "midnight" → (sortMinutes, "2:30 PM").</summary>
    public static (int Minutes, string Display) ParseTime(string? s)
    {
        s = (s ?? "").Trim().ToLowerInvariant();
        if (s.Length == 0) return (NoTime, "");
        if (s is "noon") return (12 * 60, "12:00 PM");
        if (s is "midnight") return (0, "12:00 AM");

        var m = Regex.Match(s, @"(\d{1,2})(?::(\d{2}))?\s*(am|pm)?");
        if (!m.Success) return (NoTime, "");
        var hour = int.Parse(m.Groups[1].Value);
        var min = m.Groups[2].Success ? int.Parse(m.Groups[2].Value) : 0;
        var ap = m.Groups[3].Value;
        if (ap == "pm" && hour < 12) hour += 12;
        else if (ap == "am" && hour == 12) hour = 0;
        if (hour > 23 || min > 59) return (NoTime, "");
        return (hour * 60 + min, new DateTime(1, 1, 1, hour, min, 0).ToString("h:mm tt"));
    }

    private static string Item((string Time, string Description) e) =>
        e.Time.Length > 0 ? $"{e.Description} at {e.Time}" : e.Description;

    /// <summary>Format minutes-since-midnight as a friendly clock string, e.g. 1020 → "5:00 PM". 24*60+ → "".</summary>
    public static string MinutesToDisplay(int minutes)
    {
        if (minutes < 0 || minutes >= NoTime) return "";
        return new DateTime(1, 1, 1, minutes / 60, minutes % 60, 0).ToString("h:mm tt");
    }

    /// <summary>Join a start + optional end display into a friendly range, e.g. "9 AM"+"5 PM" → "9 AM–5 PM".</summary>
    public static string RangeDisplay(string startDisplay, string endDisplay) =>
        endDisplay.Length > 0 && startDisplay.Length > 0 ? $"{startDisplay}–{endDisplay}" : startDisplay;

    /// <summary>A friendly spoken line for one day's schedule (used by the tool + the morning brief). Empty
    /// string when nothing's scheduled and <paramref name="sayEmpty"/> is false.</summary>
    public static string DayLine(MemoryStore memory, string date, string leadIn, bool sayEmpty, bool excludeWork = false)
    {
        IEnumerable<(string Time, string Description)> events = memory.GetSchedule(date);
        if (excludeWork) events = events.Where(e => !LooksLikeWork(e.Description)); // morning brief skips work shifts
        var list = events.ToList();
        if (list.Count == 0) return sayEmpty ? $"{leadIn} nothing scheduled." : "";
        return $"{leadIn} {string.Join(", ", list.Select(Item))}.";
    }

    // ---- deterministic answers (shared by the local router's zero-token reads AND the tool) ----

    private static bool LooksLikeWork(string desc)
    {
        var d = desc.ToLowerInvariant();
        return d.Contains("work") || d.Contains("shift") || d.Contains("job");
    }

    private static string DayLabel(string date)
    {
        if (date == DateTime.Today.ToString("yyyy-MM-dd")) return "Today";
        if (date == DateTime.Today.AddDays(1).ToString("yyyy-MM-dd")) return "Tomorrow";
        return DateTime.Parse(date).ToString("dddd, MMM d");
    }

    /// <summary>Answer "what's on &lt;day&gt;" / "what do I work &lt;day&gt;" from the DB. <paramref name="workOnly"/>
    /// narrows to work/shift events (the "what do I work" phrasing).</summary>
    public static string AnswerDay(MemoryStore memory, string dayToken, bool workOnly)
    {
        // Live 2026-10-30: "this weekend" got read as the whole week and Tuesday's work day was listed as "this weekend".
        if (dayToken.Contains("weekend", StringComparison.OrdinalIgnoreCase)) return AnswerWeekend(memory);
        var date = ResolveDate(dayToken.Trim().Length == 0 ? "today" : dayToken);
        if (date is null) return $"Which day? I couldn't read \"{dayToken}\".";
        var all = memory.GetSchedule(date);
        var label = DayLabel(date);

        if (!workOnly)
            return all.Count == 0 ? $"{label}: nothing scheduled." : $"{label}: {string.Join(", ", all.Select(Item))}.";

        var work = all.Where(e => LooksLikeWork(e.Description)).ToList();
        if (work.Count > 0) return $"{label}: {string.Join(", ", work.Select(Item))}.";
        if (all.Count > 0) return $"No work {label.ToLowerInvariant()} — but you have {string.Join(", ", all.Select(Item))}.";
        return $"You're not down to work {label.ToLowerInvariant()} — nothing scheduled at all.";
    }

    /// <summary>Answer "what's next" — the soonest upcoming timed event from now, scanning the next week.</summary>
    public static string AnswerNext(MemoryStore memory, DateTime? now = null)
    {
        var at = now ?? DateTime.Now;
        var nowMin = at.Hour * 60 + at.Minute;
        for (var offset = 0; offset < 8; offset++)
        {
            var date = at.Date.AddDays(offset);
            foreach (var e in memory.GetScheduleEvents(date.ToString("yyyy-MM-dd")))
            {
                if (e.Minutes >= NoTime) continue;                       // untimed — can't be "next"
                if (offset == 0 && e.Minutes < nowMin) continue;         // already passed today
                var whenDay = offset == 0 ? "today" : offset == 1 ? "tomorrow" : date.ToString("dddd");
                var at2 = e.Time.Length > 0 ? $" at {e.Time}" : "";
                return $"Next up: {e.Description}{at2} {whenDay}.";
            }
        }
        return "Nothing else coming up in the next week.";
    }

    /// <summary>Answer "what's on this weekend" — Saturday + Sunday ONLY (today counts; on a Sunday, just today).</summary>
    public static string AnswerWeekend(MemoryStore memory, DateTime? today = null)
    {
        var t = (today ?? DateTime.Today).Date;
        var sat = t.DayOfWeek == DayOfWeek.Sunday ? t.AddDays(-1) : t.AddDays(((int)DayOfWeek.Saturday - (int)t.DayOfWeek + 7) % 7);
        var days = new[] { sat, sat.AddDays(1) }.Where(d => d >= t).ToList();
        var parts = days.Select(d =>
        {
            var list = memory.GetSchedule(d.ToString("yyyy-MM-dd"));
            return $"{d:dddd, MMM d}: {(list.Count == 0 ? "nothing" : string.Join(", ", list.Select(Item)))}";
        });
        return $"This weekend — {string.Join(". ", parts)}.";
    }

    private static string Stem(string w) => w.Length > 3 ? w.TrimEnd('s') : w;

    private static readonly HashSet<string> FindFiller =
        ["i", "my", "the", "a", "an", "is", "are", "at", "on", "in", "for", "of", "to", "this", "that", "next", "upcoming", "event", "thing"];

    private static string[] FindWords(string s) =>
        Regex.Replace(s.ToLowerInvariant().Replace("’", "'"), @"'s\b", "")
            .Split([' ', ',', '.', '?', '!', '\'', '-'], StringSplitOptions.RemoveEmptyEntries)
            .Where(w => !FindFiller.Contains(w)).ToArray();

    /// <summary>Answer "when is X" — finds X by description across the next ~3 months (holidays included).
    /// Every word must match ("jay's performance" finds "Jay performance in Bowling Green"). Null when nothing
    /// matches, so the router can fall through ("when is the Super Bowl" is a web question, not his calendar).</summary>
    public static string? AnswerWhen(MemoryStore memory, string what, DateTime? today = null)
    {
        // Live 2026-10-30: "when is Jay's performance" got "not scheduled for today" — reads only knew a DAY, not a thing.
        var words = FindWords(what);
        if (words.Length == 0) return null;
        var t = (today ?? DateTime.Today).Date;
        var hits = memory.GetScheduleRange(t.ToString("yyyy-MM-dd"), t.AddDays(90).ToString("yyyy-MM-dd"))
            .Where(e =>
            {
                // Whole words (a substring would let "it" match "Kitchen"); TrimEnd('s') so "rehearsals" finds "rehearsal".
                var desc = FindWords(e.Description).Select(Stem).ToHashSet();
                return words.All(w => desc.Contains(Stem(w)));
            })
            .Take(3).ToList();
        if (hits.Count == 0) return null;

        string When((string Date, string Time, string Description) e)
        {
            var d = DateTime.Parse(e.Date).Date;
            var day = d == t ? "today" : d == t.AddDays(1) ? "tomorrow" : d.ToString("dddd, MMM d");
            return e.Time.Length > 0 ? $"{day} at {e.Time}" : day;
        }
        return hits.Count == 1
            ? $"{hits[0].Description} is {When(hits[0])}."
            : string.Join("; ", hits.Select(e => $"{e.Description} — {When(e)}")) + ".";
    }

    /// <summary>Answer "what does my week look like" — the next 7 days grouped by day.</summary>
    public static string AnswerWeek(MemoryStore memory)
    {
        var from = DateTime.Today;
        var events = memory.GetScheduleRange(from.ToString("yyyy-MM-dd"), from.AddDays(6).ToString("yyyy-MM-dd"));
        if (events.Count == 0) return "Nothing on your schedule for the next 7 days.";
        var sb = new StringBuilder("Your week:");
        foreach (var g in events.GroupBy(e => e.Date))
        {
            sb.Append($"\n{DateTime.Parse(g.Key):dddd, MMM d}: ");
            sb.Append(string.Join(", ", g.Select(e => e.Time.Length > 0 ? $"{e.Description} at {e.Time}" : e.Description)));
        }
        return sb.ToString();
    }
}

/// <summary>
/// Give Marvin your week ahead, dated + timed; ask what's on today or the week. The morning brief reads
/// today's automatically. Stored locally in the memory DB.
/// </summary>
public sealed class ScheduleTool(MemoryStore memory, Action? onShow = null) : ITool
{
    public string Name => "manage_schedule";
    public string Description =>
        "Manage Zach's schedule (dated events with times). action: 'add' (needs day + time + description — " +
        "call it ONCE PER EVENT; when he lists a whole week, add each event separately; for a shift/range also " +
        "pass 'end', e.g. time '12:30pm' end '9pm'. If it reports a DUPLICATE nothing was added; if it reports " +
        "an OVERLAP nothing was added — relay the clash and, only if he says keep both, call 'add' again with " +
        "force true); 'update' (change ONE existing event — 'move gym to 7', 'make Friday's shift end at 4', " +
        "'change dentist to 2:30', 'rename band practice to rehearsal': give 'description' to find it [and 'day' " +
        "if known] plus any of new_time / new_end / new_description; moving the start keeps the duration if it " +
        "had an end); 'remove' (day + description — deletes ONE matching event; to fix a single wrong entry, NOT " +
        "clear); 'read' (day, default today — 'what's on today', 'what do I have Wednesday'); 'week' (next 7 " +
        "days); 'next' ('what's next'); 'find' (description — 'when is Jay's performance', 'when's my dentist': " +
        "searches the next 3 months by name, no day needed); 'show' (pop the visual Schedule tab); 'clear' (a whole day, or 'week'/" +
        "'all' — only when he really means the whole day). 'day' takes a weekday, 'today', 'tomorrow', or a " +
        "date; times like '2pm', '2:30pm', '14:00', 'noon'. The morning brief already reads today's schedule. " +
        "US holidays (Halloween, Thanksgiving, Christmas, Easter, July 4th, etc.) are BUILT IN — computed every " +
        "year and always shown on the calendar and in reads; never 'add' them, and they can't be removed.";

    public object InputSchema => new
    {
        type = "object",
        properties = new
        {
            action = new { type = "string", @enum = new[] { "add", "update", "remove", "read", "week", "next", "find", "show", "clear" } },
            day = new { type = "string", description = "Weekday / 'today' / 'tomorrow' / 'weekend' / a date. For clear: also 'week' or 'all'. Optional for 'update' (searches the next 2 weeks if omitted)." },
            time = new { type = "string", description = "Start time, e.g. '2pm', '14:00', 'noon' (for add)" },
            end = new { type = "string", description = "Optional END time for a shift/range, e.g. '9pm' (for add)" },
            description = new { type = "string", description = "What the event is — for 'add'; or the text to MATCH for 'update'/'remove'/'find'" },
            new_time = new { type = "string", description = "For 'update': the new START time" },
            new_end = new { type = "string", description = "For 'update': the new END time (e.g. 'make it end at 4')" },
            new_description = new { type = "string", description = "For 'update': rename the event to this" },
            force = new { type = "boolean", description = "For 'add': add even if it overlaps an existing event (use only after Zach says to keep both)" },
        },
        required = new[] { "action" },
    };

    public Task<string> ExecuteAsync(JsonElement input)
    {
        var action = (input.TryGetProperty("action", out var a) ? a.GetString() : null)?.Trim().ToLowerInvariant() ?? "";
        var dayStr = (input.TryGetProperty("day", out var d) ? d.GetString() : null)?.Trim() ?? "";
        var timeStr = (input.TryGetProperty("time", out var t) ? t.GetString() : null)?.Trim() ?? "";
        var endStr = (input.TryGetProperty("end", out var en) ? en.GetString() : null)?.Trim() ?? "";
        var desc = (input.TryGetProperty("description", out var de) ? de.GetString() : null)?.Trim() ?? "";
        var newTimeStr = (input.TryGetProperty("new_time", out var nt) ? nt.GetString() : null)?.Trim() ?? "";
        var newEndStr = (input.TryGetProperty("new_end", out var ne) ? ne.GetString() : null)?.Trim() ?? "";
        var newDesc = (input.TryGetProperty("new_description", out var nd) ? nd.GetString() : null)?.Trim() ?? "";
        var force = input.TryGetProperty("force", out var f) && f.ValueKind == JsonValueKind.True;

        const int NoTime = 24 * 60;

        switch (action)
        {
            case "add":
            {
                if (desc.Length == 0) return Task.FromResult("What's the event?");
                var date = ScheduleHelper.ResolveDate(dayStr);
                if (date is null) return Task.FromResult($"Which day? I couldn't read \"{dayStr}\".");
                var (minutes, display) = ScheduleHelper.ParseTime(timeStr);
                int? endMinutes = null;
                if (endStr.Length > 0) // a shift/range → "12:30 PM–9:00 PM"
                {
                    var (endMin, endDisplay) = ScheduleHelper.ParseTime(endStr);
                    if (endMin < NoTime) endMinutes = endMin;
                    display = ScheduleHelper.RangeDisplay(display, endDisplay);
                }
                var when = DateTime.Parse(date).ToString("dddd, MMM d");

                // Item 4: don't duplicate an identical event; warn on a time clash (unless told to keep both).
                if (memory.FindDuplicateSchedule(date, minutes, desc) is not null)
                    return Task.FromResult(display.Length > 0
                        ? $"That's already on your schedule — {desc} at {display} on {when}. Nothing added."
                        : $"That's already on your schedule — {desc} on {when}. Nothing added.");

                if (!force)
                {
                    var clashes = memory.FindScheduleOverlaps(date, minutes, endMinutes);
                    if (clashes.Count > 0)
                    {
                        var with = string.Join(", ", clashes.Select(c => c.Time.Length > 0 ? $"{c.Description} ({c.Time})" : c.Description));
                        return Task.FromResult(
                            $"Heads up — {desc}{(display.Length > 0 ? $" at {display}" : "")} on {when} overlaps {with}. " +
                            "Want me to keep both?");
                    }
                }

                memory.AddScheduleEvent(date, minutes, display, desc, endMinutes);
                return Task.FromResult(display.Length > 0
                    ? $"Added: {desc} at {display} on {when}."
                    : $"Added: {desc} on {when}.");
            }

            case "update":
            {
                if (desc.Length == 0) return Task.FromResult("Which event should I change? Give me part of its name.");
                if (newTimeStr.Length == 0 && newEndStr.Length == 0 && newDesc.Length == 0)
                    return Task.FromResult("What should I change about it — the time, the end time, or the name?");

                // Find the event: a named day, else the next two weeks.
                List<MemoryStore.ScheduleEvent> matches;
                if (dayStr.Length > 0)
                {
                    var date = ScheduleHelper.ResolveDate(dayStr);
                    if (date is null) return Task.FromResult($"Which day? I couldn't read \"{dayStr}\".");
                    matches = memory.FindScheduleEvents(date, date, desc).ToList();
                }
                else
                {
                    var from = DateTime.Today.ToString("yyyy-MM-dd");
                    var to = DateTime.Today.AddDays(14).ToString("yyyy-MM-dd");
                    matches = memory.FindScheduleEvents(from, to, desc).ToList();
                }

                if (matches.Count == 0)
                    return Task.FromResult($"I couldn't find \"{desc}\"{(dayStr.Length > 0 ? $" on {dayStr}" : " in the next couple weeks")} — nothing changed.");
                if (matches.Count > 1)
                {
                    var opts = string.Join("; ", matches.Select(m => $"{m.Description} on {DateTime.Parse(m.Date):ddd MMM d}{(m.Time.Length > 0 ? $" at {m.Time}" : "")}"));
                    return Task.FromResult($"I found more than one \"{desc}\": {opts}. Which day did you mean?");
                }

                var e = matches[0];
                int? newStart = null, newEnd = e.EndMinutes;
                string startDisplay = e.Time, endDisplay = "";

                // Existing display may be a range "9 AM–5 PM"; split so we can rebuild it.
                var dash = e.Time.IndexOf('–');
                if (dash >= 0) { startDisplay = e.Time[..dash]; endDisplay = e.Time[(dash + 1)..]; }

                if (newTimeStr.Length > 0)
                {
                    var (sm, sd) = ScheduleHelper.ParseTime(newTimeStr);
                    if (sm >= NoTime) return Task.FromResult($"I couldn't read the new time \"{newTimeStr}\".");
                    // Keep the duration if it had an end time (moving 6→7 shifts a 6–8 block to 7–9).
                    if (e.EndMinutes is { } oldEnd) { newEnd = oldEnd + (sm - e.Minutes); endDisplay = ScheduleHelper.MinutesToDisplay(newEnd.Value); }
                    newStart = sm; startDisplay = sd;
                }
                if (newEndStr.Length > 0)
                {
                    var (em, ed) = ScheduleHelper.ParseTime(newEndStr);
                    if (em >= NoTime) return Task.FromResult($"I couldn't read the new end time \"{newEndStr}\".");
                    newEnd = em; endDisplay = ed;
                }

                var display = ScheduleHelper.RangeDisplay(startDisplay, endDisplay);
                memory.UpdateScheduleEvent(e.Id, newStart, newEnd, display.Length > 0 ? display : null,
                    newDesc.Length > 0 ? newDesc : null);

                var name = newDesc.Length > 0 ? newDesc : e.Description;
                var on = DateTime.Parse(e.Date).ToString("dddd, MMM d");
                return Task.FromResult(display.Length > 0
                    ? $"Updated: {name} is now {display} on {on}."
                    : $"Updated: {name} on {on}.");
            }

            case "next":
                return Task.FromResult(ScheduleHelper.AnswerNext(memory));

            case "find":
                if (desc.Length == 0) return Task.FromResult("What should I look for on your schedule?");
                return Task.FromResult(ScheduleHelper.AnswerWhen(memory, desc)
                    ?? $"I don't see \"{desc}\" on your schedule in the next 3 months.");

            case "remove":
            {
                var date = ScheduleHelper.ResolveDate(dayStr);
                if (date is null) return Task.FromResult($"Which day? I couldn't read \"{dayStr}\".");
                if (desc.Length == 0) return Task.FromResult("Which event should I remove? Give me part of its name.");
                var removed = memory.RemoveScheduleEvent(date, desc);
                var when = DateTime.Parse(date).ToString("dddd, MMM d");
                return Task.FromResult(removed.Count == 0
                    ? $"I didn't find \"{desc}\" on {when} — nothing removed."
                    : $"Removed {string.Join(", ", removed.Select(x => $"\"{x}\""))} from {when}.");
            }

            case "read":
                return Task.FromResult(ScheduleHelper.AnswerDay(memory, dayStr, workOnly: false));

            case "show":
            {
                onShow?.Invoke(); // pops the visual Schedule tab on the cockpit
                var events = memory.GetScheduleRange(DateTime.Today.ToString("yyyy-MM-dd"), DateTime.Today.AddDays(6).ToString("yyyy-MM-dd"));
                return Task.FromResult(onShow is null
                    ? "I can only show the schedule on the PC screen, not from here."
                    : events.Count == 0 ? "Here's your schedule — it's empty right now." : "Here's your week on screen.");
            }

            case "week":
                return Task.FromResult(ScheduleHelper.AnswerWeek(memory));

            case "clear":
            {
                var today = DateTime.Today;
                if (dayStr is "all")
                    return Task.FromResult($"Cleared {memory.ClearScheduleRange("0000-01-01", "9999-12-31")} event(s) from your schedule.");
                if (dayStr is "week" or "")
                    return Task.FromResult($"Cleared this week — {memory.ClearScheduleRange(today.ToString("yyyy-MM-dd"), today.AddDays(6).ToString("yyyy-MM-dd"))} event(s).");
                var date = ScheduleHelper.ResolveDate(dayStr);
                if (date is null) return Task.FromResult($"Which day? I couldn't read \"{dayStr}\".");
                var n = memory.ClearSchedule(date);
                return Task.FromResult($"Cleared {n} event(s) on {DateTime.Parse(date):dddd, MMM d}.");
            }

            default:
                return Task.FromResult("I can add events, read a day, read your week, or clear a day.");
        }
    }
}
