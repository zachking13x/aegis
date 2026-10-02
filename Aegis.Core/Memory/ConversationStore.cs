using System.Text.Json;

namespace Aegis.Core.Memory;

/// <summary>
/// Persists the running conversation (clean user/assistant text, no tool-call internals) to a small JSON
/// file so Marvin remembers what you talked about ACROSS restarts — not just within one session. Capped to
/// the most recent turns so it can't grow unbounded or blow up prompt cost. The brain seeds its history
/// from here on startup; each finished turn appends to it.
/// </summary>
public sealed class ConversationStore
{
    private const int Keep = 1500; // long archive (~months of chat) so old talk stays SEARCHABLE, not just recent
    private readonly string _path;
    private readonly object _lock = new();

    public ConversationStore(string? path = null) =>
        _path = path ?? System.IO.Path.Combine(AegisPaths.DataDir, "conversation.json");

    public sealed record Entry(string Role, string Text);

    /// <summary>Append one turn ("user"/"assistant"). Trims to the cap. Best-effort — never throws into a turn.</summary>
    public void Append(string role, string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        lock (_lock)
        {
            try
            {
                var list = LoadRaw();
                list.Add(new Entry(role, text.Length > 4000 ? text[..4000] : text.Trim()));
                if (list.Count > Keep) list = list.GetRange(list.Count - Keep, Keep);
                System.IO.File.WriteAllText(_path, JsonSerializer.Serialize(list));
            }
            catch { /* persistence is best-effort */ }
        }
    }

    /// <summary>The most recent <paramref name="n"/> entries, oldest-first — for seeding the brain's history.</summary>
    public IReadOnlyList<Entry> LoadRecent(int n)
    {
        lock (_lock)
        {
            var list = LoadRaw();
            var start = Math.Max(0, list.Count - n);
            return list.GetRange(start, list.Count - start);
        }
    }

    /// <summary>Search the whole archive for entries containing every whitespace-separated term (case-
    /// insensitive), most-recent first — so Marvin can look back ("what did I say about the band schedule?")
    /// without carrying the entire history in the prompt every turn.</summary>
    public IReadOnlyList<Entry> Search(string query, int limit)
    {
        var terms = (query ?? "").ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (terms.Length == 0) return [];
        lock (_lock)
        {
            var list = LoadRaw();
            var hits = new List<Entry>();
            for (var i = list.Count - 1; i >= 0 && hits.Count < limit; i--)
            {
                var lower = list[i].Text.ToLowerInvariant();
                if (terms.All(lower.Contains)) hits.Add(list[i]);
            }
            return hits;
        }
    }

    /// <summary>How many turns are archived — for the "what Marvin knows" view. Best-effort.</summary>
    public int Count { get { lock (_lock) return LoadRaw().Count; } }

    public void Clear()
    {
        lock (_lock)
        {
            try { if (System.IO.File.Exists(_path)) System.IO.File.Delete(_path); } catch { }
        }
    }

    private List<Entry> LoadRaw()
    {
        try
        {
            return System.IO.File.Exists(_path)
                ? JsonSerializer.Deserialize<List<Entry>>(System.IO.File.ReadAllText(_path)) ?? []
                : [];
        }
        catch { return []; }
    }
}
