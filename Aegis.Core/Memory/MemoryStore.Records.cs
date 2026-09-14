using Microsoft.Data.Sqlite;

namespace Aegis.Core.Memory;

/// <summary>
/// Typed, searchable memory — notes, decisions ("why we chose X"), and captured ideas. One table, one shape:
/// a kind + title + body (+ freeform tags). Adds and edits are undoable and back up with everything else.
/// </summary>
public sealed partial class MemoryStore
{
    public sealed record Rec(long Id, string Kind, string Title, string Body, string Tags, DateTime Ts, DateTime Updated);

    private const string RecCols = "rowid, kind, title, body, tags, ts, updated";
    private static Rec MapRec(SqliteDataReader r) => new(
        r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4),
        DateTime.Parse(r.GetString(5), null, System.Globalization.DateTimeStyles.RoundtripKind),
        DateTime.Parse(r.GetString(6), null, System.Globalization.DateTimeStyles.RoundtripKind));

    /// <summary>Save a note / decision / idea. kind is normalized to note|decision|idea. Returns the id.</summary>
    public long AddRecord(string kind, string title, string body, string tags = "")
    {
        var k = NormalizeKind(kind);
        var now = DateTime.UtcNow.ToString("o");
        Execute("INSERT INTO records(kind, title, body, tags, ts, updated) VALUES($1, $2, $3, $4, $5, $5)",
            k, title.Trim(), body.Trim(), tags.Trim(), now);
        var id = Query("SELECT last_insert_rowid()", r => r.GetInt64(0))[0];
        PushUndo($"saved a {k}: \"{Trunc(title)}\"", new { op = "row.delete", table = "records", id });
        Bump();
        return id;
    }

    /// <summary>Edit a record's title/body/tags (only the non-null fields). Undoable. False if id is gone.</summary>
    public bool UpdateRecord(long id, string? title = null, string? body = null, string? tags = null)
    {
        var e = GetRecord(id);
        if (e is null) return false;
        PushUndo($"changed the {e.Kind} \"{Trunc(e.Title)}\"",
            new { op = "row.restore", table = "records", id, cols = new { title = e.Title, body = e.Body, tags = e.Tags, updated = e.Updated.ToString("o") } });
        Execute("UPDATE records SET title = $2, body = $3, tags = $4, updated = $5 WHERE rowid = $1",
            id, (title ?? e.Title).Trim(), (body ?? e.Body).Trim(), (tags ?? e.Tags).Trim(), DateTime.UtcNow.ToString("o"));
        Bump();
        return true;
    }

    public Rec? GetRecord(long id) =>
        Query($"SELECT {RecCols} FROM records WHERE rowid = $1", MapRec, id).FirstOrDefault();

    /// <summary>Most recent records, optionally of one kind, newest first.</summary>
    public IReadOnlyList<Rec> RecentRecords(string? kind = null, int limit = 20) =>
        kind is null
            ? Query($"SELECT {RecCols} FROM records ORDER BY updated DESC LIMIT $1", MapRec, limit)
            : Query($"SELECT {RecCols} FROM records WHERE kind = $1 ORDER BY updated DESC LIMIT $2", MapRec, NormalizeKind(kind), limit);

    /// <summary>Search title/body/tags for every whitespace term (case-insensitive), newest first.</summary>
    public IReadOnlyList<Rec> SearchRecords(string query, string? kind = null, int limit = 10)
    {
        var terms = (query ?? "").ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var pool = RecentRecords(kind, 500);
        if (terms.Length == 0) return pool.Take(limit).ToList();
        return pool.Where(r =>
        {
            var hay = $"{r.Title}\n{r.Body}\n{r.Tags}".ToLowerInvariant();
            return terms.All(hay.Contains);
        }).Take(limit).ToList();
    }

    /// <summary>Delete records whose title matches (case-insensitive substring), optionally of one kind.
    /// Returns the titles removed.</summary>
    public IReadOnlyList<string> RemoveRecords(string titleNeedle, string? kind = null)
    {
        var needle = titleNeedle.Trim();
        if (needle.Length == 0) return [];
        var sql = kind is null
            ? "SELECT rowid, title FROM records WHERE title LIKE $1 COLLATE NOCASE"
            : "SELECT rowid, title FROM records WHERE title LIKE $1 COLLATE NOCASE AND kind = $2";
        var matches = kind is null
            ? Query(sql, r => (r.GetInt64(0), r.GetString(1)), $"%{needle}%")
            : Query(sql, r => (r.GetInt64(0), r.GetString(1)), $"%{needle}%", NormalizeKind(kind));
        foreach (var (rowid, _) in matches) ExecuteCount("DELETE FROM records WHERE rowid = $1", rowid);
        if (matches.Count > 0) Bump();
        return matches.Select(m => m.Item2).ToList();
    }

    public int RecordCount(string? kind = null) =>
        kind is null
            ? Query("SELECT COUNT(*) FROM records", r => r.GetInt32(0))[0]
            : Query("SELECT COUNT(*) FROM records WHERE kind = $1", r => r.GetInt32(0), NormalizeKind(kind))[0];

    private static string NormalizeKind(string kind)
    {
        var k = (kind ?? "").Trim().ToLowerInvariant();
        return k switch
        {
            "decision" or "decisions" or "decided" => "decision",
            "idea" or "ideas" => "idea",
            _ => "note",
        };
    }

    private static string Trunc(string s) => s.Length <= 50 ? s : s[..50] + "…";
}
