using Aegis.Core.Memory;
using Xunit;

namespace Aegis.Tests;

public class UndoTests : IDisposable
{
    private readonly string _db = Path.Combine(Path.GetTempPath(), $"aegis-undo-{Guid.NewGuid():N}.db");

    [Fact]
    public void Undo_removes_a_newly_saved_preference()
    {
        using var m = new MemoryStore(_db);
        m.SetPreference("coffee order", "flat white");
        Assert.Contains(("coffee order", "flat white"), m.GetPreferences());

        var label = m.UndoLast();
        Assert.NotNull(label);
        Assert.DoesNotContain(m.GetPreferences(), p => p.Key == "coffee order"); // gone entirely
    }

    [Fact]
    public void Undo_restores_the_previous_value_when_a_save_overwrote_one()
    {
        using var m = new MemoryStore(_db);
        m.SetPreference("coffee order", "flat white");
        m.SetPreference("coffee order", "black, no sugar"); // overwrite

        var label = m.UndoLast();
        Assert.Contains("changed", label);
        Assert.Contains(("coffee order", "flat white"), m.GetPreferences()); // prior value restored, not deleted
    }

    [Fact]
    public void Undo_reverses_a_schedule_add_without_touching_other_events()
    {
        using var m = new MemoryStore(_db);
        const string day = "2026-09-20";
        m.AddScheduleEvent(day, 540, "9:00 AM", "work");
        m.AddScheduleEvent(day, 1080, "6:00 PM", "gym"); // the mistake

        m.UndoLast();

        var left = m.GetSchedule(day).Select(e => e.Description).ToList();
        Assert.Equal(new[] { "work" }, left);
    }

    [Fact]
    public void Undo_reverses_a_list_add()
    {
        using var m = new MemoryStore(_db);
        m.AddListItem("grocery", "milk");
        m.AddListItem("grocery", "eggs");

        m.UndoLast(); // removes eggs
        Assert.Equal(new[] { "milk" }, m.GetList("grocery"));
    }

    [Fact]
    public void Undo_is_LIFO_across_kinds_and_reports_nothing_when_empty()
    {
        using var m = new MemoryStore(_db);
        m.SetPreference("k", "v");
        m.SetAlias("the shop", "my Etsy store");

        Assert.Contains("shortcut", m.UndoLast());   // most recent first (alias)
        Assert.Contains("fact", m.UndoLast());        // then the preference
        Assert.Null(m.UndoLast());                    // nothing left
    }

    [Fact]
    public void Peek_reports_the_next_undo_without_changing_anything()
    {
        using var m = new MemoryStore(_db);
        m.SetPreference("dog name", "Rex");

        var peek = m.PeekUndo();
        Assert.NotNull(peek);
        Assert.Contains("dog name", peek!.Value.Label);
        Assert.Contains(("dog name", "Rex"), m.GetPreferences()); // peek didn't undo it
    }

    [Fact]
    public void Applying_an_undo_does_not_itself_become_undoable()
    {
        using var m = new MemoryStore(_db);
        m.SetPreference("k", "v");
        m.UndoLast();                 // reverses the save
        Assert.Null(m.UndoLast());    // the undo itself is not on the journal
    }

    public void Dispose()
    {
        try { File.Delete(_db); } catch { }
    }
}
