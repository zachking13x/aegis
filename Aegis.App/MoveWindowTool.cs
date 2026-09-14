using System.Text.Json;
using Aegis.Core.Tools;

namespace Aegis.App;

/// <summary>TASK-WIN1: "move this to screen 2", "put Chrome on my second monitor".</summary>
public sealed class MoveWindowTool : ITool
{
    public string Name => "move_window";
    public string Description =>
        "Move a window to another monitor. 'target' = an app name, or 'this'/omitted for the current foreground " +
        "window. 'screen' = the 1-based monitor number. Use for 'move this to screen 2', 'put Chrome on my second " +
        "monitor', 'move it back to screen 1'.";
    public object InputSchema => new
    {
        type = "object",
        properties = new
        {
            target = new { type = "string", description = "App name, or 'this' for the foreground window" },
            screen = new { type = "integer", description = "1-based monitor number" },
        },
        required = new[] { "screen" },
    };

    public Task<string> ExecuteAsync(JsonElement input)
    {
        var target = input.TryGetProperty("target", out var t) ? t.GetString() : null;
        var screen = input.TryGetProperty("screen", out var s) && s.TryGetInt32(out var n) ? n : 0;
        if (screen == 0) return Task.FromResult("Which screen number — 1, 2…?");
        return Task.FromResult(WindowMover.Move(target, screen));
    }
}
