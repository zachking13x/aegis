using Aegis.Core.Memory;

namespace Aegis.Tests;

public class MemoryStoreTests : IDisposable
{
    private readonly string _dbPath = Path.Combine(Path.GetTempPath(), $"aegis-test-{Guid.NewGuid():N}.db");

    [Fact]
    public void Alias_survives_reopen() // TASK-17 verify: teach -> restart -> still resolves
    {
        using (var memory = new MemoryStore(_dbPath))
            memory.SetAlias("the tracker", "Clean Aim Tracker");

        using var reopened = new MemoryStore(_dbPath);
        Assert.Equal("Clean Aim Tracker", reopened.ResolveAlias("the tracker"));
        Assert.Equal("Clean Aim Tracker", reopened.ResolveAlias("The Tracker")); // case-insensitive
    }

    [Fact]
    public void Version_bumps_only_on_write()
    {
        using var memory = new MemoryStore(_dbPath);
        var v0 = memory.Version;
        memory.SetPreference("night volume", "25%");
        Assert.True(memory.Version > v0);

        var v1 = memory.Version;
        _ = memory.ResolveAlias("nothing"); // a read must not bump
        Assert.Equal(v1, memory.Version);
    }

    [Fact]
    public void Routine_round_trips()
    {
        using var memory = new MemoryStore(_dbPath);
        memory.SaveRoutine("dev session", ["open visual studio", "open spotify", "dnd on"]);

        var steps = memory.GetRoutine("dev session");
        Assert.NotNull(steps);
        Assert.Equal(3, steps!.Count);
        Assert.Equal("open visual studio", steps[0]);
    }

    [Fact]
    public void Action_log_is_recallable()
    {
        using var memory = new MemoryStore(_dbPath);
        memory.LogAction("launch_app", "Epic Games Launcher", ok: true);
        memory.LogAction("launch_app", "Spotify", ok: true);

        var hits = memory.Recall("epic");
        Assert.Contains("Epic Games Launcher", hits);
        Assert.DoesNotContain("Spotify", hits);
    }

    [Fact]
    public void Recall_misses_return_a_friendly_message()
    {
        using var memory = new MemoryStore(_dbPath);
        Assert.Contains("Nothing", memory.Recall("nonexistent"));
    }

    public void Dispose()
    {
        if (File.Exists(_dbPath)) File.Delete(_dbPath);
    }
}
