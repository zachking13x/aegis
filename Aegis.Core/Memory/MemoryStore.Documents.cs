namespace Aegis.Core.Memory;

/// <summary>
/// A log of documents Marvin has created for Zach (via write_document) — path, title, kind, when — so he can
/// pull them up and reopen them later (KNOWS tab → "Documents I made"). Newest first, bounded, de-duped by
/// path (re-writing the same file bumps it instead of duplicating).
/// </summary>
public sealed partial class MemoryStore
{
    public sealed record MadeDocument(long Id, string Path, string Title, string Kind, DateTime Created);

    private const int MaxDocuments = 60;

    /// <summary>Record a document Marvin just wrote. De-dupes on path (bumps its timestamp). Bounded.</summary>
    public void RecordDocument(string path, string title, string kind)
    {
        var p = path.Trim();
        if (p.Length == 0) return;

        var existing = Query("SELECT id FROM documents WHERE path = $1 COLLATE NOCASE", r => r.GetInt64(0), p).FirstOrDefault();
        if (existing != 0)
        {
            Execute("UPDATE documents SET created = $2, title = $3, kind = $4 WHERE id = $1",
                existing, DateTime.UtcNow.ToString("o"), title.Trim(), kind.Trim());
        }
        else
        {
            Execute("INSERT INTO documents(path, title, kind, created) VALUES($1, $2, $3, $4)",
                p, title.Trim(), kind.Trim(), DateTime.UtcNow.ToString("o"));
            ExecuteCount("DELETE FROM documents WHERE id NOT IN (SELECT id FROM documents ORDER BY created DESC LIMIT $1)", MaxDocuments);
        }
        Bump();
    }

    /// <summary>Documents Marvin made, newest first.</summary>
    public IReadOnlyList<MadeDocument> RecentDocuments(int limit = 20) =>
        Query($"SELECT id, path, title, kind, created FROM documents ORDER BY created DESC LIMIT {Math.Clamp(limit, 1, MaxDocuments)}",
            r => new MadeDocument(r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetString(3),
                DateTime.Parse(r.GetString(4), null, System.Globalization.DateTimeStyles.RoundtripKind)));

    public int DocumentCount() => Query("SELECT COUNT(*) FROM documents", r => r.GetInt32(0))[0];
}
