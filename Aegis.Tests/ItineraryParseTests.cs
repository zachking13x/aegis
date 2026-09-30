using Aegis.Core.Schedule;
using Xunit;

namespace Aegis.Tests;

public class ItineraryParseTests
{
    [Fact]
    public void Reads_events_with_start_and_end()
    {
        var events = ItineraryParse.FromJson("""
            {"events":[{"date":"2026-10-03","start":"7:00 AM","end":"3:30 PM","description":"Work shift"}]}
            """);
        var e = Assert.Single(events);
        Assert.Equal("2026-10-03", e.Date);
        Assert.Equal(7 * 60, e.Minutes);
        Assert.Equal(15 * 60 + 30, e.EndMinutes);
        Assert.Equal("7:00 AM–3:30 PM", e.Display);
        Assert.Equal("Work shift", e.Description);
    }

    [Fact]
    public void An_entry_with_no_time_is_all_day()
    {
        var e = Assert.Single(ItineraryParse.FromJson("""
            {"events":[{"date":"2026-10-03","start":"","description":"Kids' dentist"}]}
            """));
        Assert.Equal("", e.Display);
        Assert.Null(e.EndMinutes);
        Assert.Equal(24 * 60, e.Minutes); // sorts after timed events, shown without a clock
    }

    [Fact]
    public void An_overnight_end_keeps_the_range_but_not_a_backwards_finish()
    {
        var e = Assert.Single(ItineraryParse.FromJson("""
            {"events":[{"date":"2026-10-03","start":"7:00 PM","end":"12:30 AM","description":"Close"}]}
            """));
        Assert.Equal("7:00 PM–12:30 AM", e.Display);
        Assert.Null(e.EndMinutes);
    }

    [Fact]
    public void Prose_and_code_fences_around_the_json_are_tolerated()
    {
        var events = ItineraryParse.FromJson("""
            Here's what I found:
            ```json
            {"events":[{"date":"2026-10-05","start":"9am","description":"Standup"}]}
            ```
            """);
        Assert.Equal("Standup", Assert.Single(events).Description);
    }

    [Theory]
    [InlineData("""{"events":[{"date":"","description":"No date"}]}""")]          // undated → dropped, never guessed
    [InlineData("""{"events":[{"date":"2026-10-03","description":""}]}""")]        // nothing to call it
    [InlineData("""{"events":[{"date":"not a date","description":"Nope"}]}""")]
    [InlineData("""{"events":[]}""")]
    [InlineData("I couldn't read that image.")]
    [InlineData("")]
    public void Unreadable_entries_are_dropped(string reply) => Assert.Empty(ItineraryParse.FromJson(reply));

    [Fact]
    public void Caps_a_runaway_list()
    {
        var items = string.Join(",", Enumerable.Range(1, 60).Select(i => $$"""{"date":"2026-10-03","description":"E{{i}}"}"""));
        Assert.Equal(ItineraryParse.MaxEvents, ItineraryParse.FromJson($$"""{"events":[{{items}}]}""").Count);
    }

    [Fact]
    public void Line_reads_like_the_approval_card()
    {
        var e = Assert.Single(ItineraryParse.FromJson("""
            {"events":[{"date":"2026-10-03","start":"7:00 AM","end":"12:30 PM","description":"Drop off Jay"}]}
            """));
        Assert.Equal("Sat Oct 3 · 7:00 AM–12:30 PM · Drop off Jay", ItineraryParse.Line(e));
    }

    [Fact]
    public void Prompt_pins_todays_date_so_weekdays_resolve()
    {
        var prompt = ItineraryParse.Prompt(new DateOnly(2026, 9, 29));
        Assert.Contains("2026-09-29", prompt);
        Assert.Contains("Tuesday", prompt);
    }
}
