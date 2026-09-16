using Microsoft.Data.Sqlite;

namespace Aegis.Core.Memory;

/// <summary>
/// The correction loop's store — durable LESSONS learned when Zach corrects a mistake. Each is a short,
/// general rule ("Zach's grocery list is a LIST — use manage_list, not manage_notes"). These are injected
/// into every turn's context (see Brain.MemoryBlock) so the same slip isn't repeated. Newest first; a small
/// cap keeps the context lean. Adds are undoable, and near-duplicate lessons are de-duplicated.
/// </summary>
public sealed partial class MemoryStore
{
    public sealed record Correction(long Id, string Lesson, DateTime Created);

    private const int MaxCorrections = 40;

    /// <summary>Save a lesson from a correction. Returns its id. De-dupes an identical lesson (bumps it to
    /// newest instead of duplicating). Adds are undoable.</summary>
    public long AddCorrection(string lesson)
    {
        var text = lesson.Trim();
        if (text.Length == 0) return 0;

        // If we already learned this exact lesson, just refresh its timestamp (keep it near the top).
        var existing = Query("SELECT id FROM corrections WHERE lesson = $1 COLLATE NOCASE",
            r => r.GetInt64(0), text).FirstOrDefault();
        if (existing != 0)
        {
            Execute("UPDATE corrections SET created = $2 WHERE id = $1", existing, DateTime.UtcNow.ToString("o"));
            Bump();
            return existing;
        }

        Execute("INSERT INTO corrections(lesson, created) VALUES($1, $2)", text, DateTime.UtcNow.ToString("o"));
        var id = Query("SELECT last_insert_rowid()", r => r.GetInt64(0))[0];
        PushUndo($"learned a correction: \"{Shorten(text)}\"", new { op = "row.delete", table = "corrections", id });

        // Keep the list bounded so it never bloats the prompt.
        ExecuteCount("DELETE FROM corrections WHERE id NOT IN (SELECT id FROM corrections ORDER BY created DESC LIMIT $1)", MaxCorrections);
        Bump();
        return id;
    }

    public IReadOnlyList<Correction> GetCorrections(int limit = MaxCorrections) =>
        Query($"SELECT id, lesson, created FROM corrections ORDER BY created DESC LIMIT {Math.Clamp(limit, 1, MaxCorrections)}",
            r => new Correction(r.GetInt64(0), r.GetString(1),
                DateTime.Parse(r.GetString(2), null, System.Globalization.DateTimeStyles.RoundtripKind)));

    public IReadOnlyList<string> RemoveCorrections(string needle)
    {
        var n = needle.Trim();
        if (n.Length == 0) return [];
        var hits = Query("SELECT id, lesson FROM corrections WHERE lesson LIKE $1 COLLATE NOCASE",
            r => (r.GetInt64(0), r.GetString(1)), $"%{n}%");
        foreach (var (id, _) in hits) ExecuteCount("DELETE FROM corrections WHERE id = $1", id);
        if (hits.Count > 0) Bump();
        return hits.Select(h => h.Item2).ToList();
    }

    public int CorrectionCount() => Query("SELECT COUNT(*) FROM corrections", r => r.GetInt32(0))[0];

    private static string Shorten(string s) => s.Length <= 60 ? s : s[..60] + "…";
}
