using System.Text.Json;
using Aegis.Core.Panels;

namespace Aegis.Core.Tools;

/// <summary>
/// Put information on a floating GLASS PANEL on the user's screen (the barehands hand-mode overlay). This is
/// Marvin's visual output surface: a short titled card Zach can glance at and move with his hand. Benign — it
/// only shows a panel — so it isn't gated. Turns hand mode on if it isn't already. The App does the drawing.
/// </summary>
public sealed class SummonPanelTool(Action<PanelSpec> summon) : ITool
{
    public string Name => "summon_panel";

    public string Description =>
        "Put information on a floating glass PANEL on Zach's screen that he can move with his hand. Use when he " +
        "asks to 'put X on a panel', 'show me X as a panel', 'summon a panel with X', or when a glanceable card " +
        "is the right way to surface something (a note, his schedule, weather, a list, a short answer). Give a " +
        "short 'title' and the 'content' to display. Compose the content yourself from what you know or fetched. " +
        "Set 'where' to 'wall' when he asks for it on the wall/projector (it fills that display); otherwise leave it off. " +
        "Pick the 'kind' that suits the content — 'list' for items (one per line), 'pairs' for label: value rows " +
        "(a schedule, a set of readings), 'metric' for one number with a caption under it (first line the number, " +
        "the rest the caption), 'text' for a short answer or note. A glanceable shape beats a paragraph.";

    public object InputSchema => new
    {
        type = "object",
        properties = new
        {
            title = new { type = "string", description = "Short panel heading (a few words)." },
            content = new { type = "string", description = "The text to show on the panel." },
            where = new { type = "string", @enum = new[] { "screen", "wall" }, description = "Which display: 'wall' = the projector/wall display, 'screen' (default) = the main screen." },
            kind = new { type = "string", @enum = new[] { "text", "list", "pairs", "metric" }, description = "How to lay the content out. Default 'text'." },
        },
        required = new[] { "title", "content" },
    };

    public Task<string> ExecuteAsync(JsonElement input)
    {
        string S(string k) => input.TryGetProperty(k, out var v) ? v.GetString()?.Trim() ?? "" : "";
        var title = S("title");
        var content = S("content");
        if (title.Length == 0 && content.Length == 0) return Task.FromResult("Give me a title and content for the panel.");
        var where = S("where");
        summon(new PanelSpec(title.Length > 0 ? title : "Panel", content, where, S("kind")));
        return Task.FromResult(where.Equals("wall", StringComparison.OrdinalIgnoreCase)
            ? $"Put \"{title}\" on a glass panel on the wall — say \"clear panels\" to dismiss."
            : $"Put \"{title}\" on a glass panel — grab it with a fist to move it, or say \"clear panels\" to dismiss.");
    }
}
