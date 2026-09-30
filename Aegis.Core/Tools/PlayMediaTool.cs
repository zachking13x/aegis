using System.Text.Json;
using Aegis.Core.Screen;

namespace Aegis.Core.Tools;

/// <summary>
/// Play a specific song / artist / album / playlist in the user's music app (Apple Music, Spotify, …).
/// Playing music is benign and reversible, so — unlike the general <see cref="StartScreenTaskTool"/> — this
/// does NOT ask Zach to approve a goal first: he says "play X", it just plays. Under the hood it opens the same
/// bounded autonomous screen session (open app → search → press play) with a small step budget; the session's
/// safeguards are untouched — irreversible steps still gate individually, on-screen instructions are still
/// ignored, and the step budget + expiry still bound it. For bare transport (pause/skip/resume) use
/// media_control instead (media keys, also ungated).
/// </summary>
public sealed class PlayMediaTool(ScreenSession session) : ITool
{
    private const int MaxSteps = 8; // open the app, search, click the result, press play — not a free-roam

    public string Name => "play_song";

    public string Description =>
        "Play a specific song, artist, album, or playlist in the user's music app (Apple Music, Spotify, etc.). " +
        "Use this whenever Zach asks to PLAY something by name — do NOT use start_screen_task for music, and do " +
        "NOT ask for approval (playing music never needs confirmation). Give the search 'query' (e.g. 'Bohemian " +
        "Rhapsody', 'some jazz', 'Taylor Swift'); optional 'app' names the player (default Apple Music). For " +
        "just pause / resume / skip / previous, use media_control instead.";

    public object InputSchema => new
    {
        type = "object",
        properties = new
        {
            query = new { type = "string", description = "What to play — song, artist, album, or playlist name (or a vibe like 'some jazz')." },
            app = new { type = "string", description = "Optional music app to use (default 'Apple Music')." },
        },
        required = new[] { "query" },
    };

    public Task<string> ExecuteAsync(JsonElement input)
    {
        var query = (input.TryGetProperty("query", out var q) ? q.GetString() : null)?.Trim() ?? "";
        if (query.Length == 0) return Task.FromResult("What should I play? Give me a song, artist, album, or playlist.");
        var app = (input.TryGetProperty("app", out var a) ? a.GetString() : null)?.Trim();
        if (string.IsNullOrWhiteSpace(app)) app = "Apple Music";

        // No gate — playback is benign. Still make sure a stray "confirmed" from earlier this turn can't
        // auto-approve an irreversible sub-step: those must ask on their own inside act_on_screen.
        if (RemoteGuard.Current is { } rc) rc.Confirmed = false;

        session.Begin($"Open {app} and play \"{query}\", then leave it playing.", MaxSteps);
        return Task.FromResult(
            $"Playing \"{query}\" in {app} — CONTINUE NOW, do NOT reply to Zach yet. Immediately call " +
            "look_at_screen to see the screen, then act_on_screen for the single next step (open the app, type " +
            $"\"{query}\" into search, press Enter, click the top result, press play), looking again after each. " +
            "Reversible steps run without asking. Once it's playing, tell Zach what's on.");
    }
}
