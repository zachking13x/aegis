using Aegis.Core.Tools;
using Xunit;

namespace Aegis.Tests;

/// <summary>Parsing Epic/Steam install manifests into (name, launch-id) — so "open &lt;any installed game&gt;" resolves.</summary>
public class InstalledGamesTests
{
    [Fact]
    public void Parses_an_epic_manifest()
    {
        var json = """{"DisplayName":"Destiny 2","AppName":"592c359fb0e0413fb46dee2d24448eb4","bIsApplication":true}""";
        var p = InstalledGames.ParseEpicItem(json);
        Assert.NotNull(p);
        Assert.Equal("Destiny 2", p!.Value.name);
        Assert.Equal("592c359fb0e0413fb46dee2d24448eb4", p.Value.appName);
    }

    [Fact]
    public void Skips_epic_entries_that_are_not_applications()
    {
        var json = """{"DisplayName":"Some Plugin","AppName":"xyz","bIsApplication":false}""";
        Assert.Null(InstalledGames.ParseEpicItem(json));
    }

    [Fact]
    public void Parses_a_steam_appmanifest()
    {
        var acf = "\"AppState\"\n{\n\t\"appid\"\t\"1085660\"\n\t\"name\"\t\"Destiny 2\"\n}";
        var p = InstalledGames.ParseSteamAcf(acf);
        Assert.NotNull(p);
        Assert.Equal("Destiny 2", p!.Value.name);
        Assert.Equal("1085660", p.Value.id);
    }
}
