using Aegis.Core.Memory;
using Aegis.Core.Schedule;
using Xunit;

namespace Aegis.Tests;

/// <summary>The morning brief reads today's calendar but SKIPS work shifts (Zach's preference) — DayLine's
/// excludeWork option drops work/shift/job events while keeping everything else.</summary>
public class MorningBriefScheduleTests : IDisposable
{
    private readonly string _db = Path.Combine(Path.GetTempPath(), $"aegis-morn-{Guid.NewGuid():N}.db");

    [Fact]
    public void ExcludeWork_drops_work_shifts_keeps_the_rest()
    {
        using var m = new MemoryStore(_db);
        var today = DateTime.Today.ToString("yyyy-MM-dd");
        m.AddScheduleEvent(today, 600, "10:00 AM", "work shift");
        m.AddScheduleEvent(today, 780, "1:00 PM", "Anna's doctor appointment");
        m.AddScheduleEvent(today, 1020, "5:00 PM", "gym");

        var withWork = ScheduleHelper.DayLine(m, today, "On your calendar today:", sayEmpty: false);
        Assert.Contains("work shift", withWork);

        var noWork = ScheduleHelper.DayLine(m, today, "On your calendar today:", sayEmpty: false, excludeWork: true);
        Assert.DoesNotContain("work", noWork, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("doctor", noWork);
        Assert.Contains("gym", noWork);
    }

    [Fact]
    public void ExcludeWork_is_empty_when_the_only_thing_is_work()
    {
        using var m = new MemoryStore(_db);
        var today = DateTime.Today.ToString("yyyy-MM-dd");
        m.AddScheduleEvent(today, 600, "10:00 AM", "work shift");
        Assert.Equal("", ScheduleHelper.DayLine(m, today, "On your calendar today:", sayEmpty: false, excludeWork: true));
    }

    public void Dispose() { try { if (File.Exists(_db)) File.Delete(_db); } catch { } }
}
