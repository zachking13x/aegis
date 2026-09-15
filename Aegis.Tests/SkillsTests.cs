using System.Text.Json;
using Aegis.Core.Memory;
using Xunit;

// These tools' ExecuteAsync bodies are synchronous (Task.FromResult), so reading .Result here can't
// deadlock — suppress the "don't block on tasks" analyzer.
#pragma warning disable xUnit1031

namespace Aegis.Tests;

/// <summary>
/// The learning backbone — procedural "skills" AEGIS records so it can recall and adapt how it did a task
/// instead of re-deriving it. Covers save/upsert/find ranking, use-tracking, recall marking, the two tools'
/// wiring, undo of adds and refinements, and that ClearAll wipes them.
/// </summary>
public class SkillsTests : IDisposable
{
    private readonly string _db = Path.Combine(Path.GetTempPath(), $"aegis-skills-{Guid.NewGuid():N}.db");
    private static JsonElement In(object o) => JsonSerializer.SerializeToElement(o);

    [Fact]
    public void Save_then_find_returns_the_steps()
    {
        using var m = new MemoryStore(_db);
        m.SaveSkill("build the Aegis solution", "build compile dotnet aegis", "1. dotnet build Aegis.slnx  2. run tests", "dev");

        var hit = m.FindSkills("how do I build aegis").Single();
        Assert.Equal("build the Aegis solution", hit.Name);
        Assert.Contains("dotnet build", hit.Steps);
    }

    [Fact]
    public void Saving_same_name_refines_in_place_not_duplicates()
    {
        using var m = new MemoryStore(_db);
        m.SaveSkill("open snhu", "snhu login school", "web_search for SNHU login URL then open_url");
        m.SaveSkill("open snhu", "snhu login school", "open_url https://my.snhu.edu directly (URL now known)");

        Assert.Equal(1, m.SkillCount());
        Assert.Contains("my.snhu.edu", m.GetSkill("open snhu")!.Steps);
    }

    [Fact]
    public void Find_ranks_most_used_first()
    {
        using var m = new MemoryStore(_db);
        m.SaveSkill("skill a", "deploy release", "steps a");
        m.SaveSkill("skill b", "deploy release", "steps b");
        m.MarkSkillUsed("skill b");
        m.MarkSkillUsed("skill b");

        var hits = m.FindSkills("deploy release");
        Assert.Equal("skill b", hits[0].Name);   // proven skill ranks ahead
    }

    [Fact]
    public void Find_matches_on_meaningful_terms_and_ignores_filler()
    {
        using var m = new MemoryStore(_db);
        m.SaveSkill("package msix", "package msix store publish", "makeappx then sign");

        Assert.Single(m.FindSkills("how should I package the msix"));  // filler dropped, terms hit
        Assert.Single(m.FindSkills("package the store build"));         // partial overlap still recalls
        Assert.Empty(m.FindSkills("brew some coffee"));                 // no meaningful overlap → nothing
    }

    [Fact]
    public void Remember_tool_saves_and_recall_tool_returns_and_marks_used()
    {
        using var m = new MemoryStore(_db);
        var remember = new RememberSkillTool(m);
        var recall = new RecallSkillTool(m);

        Assert.Contains("Learned", remember.ExecuteAsync(In(new { name = "add a tool", steps = "1. write ITool  2. register in AegisServices + Program" })).Result);
        Assert.Contains("Refined", remember.ExecuteAsync(In(new { name = "add a tool", steps = "1. write ITool  2. register in both hosts  3. add a test" })).Result);

        var result = recall.ExecuteAsync(In(new { query = "how to add a tool" })).Result;
        Assert.Contains("register in both hosts", result);
        Assert.Equal(1, m.GetSkill("add a tool")!.Uses);    // recall counted as a use
    }

    [Fact]
    public void Recall_with_no_match_tells_the_model_to_work_it_out()
    {
        using var m = new MemoryStore(_db);
        var result = new RecallSkillTool(m).ExecuteAsync(In(new { query = "something never seen" })).Result;
        Assert.Contains("No saved skill", result);
    }

    [Fact]
    public void Undo_reverses_an_add_then_a_refine()
    {
        using var m = new MemoryStore(_db);
        m.SaveSkill("brew coffee", "coffee", "grind then pour");
        m.SaveSkill("brew coffee", "coffee", "grind, bloom 30s, then pour");   // refine
        Assert.Contains("bloom", m.GetSkill("brew coffee")!.Steps);

        Assert.Contains("changed", m.UndoLast());            // undo the refine
        Assert.Equal("grind then pour", m.GetSkill("brew coffee")!.Steps);

        Assert.Contains("learned", m.UndoLast());            // undo the add
        Assert.Null(m.GetSkill("brew coffee"));
    }

    [Fact]
    public void ClearAll_wipes_skills()
    {
        using var m = new MemoryStore(_db);
        m.SaveSkill("x", "x", "x");
        m.ClearAll();
        Assert.Equal(0, m.SkillCount());
    }

    public void Dispose()
    {
        try { if (File.Exists(_db)) File.Delete(_db); } catch { /* temp file */ }
    }
}
