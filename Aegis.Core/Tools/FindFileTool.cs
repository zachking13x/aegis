using System.Diagnostics;
using System.IO;
using System.Text.Json;

namespace Aegis.Core.Tools;

/// <summary>
/// TASK-SEARCH1: "open my resume", "find the budget spreadsheet", "open the screenshots folder".
/// Clear top match → opens it (non-destructive, no gate). Ambiguous → ONE clean question that ends
/// in "?" so the follow-up mic opens — never a list-dump.
/// </summary>
public sealed class FindFileTool : ITool
{
    private readonly FileIndex _index;
    public FindFileTool(FileIndex index) => _index = index;

    public string Name => "find_file";
    public string Description =>
        "Find and open a file or folder by fuzzy name match across the user's common folders (Desktop, " +
        "Documents, Downloads, Pictures, source/repos). Opening is non-destructive. Use for 'open my resume', " +
        "'find the budget spreadsheet', 'open the screenshots folder'. Set refresh=true to re-scan first if a " +
        "recent file isn't found.";
    public object InputSchema => new
    {
        type = "object",
        properties = new
        {
            query = new { type = "string", description = "Name or partial name of the file/folder to open" },
            refresh = new { type = "boolean", description = "Re-scan the index before searching (default false)" },
        },
        required = new[] { "query" },
    };

    public Task<string> ExecuteAsync(JsonElement input)
    {
        var query = input.TryGetProperty("query", out var q) ? q.GetString() ?? "" : "";
        if (string.IsNullOrWhiteSpace(query)) return Task.FromResult("What file should I look for?");

        if (input.TryGetProperty("refresh", out var r) && r.ValueKind == JsonValueKind.True)
            _index.Rebuild();
        else
            _index.EnsureFresh(TimeSpan.FromMinutes(30));

        var m = _index.Match(query);

        if (m.Winner is { } w)
        {
            try { Process.Start(new ProcessStartInfo(w.FullPath) { UseShellExecute = true }); }
            catch (Exception ex) { return Task.FromResult($"Found {w.Name} but couldn't open it: {ex.Message}"); }
            return Task.FromResult(w.IsDir ? $"Opening the {w.Name} folder." : $"Opening {w.Name}.");
        }

        if (m.Candidates.Count == 0)
            return Task.FromResult(
                $"I couldn't find anything matching '{query}' in your usual folders. Want me to re-scan and try again?");

        var names = m.Candidates.Select(Describe).ToArray();
        return names.Length == 2
            ? Task.FromResult($"Did you mean {names[0]} or {names[1]}?")
            : Task.FromResult($"A few things match '{query}': {string.Join(", ", names[..^1])}, or {names[^1]}. Which one?");
    }

    private static string Describe(FileIndex.Entry e)
    {
        var parent = Path.GetFileName(Path.GetDirectoryName(e.FullPath) ?? "");
        if (e.IsDir) return $"the {e.Name} folder";
        return parent.Length > 0 ? $"{e.Name} (in {parent})" : e.Name;
    }
}

/// <summary>
/// Resolve a file's absolute PATH by fuzzy name WITHOUT opening it — the missing link for "open this file on
/// my computer and add/change X" (from the phone or the desk). find_file opens for a human to look at;
/// locate_file hands the path back to Marvin so it can then read_file and edit_file/write_file it. Read-only.
/// A clear winner returns its path; genuinely comparable matches come back as a short numbered list to pick
/// from; nothing matched says so. Paths are the user's own filesystem — reported plainly.
/// </summary>
public sealed class LocateFileTool : ITool
{
    private readonly FileIndex _index;
    public LocateFileTool(FileIndex index) => _index = index;

    public string Name => "locate_file";
    public string Description =>
        "Find a file's absolute PATH by fuzzy name, WITHOUT opening it, so you can then read_file / edit_file / " +
        "write_file it. This is the first step for 'open <file> and add/change/fix X' — locate the path, read it, " +
        "then make the edit (which is gated). Returns the best-match path, or a short numbered list when several " +
        "match (ask which), or not-found. Set refresh=true to re-scan if a just-created file isn't found. Read-only.";
    public object InputSchema => new
    {
        type = "object",
        properties = new
        {
            query = new { type = "string", description = "Name or partial name of the file to locate" },
            refresh = new { type = "boolean", description = "Re-scan the index before searching (default false)" },
        },
        required = new[] { "query" },
    };

    public Task<string> ExecuteAsync(JsonElement input)
    {
        var query = input.TryGetProperty("query", out var q) ? q.GetString() ?? "" : "";
        if (string.IsNullOrWhiteSpace(query)) return Task.FromResult("Which file should I locate?");

        if (input.TryGetProperty("refresh", out var r) && r.ValueKind == JsonValueKind.True)
            _index.Rebuild();
        else
            _index.EnsureFresh(TimeSpan.FromMinutes(30));

        var m = _index.Match(query);

        if (m.Winner is { } w)
            return Task.FromResult($"{(w.IsDir ? "Folder" : "File")}: {w.Name}\nPath: {w.FullPath}");

        if (m.Candidates.Count == 0)
            return Task.FromResult($"I couldn't find a file matching '{query}' in your usual folders. Want me to re-scan?");

        var lines = m.Candidates.Select((e, i) => $"{i + 1}. {e.Name}  —  {e.FullPath}");
        return Task.FromResult($"A few things match '{query}' — which one?\n" + string.Join("\n", lines));
    }
}
