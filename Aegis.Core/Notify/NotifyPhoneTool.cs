using System.Text.Json;
using Aegis.Core.Tools;

namespace Aegis.Core.Notify;

/// <summary>Send a push notification to Zach's phone on demand (also the "test my phone notifications" path).
/// Reminders/timers/alerts push automatically; this is for ad-hoc "ping my phone that X".</summary>
public sealed class NotifyPhoneTool : ITool
{
    public string Name => "notify_phone";
    public string Description =>
        "Send a push notification to Zach's phone (via Pushover). Use for 'send a notification to my phone " +
        "that X', 'ping my phone', 'notify my phone when done', or 'test my phone notifications'. Works while " +
        "the PC is on and online. If it says not set up, tell him to open tray → Phone notifications. " +
        "(Reminders, timers, and alerts already push on their own — don't double-send those.)";
    public object InputSchema => new
    {
        type = "object",
        properties = new
        {
            message = new { type = "string", description = "The notification text (use a friendly test line if he just wants to test it)" },
            title = new { type = "string", description = "Optional title; defaults to 'AEGIS'" },
        },
        required = new[] { "message" },
    };

    public async Task<string> ExecuteAsync(JsonElement input)
    {
        if (!PhonePush.Configured)
            return "Phone notifications aren't set up yet — open the tray menu → \"Phone notifications\" and add your Pushover keys first.";

        var message = (input.TryGetProperty("message", out var m) ? m.GetString() : null)?.Trim() ?? "";
        var title = (input.TryGetProperty("title", out var t) ? t.GetString() : null)?.Trim();
        if (message.Length == 0) return "What should I send to your phone?";

        var ok = await PhonePush.SendAsync(message, string.IsNullOrWhiteSpace(title) ? "AEGIS" : title);
        return ok
            ? "Sent to your phone. 📲"
            : "I couldn't reach Pushover just now — double-check the keys (tray → Phone notifications) and that the PC's online.";
    }
}
