using System.Text.Json;

namespace Aegis.Core.Tools;

/// <summary>
/// Snaps the foreground window via the OS Win+Arrow gestures (TASK-16 dev-session
/// step "windows left/right"). Works with Snap Assist exactly like the keyboard does.
/// </summary>
public sealed class WindowTool : ITool
{
    public string Name => "snap_window";
    public string Description =>
        "Snap or arrange the foreground window: left/right half, maximize, or minimize. " +
        "Call when the user asks to move, snap, or arrange a window.";
    public object InputSchema => new
    {
        type = "object",
        properties = new
        {
            position = new { type = "string", @enum = new[] { "left", "right", "maximize", "minimize" } },
        },
        required = new[] { "position" },
    };

    public Task<string> ExecuteAsync(JsonElement input) =>
        Task.FromResult(Snap(input.GetProperty("position").GetString() ?? ""));

    public string Snap(string position)
    {
        switch (position)
        {
            case "left": KeyboardInput.SendCombo(KeyboardInput.VK_LWIN, KeyboardInput.VK_LEFT); break;
            case "right": KeyboardInput.SendCombo(KeyboardInput.VK_LWIN, KeyboardInput.VK_RIGHT); break;
            case "maximize": KeyboardInput.SendCombo(KeyboardInput.VK_LWIN, KeyboardInput.VK_UP); break;
            case "minimize": KeyboardInput.SendCombo(KeyboardInput.VK_LWIN, KeyboardInput.VK_DOWN); break;
            default: return $"Unknown window position '{position}'.";
        }
        return $"Window snapped {position}.";
    }
}
