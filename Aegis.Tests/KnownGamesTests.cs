using Aegis.Core.Tools;

namespace Aegis.Tests;

public class KnownGamesTests
{
    [Fact]
    public void Fortnite_resolves_to_the_epic_launch_uri()
    {
        Assert.True(KnownGames.TryResolve("Fortnite", out var name, out var uri));
        Assert.Equal("Fortnite", name);
        Assert.Equal("com.epicgames.launcher://apps/Fortnite?action=launch&silent=true", uri);
    }

    [Theory]
    [InlineData("cs2", "steam://rungameid/730")]
    [InlineData("counter strike 2", "steam://rungameid/730")]
    [InlineData("elden ring", "steam://rungameid/1245620")]
    public void Steam_titles_resolve_to_rungameid(string query, string expected)
    {
        Assert.True(KnownGames.TryResolve(query, out _, out var uri));
        Assert.Equal(expected, uri);
    }

    [Fact]
    public void Punctuation_and_case_are_ignored()
    {
        Assert.True(KnownGames.TryResolve("GTA 5", out _, out var uri));
        Assert.Equal("steam://rungameid/271590", uri);
    }

    [Fact]
    public void A_non_game_does_not_resolve()
    {
        Assert.False(KnownGames.TryResolve("notepad", out _, out _));
        Assert.False(KnownGames.TryResolve("visual studio", out _, out _));
    }
}
