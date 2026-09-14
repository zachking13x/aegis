using Aegis.Core.Memory;
using Xunit;

namespace Aegis.Tests;

public class ScheduleEditTests : IDisposable
{
    private readonly string _mem = Path.Combine(Path.GetTempPath(), $"aegis-sched-{Guid.NewGuid():N}.db");
    private readonly string _convo = Path.Combine(Path.GetTempPath(), $"aegis-convo-{Guid.NewGuid():N}.json");

    [Fact]
    public void Remove_deletes_only_the_matching_event_not_the_whole_day()
    {
        using var m = new MemoryStore(_mem);
        const string day = "2026-09-15";
        m.AddScheduleEvent(day, 540, "9:00 AM", "work 9-5");
        m.AddScheduleEvent(day, 1080, "6:00 PM", "gym");
        m.AddScheduleEvent(day, 1140, "7:00 PM", "dinner with mom");

        var removed = m.RemoveScheduleEvent(day, "gym");
        Assert.Equal(new[] { "gym" }, removed);

        var left = m.GetSchedule(day).Select(e => e.Description).ToList();
        Assert.Equal(new[] { "work 9-5", "dinner with mom" }, left); // the other two survive
    }

    [Fact]
    public void Remove_reports_nothing_when_no_match()
    {
        using var m = new MemoryStore(_mem);
        m.AddScheduleEvent("2026-09-15", 540, "9:00 AM", "work");
        Assert.Empty(m.RemoveScheduleEvent("2026-09-15", "dentist"));
        Assert.Single(m.GetSchedule("2026-09-15")); // untouched
    }

    [Fact]
    public void Conversation_persists_and_reloads_recent_in_order()
    {
        var store = new ConversationStore(_convo);
        store.Append("user", "remember my dog's name is Rex");
        store.Append("assistant", "Got it — Rex.");
        store.Append("user", "what's my dog's name?");

        // A fresh store over the same file (simulating a restart) still has it.
        var reopened = new ConversationStore(_convo);
        var recent = reopened.LoadRecent(10);
        Assert.Equal(3, recent.Count);
        Assert.Equal("user", recent[0].Role);
        Assert.Contains("Rex", recent[0].Text);
        Assert.Equal("what's my dog's name?", recent[^1].Text);
    }

    [Fact]
    public void Conversation_search_finds_old_talk_by_terms()
    {
        var store = new ConversationStore(_convo);
        store.Append("user", "the band schedule changed, practice is now Thursdays");
        store.Append("assistant", "Noted.");
        store.Append("user", "also the shop wifi password is bluefox42");

        var band = store.Search("band schedule", 5);
        Assert.Single(band);
        Assert.Contains("Thursdays", band[0].Text);

        var wifi = store.Search("wifi password", 5);
        Assert.Contains("bluefox42", wifi[0].Text);

        Assert.Empty(store.Search("nonexistent topic", 5));
    }

    [Fact]
    public void Conversation_clear_wipes_it()
    {
        var store = new ConversationStore(_convo);
        store.Append("user", "hi");
        store.Clear();
        Assert.Empty(new ConversationStore(_convo).LoadRecent(10));
    }

    public void Dispose()
    {
        try { File.Delete(_mem); } catch { }
        try { File.Delete(_convo); } catch { }
    }
}
