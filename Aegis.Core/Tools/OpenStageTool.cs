using System.Text.Json;

namespace Aegis.Core.Tools;

/// <summary>Open the barehands "Stage" — the hand-controlled glass board (webcam feed + a 3D scene you drive
/// with your bare hands). The App supplies the actual show-window action.</summary>
public sealed class OpenStageTool(Action open) : ITool
{
    public string Name => "open_stage";

    public string Description =>
        "Open the barehands Stage — the hand-controlled glass board (your camera with a 3D scene you move with " +
        "your bare hands). Use when Zach says 'open barehands', 'open the stage', or 'open the glass board'.";

    public object InputSchema => new { type = "object", properties = new { } };

    public Task<string> ExecuteAsync(JsonElement input)
    {
        open();
        return Task.FromResult("Opening the barehands Stage — show your hand to the camera and a ring will follow it.");
    }
}
