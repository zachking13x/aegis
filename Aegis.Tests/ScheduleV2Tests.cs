using System.Text.Json;
using Aegis.Core.Memory;
using Aegis.Core.Routing;
using Aegis.Core.Schedule;
using Aegis.Core.Tools;
using Xunit;

namespace Aegis.Tests;

/// <summary>
/// Item-5 acceptance suite for the precise-schedule commit: the real phrases and journeys — move an event
/// (restart-crossing), remove only the requested one of two "work" events, refuse duplicates, warn on
/// overlaps, and answer "what's next" before/after an event — plus the deterministic router reads that
/// answer schedule questions with no model call. Tool actions are driven through ExecuteAsync exactly as
/// the brain would.
/// </summary>
public class ScheduleV2Tests : IDisposable
{
    private readonly string _db = Path.Combine(Path.GetTempPath(), $"aegis-schv2-{Guid.NewGuid():N}.db");

    private static JsonElement In(object o) => JsonSerializer.SerializeToElement(o);
    private static string Run(ScheduleTool tool, object input) => tool.ExecuteAsync(In(input)).Result;

    private LocalIntentRouter Router(MemoryStore m) => new(
        new AppResolver(), new SetVolumeTool(), new MediaControlTool(), new SystemStatsTool(new HardwareMonitor()), m);

    [Fact]
    public void Add_shift_ask_tomorrow_move_it_restart_ask_again()
    {
        var tomorrow = DateTime.Today.AddDays(1).ToString("yyyy-MM-dd");
        using (var m = new MemoryStore(_db))
        {
            var tool = new ScheduleTool(m);
            Assert.Contains("Added", Run(tool, new { action = "add", day = "tomorrow", time = "6pm", description = "gym" }));

            // "what do I have tomorrow" — deterministic, via the tool's read (same helper the router uses)
            Assert.Contains("gym", Run(tool, new { action = "read", day = "tomorrow" }));

            // "move gym tomorrow to 7"
            var moved = Run(tool, new { action = "update", day = "tomorrow", description = "gym", new_time = "7pm" });
            Assert.Contains("7:00 PM", moved);
        }
        // restart → ask again: the move persisted
        using (var m2 = new MemoryStore(_db))
        {
            var e = m2.GetScheduleEvents(tomorrow).Single(x => x.Description == "gym");
            Assert.Equal(19 * 60, e.Minutes); // 7 PM
        }
    }

    [Fact]
    public void Move_a_ranged_shift_keeps_its_duration()
    {
        using var m = new MemoryStore(_db);
        var tool = new ScheduleTool(m);
        Run(tool, new { action = "add", day = "friday", time = "9am", end = "5pm", description = "work shift" });

        // move start 9am → 10am: an 8-hour block should become 10am–6pm
        Run(tool, new { action = "update", day = "friday", description = "shift", new_time = "10am" });

        var e = m.FindScheduleEvents(DateTime.Today.ToString("yyyy-MM-dd"), DateTime.Today.AddDays(14).ToString("yyyy-MM-dd"), "shift").Single();
        Assert.Equal(10 * 60, e.Minutes);
        Assert.Equal(18 * 60, e.EndMinutes); // shifted end
        Assert.Contains("–", e.Time);        // still a range display
    }

    [Fact]
    public void Make_shift_end_at_four_updates_end_and_display()
    {
        using var m = new MemoryStore(_db);
        var tool = new ScheduleTool(m);
        Run(tool, new { action = "add", day = "friday", time = "9am", end = "5pm", description = "shift" });
        Run(tool, new { action = "update", day = "friday", description = "shift", new_end = "4pm" });

        var e = m.FindScheduleEvents(DateTime.Today.ToString("yyyy-MM-dd"), DateTime.Today.AddDays(14).ToString("yyyy-MM-dd"), "shift").Single();
        Assert.Equal(16 * 60, e.EndMinutes);
        Assert.Contains("4:00 PM", e.Time);
    }

    [Fact]
    public void Rename_changes_only_the_description()
    {
        using var m = new MemoryStore(_db);
        var tool = new ScheduleTool(m);
        Run(tool, new { action = "add", day = "monday", time = "7pm", description = "band practice" });
        Run(tool, new { action = "update", day = "monday", description = "band practice", new_description = "rehearsal" });

        var day = ScheduleHelper.ResolveDate("monday")!;
        Assert.Equal(new[] { "rehearsal" }, m.GetSchedule(day).Select(e => e.Description));
    }

