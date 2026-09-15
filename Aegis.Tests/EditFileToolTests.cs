using System.Text.Json;
using Aegis.Core;
using Aegis.Core.Confirm;
using Aegis.Core.Memory;
using Aegis.Core.Tools;
using Xunit;

#pragma warning disable xUnit1031

namespace Aegis.Tests;

/// <summary>
/// Surgical edits — edit_file swaps an exact snippet and leaves the rest of the file intact, gated. Covers
/// the happy path, uniqueness enforcement (no silent wrong-hit), missing-text, replace_all, gate-cancel
/// (no write), and the PathGuard boundary (won't edit AEGIS's own protected data even with approval).
/// </summary>
public class EditFileToolTests : IDisposable
{
    private readonly string _db = Path.Combine(Path.GetTempPath(), $"aegis-edit-{Guid.NewGuid():N}.db");
    private readonly string _file = Path.Combine(Path.GetTempPath(), $"aegis-edit-{Guid.NewGuid():N}.cs");
    private readonly MemoryStore _memory;

    public EditFileToolTests() => _memory = new MemoryStore(_db);

    private static JsonElement In(object o) => JsonSerializer.SerializeToElement(o);
    private ConfirmationGate Approving => new(_memory, (p, _) => Task.FromResult(new ConfirmOutcome(ConfirmDecision.Approved, p)));
    private ConfirmationGate Cancelling => new(_memory, (p, _) => Task.FromResult(new ConfirmOutcome(ConfirmDecision.Cancelled, p)));

    [Fact]
    public async Task Replaces_an_exact_unique_snippet()
    {
        File.WriteAllText(_file, "int x = 1;\nint y = 2;\n");
        var tool = new EditFileTool(Approving);
        var result = await tool.ExecuteAsync(In(new { path = _file, old_string = "int y = 2;", new_string = "int y = 42;" }));
        Assert.Contains("Edited", result);
        Assert.Equal("int x = 1;\nint y = 42;\n", File.ReadAllText(_file));
    }

    [Fact]
    public async Task Refuses_an_ambiguous_match_and_leaves_the_file_untouched()
    {
        File.WriteAllText(_file, "a\na\n");
        var tool = new EditFileTool(Approving);
        var result = await tool.ExecuteAsync(In(new { path = _file, old_string = "a", new_string = "b" }));
        Assert.Contains("appears 2 times", result);
        Assert.Equal("a\na\n", File.ReadAllText(_file));      // nothing changed
    }

    [Fact]
    public async Task Replace_all_changes_every_occurrence()
    {
        File.WriteAllText(_file, "a\na\n");
        var tool = new EditFileTool(Approving);
        var result = await tool.ExecuteAsync(In(new { path = _file, old_string = "a", new_string = "b", replace_all = true }));
        Assert.Contains("2 occurrences", result);
        Assert.Equal("b\nb\n", File.ReadAllText(_file));
    }

    [Fact]
    public async Task Missing_text_is_reported_not_written()
    {
        File.WriteAllText(_file, "hello world");
        var tool = new EditFileTool(Approving);
        var result = await tool.ExecuteAsync(In(new { path = _file, old_string = "goodbye", new_string = "x" }));
        Assert.Contains("isn't in", result);
        Assert.Equal("hello world", File.ReadAllText(_file));
    }

    [Fact]
    public async Task Cancelled_gate_does_not_write()
    {
        File.WriteAllText(_file, "keep me");
        var tool = new EditFileTool(Cancelling);
        var result = await tool.ExecuteAsync(In(new { path = _file, old_string = "keep me", new_string = "changed" }));
        Assert.Contains("Cancelled", result);
        Assert.Equal("keep me", File.ReadAllText(_file));     // untouched
    }

    [Fact]
    public async Task Refuses_a_protected_path_even_when_approved()
    {
        var protectedPath = Path.Combine(AegisPaths.DataDir, "memory.db");
        var tool = new EditFileTool(Approving);
        var result = await tool.ExecuteAsync(In(new { path = protectedPath, old_string = "x", new_string = "y" }));
        Assert.Contains("protected location", result);
    }

    [Fact]
    public async Task Identical_strings_are_a_no_op_error()
    {
        File.WriteAllText(_file, "same");
        var tool = new EditFileTool(Approving);
        var result = await tool.ExecuteAsync(In(new { path = _file, old_string = "same", new_string = "same" }));
        Assert.Contains("identical", result);
    }

    public void Dispose()
    {
        _memory.Dispose();
        try { File.Delete(_db); } catch { }
        try { File.Delete(_file); } catch { }
    }
}
