using System.Text.Json;
using System.Text.RegularExpressions;
using Aegis.Core.Tools;

namespace Aegis.Core.Reminders;

/// <summary>
/// The real reminder capability the brain was previously faking. Persists to ReminderStore and
/// fires when due (via the app's ReminderService). Without this tool, Marvin has NO way to keep a
/// promise across turns — the personality forbids claiming otherwise.
/// </summary>
public sealed class SetReminderTool(ReminderStore store) : ITool
{
    public string Name => "set_reminder";
    public string Description =>
        "Set a reminder Marvin will announce later. Provide 'text' (what to remind about) and 'when' " +
        "as a natural phrase: 'in 20 minutes', 'in 2 hours', 'in 3 days', 'at 3pm', 'at 15:30', " +
        "'tomorrow at 9am'. It persists across restarts and fires when due. Use this whenever Zach asks " +
        "to be reminded — never just promise it. When it fires it surfaces on the cockpit, speaks (if free), " +
        "AND pushes a notification to his phone — so a reminder DOES reach the phone. HONEST LIMIT: all of that " +
        "only happens while the PC is on and online; it canNOT wake a sleeping/off PC, so don't let Zach rely " +
        "on it for a critical alarm the way a phone's own alarm would. (For a pure 'push my phone at <time>' " +
        "with no spoken reminder, notify_phone with a 'when' also works.)";
    public object InputSchema => new
    {
        type = "object",
        properties = new
        {
            text = new { type = "string", description = "What to remind Zach about" },
            when = new { type = "string", description = "When to fire, e.g. 'in 20 minutes', 'at 3pm', 'tomorrow at 9am'" },
        },
        required = new[] { "text", "when" },
    };

    public Task<string> ExecuteAsync(JsonElement input)
    {
        var text = (input.TryGetProperty("text", out var t) ? t.GetString() : null)?.Trim() ?? "";
        var when = (input.TryGetProperty("when", out var w) ? w.GetString() : null)?.Trim() ?? "";
        if (text.Length == 0) return Task.FromResult("What should I remind you about?");

        var due = ParseWhen(when, DateTime.Now);
        if (due is null)
            return Task.FromResult($"I couldn't read \"{when}\" as a time. Try 'in 20 minutes', 'at 3pm', or 'tomorrow at 9am'.");
        if (due.Value <= DateTime.Now)
            return Task.FromResult("That time's already passed — give me a future time.");

        store.Add(text, due.Value.ToUniversalTime());
        // Honest tier (TASK-LIFE3): for anything not imminent, remind Zach this fires only while the PC's on
        // — so he never mistakes it for a guaranteed phone alarm. Skip the caveat for "in a few minutes".
        var farOff = due.Value.Date != DateTime.Today || (due.Value - DateTime.Now) > TimeSpan.FromHours(6);
        var caveat = farOff ? " (I'll nudge you when it's due — as long as the PC's on.)" : "";
        return Task.FromResult($"Reminder set for {FormatWhen(due.Value)}: {text}.{caveat}");
    }

    /// <summary>Human "today/tomorrow/Wed Jun 18 at 3:00 PM". Public — reused by timers + the App's fire path.</summary>
    public static string FormatWhen(DateTime local)
    {
        var day = local.Date == DateTime.Today ? "today"
            : local.Date == DateTime.Today.AddDays(1) ? "tomorrow"
            : local.ToString("ddd MMM d");
        return $"{day} at {local:h:mm tt}";
    }

