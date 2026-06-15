using Aegis.Core.Memory;

namespace Aegis.Tests;

public class MemoryV2Tests : IDisposable
{
    private readonly string _dbPath = Path.Combine(Path.GetTempPath(), $"aegis-v2-{Guid.NewGuid():N}.db");
    private readonly MemoryStore _memory;

    public MemoryV2Tests() => _memory = new MemoryStore(_dbPath);

    [Fact]
    public void Forget_removes_an_alias() // TASK-17b: inspectable + deletable
    {
        _memory.SetAlias("the tracker", "Clean Aim Tracker");
        var removed = _memory.Forget("the tracker");

        Assert.Contains("alias 'the tracker'", removed);
        Assert.Null(_memory.ResolveAlias("the tracker"));
    }

    [Fact]
    public void ClearAll_wipes_everything()
    {
        _memory.SetAlias("a", "b");
        _memory.SaveRoutine("r", ["mute"]);
        _memory.LogAction("launch_app", "x", true);
        _memory.ClearAll();

        Assert.Empty(_memory.GetAliases());
        Assert.Empty(_memory.ListRoutines());
        Assert.Empty(_memory.RecentActions());
    }

    [Fact]
    public void PruneActionLog_drops_rows_outside_retention()
    {
        _memory.LogAction("launch_app", "x", true);
        var pruned = _memory.PruneActionLog(0); // retention 0 days -> everything is old
        Assert.True(pruned >= 1);
        Assert.Empty(_memory.RecentActions());
    }

    [Fact]
    public void LaunchCounts_aggregates_by_app()
    {
        _memory.LogAction("launch_app", "Spotify", true);
        _memory.LogAction("launch_app", "Spotify", true);
        _memory.LogAction("launch_app", "Discord", true);

        var counts = _memory.LaunchCounts(30);
        Assert.Equal("Spotify", counts[0].App); // most frequent first
        Assert.Equal(2, counts[0].Count);
    }

    public void Dispose()
    {
        _memory.Dispose();
        if (File.Exists(_dbPath)) File.Delete(_dbPath);
    }
}

public class ProactiveRecallTests : IDisposable
{
    private readonly string _dbPath = Path.Combine(Path.GetTempPath(), $"aegis-pr-{Guid.NewGuid():N}.db");
    private readonly MemoryStore _memory;

    public ProactiveRecallTests()
    {
        _memory = new MemoryStore(_dbPath);
        for (var i = 0; i < 4; i++) _memory.LogAction("launch_app", "Obsidian", true);
    }

    [Fact]
    public void Disabled_never_volunteers() // verify: proactive OFF never volunteers
    {
        var pr = new ProactiveRecall(_memory) { Enabled = false };
        Assert.Null(pr.TryGetSuggestion());
    }

    [Fact]
    public void Enabled_offers_exactly_once_per_session() // verify: ON offers exactly once
    {
        var pr = new ProactiveRecall(_memory) { Enabled = true };
        var first = pr.TryGetSuggestion();
        var second = pr.TryGetSuggestion();

        Assert.NotNull(first);
        Assert.Contains("Obsidian", first);
        Assert.Null(second); // rate-limited to one per session
    }

    [Fact]
    public void Skips_apps_that_already_have_a_routine()
    {
        _memory.SaveRoutine("notes", ["open obsidian"]); // Obsidian now covered by a routine
        var pr = new ProactiveRecall(_memory) { Enabled = true };
        Assert.Null(pr.TryGetSuggestion());
    }

    public void Dispose()
    {
        _memory.Dispose();
        if (File.Exists(_dbPath)) File.Delete(_dbPath);
    }
}
