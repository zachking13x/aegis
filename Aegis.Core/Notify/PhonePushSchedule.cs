using System.Text.RegularExpressions;
using Aegis.Core.Reminders;

namespace Aegis.Core.Notify;

/// <summary>
/// Deterministic parse of "push/notify my phone [that says X] at/in &lt;time&gt;" into a message + a due time,
/// so scheduling a future phone push NEVER depends on the model calling the right tool (it kept flubbing this:
/// claiming it scheduled a push that was never stored). The router uses this to schedule it directly. Pure +
/// testable; returns false (→ fall through to the brain) whenever it isn't confidently a phone-push schedule.
/// </summary>
public static class PhonePushSchedule
{
    // A time phrase ParseWhen understands: "in N units", "at 3[:30][pm]", "tomorrow [at ...]".
    private static readonly Regex TimeRx = new(
        @"(in\s+\d+\s*(?:sec(?:ond)?|min(?:ute)?|hour|hr|day|week)s?|tomorrow(?:\s+at\s+\d{1,2}(?::\d{2})?\s*(?:am|pm)?)?|at\s+\d{1,2}(?::\d{2})?\s*(?:am|pm)?)",
        RegexOptions.IgnoreCase);

    // An explicit "…that says X" delimiter — when present, we take X verbatim as the message (safest).
    private static readonly Regex DelimRx = new(
        @"(?:that\s+says|saying|that\s+reads|which\s+says|to\s+say|:)\s+(.+)$", RegexOptions.IgnoreCase);

    /// <summary>True when this is a "schedule a phone push at/in &lt;time&gt;" request. Out: the message and the
    /// LOCAL due time. The utterance is expected already lowercased/normalized by the router.</summary>
    public static bool TryParse(string utterance, DateTime now, out string message, out DateTime dueLocal)
    {
        message = "";
        dueLocal = default;

        // Must be about the phone, with a notify/push intent — otherwise this isn't ours.
        if (!utterance.Contains("phone", StringComparison.OrdinalIgnoreCase)) return false;
        // Prefix-based so "notify"/"notification"/"reminder"/"pushes" all count (a trailing \b would miss them).
        if (!Regex.IsMatch(utterance, @"\b(push|notif|alert|remind|text|ping|send|message|buzz)\w*", RegexOptions.IgnoreCase))
            return false;

        var tm = TimeRx.Match(utterance);
        if (!tm.Success) return false;
        var due = SetReminderTool.ParseWhen(tm.Value, now);
        if (due is null || due.Value <= now) return false;
        dueLocal = due.Value;

        var body = utterance.Remove(tm.Index, tm.Length);

        // Prefer an explicit "that says …" message (verbatim, no mangling).
        var d = DelimRx.Match(body);
        if (d.Success)
        {
            message = Clean(d.Groups[1].Value);
        }
        else
        {
            // No explicit delimiter: strip the command + phone scaffolding and keep what's left.
            var b = body;
            b = Regex.Replace(b, @"\b(please|can you|could you|hey aegis)\b", " ", RegexOptions.IgnoreCase);
            b = Regex.Replace(b, @"\b(push\w*|send\w*|shoot|ping\w*|text\w*|notif\w*|remind\w*|set|schedul\w*)\b", " ", RegexOptions.IgnoreCase);
            b = Regex.Replace(b, @"\b(alert\w*|message\w*|reminder)\b", " ", RegexOptions.IgnoreCase);
            b = Regex.Replace(b, @"\b(to|on|for)?\s*(my|the)\s*phone\b", " ", RegexOptions.IgnoreCase);
            b = Regex.Replace(b, @"\bphone\b", " ", RegexOptions.IgnoreCase);
            b = Regex.Replace(b, @"^\s*(me|a|an|the|to|that)\b", " ", RegexOptions.IgnoreCase);
            message = Clean(b);
        }

        if (message.Length == 0) message = "your reminder";
        return true;
    }

    private static string Clean(string s) => Regex.Replace(s, @"\s+", " ").Trim(' ', ',', '.', ':', ';', '-', '"');
}
