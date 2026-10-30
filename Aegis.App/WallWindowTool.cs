using System.Text.Json;
using Aegis.Core.Tools;

namespace Aegis.App;

/// <summary>wall_window — throw a window or app onto the projector wall, or bring the last one back.</summary>
public sealed class WallWindowTool(Func<string, string?, string> act) : ITool
{
    public string Name => "wall_window";

    public string Description =>
        "Put a WINDOW or APP on the projector wall, maximized — or bring the last one back where it was. " +
        "action 'throw' = the foreground window ('put this on the wall'); 'throw_app' + app = any app by name, " +
        "launched first if it isn't running ('put Spotify on the projector'); a streaming service name (Netflix, Hulu, " +
        "Disney+, Max, Prime Video, YouTube…) opens it on the wall; 'return' = 'bring it back'. To show INFORMATION " +
        "on the wall use show_on_wall; for a scenery video use wall_scenery.";

    public object InputSchema => new
    {
        type = "object",
        properties = new
        {
            action = new { type = "string", @enum = new[] { "throw", "throw_app", "return" } },
            app = new { type = "string", description = "For throw_app: the app or streaming service name." },
        },
        required = new[] { "action" },
    };

    public Task<string> ExecuteAsync(JsonElement input) => Task.FromResult(act(
        input.TryGetProperty("action", out var a) ? a.GetString() ?? "throw" : "throw",
        input.TryGetProperty("app", out var p) ? p.GetString() : null));
}
