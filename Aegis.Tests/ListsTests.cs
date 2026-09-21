using System.Text.Json;
using Aegis.Core.Memory;
using Xunit;

namespace Aegis.Tests;

public class ListsTests : IDisposable
{
    private readonly string _dbPath = Path.Combine(Path.GetTempPath(), $"aegis-lists-{Guid.NewGuid():N}.db");

    [Fact]
    public void Add_read_remove_persists_across_reopen()
    {
        using (var m = new MemoryStore(_dbPath))
        {
            Assert.True(m.AddListItem("grocery", "milk"));
            Assert.True(m.AddListItem("grocery", "eggs"));
            Assert.False(m.AddListItem("grocery", "Milk")); // duplicate (case-insensitive) skipped
        }

        using var reopened = new MemoryStore(_dbPath);
        Assert.Equal(new[] { "milk", "eggs" }, reopened.GetList("grocery")); // add-order preserved
        var removed = reopened.RemoveListItem("grocery", "MILK");            // case-insensitive remove
        Assert.Equal(new[] { "milk" }, removed);
        Assert.Equal(new[] { "eggs" }, reopened.GetList("grocery"));
    }

    [Fact]
    public void Multiple_named_lists_are_independent()
    {
        using var m = new MemoryStore(_dbPath);
        m.AddListItem("grocery", "bread");
        m.AddListItem("to-do", "finish CAT build");
        Assert.Equal(new[] { "grocery", "to-do" }, m.GetListNames());
        Assert.Equal(new[] { "finish CAT build" }, m.GetList("to-do"));
        Assert.Equal(2, m.ClearList("grocery") + m.ClearList("to-do"));
        Assert.Empty(m.GetListNames());
    }

    [Fact]
    public async Task Tool_adds_and_reads_back()
    {
        using var m = new MemoryStore(_dbPath);
        var tool = new ListsTool(m);

        await tool.ExecuteAsync(Json("""{ "action":"add", "list":"grocery", "item":"milk" }"""));
        await tool.ExecuteAsync(Json("""{ "action":"add", "list":"grocery", "item":"eggs" }"""));
        var read = await tool.ExecuteAsync(Json("""{ "action":"read", "list":"grocery" }"""));

        Assert.Contains("milk", read);
        Assert.Contains("eggs", read);

        var lists = await tool.ExecuteAsync(Json("""{ "action":"lists" }"""));
        Assert.Contains("grocery", lists);
    }

    [Fact]
    public async Task Tool_show_reads_the_list_AND_pops_it_on_screen()
    {
        using var m = new MemoryStore(_dbPath);
        var opened = false;
        var tool = new ListsTool(m, () => opened = true);
        await tool.ExecuteAsync(Json("""{ "action":"add", "list":"grocery", "item":"milk" }"""));

        var shown = await tool.ExecuteAsync(Json("""{ "action":"show", "list":"grocery" }"""));
        Assert.Contains("milk", shown);   // it reads the list back
        Assert.True(opened);              // AND it fired the "open on screen" hook

        // read pops too (robust to the model picking either action for "open my list")
        opened = false;
        await tool.ExecuteAsync(Json("""{ "action":"read", "list":"grocery" }"""));
        Assert.True(opened);
    }

    [Fact]
    public async Task Tool_remove_reports_miss()
    {
        using var m = new MemoryStore(_dbPath);
        var tool = new ListsTool(m);
        var miss = await tool.ExecuteAsync(Json("""{ "action":"remove", "list":"grocery", "item":"steak" }"""));
        Assert.Contains("didn't find", miss);
    }

    private static JsonElement Json(string s) => JsonDocument.Parse(s).RootElement;

    public void Dispose()
    {
        try { File.Delete(_dbPath); } catch { }
    }
}
