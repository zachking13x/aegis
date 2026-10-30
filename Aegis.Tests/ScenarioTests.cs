using Aegis.Core.Backup;
using Aegis.Core.Memory;
using Xunit;

namespace Aegis.Tests;

/// <summary>
/// Reliability acceptance suite — the everyday journeys AEGIS is now trusted with, written as plain-language
/// scenarios and run against the REAL stores. "Restart" is modelled by disposing a store and reopening a new
/// one over the same file, exactly as a relaunch does. These are the checks I used to run by hand after every
/// change; they're now repeatable, so a regression in schedule editing, persistence, undo, or backup/restore
/// fails a test instead of surfacing in daily use.
/// </summary>
public class ScenarioTests : IDisposable
{
    // A throwaway data dir standing in for %APPDATA%\Aegis, so a real memory.db lives where BackupService looks.
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"aegis-scn-{Guid.NewGuid():N}");
    private string Db => Path.Combine(_dir, "memory.db");
    private string Convo => Path.Combine(_dir, "conversation.json");

    public ScenarioTests() => Directory.CreateDirectory(_dir);

    [Fact]
    public void Add_a_shift_ask_tomorrow_correct_it_restart_ask_again()
    {
        var tomorrow = DateTime.Today.AddDays(1).ToString("yyyy-MM-dd");

        // I tell AEGIS my day tomorrow.
        using (var m = new MemoryStore(Db))
        {
            m.AddScheduleEvent(tomorrow, 540, "9:00 AM", "work 9-5");
            m.AddScheduleEvent(tomorrow, 1080, "6:00 PM", "gym");

            // "What's on tomorrow?" — both show.
            // (built-in holidays are overlaid on reads — ignore them so this doesn't fail the day before Halloween)
            var holidays = Aegis.Core.Schedule.Holidays.On(DateOnly.Parse(tomorrow));
            Assert.Equal(new[] { "work 9-5", "gym" }, m.GetSchedule(tomorrow).Select(e => e.Description).Except(holidays));

            // "Actually the gym was wrong, drop just that." — the correction must not nuke the day (the old bug).
            var removed = m.RemoveScheduleEvent(tomorrow, "gym");
            Assert.Equal(new[] { "gym" }, removed);
            Assert.Equal(new[] { "work 9-5" }, m.GetSchedule(tomorrow).Select(e => e.Description).Except(holidays));
        }

        // Restart the PC. Ask again — the corrected schedule survived.
        using (var m2 = new MemoryStore(Db))
            Assert.Equal(new[] { "work 9-5" }, m2.GetSchedule(tomorrow).Select(e => e.Description).Except(Aegis.Core.Schedule.Holidays.On(DateOnly.Parse(tomorrow))));
    }

    [Fact]
    public void A_fact_I_tell_AEGIS_survives_a_restart()
    {
        using (var m = new MemoryStore(Db)) m.SetPreference("coffee order", "flat white");
        using (var m2 = new MemoryStore(Db))
            Assert.Contains(("coffee order", "flat white"), m2.GetPreferences());
    }

    [Fact]
    public void AEGIS_saves_the_wrong_thing_and_I_take_it_back()
    {
        using var m = new MemoryStore(Db);
        m.SetPreference("anniversary", "June 2"); // wrong
        Assert.NotNull(m.UndoLast());
        Assert.DoesNotContain(m.GetPreferences(), p => p.Key == "anniversary");
    }

    [Fact]
    public void Our_conversation_is_remembered_and_searchable_after_a_restart()
    {
        var c = new ConversationStore(Convo);
        c.Append("user", "the shop wifi password is bluefox42");
        c.Append("assistant", "Noted.");

        // New session over the same file (a restart) can still find it weeks later.
        var reopened = new ConversationStore(Convo);
        var hits = reopened.Search("wifi password", 5);
        Assert.Contains("bluefox42", hits[0].Text);
    }

    [Fact]
    public void A_backup_survives_data_loss_and_a_restore_brings_everything_back()
    {
        var day = DateTime.Today.ToString("yyyy-MM-dd");

        // Real data: a schedule + a remembered fact.
        using (var m = new MemoryStore(Db))
        {
            m.AddScheduleEvent(day, 600, "10:00 AM", "dentist");
            m.SetPreference("kid name", "Jay");
        } // dispose → file handle released (as at a normal shutdown)

        // Back it up.
        var svc = new BackupService(_dir);
        var backup = svc.Create();
        Assert.Contains("memory.db", backup.Files);

        // Disaster: memory.db is lost.
        File.Delete(Db);
        Assert.False(File.Exists(Db));

        // Restore from the backup — staged, then applied at "boot" (before any store opens).
        svc.StageRestore(backup.Path);
        var applied = svc.ApplyPendingRestore();
        Assert.Contains("memory.db", applied);

        // Everything is back.
        using var restored = new MemoryStore(Db);
        Assert.Equal(new[] { "dentist" }, restored.GetSchedule(day).Select(e => e.Description));
        Assert.Contains(("kid name", "Jay"), restored.GetPreferences());
    }

    [Fact]
    public void Undo_after_a_restart_still_reverses_the_last_saved_change()
    {
        using (var m = new MemoryStore(Db))
        {
            m.SetPreference("coffee order", "flat white");
            m.SetPreference("coffee order", "black"); // overwrite
        }
        // Restart, then "undo that" — the journal persisted, so the prior value comes back.
        using (var m2 = new MemoryStore(Db))
        {
            var label = m2.UndoLast();
            Assert.NotNull(label);
            Assert.Contains(("coffee order", "flat white"), m2.GetPreferences());
        }
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }
}