    [Fact]
    public void Remove_only_the_requested_one_of_two_work_events()
    {
        using var m = new MemoryStore(_db);
        var tool = new ScheduleTool(m);
        Run(tool, new { action = "add", day = "tuesday", time = "9am", end = "1pm", description = "work morning" });
        Run(tool, new { action = "add", day = "tuesday", time = "5pm", end = "9pm", description = "work evening" });

        Run(tool, new { action = "remove", day = "tuesday", description = "morning" });

        var day = ScheduleHelper.ResolveDate("tuesday")!;
        Assert.Equal(new[] { "work evening" }, m.GetSchedule(day).Select(e => e.Description));
    }

    [Fact]
    public void Adding_a_duplicate_reports_it_and_creates_no_second_row()
    {
        using var m = new MemoryStore(_db);
        var tool = new ScheduleTool(m);
        Run(tool, new { action = "add", day = "wednesday", time = "2pm", description = "dentist" });
        var second = Run(tool, new { action = "add", day = "wednesday", time = "2pm", description = "dentist" });

        Assert.Contains("already on your schedule", second);
        var day = ScheduleHelper.ResolveDate("wednesday")!;
        Assert.Single(m.GetSchedule(day)); // not duplicated
    }

    [Fact]
    public void Adding_an_overlapping_event_warns_and_does_not_add_until_forced()
    {
        using var m = new MemoryStore(_db);
        var tool = new ScheduleTool(m);
        Run(tool, new { action = "add", day = "thursday", time = "6pm", end = "8pm", description = "dinner" });

        var warn = Run(tool, new { action = "add", day = "thursday", time = "7pm", end = "9pm", description = "movie" });
        Assert.Contains("overlaps", warn);

        var day = ScheduleHelper.ResolveDate("thursday")!;
        Assert.Single(m.GetSchedule(day)); // movie NOT added yet

        // "keep both" → force
        Run(tool, new { action = "add", day = "thursday", time = "7pm", end = "9pm", description = "movie", force = true });
        Assert.Equal(2, m.GetSchedule(day).Count);
    }

    [Fact]
    public void Whats_next_reflects_the_clock_before_and_after_an_event()
    {
        using var m = new MemoryStore(_db);
        var today = DateTime.Today.ToString("yyyy-MM-dd");
        m.AddScheduleEvent(today, 9 * 60, "9:00 AM", "standup");
        m.AddScheduleEvent(today, 18 * 60, "6:00 PM", "gym");

        // 8am → standup is next
        Assert.Contains("standup", ScheduleHelper.AnswerNext(m, DateTime.Today.AddHours(8)));
        // 10am → standup passed, gym is next
        Assert.Contains("gym", ScheduleHelper.AnswerNext(m, DateTime.Today.AddHours(10)));
        // 8pm → nothing left today; scans forward and finds nothing this week
        Assert.Contains("Nothing", ScheduleHelper.AnswerNext(m, DateTime.Today.AddHours(20)));
    }

    [Fact]
    public void Router_answers_schedule_questions_with_no_model_call()
    {
        using var m = new MemoryStore(_db);
        var tomorrow = DateTime.Today.AddDays(1).ToString("yyyy-MM-dd");
        m.AddScheduleEvent(tomorrow, 9 * 60, "9:00 AM", "work 9-5", 17 * 60);
        var router = Router(m);

        Assert.True(router.TryMatch("what do I have tomorrow", out var r1));
        Assert.Contains("work 9-5", r1);

        Assert.True(router.TryMatch("what do I work tomorrow", out var r2));
        Assert.Contains("work 9-5", r2);

        Assert.True(router.TryMatch("what's on my schedule", out var r3)); // defaults to today
        Assert.Contains("Today", r3);

        Assert.True(router.TryMatch("what does my week look like", out var r4));
        Assert.Contains("work 9-5", r4);
    }

    [Fact]
    public void Undo_reverts_an_event_move()
    {
        using var m = new MemoryStore(_db);
        var tool = new ScheduleTool(m);
        Run(tool, new { action = "add", day = "saturday", time = "6pm", description = "gym" });
        Run(tool, new { action = "update", day = "saturday", description = "gym", new_time = "7pm" });

        var label = m.UndoLast(); // undo the move
        Assert.Contains("changed", label);

        var day = ScheduleHelper.ResolveDate("saturday")!;
        Assert.Equal(18 * 60, m.GetScheduleEvents(day).Single().Minutes); // back to 6 PM
    }

    public void Dispose() { try { File.Delete(_db); } catch { } }
}
