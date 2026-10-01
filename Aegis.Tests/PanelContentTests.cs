using Aegis.Core.Panels;
using Xunit;

namespace Aegis.Tests;

public class PanelContentTests
{
    [Theory]
    [InlineData(null, PanelKind.Text)]
    [InlineData("", PanelKind.Text)]
    [InlineData("prose", PanelKind.Text)]
    [InlineData("List", PanelKind.List)]
    [InlineData(" bullets ", PanelKind.List)]
    [InlineData("metric", PanelKind.Metric)]
    [InlineData("schedule", PanelKind.Pairs)]
    public void Kind_parses_loosely(string? given, PanelKind expected) => Assert.Equal(expected, PanelContent.Kind(given));

    [Fact]
    public void Text_keeps_the_whole_paragraph_as_one_row()
    {
        var rows = PanelContent.Rows(PanelKind.Text, "Gate C14, boards 6:40 PM.\nSeat 12A.");
        Assert.Single(rows);
        Assert.Equal("Gate C14, boards 6:40 PM.\nSeat 12A.", rows[0].Left);
    }

    [Fact]
    public void List_strips_the_bullets_the_brain_writes()
    {
        var rows = PanelContent.Rows(PanelKind.List, "- milk\n* eggs\n• bread\n2. coffee\n\n");
        Assert.Equal(new[] { "milk", "eggs", "bread", "coffee" }, rows.Select(r => r.Left));
        Assert.All(rows, r => Assert.Null(r.Right));
    }

    [Fact]
    public void Metric_is_a_number_with_a_caption()
    {
        var rows = PanelContent.Rows(PanelKind.Metric, "72°F\nfeels like 70\nclear");
        Assert.Single(rows);
        Assert.Equal("72°F", rows[0].Left);
        Assert.Equal("feels like 70 clear", rows[0].Right);
    }

    [Fact]
    public void Metric_without_a_caption_has_no_second_column()
    {
        var rows = PanelContent.Rows(PanelKind.Metric, "89%");
        Assert.Equal("89%", rows[0].Left);
        Assert.Null(rows[0].Right);
    }

    [Fact]
    public void Pairs_split_on_the_label_colon()
    {
        var rows = PanelContent.Rows(PanelKind.Pairs, "Gate: C14\nSeat: 12A");
        Assert.Equal(new[] { "Gate", "Seat" }, rows.Select(r => r.Left));
        Assert.Equal(new[] { "C14", "12A" }, rows.Select(r => r.Right));
    }

    [Fact]
    public void A_time_is_not_mistaken_for_a_label_split()
    {
        // "9:30 standup" is one label — splitting on that colon would read as "9" → "30 standup".
        var rows = PanelContent.Rows(PanelKind.Pairs, "9:30 standup: design review");
        Assert.Equal("9:30 standup", rows[0].Left);
        Assert.Equal("design review", rows[0].Right);
    }

    [Fact]
    public void A_pairs_line_with_no_colon_is_just_a_row()
    {
        var rows = PanelContent.Rows(PanelKind.Pairs, "nothing scheduled");
        Assert.Equal("nothing scheduled", rows[0].Left);
        Assert.Null(rows[0].Right);
    }

    [Fact]
    public void Empty_content_draws_nothing()
    {
        foreach (var kind in Enum.GetValues<PanelKind>())
            Assert.Empty(PanelContent.Rows(kind, "   \n  "));
    }
}
