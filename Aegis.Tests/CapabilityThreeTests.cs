using System.Text.Json;
using Aegis.Core.Confirm;
using Aegis.Core.Memory;
using Aegis.Core.Tools;
using Xunit;

#pragma warning disable xUnit1031

namespace Aegis.Tests;

/// <summary>
/// Capability #3 — "open a file on my computer and edit it" from the phone, plus app install/uninstall.
/// locate_file resolves a fuzzy name to an absolute PATH (the link that lets read_file → edit_file work);
/// uninstall_app refuses AEGIS/Windows and asks for an empty name before any winget call. The gated winget
/// paths are exercised live, not here.
/// </summary>
public class CapabilityThreeTests : IDisposable
{
    private readonly string _db = Path.Combine(Path.GetTempPath(), $"aegis-c3-{Guid.NewGuid():N}.db");
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"aegis-c3-root-{Guid.NewGuid():N}");
    private readonly MemoryStore _memory;

    public CapabilityThreeTests()
    {
        Directory.CreateDirectory(_root);
        _memory = new MemoryStore(_db);
    }

    private static JsonElement In(object o) => JsonSerializer.SerializeToElement(o);

    private LocateFileTool Locator()
    {
        var index = new FileIndex(() => new[] { _root });
        index.Rebuild();
        return new LocateFileTool(index);
    }

    [Fact]
    public async Task Locate_returns_the_absolute_path_for_editing_without_opening()
    {
        var file = Path.Combine(_root, "quarterlyreport.md");
        File.WriteAllText(file, "# draft");
        var result = await Locator().ExecuteAsync(In(new { query = "quarterlyreport" }));
        Assert.Contains("Path:", result);
        Assert.Contains(file, result);              // the real path, so read_file/edit_file can use it
    }

    [Fact]
    public async Task Locate_reports_not_found_cleanly()
    {
        File.WriteAllText(Path.Combine(_root, "something.txt"), "x");
        var result = await Locator().ExecuteAsync(In(new { query = "zzz_nonexistent_file" }));
        Assert.Contains("couldn't find", result);
    }

    [Fact]
    public async Task Locate_asks_which_file_when_query_is_blank()
    {
        var result = await Locator().ExecuteAsync(In(new { query = "  " }));
        Assert.Contains("Which file", result);
    }

    [Fact]
    public async Task Uninstall_refuses_to_remove_aegis_itself_before_touching_winget()
    {
        var tool = new UninstallAppTool(new Aegis.Core.Tools.WingetUpdates(), new ConfirmationGate(_memory));
        var result = await tool.ExecuteAsync(In(new { name = "aegis" }));
        Assert.Contains("won't uninstall", result);
        Assert.Contains("Marvin itself or a Windows component", result);
    }

    [Fact]
    public async Task Uninstall_refuses_windows_components()
    {
        var tool = new UninstallAppTool(new Aegis.Core.Tools.WingetUpdates(), new ConfirmationGate(_memory));
        var result = await tool.ExecuteAsync(In(new { name = "Windows" }));
        Assert.Contains("won't uninstall", result);
    }

    [Fact]
    public async Task Uninstall_asks_for_a_name_when_blank()
    {
        var tool = new UninstallAppTool(new Aegis.Core.Tools.WingetUpdates(), new ConfirmationGate(_memory));
        var result = await tool.ExecuteAsync(In(new { name = "" }));
        Assert.Contains("Which app", result);
    }

    public void Dispose()
    {
        _memory.Dispose();
        try { File.Delete(_db); } catch { }
        try { Directory.Delete(_root, recursive: true); } catch { }
    }
}
