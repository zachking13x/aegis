using Aegis.Core.Api;
using Aegis.Core.Briefing;
using Aegis.Core.Diag;
using Aegis.Core.FocusLens;
using Aegis.Core.Memory;
using Aegis.Core.Tools;
using Microsoft.Data.Sqlite;

namespace Aegis.Tests;

public class BriefingComposerTests : IDisposable
{
    private readonly string _tmp = Path.Combine(Path.GetTempPath(), "brief_" + Guid.NewGuid().ToString("N"));
    private readonly List<IDisposable> _disposables = [];

    private BriefingComposer Build(bool seedFocusToday)
    {
        Directory.CreateDirectory(_tmp);
        var hw = new HardwareMonitor(); _disposables.Add(hw);
        var diag = new DiagnosticsStore(Path.Combine(_tmp, "diag.db")); _disposables.Add(diag);
        var mem = new MemoryStore(Path.Combine(_tmp, "mem.db")); _disposables.Add(mem);
        var usage = new UsageLogger(_tmp);

        var flPath = Path.Combine(_tmp, "focuslens.db");
        if (seedFocusToday)
        {
            using var c = new SqliteConnection($"Data Source={flPath}");
            c.Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = @"CREATE TABLE DailySummaries (Id INTEGER PRIMARY KEY, Date TEXT UNIQUE,
                TotalSeconds INT, ProductiveSeconds INT, DistractingSeconds INT, NeutralSeconds INT,
                FocusScore INT, SwitchCount INT, DeepWorkBlocks INT, DeepWorkSeconds INT);
                INSERT INTO DailySummaries VALUES (1,'" + DateTime.Now.ToString("yyyy-MM-dd") + @"',28800,18000,5400,5400,70,30,2,7200);";
            cmd.ExecuteNonQuery();
        }
        var focus = new FocusLensReader(flPath);
        return new BriefingComposer(hw, diag, mem, usage, focus);
    }

    [Fact]
    public void Composes_three_sections_with_focus_data()
    {
        var b = Build(seedFocusToday: true).Compose("morning");

        Assert.Equal(3, b.Sections.Count);
        Assert.Equal(new[] { "PC", "MARVIN", "FOCUS" }, b.Sections.Select(s => s.Title).ToArray());
        Assert.Contains(b.Sections.Single(s => s.Title == "FOCUS").Lines, l => l.Contains("Focus score 70"));
        Assert.StartsWith("Morning.", b.Spoken);
        Assert.Contains("Focus score 70", b.Spoken);
    }

    [Fact]
    public void Degrades_gracefully_when_focuslens_absent()
    {
        var b = Build(seedFocusToday: false).Compose("evening");

        // FocusLens section still present, just says it has nothing; PC + AEGIS still reported.
        Assert.Equal(3, b.Sections.Count);
        Assert.Contains(b.Sections.Single(s => s.Title == "FOCUS").Lines, l => l.Contains("FocusLens"));
        Assert.StartsWith("Evening wrap-up.", b.Spoken);
        Assert.Contains(b.Sections, s => s.Title == "PC" && s.Lines.Count > 0); // PC unaffected
    }

    public void Dispose()
    {
        foreach (var d in _disposables) try { d.Dispose(); } catch { }
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(_tmp, recursive: true); } catch { }
    }
}
