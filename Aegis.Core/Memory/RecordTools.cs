using System.Text.Json;
using Aegis.Core.Tools;

namespace Aegis.Core.Memory;

/// <summary>
/// Notes, decisions, and captured ideas — "capture this idea", "make a note that…", "we decided to go with
/// the linen supplier because they ship faster", and later "what did we decide about the fall collection?".
/// A decision's reasoning goes in the body so the "why" is recoverable. All local; adds/edits are undoable.
/// </summary>
public sealed class RecordTool(MemoryStore memory) : ITool
{
    public string Name => "manage_notes";
    public string Description =>
        "Save and recall Zach's notes, DECISIONS, and ideas (typed memory, all local). action: 'save' (kind " +
        "note|decision|idea + title; for a DECISION put the reasoning/why in body — 'we decided X because Y'); " +
        "'find' (search by query, optionally a kind — 'what did we decide about the fall collection?', 'find " +
        "my note about the packaging'); 'list' (recent, optionally a kind); 'remove' (by part of the title). " +
        "Use 'save' proactively when Zach makes a decision or says 'note that' / 'capture this' — don't wait to " +
        "be told to remember. Titles are short; bodies hold the detail.";
    public object InputSchema => new
    {
        type = "object",
        properties = new
        {
            action = new { type = "string", @enum = new[] { "save", "find", "list", "remove" } },
            kind = new { type = "string", @enum = new[] { "note", "decision", "idea" }, description = "What sort of record (default note)." },
            title = new { type = "string", description = "Short headline — for 'save', or the text to match for 'remove'." },
            body = new { type = "string", description = "The detail; for a decision, the reasoning/why." },
            tags = new { type = "string", description = "Optional comma-separated tags." },
            query = new { type = "string", description = "For 'find': what to search for." },
        },
        required = new[] { "action" },
    };

    public Task<string> ExecuteAsync(JsonElement input)
    {
        string Get(string p) => (input.TryGetProperty(p, out var v) ? v.GetString() : null)?.Trim() ?? "";
        var action = Get("action").ToLowerInvariant();
        var kindArg = Get("kind");
        string? kind = kindArg.Length > 0 ? kindArg : null;

        switch (action)
        {
            case "save":
            {
                var title = Get("title");
                var body = Get("body");
                if (title.Length == 0 && body.Length == 0) return Task.FromResult("What should I note down?");
                if (title.Length == 0) { title = body.Length > 60 ? body[..60] : body; body = ""; }
                memory.AddRecord(kind ?? "note", title, body, Get("tags"));
                var k = kind ?? "note";
                return Task.FromResult($"Saved that {k}: \"{title}\".");
            }

            case "find":
            {
                var query = Get("query");
                if (query.Length == 0) query = Get("title");
                var hits = memory.SearchRecords(query, kind, 8);
                if (hits.Count == 0)
                    return Task.FromResult($"I don't have a {kind ?? "note"} matching \"{query}\".");
                return Task.FromResult(string.Join("\n", hits.Select(Format)));
            }

            case "list":
            {
                var recent = memory.RecentRecords(kind, 10);
                if (recent.Count == 0) return Task.FromResult($"No {kind ?? "note"}s saved yet.");
                return Task.FromResult(string.Join("\n", recent.Select(Format)));
            }

            case "remove":
            {
                var title = Get("title");
                if (title.Length == 0) return Task.FromResult("Which one? Give me part of its title.");
                var removed = memory.RemoveRecords(title, kind);
                return Task.FromResult(removed.Count == 0
                    ? $"I didn't find a {kind ?? "note"} titled like \"{title}\"."
                    : $"Removed: {string.Join(", ", removed.Select(t => $"\"{t}\""))}.");
            }

            default:
                return Task.FromResult("I can save, find, list, or remove notes, decisions, and ideas.");
        }
    }

    private static string Format(MemoryStore.Rec r)
    {
        var when = r.Ts.ToLocalTime().ToString("MMM d, yyyy");
        var head = $"[{r.Kind}] {r.Title} ({when})";
        return r.Body.Length > 0 ? $"{head}\n   {r.Body}" : head;
    }
}
