using System.Text.Json;
using Aegis.Core.Reminders;
using Aegis.Core.Tools;

namespace Aegis.Core.Notify;

/// <summary>Send a push notification to Zach's phone — NOW, or SCHEDULED for a future time. An immediate push
/// goes straight to Pushover; a scheduled one rides the reminder scheduler (a due reminder pushes to the phone
/// when the PC is on), which is the "schedule a push notification" hook. Reminders/timers/alerts also push on
/// their own — don't double-send those.</summary>
public sealed class NotifyPhoneTool(ReminderStore? reminders = null) : ITool
{
    public string Name => "notify_phone";
    public string Description =>
        "Send a push notification to Zach's phone (via Pushover) — either NOW or SCHEDULED for later. Use for " +
        "'send/ping my phone that X', 'notify my phone when done', 'test my phone notifications', AND for " +
        "'push me a notification at 3pm / in 2 hours / tomorrow morning' — for a scheduled one, pass 'when'. " +
        "This IS the way to schedule a future phone notification. A scheduled push fires while the PC is on and " +
        "online (it can't wake a sleeping/off PC). If it says not set up, tell him to open tray → Phone " +
        "notifications. (Reminders/timers/alerts already push on their own — don't double-send those.)";
    public object InputSchema => new
    {
        type = "object",
        properties = new
        {
            message = new { type = "string", description = "The notification text (use a friendly test line if he just wants to test it)." },
            title = new { type = "string", description = "Optional title; defaults to 'Marvin'." },
            when = new { type = "string", description = "Optional — schedule it for later instead of sending now: 'in 20 minutes', 'at 3pm', 'tomorrow at 9am'. Omit to send immediately." },
        },
        required = new[] { "message" },
    };

    public async Task<string> ExecuteAsync(JsonElement input)
    {
        if (!PhonePush.Configured)
            return "Phone notifications aren't set up yet — open the tray menu → \"Phone notifications\" and add your Pushover keys first.";

        var message = (input.TryGetProperty("message", out var m) ? m.GetString() : null)?.Trim() ?? "";
        var title = (input.TryGetProperty("title", out var t) ? t.GetString() : null)?.Trim();
        var when = (input.TryGetProperty("when", out var w) ? w.GetString() : null)?.Trim() ?? "";
        if (message.Length == 0) return "What should I send to your phone?";

        // Scheduled push: schedule it on the reminder store — a due reminder pushes to the phone (PC on).
        if (when.Length > 0)
        {
            if (reminders is null)
                return "I can't schedule a future push right now, but I can send it immediately if you'd like.";
            var due = SetReminderTool.ParseWhen(when, DateTime.Now);
            if (due is null)
                return $"I couldn't read \"{when}\" as a time. Try 'in 20 minutes', 'at 3pm', or 'tomorrow at 9am'.";
            if (due.Value <= DateTime.Now)
                return "That time's already passed — give me a future time.";

            reminders.Add(message, due.Value.ToUniversalTime());
            return $"Scheduled — I'll push \"{message}\" to your phone {SetReminderTool.FormatWhen(due.Value)} (as long as the PC's on and online).";
        }

        var ok = await PhonePush.SendAsync(message, string.IsNullOrWhiteSpace(title) ? "Marvin" : title);
        return ok
            ? "Sent to your phone. 📲"
            : "I couldn't reach Pushover just now — double-check the keys (tray → Phone notifications) and that the PC's online.";
    }
}
