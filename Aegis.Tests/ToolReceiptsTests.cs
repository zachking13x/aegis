using System.Text.Json;
using Aegis.Core;
using Xunit;

namespace Aegis.Tests;

public class ToolReceiptsTests
{
    private static JsonElement J(string json) => JsonDocument.Parse(json).RootElement;

    [Fact]
    public void Schedule_add_gets_a_calendar_receipt_with_the_event()
    {
        var r = ToolReceipts.Describe("manage_schedule", J("""{"action":"add","description":"Jay drop-off / pick-up","day":"saturday"}"""), false);
        Assert.Equal(new ToolReceipt("CALENDAR", "ADDED", "Jay drop-off / pick-up", false), r);
    }

    [Theory]
    [InlineData("manage_schedule", """{"action":"read"}""")]
    [InlineData("manage_list", """{"action":"show","list":"grocery"}""")]
    [InlineData("get_weather", """{}""")]
    [InlineData("recall", """{"query":"jay"}""")]
    public void Reads_get_no_receipt(string tool, string input) =>
        Assert.Null(ToolReceipts.Describe(tool, J(input), false));

    [Fact]
    public void A_failed_action_always_gets_a_receipt_even_for_a_read_action()
    {
        var r = ToolReceipts.Describe("manage_schedule", J("""{"action":"read"}"""), true);
        Assert.NotNull(r);
        Assert.True(r!.Failed);
        Assert.Equal("FAILED", r.Verb);
    }

    [Fact]
    public void Tools_without_an_action_use_their_own_verb()
    {
        var r = ToolReceipts.Describe("launch_app", J("""{"app":"Spotify"}"""), false);
        Assert.Equal(new ToolReceipt("APP", "OPENED", "Spotify", false), r);
    }

    [Fact]
    public void Long_details_are_trimmed()
    {
        var r = ToolReceipts.Describe("manage_notes", J($$"""{"action":"save","text":"{{new string('x', 200)}}"}"""), false);
        Assert.True(r!.Detail!.Length <= 88);
        Assert.EndsWith("…", r.Detail);
    }

    [Fact]
    public void Non_object_input_is_tolerated() =>
        Assert.Equal(new ToolReceipt("INTERCOM", "ANNOUNCED", null, false), ToolReceipts.Describe("announce", J("null"), false));
}
