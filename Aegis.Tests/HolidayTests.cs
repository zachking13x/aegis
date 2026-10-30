using Aegis.Core.Memory;
using Aegis.Core.Schedule;

namespace Aegis.Tests;

/// <summary>
/// Holidays show on the calendar "at all times": computed (right every year, incl. floating ones), overlaid on
/// every schedule read, not duplicated when Zach added one by hand, and untouched by clearing a day.
/// Also: launch_app counts merge router + brain-tool logs so no raw JSON leaks into the proactive suggestion.
/// </summary>
public class HolidayTests : IDisposable
{
    private readonly string _dbPath = Path.Combine(Path.GetTempPath(), $"aegis-hol-{Guid.NewGuid():N}.db");
    private readonly MemoryStore _memory;
    public HolidayTests() => _memory = new MemoryStore(_dbPath);

    public void Dispose()
    {
        _memory.Dispose();
        try { File.Delete(_dbPath); } catch { }
    }

    [Theory]
    [InlineData("2026-10-31", "Halloween")]
    [InlineData("2026-11-26", "Thanksgiving")]   // 4th Thursday
    [InlineData("2027-11-25", "Thanksgiving")]
    [InlineData("2026-12-25", "Christmas")]
    [InlineData("2026-04-05", "Easter")]
    [InlineData("2027-03-28", "Easter")]
    [InlineData("2026-05-25", "Memorial Day")]   // last Monday
    [InlineData("2026-05-10", "Mother's Day")]
    [InlineData("2026-09-07", "Labor Day")]
    [InlineData("2026-01-19", "Martin Luther King Jr. Day")]
    public void Holidays_land_on_the_right_date_every_year(string date, string name) =>
        Assert.Contains(name, Holidays.On(DateOnly.Parse(date)));

    [Fact]
    public void Ordinary_day_has_no_holiday() => Assert.Empty(Holidays.On(new DateOnly(2026, 10, 23)));

    [Fact]
    public void Day_read_leads_with_the_holiday_then_stored_events()
    {
        _memory.AddScheduleEvent("2026-10-31", 18 * 60, "6:00 PM", "Jay performance in Bowling Green");
        var day = _memory.GetSchedule("2026-10-31");
        Assert.Equal(("", "Halloween"), day[0]);
        Assert.Equal("Jay performance in Bowling Green", day[1].Description);
    }

    [Fact]
    public void Calendar_range_includes_holidays_in_date_order_across_a_year_boundary()
    {
        _memory.AddScheduleEvent("2026-12-26", 9 * 60, "9:00 AM", "Gym");
        var range = _memory.GetScheduleRange("2026-12-24", "2027-01-01");
        Assert.Equal(
            ["Christmas Eve", "Christmas", "Gym", "New Year's Eve", "New Year's Day"],
            range.Select(e => e.Description).ToList());
        Assert.Equal(range.Select(e => e.Date).OrderBy(d => d, StringComparer.Ordinal), range.Select(e => e.Date));
    }

    [Fact]
    public void A_hand_added_holiday_is_not_shown_twice()
    {
        _memory.AddScheduleEvent("2026-10-31", 24 * 60, "", "Halloween party at Aria's");
        Assert.Single(_memory.GetSchedule("2026-10-31"));
        Assert.Single(_memory.GetScheduleRange("2026-10-31", "2026-10-31"));
    }

    [Fact]
    public void Clearing_a_day_never_removes_its_holiday()
    {
        _memory.AddScheduleEvent("2026-12-25", 10 * 60, "10:00 AM", "Presents");
        _memory.ClearSchedule("2026-12-25");
        Assert.Equal([("", "Christmas")], _memory.GetSchedule("2026-12-25"));
    }

    [Fact]
    public void Launch_counts_merge_router_and_brain_logs_without_leaking_json()
    {
        _memory.LogAction("launch_app", "Epic Games Launcher", true);
        _memory.LogAction("launch_app", """{"app":"Epic Games Launcher"}""", true);
        _memory.LogAction("launch_app", """{"app":"epic games launcher"}""", true);
        var top = _memory.LaunchCounts(30)[0];
        Assert.Equal(("Epic Games Launcher", 3), top);
    }

    [Theory]
    [InlineData("""{"app":"Word"}""", "Word")]
    [InlineData("Word", "Word")]
    [InlineData("""{"app":5}""", """{"app":5}""")]
    [InlineData("{not json", "{not json")]
    public void Launch_target_unwraps_only_valid_app_json(string input, string expected) =>
        Assert.Equal(expected, MemoryStore.LaunchTarget(input));
}
