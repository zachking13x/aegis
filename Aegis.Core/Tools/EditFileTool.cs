using System.IO;
using System.Text.Json;
using Aegis.Core.Confirm;

namespace Aegis.Core.Tools;

/// <summary>
/// SEC3: a SURGICAL code edit — replace an exact snippet in a file, instead of rewriting the whole thing.
/// This is how the coding agent changes code correctly: find the exact text to change and swap it, so the
/// rest of the file is untouched (no accidental drops, no re-emitting a huge file). GATED like write_file
/// (shows the path + the before/after) and blocked in protected locations. old_string must appear EXACTLY
/// once unless replace_all is set, so an edit can't silently hit the wrong place.
/// </summary>
public sealed class EditFileTool(ConfirmationGate gate) : ITool
{
    public string Name => "edit_file";
    public string Description =>
        "Make a surgical edit to a text/code file: replace an exact snippet (old_string) with new_string, by " +
        "absolute path. Prefer this over write_file for changing existing code — it leaves the rest of the file " +
        "intact. old_string must match the file EXACTLY (including whitespace) and be UNIQUE unless replace_all " +
        "is true. Asks for confirmation, showing the before/after. Won't touch system files or Marvin's own data.";
    public object InputSchema => new
    {
        type = "object",
        properties = new
        {
            path = new { type = "string", description = "Absolute path to the file to edit" },
            old_string = new { type = "string", description = "Exact text to replace (must be unique unless replace_all)" },
            new_string = new { type = "string", description = "Replacement text (may be empty to delete old_string)" },
            replace_all = new { type = "boolean", description = "Replace every occurrence instead of requiring a unique match" },
        },
        required = new[] { "path", "old_string", "new_string" },
    };

    public async Task<string> ExecuteAsync(JsonElement input)
    {
        var path = (input.TryGetProperty("path", out var p) ? p.GetString() : null)?.Trim() ?? "";
        var oldStr = input.TryGetProperty("old_string", out var o) ? o.GetString() ?? "" : "";
        var newStr = input.TryGetProperty("new_string", out var n) ? n.GetString() ?? "" : "";
        var replaceAll = input.TryGetProperty("replace_all", out var ra) && ra.ValueKind == JsonValueKind.True;

        if (path.Length == 0) return "Which file should I edit?";
        if (oldStr.Length == 0) return "Give me the exact text to replace (old_string).";
        if (oldStr == newStr) return "old_string and new_string are identical — nothing to change.";
        if (!PathGuard.CanWrite(path, out var why)) return why;
        if (!File.Exists(path)) return $"No file at '{path}' to edit.";

        string content;
        try { content = File.ReadAllText(path); }
        catch (Exception ex) { return $"Couldn't read '{path}': {ex.Message}"; }

        var count = CountOccurrences(content, oldStr);
        if (count == 0) return $"That exact text isn't in {Path.GetFileName(path)} — check whitespace and try again.";
        if (count > 1 && !replaceAll)
            return $"That text appears {count} times in {Path.GetFileName(path)}. Add more context to make it unique, or set replace_all.";

        var updated = replaceAll ? content.Replace(oldStr, newStr) : ReplaceFirst(content, oldStr, newStr);

        var (approved, message, token) = await gate.RequireAsync(new ActionPayload(
            Kind: "edit_file",
            Title: $"Edit {Path.GetFileName(path)}",
            Fields:
            [
                new ActionField("Path", path),
                new ActionField("Replacing", count > 1 ? $"{count} occurrence(s)" : "1 occurrence"),
                new ActionField("Before", Snippet(oldStr)),
                new ActionField("After", Snippet(newStr)),
            ],
            Body: null));   // a source change is gated like write_file — desktop card; remote needs a tap
        if (!approved) return message;

        try { FileActions.Write(token!, path, updated); }
        catch (Exception ex) { return $"Edit failed: {ex.Message}"; }
        return $"Edited {path}" + (replaceAll && count > 1 ? $" ({count} occurrences)." : ".");
    }

    private static int CountOccurrences(string haystack, string needle)
    {
        int count = 0, i = 0;
        while ((i = haystack.IndexOf(needle, i, StringComparison.Ordinal)) >= 0) { count++; i += needle.Length; }
        return count;
    }

    private static string ReplaceFirst(string haystack, string needle, string replacement)
    {
        var i = haystack.IndexOf(needle, StringComparison.Ordinal);
        return i < 0 ? haystack : haystack[..i] + replacement + haystack[(i + needle.Length)..];
    }

    private static string Snippet(string s)
    {
        s = s.Replace("\r\n", "\n");
        if (s.Length > 200) s = s[..200] + "…";
        return s.Length == 0 ? "(empty — deletes the text)" : s;
    }
}
