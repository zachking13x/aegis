using Aegis.Core.Routing;
using Xunit;

namespace Aegis.Tests;

/// <summary>
/// Speech-to-text drops the dots in a spoken URL ("console.anthropic.com" -> "console anthropic com"), which
/// used to fall through to app matching and dump a "did you mean…" list. NormalizeSpokenDomain rebuilds the
/// domain when a phrase ends in a known TLD, and leaves ordinary app names alone.
/// </summary>
public class SpokenDomainTests
{
    [Theory]
    [InlineData("console anthropic com", "console.anthropic.com")]
    [InlineData("console dot anthropic dot com", "console.anthropic.com")]
    [InlineData("github com", "github.com")]
    [InlineData("my site dot io", "my.site.io")]
    [InlineData("console.anthropic.com", "console.anthropic.com")]   // already a domain, unchanged
    public void Spoken_domains_become_real_domains(string spoken, string expected)
    {
        Assert.Equal(expected, LocalIntentRouter.NormalizeSpokenDomain(spoken));
    }

    [Theory]
    [InlineData("clean aim tracker")]   // last word isn't a TLD -> an app, left alone
    [InlineData("spotify")]
    [InlineData("visual studio code")]
    [InlineData("word")]
    // "tv"/"app" are everyday command words, NOT treated as spoken TLDs — so a TV/app command never
    // collapses into a fake domain and opens a browser (regression: "open Hulu on the bedroom TV").
    [InlineData("hulu on the bedroom tv")]
    [InlineData("netflix on the living room tv")]
    [InlineData("twitch tv")]
    [InlineData("notes app")]
    public void App_names_are_left_untouched(string appName)
    {
        Assert.Equal(appName, LocalIntentRouter.NormalizeSpokenDomain(appName));
    }
}