    /// <summary>Parse a natural "when" into a local time. Returns null if unrecognized. Pure + testable.</summary>
    internal static DateTime? ParseWhen(string when, DateTime now)
    {
        if (string.IsNullOrWhiteSpace(when)) return null;
        var s = when.Trim().ToLowerInvariant();

        // "in N <unit>"
        var rel = Regex.Match(s, @"^in\s+(\d+)\s*(sec(?:ond)?|min(?:ute)?|hour|hr|day|week)s?\b");
        if (rel.Success)
        {
            var n = int.Parse(rel.Groups[1].Value);
            return rel.Groups[2].Value switch
            {
                "sec" or "second" => now.AddSeconds(n),
                "min" or "minute" => now.AddMinutes(n),
                "hour" or "hr" => now.AddHours(n),
                "day" => now.AddDays(n),
                "week" => now.AddDays(7 * n),
                _ => null,
            };
        }

        var tomorrow = s.StartsWith("tomorrow");
        var baseDate = tomorrow ? now.Date.AddDays(1) : now.Date;

        // time-of-day: "3pm", "3:30 pm", "15:00", "at 9"
        var tm = Regex.Match(s, @"\b(\d{1,2})(?::(\d{2}))?\s*(am|pm)?\b");
        if (tm.Success && Regex.IsMatch(s, @"\d"))
        {
            var hour = int.Parse(tm.Groups[1].Value);
            var min = tm.Groups[2].Success ? int.Parse(tm.Groups[2].Value) : 0;
            var ampm = tm.Groups[3].Value;
            if (ampm == "pm" && hour < 12) hour += 12;
            else if (ampm == "am" && hour == 12) hour = 0;
            if (hour > 23 || min > 59) return null;

            var dt = baseDate.AddHours(hour).AddMinutes(min);
            if (!tomorrow && dt <= now) dt = dt.AddDays(1); // a bare past time means the next occurrence
            return dt;
        }

        if (tomorrow) return baseDate.AddHours(9); // "tomorrow" with no time → 9am
        return null;
    }
}

/// <summary>Cancel a pending reminder by its text, or all of them.</summary>
public sealed class CancelReminderTool(ReminderStore store) : ITool
{
    public string Name => "cancel_reminder";
    public string Description =>
        "Cancel a pending reminder. Pass 'which' to match by text ('cancel my rent reminder' → which='rent'), " +
        "or leave it empty / 'all' to cancel every reminder. Use when Zach wants to drop a reminder he set.";
    public object InputSchema => new
    {
        type = "object",
        properties = new { which = new { type = "string", description = "Text to match; empty or 'all' = every reminder" } },
    };

    public Task<string> ExecuteAsync(JsonElement input)
    {
        var which = (input.TryGetProperty("which", out var w) ? w.GetString() : null)?.Trim() ?? "";
        if (which.Equals("all", StringComparison.OrdinalIgnoreCase)) which = "";
        var cancelled = store.CancelMatching(which);
        if (cancelled.Count == 0)
            return Task.FromResult(which.Length == 0 ? "You have no reminders to cancel." : $"I didn't find a reminder matching \"{which}\".");
        return Task.FromResult($"Cancelled {cancelled.Count} reminder{(cancelled.Count == 1 ? "" : "s")}: {string.Join("; ", cancelled)}.");
    }
}

/// <summary>Read-only: pending reminders AND recently-due ones (so "what were you supposed to remind me?"
/// can be answered even after a reminder fired).</summary>
public sealed class ListRemindersTool(ReminderStore store) : ITool
{
    public string Name => "list_reminders";
    public string Description =>
        "List Zach's reminders — both upcoming (pending) AND ones that recently came due (already fired or " +
        "cleared, last ~36h). ALWAYS call this when he asks what reminders he has, OR 'what were you supposed " +
        "to remind me about' — report what you find; NEVER ask him to re-tell you what he wanted remembered.";
    public object InputSchema => new { type = "object", properties = new { } };

    public Task<string> ExecuteAsync(JsonElement input)
    {
        var pending = store.Pending();
        var recent = store.RecentlyDue(DateTime.UtcNow.AddHours(-36));
        var sb = new System.Text.StringBuilder();

        if (pending.Count > 0)
        {
            sb.AppendLine($"{pending.Count} coming up:");
            foreach (var r in pending) sb.AppendLine($"• {SetReminderTool.FormatWhen(r.DueUtc.ToLocalTime())} — {r.Text}");
        }
        if (recent.Count > 0)
        {
            if (sb.Length > 0) sb.AppendLine();
            sb.AppendLine("Recently due (already fired or cleared):");
            foreach (var r in recent) sb.AppendLine($"• {SetReminderTool.FormatWhen(r.DueUtc.ToLocalTime())} — {r.Text}");
        }

        return Task.FromResult(sb.Length == 0 ? "No reminders set, and nothing's come due recently." : sb.ToString().TrimEnd());
    }
}
