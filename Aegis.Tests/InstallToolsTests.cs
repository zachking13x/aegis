using Aegis.Core.Tools;

namespace Aegis.Tests;

public class InstallToolsTests
{
    [Fact]
    public void ParseSearch_extracts_name_and_id_from_the_winget_table()
    {
        // Representative `winget search` fixed-width output.
        const string output =
            "Name               Id                    Version   Source\n" +
            "----------------------------------------------------------\n" +
            "Spotify            Spotify.Spotify       1.2.3     winget\n" +
            "Spotify Lite       SomeOther.SpotifyLite 0.9       winget\n" +
            "5 packages found.\n";

        var rows = WingetUpdates.ParseSearch(output);

        Assert.Equal(2, rows.Count);
        Assert.Equal("Spotify", rows[0].Name);
        Assert.Equal("Spotify.Spotify", rows[0].Id);
        Assert.Equal("SomeOther.SpotifyLite", rows[1].Id);
    }

    [Fact]
    public void ParseSearch_returns_empty_when_there_is_no_table()
    {
        Assert.Empty(WingetUpdates.ParseSearch("No package found matching input criteria.\n"));
    }

    [Fact]
    public void StoreUri_known_app_deep_links_to_product_page()
        => Assert.Equal("ms-windows-store://pdp/?productid=9PFHDD62MXS1", InstallAppTool.StoreUri("Apple Music"));

    [Fact]
    public void StoreUri_unknown_app_falls_back_to_search()
        => Assert.Equal("ms-windows-store://search/?query=Some%20Random%20App", InstallAppTool.StoreUri("Some Random App"));
}
