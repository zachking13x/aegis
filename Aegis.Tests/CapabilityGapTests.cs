using System.Text.Json;
using Aegis.Core.Dev;
using Aegis.Core.Memory;

namespace Aegis.Tests;

/// <summary>
/// "Why couldn't Aegis teach itself that?" — a clean "no tool for that" must leave a record (gap), repeat asks
/// count up instead of duplicating, a drafted plan sticks to the gap, and Marvin building its OWN repo targets
/// the test project so it doesn't fail on the live app's locked DLLs.
/// </summary>
public class CapabilityGapTests : IDisposable
{
    private readonly string _dbPath = Path.Combine(Path.GetTempPath(), $"aegis-gap-{Guid.NewGuid():N}.db");
    private readonly MemoryStore _memory;
    private readonly CapabilityGapTool _tool;

    public CapabilityGapTests()
    {
        _memory = new MemoryStore(_dbPath);
        _tool = new CapabilityGapTool(_memory);
    }

    public void Dispose()
    {
        _memory.Dispose();
        try { File.Delete(_dbPath); } catch { }
    }

    private string Run(object args) => _tool.ExecuteAsync(JsonSerializer.SerializeToElement(args)).Result;

    [Fact]
    public void Logging_a_gap_records_it_and_tells_the_model_to_offer_a_fix()
    {
        var reply = Run(new { action = "log", capability = "auto-add holidays", request = "calendar should show holidays" });
        Assert.Contains("offer to draft", reply);
        var gap = Assert.Single(_memory.GetGaps());
        Assert.Equal(("auto-add holidays", "open", 1), (gap.Capability, gap.Status, gap.Asks));
    }

    [Fact]
    public void Repeat_asks_bump_the_count_instead_of_duplicating()
    {
        Run(new { action = "log", capability = "Auto-add holidays", request = "first" });
        var reply = Run(new { action = "log", capability = "auto-add HOLIDAYS", request = "second" });
        Assert.Contains("2 times", reply);
        var gap = Assert.Single(_memory.GetGaps());
        Assert.Equal((2, "second"), (gap.Asks, gap.Request));
    }

    [Fact]
    public void Proposed_plan_sticks_and_closing_hides_it_from_the_open_list()
    {
        var (id, _) = _memory.RecordGap("x", "y");
        Assert.Contains("Plan saved", Run(new { action = "propose", id, plan = "Add Holidays.cs; overlay in GetSchedule; tests." }));
        Assert.Contains("Holidays.cs", Run(new { action = "show", id }));
        Assert.Equal("proposed", _memory.GetGap(id)!.Status);

        Assert.Contains("marked built", Run(new { action = "resolve", id, status = "built" }));
        Assert.Empty(_memory.GetGaps());
        // A built gap that's asked for again starts a fresh open gap (it regressed or wasn't enough).
        Assert.True(_memory.RecordGap("x", "again").IsNew);
    }

    [Fact]
    public void Resolve_rejects_non_closing_statuses_without_changing_anything()
    {
        var (id, _) = _memory.RecordGap("x", "y");
        Assert.Contains("must be built or dismissed", Run(new { action = "resolve", id, status = "open" }));
        Assert.Contains("must be built or dismissed", Run(new { action = "resolve", id = 999, status = "built" }));
        Assert.Equal("open", _memory.GetGap(id)!.Status);
    }

    [Fact]
    public void Building_its_own_repo_targets_the_test_project_not_the_locked_app()
    {
        var repo = Directory.CreateTempSubdirectory("aegis-selfbuild").FullName;
        try
        {
            Directory.CreateDirectory(Path.Combine(repo, "App.Tests"));
            File.WriteAllText(Path.Combine(repo, "App.Tests", "App.Tests.csproj"), "<Project />");
            var tc = new Toolchain("C#/.NET", "App.slnx", "dotnet", "build -clp:ErrorsOnly", "dotnet", "test --nologo");

            var self = ProjectToolchain.AvoidSelfLock(tc, repo, Path.Combine(repo, @"App\bin\Debug"));
            Assert.Equal($"build \"{Path.Combine("App.Tests", "App.Tests.csproj")}\" -clp:ErrorsOnly", self.BuildArgs);
            Assert.StartsWith("test \"", self.TestArgs);

            // Another repo (or a sibling folder whose name merely starts the same) is left alone.
            Assert.Same(tc, ProjectToolchain.AvoidSelfLock(tc, repo, @"C:\elsewhere\bin"));
            Assert.Same(tc, ProjectToolchain.AvoidSelfLock(tc, repo, repo + "Other\\bin"));
        }
        finally { Directory.Delete(repo, recursive: true); }
    }
}
