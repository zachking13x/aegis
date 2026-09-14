using System.Text;
using System.Text.Json;
using Aegis.Core.Reminders;
using Aegis.Core.Tools;

namespace Aegis.Core.Timers;

/// <summary>
/// TASK-LIFE4: the most-used voice-assistant feature — countdown timers ("10-minute timer") and clock
/// alarms ("alarm for 3pm"). Persists to TimerStore; the app's TimerService fires them (spoken + a
/// cockpit card) when due. Honest scope: fires while the PC is on — the rock-solid kitchen-timer case.
/// </summary>
public sealed class SetTimerTool(TimerStore store) : ITool
{
    public string Name => "set_timer";
    public string Description =>
        "Set a countdown timer or a clock alarm. For a countdown ('set a 10 minute timer', '90 second timer', " +
        "'timer for 1 hour 30 minutes') pass hours/minutes/seconds. For a clock alarm ('alarm for 3pm', 'wake me " +
        "at 7:30am') pass 'at' as the time. 'label' is optional ('pasta', 'wake up'). It counts down and alerts " +
        "when done — works while the PC is on.";

    public object InputSchema => new
    {
        type = "object",
        properties = new
        {
            hours = new { type = "integer", description = "Countdown hours" },
            minutes = new { type = "integer", description = "Countdown minutes" },
            seconds = new { type = "integer", description = "Countdown seconds" },
            at = new { type = "string", description = "Clock time for an alarm, e.g. '3pm', '7:30am', '15:00'. Use INSTEAD of hours/minutes/seconds." },
            label = new { type = "string", description = "Optional name, e.g. 'pasta', 'wake up'" },
        },
    };

    public Task<string> ExecuteAsync(JsonElement input)
    {
        var label = (input.TryGetProperty("label", out var l) ? l.GetString() : null)?.Trim() ?? "";
        var at = (input.TryGetProperty("at", out var a) ? a.GetString() : null)?.Trim() ?? "";

        // Alarm path: a clock time.
        if (at.Length > 0)
        {
            var due = SetReminderTool.ParseWhen(at, DateTime.Now);
            if (due is null)
                return Task.FromResult($"I couldn't read \"{at}\" as a time. Try 'at 3pm' or 'at 7:30am'.");
            if (due.Value <= DateTime.Now)
                return Task.FromResult("That time's already passed — give me a future time.");
            store.Add(label, due.Value.ToUniversalTime(), "alarm");
            var named = label.Length > 0 ? $" ({label})" : "";
            return Task.FromResult($"Alarm set for {SetReminderTool.FormatWhen(due.Value)}{named}.");
        }

        // Countdown path: hours/minutes/seconds.
        var secs = Int(input, "hours") * 3600 + Int(input, "minutes") * 60 + Int(input, "seconds");
        if (secs <= 0)
            return Task.FromResult("How long? Tell me like 'a 10 minute timer' or 'an alarm for 3pm'.");
        store.Add(label, DateTime.UtcNow.AddSeconds(secs), "timer");
        var name = label.Length > 0 ? $" for {label}" : "";
        return Task.FromResult($"Timer set{name}: {Humanize(TimeSpan.FromSeconds(secs))}.");
    }

    private static int Int(JsonElement input, string key) =>
        input.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n) ? Math.Max(0, n) : 0;

    /// <summary>"1 hour 5 minutes", "10 minutes", "45 seconds" — round, speakable. Public for status/firing.</summary>
    public static string Humanize(TimeSpan t)
    {
        if (t.TotalSeconds < 1) return "0 seconds";
        var parts = new List<string>();
        var h = (int)t.TotalHours; var m = t.Minutes; var s = t.Seconds;
        if (h > 0) parts.Add($"{h} hour{(h == 1 ? "" : "s")}");
        if (m > 0) parts.Add($"{m} minute{(m == 1 ? "" : "s")}");
        // only mention seconds when the whole thing is under an hour (keeps long timers tidy)
        if (s > 0 && h == 0) parts.Add($"{s} second{(s == 1 ? "" : "s")}");
        return parts.Count > 0 ? string.Join(" ", parts) : "0 seconds";
    }
}

/// <summary>"How much time left?" / "what timers do I have?" — read-only.</summary>
public sealed class TimerStatusTool(TimerStore store) : ITool
{
    public string Name => "timer_status";
    public string Description =>
        "Report active timers and alarms and how much time is left on each. Use for 'how much time left', " +
        "'how long on my timer', 'what timers do I have', 'when's my alarm'.";
    public object InputSchema => new { type = "object", properties = new { } };

    public Task<string> ExecuteAsync(JsonElement input)
    {
        var active = store.Active();
        if (active.Count == 0) return Task.FromResult("No timers or alarms running.");
        var now = DateTime.UtcNow;
        var sb = new StringBuilder();
        foreach (var t in active)
        {
            var left = t.DueUtc - now;
            if (left < TimeSpan.Zero) left = TimeSpan.Zero;
            var who = t.Label.Length > 0 ? t.Label : (t.Kind == "alarm" ? "alarm" : "timer");
            sb.AppendLine(t.Kind == "alarm"
                ? $"• {who}: {SetReminderTool.FormatWhen(t.DueUtc.ToLocalTime())} ({SetTimerTool.Humanize(left)} left)"
                : $"• {who}: {SetTimerTool.Humanize(left)} left");
        }
        return Task.FromResult(sb.ToString().TrimEnd());
    }
}

/// <summary>Cancel a timer/alarm by name, or all of them.</summary>
public sealed class CancelTimerTool(TimerStore store) : ITool
{
    public string Name => "cancel_timer";
    public string Description =>
        "Cancel a running timer or alarm. Pass 'label' to cancel one by name ('cancel the pasta timer'), or leave " +
        "it empty / pass 'all' to cancel everything ('cancel all my timers', 'stop the timer').";
    public object InputSchema => new
    {
        type = "object",
        properties = new { label = new { type = "string", description = "Which to cancel; empty or 'all' = everything" } },
    };

    public Task<string> ExecuteAsync(JsonElement input)
    {
        var label = (input.TryGetProperty("label", out var l) ? l.GetString() : null)?.Trim() ?? "";
        if (label.Equals("all", StringComparison.OrdinalIgnoreCase)) label = "";
        var cancelled = store.Cancel(label);
        if (cancelled.Count == 0)
            return Task.FromResult(label.Length == 0 ? "There were no timers to cancel." : $"I didn't find a timer called \"{label}\".");
        return Task.FromResult($"Cancelled: {string.Join(", ", cancelled.Select(c => c.Length > 0 ? c : "(unnamed)"))}.");
    }
}
