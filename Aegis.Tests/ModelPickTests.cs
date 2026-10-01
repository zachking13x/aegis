using Aegis.Core.Tools;
using Xunit;

namespace Aegis.Tests;

public class ModelPickTests
{
    private static ModelPick.Candidate C(string title) => new(title, "someone", "https://x/" + title + ".glb");

    [Fact]
    public void Picks_the_subject_over_a_scene_that_merely_mentions_it()
    {
        // The real failure: the API's first hit was a diorama, so a "dinosaur" came out as a jeep.
        var best = ModelPick.Best("dinosaur", new[]
        {
            C("Jeep chased by a dinosaur in the jungle"),
            C("Dinosaur"),
            C("Dinosaur bones museum exhibit"),
        });
        Assert.Equal("Dinosaur", best!.Title);
    }

    [Fact]
    public void Exact_title_beats_an_earlier_partial_match()
    {
        var best = ModelPick.Best("t rex", new[] { C("T-Rex skeleton"), C("T Rex") });
        Assert.Equal("T Rex", best!.Title);
    }

    [Fact]
    public void A_qualifier_is_fine_when_the_whole_subject_is_there()
    {
        var best = ModelPick.Best("spider", new[] { C("Cartoon house"), C("Spider low poly") });
        Assert.Equal("Spider low poly", best!.Title);
    }

    [Fact]
    public void Plurals_still_match()
    {
        Assert.True(ModelPick.Score("dinosaurs", "Dinosaur") > 0);
        Assert.True(ModelPick.Score("dinosaur", "Dinosaurs") > 0);
    }

    [Fact]
    public void Multi_word_queries_prefer_titles_carrying_both_words()
    {
        var best = ModelPick.Best("space shuttle", new[] { C("Shuttle bus"), C("Space Shuttle") });
        Assert.Equal("Space Shuttle", best!.Title);
    }

    [Fact]
    public void Ties_keep_the_search_order()
    {
        var best = ModelPick.Best("car", new[] { C("Car"), C("Car") });
        Assert.Equal("https://x/Car.glb", best!.Url);
    }

    [Fact]
    public void Nothing_to_choose_from_is_null_not_a_crash()
    {
        Assert.Null(ModelPick.Best("anything", Array.Empty<ModelPick.Candidate>()));
    }

    [Fact]
    public void An_unrelated_title_still_wins_when_it_is_all_there_is()
    {
        var best = ModelPick.Best("octopus", new[] { C("Rusty barrel") });
        Assert.Equal("Rusty barrel", best!.Title);   // better to show something than to refuse
    }
}
