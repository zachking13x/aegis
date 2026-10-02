using System.Text.Json;
using Aegis.Core.Tools;

namespace Aegis.Core.Confirm;

/// <summary>
/// Diagnostic for the TASK-43 spine: routes a harmless sample payload through the
/// confirmation gate so the approve/cancel flow (desktop card + remote confirm tap)
/// can be verified before any real account tool exists. Performs no side effect.
/// </summary>
public sealed class ConfirmSelfTestTool(ConfirmationGate gate) : ITool
{
    public string Name => "confirmation_selftest";
    public string Description =>
        "Diagnostic only — runs a sample (fake) action through the confirmation gate to verify the " +
        "approve/cancel flow. Call ONLY if Zach explicitly asks to 'test the confirmation system'. Sends nothing.";
    public object InputSchema => new
    {
        type = "object",
        properties = new { to = new { type = "string" }, note = new { type = "string" } },
    };

    public async Task<string> ExecuteAsync(JsonElement input)
    {
        var to = input.TryGetProperty("to", out var t) ? t.GetString() ?? "alice@example.com" : "alice@example.com";
        var note = input.TryGetProperty("note", out var n) ? n.GetString() ?? "Hello from Marvin." : "Hello from Marvin.";

        var payload = new ActionPayload(
            Kind: "selftest_email",
            Title: $"Send test email to {to}",
            Fields: [new ActionField("To", to), new ActionField("Subject", "Marvin confirmation self-test")],
            Body: note);

        var outcome = await gate.ConfirmAsync(payload);
        return outcome.Approved
            ? $"[self-test] Approved — would send to {to} (nothing actually sent). Payload hash {payload.Hash()}."
            : "[self-test] Cancelled / awaiting confirmation — nothing sent.";
    }
}
