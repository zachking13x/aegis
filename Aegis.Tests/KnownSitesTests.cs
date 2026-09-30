using Aegis.Core.Tools;
using Xunit;

namespace Aegis.Tests;

/// <summary>"open YouTube/Netflix/Gmail" should resolve to the site URL so the app resolver opens the browser
/// instead of dead-ending on a missing app.</summary>
public class KnownSitesTests
{
    [Theory]
    [InlineData("youtube", "https://youtube.com")]
    [InlineData("YouTube", "https://youtube.com")]      // case-insensitive
    [InlineData("gmail", "https://mail.google.com")]    // real URL isn't gmail.com
    [InlineData("twitch", "https://twitch.tv")]         // .tv, not .com
    [InlineData("prime video", "https://primevideo.com")] // multi-word (bare .com fallback can't reach it)
    [InlineData("disney+", "https://disneyplus.com")]
    public void Resolves_known_services_to_their_url(string query, string expectedUrl)
    {
        Assert.True(KnownSites.TryResolve(query, out var name, out var url));
        Assert.Equal(expectedUrl, url);
        Assert.False(string.IsNullOrWhiteSpace(name));
    }

    [Fact]
    public void Unknown_name_does_not_resolve()
    {
        Assert.False(KnownSites.TryResolve("some random app name", out _, out _));
    }
}
