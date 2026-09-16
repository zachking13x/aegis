using Aegis.Core.Memory;
using Xunit;

namespace Aegis.Tests;

/// <summary>
/// The self-fixing loop's issue log: struggled turns are recorded (with a resolved flag), read back newest
/// first, bounded, resolvable, and wiped by ClearAll. Unlike lessons, issues are telemetry — NOT injected.
/// </summary>
public class IssueLogTests : IDisposable
{
    private readonly string _db = Path.Combine(Path.GetTempPath(), $"aegis-issue-{Guid.NewGuid():N}.db");

    [Fact]
    public void Recorded_issue_reads_back_newest_first()
    {
        using var m = new MemoryStore(_db);
        m.RecordIssue("update my schedule", "local model spiralled", "ollama", resolved: false);
        m.RecordIssue("open outlook", "local model's tool calls all failed", "ollama→claude", resolved: true);

        var all = m.GetIssues();
        Assert.Equal(2, all.Count);
        Assert.Equal("open outlook", all[0].Request);   // newest first
        Assert.True(all[0].Resolved);
        Assert.False(all[1].Resolved);
    }

    [Fact]
    public void Mark_resolved_flips_the_flag()
    {
        using var m = new MemoryStore(_db);
        var id = m.RecordIssue("what's eating my disk", "spiralled", "ollama", resolved: false);
        m.MarkIssueResolved(id);
        Assert.True(m.GetIssues()[0].Resolved);
        Assert.Equal(0, m.IssueCount(unresolvedOnly: true));
    }

    [Fact]
    public void Issue_count_can_filter_to_unresolved()
    {
        using var m = new MemoryStore(_db);
        m.RecordIssue("a", "f", "ollama", resolved: false);
        m.RecordIssue("b", "f", "ollama", resolved: true);
        Assert.Equal(2, m.IssueCount());
        Assert.Equal(1, m.IssueCount(unresolvedOnly: true));
    }

    [Fact]
    public void Log_is_bounded()
    {
        using var m = new MemoryStore(_db);
        for (var i = 0; i < 120; i++) m.RecordIssue($"req {i}", "f", "ollama", resolved: false);
        Assert.True(m.IssueCount() <= 80);
    }

    [Fact]
    public void ClearAll_wipes_issues()
    {
        using var m = new MemoryStore(_db);
        m.RecordIssue("x", "f", "ollama", resolved: false);
        m.ClearAll();
        Assert.Equal(0, m.IssueCount());
    }

    public void Dispose()
    {
        try { if (File.Exists(_db)) File.Delete(_db); } catch { }
    }
}
