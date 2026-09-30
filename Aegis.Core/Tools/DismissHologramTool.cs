using System.Text.Json;

namespace Aegis.Core.Tools;

/// <summary>Close the floating hologram currently on screen. The brain uses this whenever Zach asks to close,
/// dismiss, hide, or get rid of the hologram — so it never mistakenly tries to SHOW one instead.</summary>
public sealed class DismissHologramTool(Action dismiss) : ITool
{
    public string Name => "dismiss_hologram";
    public string Description =>
        "Close/dismiss the floating hologram on screen. Use this whenever Zach asks to close, dismiss, hide, " +
        "take down, or get rid of the hologram — NEVER call show_hologram for that.";
    public object InputSchema => new { type = "object", properties = new { } };
    public Task<string> ExecuteAsync(JsonElement input) { dismiss(); return Task.FromResult("Hologram dismissed."); }
}
