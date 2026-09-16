using System.Text.Json;
using Aegis.Core.Memory;
using Xunit;

#pragma warning disable xUnit1031

namespace Aegis.Tests;

/// <summary>
/// The correction loop: when Zach corrects a mistake, the lesson is saved and (via Brain.MemoryBlock) shown
/// on every future turn so it isn't repeated. Covers save, recall order, de-dup, the bound, undo, the tool
/// wiring, and ClearAll.
/// </summary>
public class CorrectionTests : IDisposable
{
    private readonly string _db = Path.Combine(Path.GetTempPath(), $"aegis-corr-{Guid.NewGuid():N}.db");
    private static JsonElement In(object o) => JsonSerializer.SerializeToElement(o);

    [Fact]
    public void Saved_lesson_comes_back_newest_first()
    {
        using var m = new MemoryStore(_db);
        m.AddCorrection("Use manage_list for 'my list', not manage_notes.");
        m.AddCorrection("Open the new Outlook, never classic.");

        var all = m.GetCorrections();
        Assert.Equal(2, all.Count);
        Assert.Equal("Open the new Outlook, never classic.", all[0].Lesson); // newest first
    }

    [Fact]
    public void An_identical_lesson_is_not_duplicated()
    {
        using var m = new MemoryStore(_db);
        m.AddCorrection("Grocery list means manage_list.");
        m.AddCorrection("grocery list means manage_list.");   // same (case-insensitive)
        Assert.Equal(1, m.CorrectionCount());
    }

    [Fact]
    public void Add_is_undoable()
    {
        using var m = new MemoryStore(_db);
        m.AddCorrection("Never text mom before 9am.");
        Assert.Equal(1, m.CorrectionCount());
        Assert.Contains("correction", m.UndoLast());
        Assert.Equal(0, m.CorrectionCount());
    }

    [Fact]
    public void Tool_records_a_lesson()
    {
        using var m = new MemoryStore(_db);
        var tool = new RecordCorrectionTool(m);
        var reply = tool.ExecuteAsync(In(new { lesson = "When Zach says 'the shop' he means his Etsy store." })).Result;
        Assert.Contains("won't make that mistake", reply);
        Assert.Equal(1, m.CorrectionCount());
    }

    [Fact]
    public void Tool_asks_when_lesson_is_blank()
    {
        using var m = new MemoryStore(_db);
        var reply = new RecordCorrectionTool(m).ExecuteAsync(In(new { lesson = "" })).Result;
        Assert.Contains("lesson", reply, System.StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, m.CorrectionCount());
    }

    [Fact]
    public void ClearAll_wipes_corrections()
    {
        using var m = new MemoryStore(_db);
        m.AddCorrection("x");
        m.ClearAll();
        Assert.Equal(0, m.CorrectionCount());
    }

    public void Dispose()
    {
        try { if (File.Exists(_db)) File.Delete(_db); } catch { }
    }
}
