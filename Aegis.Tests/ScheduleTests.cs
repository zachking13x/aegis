using System.Text.Json;
using Aegis.Core.Memory;
using Aegis.Core.Schedule;
using Xunit;

namespace Aegis.Tests;

public class ScheduleTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"aegis-sched-{Guid.NewGuid():N}.db");
    private readonly MemoryStore _memory;
    private readonly ScheduleTool _tool;

    public ScheduleTests()
    {
        _memory = new MemoryStore(_path);
        _tool = new ScheduleTool(_memory);
    }

    private static JsonElement J(string s) => JsonDocument.Parse(s).RootElement;

    [Theory]
    [InlineData("2pm", 840, "2:00 PM")]
    [InlineData("2:30 pm", 870, "2:30 PM")]
    [InlineData("14:00", 840, "2:00 PM")]
    [InlineData("9am", 540, "9:00 AM")]
    [InlineData("noon", 720, "12:00 PM")]
    public void ParseTime_reads_common_forms(string input, int minutes, string display)
    {
        var (m, d) = ScheduleHelper.ParseTime(input);
        Assert.Equal(minutes, m);
        Assert.Equal(display, d);
    }

    [Fact]
    public void ResolveDate_handles_today_tomorrow_and_weekday()
    {
        Assert.Equal(DateTime.Today.ToString("yyyy-MM-dd"), ScheduleHelper.ResolveDate("today"));
        Assert.Equal(DateTime.Today.AddDays(1).ToString("yyyy-MM-dd"), ScheduleHelper.ResolveDate("tomorrow"));
        var mon = ScheduleHelper.ResolveDate("monday");
        Assert.NotNull(mon);
        Assert.Equal(DayOfWeek.Monday, DateTime.Parse(mon!).DayOfWeek);
    }

    [Fact]
    public async Task Add_then_read_today_sorted_by_time_with_persistence()
    {
        await _tool.ExecuteAsync(J("""{ "action":"add", "day":"today", "time":"6pm", "description":"gym" }"""));
        await _tool.ExecuteAsync(J("""{ "action":"add", "day":"today", "time":"2pm", "description":"dentist" }"""));

        var read = await _tool.ExecuteAsync(J("""{ "action":"read", "day":"today" }"""));
        Assert.Contains("dentist at 2:00 PM", read);
        Assert.Contains("gym at 6:00 PM", read);
        Assert.True(read.IndexOf("dentist", StringComparison.Ordinal) < read.IndexOf("gym", StringComparison.Ordinal)); // sorted

        // survives a reopen
        using var reopened = new MemoryStore(_path);
        var today = DateTime.Today.ToString("yyyy-MM-dd");
        Assert.Equal(2, reopened.GetSchedule(today).Count);
    }

    [Fact]
    public async Task Read_empty_day_says_so()
    {
        var read = await _tool.ExecuteAsync(J("""{ "action":"read", "day":"today" }"""));
        Assert.Contains("nothing scheduled", read, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Week_groups_by_day_and_clear_removes()
    {
        await _tool.ExecuteAsync(J("""{ "action":"add", "day":"today", "time":"9am", "description":"standup" }"""));
        await _tool.ExecuteAsync(J("""{ "action":"add", "day":"tomorrow", "time":"3pm", "description":"call mom" }"""));

        var week = await _tool.ExecuteAsync(J("""{ "action":"week" }"""));
        Assert.Contains("standup", week);
        Assert.Contains("call mom", week);

        await _tool.ExecuteAsync(J("""{ "action":"clear", "day":"today" }"""));
        // Built-in holidays are overlaid on reads (and can't be cleared) — count only real events.
        static IEnumerable<string> Real(MemoryStore m, DateTime d) =>
            m.GetSchedule(d.ToString("yyyy-MM-dd")).Select(e => e.Description).Except(Holidays.On(DateOnly.FromDateTime(d)));
        Assert.Empty(Real(_memory, DateTime.Today));
        Assert.Single(Real(_memory, DateTime.Today.AddDays(1)));
    }

    public void Dispose() { _memory.Dispose(); try { File.Delete(_path); } catch { } }
}
