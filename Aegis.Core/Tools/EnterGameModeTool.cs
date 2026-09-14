using System.Text.Json;

namespace Aegis.Core.Tools;

/// <summary>
/// Game mode (Zach's spec). Deterministically launches Clean Aim Tracker + Apple Music, then ends
/// with the close question so the follow-up mic opens. The brain finishes the procedure: on a "yes"
/// (or if Zach pre-authorized an override) it closes browser tabs + Claude, then asks what to play
/// and launches it. Closing distractions is checked with Zach first by design — never automatic.
/// </summary>
public sealed class EnterGameModeTool : ITool
{
    private readonly AppResolver _resolver;
    public EnterGameModeTool(AppResolver resolver) => _resolver = resolver;

    public string Name => "enter_game_mode";
    public string Description =>
        "Start game mode. Launches Clean Aim Tracker and Apple Music and returns the next question. " +
        "Call this whenever Zach says 'game mode', 'gaming mode', or 'enter/launch/go to/switch to game " +
        "mode'. AFTER calling it, follow the game-mode procedure in your instructions: offer to close his " +
        "browser tabs and Claude (close_app 'Claude' + browser_close_tabs) — asking first unless he told " +
        "you to go ahead/override — then ask what he wants to play and launch it with launch_app.";
    public object InputSchema => new { type = "object", properties = new { } };

    public Task<string> ExecuteAsync(JsonElement input)
    {
        var failed = new List<string>();
        foreach (var app in new[] { "Clean Aim Tracker", "Apple Music" })
            if (!_resolver.Launch(app).Launched) failed.Add(app);

        var status = failed.Count == 0
            ? "Game mode — Clean Aim Tracker and Apple Music are starting."
            : $"Game mode — starting up, but I couldn't get {string.Join(" or ", failed)} going.";

        // Ends with a question so the follow-up mic opens for Zach's answer.
        return Task.FromResult($"{status} Want me to close your browser tabs and Claude before you play?");
    }
}
