using System.Text.Json;
using Aegis.Core.Screen;
using Aegis.Core.Tools;
using Xunit;

namespace Aegis.Tests;

/// <summary>Playing a song is benign, so play_song must NOT gate — it just opens a bounded autonomous playback
/// session (unlike start_screen_task, which asks Zach to approve the goal first).</summary>
public class PlayMediaToolTests
{
    private static JsonElement Json(string s) => JsonDocument.Parse(s).RootElement;

    [Fact]
    public async Task Playing_a_song_starts_a_session_without_asking()
    {
        var session = new ScreenSession();
        var tool = new PlayMediaTool(session);
        var reply = await tool.ExecuteAsync(Json("""{"query":"Bohemian Rhapsody"}"""));
        Assert.True(session.IsActive);                 // a playback session began (no approval step)
        Assert.Contains("Bohemian Rhapsody", reply);   // and the model is told to drive it
    }

    [Fact]
    public async Task Empty_query_asks_what_to_play_and_starts_nothing()
    {
        var session = new ScreenSession();
        var tool = new PlayMediaTool(session);
        var reply = await tool.ExecuteAsync(Json("""{"query":"   "}"""));
        Assert.False(session.IsActive);
        Assert.Contains("What should I play", reply);
    }
}
