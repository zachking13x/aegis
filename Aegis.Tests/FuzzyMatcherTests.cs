using Aegis.Core.Tools;

namespace Aegis.Tests;

public class FuzzyMatcherTests
{
    private static readonly string[] TypicalCatalog =
    [
        "Epic Games Launcher", "Word", "WordPad", "Notepad", "Clean Aim Tracker",
        "Visual Studio 2026", "Steam", "Discord", "OBS Studio", "Calculator",
    ];

    [Fact] // the spec's required case (TASK-26b)
    public void Epic_resolves_to_Epic_Games_Launcher()
    {
        var result = FuzzyMatcher.Resolve("epic", TypicalCatalog);
        Assert.Equal("Epic Games Launcher", result.Winner?.Name);
    }

    [Fact]
    public void Stop_words_are_ignored_on_both_sides()
    {
        var result = FuzzyMatcher.Resolve("the epic app", TypicalCatalog);
        Assert.Equal("Epic Games Launcher", result.Winner?.Name);
    }

    [Fact]
    public void Casual_phrasing_maps_to_catalog_name()
    {
        var result = FuzzyMatcher.Resolve("the aim tracker", TypicalCatalog);
        Assert.Equal("Clean Aim Tracker", result.Winner?.Name);
    }

    [Fact]
    public void Exact_match_beats_prefix_match_without_asking()
    {
        // "word" clears the bar for both Word (100) and WordPad (90) — the exact
        // hit must win silently, not trigger a which-one question.
        var result = FuzzyMatcher.Resolve("word", TypicalCatalog);
        Assert.Equal("Word", result.Winner?.Name);
        Assert.False(result.IsAmbiguous);
    }

    [Fact]
    public void Comparable_matches_return_candidates_not_a_winner()
    {
        var result = FuzzyMatcher.Resolve("epic", ["Epic Games Launcher", "Epic Pinball Launcher"]);
        Assert.Null(result.Winner);
        Assert.True(result.IsAmbiguous);
        Assert.Equal(2, result.Candidates.Count);
    }

    [Fact]
    public void Nonsense_returns_no_winner_and_no_candidates()
    {
        var result = FuzzyMatcher.Resolve("flurblegarb", TypicalCatalog);
        Assert.Null(result.Winner);
        Assert.Empty(result.Candidates);
    }

    [Fact]
    public void Near_miss_returns_did_you_mean_candidates()
    {
        var result = FuzzyMatcher.Resolve("epic store", TypicalCatalog);
        Assert.Null(result.Winner);
        Assert.Contains(result.Candidates, c => c.Name == "Epic Games Launcher");
    }

    [Fact]
    public void Punctuation_and_case_are_irrelevant()
    {
        var result = FuzzyMatcher.Resolve("OBS!", TypicalCatalog);
        Assert.Equal("OBS Studio", result.Winner?.Name);
    }
}
