using System.Text.Json;

namespace Aegis.Core.Tools;

/// <summary>Dismiss every summoned glass panel. The spoken phrase "clear panels" already does this locally, but
/// the brain needs its own handle: panels thrown on the wall/projector can't be grabbed or flicked away by hand
/// (the tracker only maps onto the main screen), so asking for them to go is the only way to get rid of them.</summary>
public sealed class ClearPanelsTool(Action clear) : ITool
{
    public string Name => "clear_panels";
    public string Description =>
        "Dismiss all the floating glass panels on screen (including any on the wall/projector). Use this whenever " +
        "Zach asks to clear, dismiss, close, hide, or get rid of the panels/cards — NEVER call summon_panel for that.";
    public object InputSchema => new { type = "object", properties = new { } };
    public Task<string> ExecuteAsync(JsonElement input) { clear(); return Task.FromResult("Cleared the panels."); }
}
