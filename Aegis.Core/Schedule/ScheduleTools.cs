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

    /// <summary>A friendly spoken line for one day's schedule (used by the tool + the morning brief). Empty
    /// string when nothing's scheduled and <paramref name="sayEmpty"/> is false.</summary>
    public static string DayLine(MemoryStore memory, string date, string leadIn, bool sayEmpty)
    {
        var events = memory.GetSchedule(date);
        if (events.Count == 0) return sayEmpty ? $"{leadIn} nothing scheduled." : "";
        return $"{leadIn} {string.Join(", ", events.Select(Item))}.";
    }
}

/// <summary>
/// Give AEGIS your week ahead, dated + timed; ask what's on today or the week. The morning brief reads
/// today's automatically. Stored locally in the memory DB.
/// </summary>
public sealed class ScheduleTool(MemoryStore memory, Action? onShow = null) : ITool
{
    public string Name => "manage_schedule";
    public string Description =>
        "Manage Zach's schedule (dated events with times). action: 'add' (needs day + time + description — " +
        "call it ONCE PER EVENT; when he lists a whole week, add each event separately; for a shift/range also " +
        "pass 'end', e.g. time '12:30pm' end '9pm'); 'remove' (day + description — deletes ONE matching event; " +
        "USE THIS to fix a single wrong entry, NOT clear); 'read' (day, default today — answers 'what's on " +
        "today', 'what do I have Wednesday', 'what time do I work Friday'); 'week' (next 7 days); 'show' (pop " +
        "the visual Schedule tab — 'show me my schedule'); 'clear' (a whole day, or 'week'/'all' — only when he " +
        "really means the whole day). 'day' takes a weekday, 'today', 'tomorrow', or a date; times like '2pm', " +
        "'2:30pm', '14:00', 'noon'. The morning brief already reads today's schedule; don't re-read unprompted.";

    public object InputSchema => new
    {
        type = "object",
        properties = new
        {
            action = new { type = "string", @enum = new[] { "add", "remove", "read", "week", "show", "clear" } },
            day = new { type = "string", description = "Weekday / 'today' / 'tomorrow' / a date. For clear: also 'week' or 'all'." },
            time = new { type = "string", description = "Start time, e.g. '2pm', '14:00', 'noon' (for add)" },
            end = new { type = "string", description = "Optional END time for a shift/range, e.g. '9pm' (for add)" },
            description = new { type = "string", description = "What the event is — for 'add', or the text to match for 'remove'" },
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

        switch (action)
        {
            case "add":
            {
                if (desc.Length == 0) return Task.FromResult("What's the event?");
                var date = ScheduleHelper.ResolveDate(dayStr);
                if (date is null) return Task.FromResult($"Which day? I couldn't read \"{dayStr}\".");
                var (minutes, display) = ScheduleHelper.ParseTime(timeStr);
                if (endStr.Length > 0) // a shift/range → "12:30 PM–9:00 PM"
                {
                    var (_, endDisplay) = ScheduleHelper.ParseTime(endStr);
                    if (endDisplay.Length > 0 && display.Length > 0) display = $"{display}–{endDisplay}";
                }
                memory.AddScheduleEvent(date, minutes, display, desc);
                var when = DateTime.Parse(date).ToString("dddd, MMM d");
                return Task.FromResult(display.Length > 0
                    ? $"Added: {desc} at {display} on {when}."
                    : $"Added: {desc} on {when}.");
            }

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
            {
                var date = ScheduleHelper.ResolveDate(dayStr.Length == 0 ? "today" : dayStr);
                if (date is null) return Task.FromResult($"Which day? I couldn't read \"{dayStr}\".");
                var label = date == DateTime.Today.ToString("yyyy-MM-dd") ? "Today:"
                    : $"{DateTime.Parse(date):dddd, MMM d}:";
                return Task.FromResult(ScheduleHelper.DayLine(memory, date, label, sayEmpty: true));
            }

            case "show":
            {
                onShow?.Invoke(); // pops the visual Schedule tab on the cockpit
                var events = memory.GetScheduleRange(DateTime.Today.ToString("yyyy-MM-dd"), DateTime.Today.AddDays(6).ToString("yyyy-MM-dd"));
                return Task.FromResult(onShow is null
                    ? "I can only show the schedule on the PC screen, not from here."
                    : events.Count == 0 ? "Here's your schedule — it's empty right now." : "Here's your week on screen.");
            }

            case "week":
            {
                var from = DateTime.Today;
                var events = memory.GetScheduleRange(from.ToString("yyyy-MM-dd"), from.AddDays(6).ToString("yyyy-MM-dd"));
                if (events.Count == 0) return Task.FromResult("Nothing on your schedule for the next 7 days.");
                var sb = new StringBuilder("Your week:");
                foreach (var g in events.GroupBy(e => e.Date))
                {
                    sb.Append($"\n{DateTime.Parse(g.Key):dddd, MMM d}: ");
                    sb.Append(string.Join(", ", g.Select(e => e.Time.Length > 0 ? $"{e.Description} at {e.Time}" : e.Description)));
                }
                return Task.FromResult(sb.ToString());
            }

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
