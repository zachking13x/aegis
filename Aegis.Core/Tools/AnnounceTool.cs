using System.Text.Json;

namespace Aegis.Core.Tools;

/// <summary>
/// Speak a message OUT LOUD on the house PC's speakers — a spoken announcement / intercom anyone in the house
/// can hear (e.g. "dinner's ready", "time to leave in five"). Works whether Zach is home (voice) or away
/// (triggered from his phone) — either way the PC says it aloud so the household hears it. It SPEAKS on the PC;
/// it does not send a text/DM. Low-risk (it's just text-to-speech), so it isn't gated.
/// </summary>
public sealed class AnnounceTool(Func<string, Task> speakAloud) : ITool
{
    public string Name => "announce";

    public string Description =>
        "Say a message OUT LOUD on the house PC's speakers so anyone in the house hears it — a spoken " +
        "announcement / intercom. Use for 'announce that dinner's ready', 'tell everyone we're leaving in 10', " +
        "'let the house know…'. Works whether Zach is home or triggering it from his phone. Provide 'message' " +
        "(what to say). This SPEAKS aloud on the PC; it does not send a text message.";

    public object InputSchema => new
    {
        type = "object",
        properties = new
        {
            message = new { type = "string", description = "Exactly what to say out loud to the house." },
        },
        required = new[] { "message" },
    };

    public async Task<string> ExecuteAsync(JsonElement input)
    {
        var msg = (input.TryGetProperty("message", out var m) ? m.GetString() : null)?.Trim() ?? "";
        if (msg.Length == 0) return "What should I announce?";
        try
        {
            await speakAloud(msg);
            return $"Announced out loud: \"{msg}\"";
        }
        catch (Exception ex)
        {
            return $"Couldn't play the announcement: {ex.Message}";
        }
    }
}
