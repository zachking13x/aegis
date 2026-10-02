using Microsoft.Data.Sqlite;

namespace Aegis.Core.Memory;

/// <summary>
/// Learning backbone — procedural "skills": how Marvin accomplished something, saved so it can recall and
/// adapt it next time instead of figuring it out cold. A skill is a name + trigger keywords + the steps/
/// approach (+ tags). Saving the same name UPSERTS (refines the skill). Unlike routines (zero-token router
/// command sequences), skills are brain-facing knowledge the model recalls while reasoning.
/// </summary>
public sealed partial class MemoryStore
{
    public sealed record Skill(long Id, string Name, string Keywords, string Steps, string Tags, int Uses, DateTime Created, DateTime LastUsed);

    private const string SkillCols = "id, name, keywords, steps, tags, uses, created, last_used";
    private static Skill MapSkill(SqliteDataReader r) => new(
        r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4), r.GetInt32(5),
        DateTime.Parse(r.GetString(6), null, System.Globalization.DateTimeStyles.RoundtripKind),
        DateTime.Parse(r.GetString(7), null, System.Globalization.DateTimeStyles.RoundtripKind));

    /// <summary>Save (or refine, by name) a skill. Returns its id. Adds are undoable.</summary>
    public long SaveSkill(string name, string keywords, string steps, string tags = "")
    {
        var n = name.Trim();
        var existing = GetSkill(n);
        var now = DateTime.UtcNow.ToString("o");
        if (existing is not null)
        {
            PushUndo($"changed the skill \"{n}\"",
                new { op = "row.restore", table = "skills", id = existing.Id, cols = new { keywords = existing.Keywords, steps = existing.Steps, tags = existing.Tags } });
            Execute("UPDATE skills SET keywords = $2, steps = $3, tags = $4 WHERE id = $1",
                existing.Id, keywords.Trim(), steps.Trim(), tags.Trim());
            Bump();
            return existing.Id;
        }
        Execute("INSERT INTO skills(name, keywords, steps, tags, uses, created, last_used) VALUES($1, $2, $3, $4, 0, $5, $5)",
            n, keywords.Trim(), steps.Trim(), tags.Trim(), now);
        var id = Query("SELECT last_insert_rowid()", r => r.GetInt64(0))[0];
        PushUndo($"learned the skill \"{n}\"", new { op = "row.delete", table = "skills", id });
        Bump();
        return id;
    }

    public Skill? GetSkill(string name) =>
        Query($"SELECT {SkillCols} FROM skills WHERE name = $1 COLLATE NOCASE", MapSkill, name.Trim()).FirstOrDefault();

    // Common filler dropped from a recall query so natural phrasing ("how do I build aegis") matches on the
    // words that carry meaning ("build", "aegis"), not the glue. Short tokens (≤2 chars) are dropped too.
    private static readonly HashSet<string> SkillStopWords = new(StringComparer.Ordinal)
        { "how", "the", "for", "and", "you", "your", "can", "did", "does", "with", "that", "this", "what", "when", "should", "would" };

    /// <summary>Skills relevant to the query, ranked by how many meaningful query terms they match (then by
    /// proven use, then recency) — so the brain can recall "have I done this before?" from a natural task
    /// description. The model itself judges whether a returned skill fits, so this errs toward recall.</summary>
    public IReadOnlyList<Skill> FindSkills(string query, int limit = 5)
    {
        var all = Query($"SELECT {SkillCols} FROM skills ORDER BY uses DESC, last_used DESC", MapSkill);
        var terms = (query ?? "").ToLowerInvariant()
            .Split(new[] { ' ', ',', '.', '?', '!', '\n', '\t', ';', ':' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(t => t.Length > 2 && !SkillStopWords.Contains(t))
            .Distinct()
            .ToArray();
        if (terms.Length == 0) return all.Take(limit).ToList();
        return all
            .Select(s =>
            {
                var hay = $"{s.Name}\n{s.Keywords}\n{s.Steps}\n{s.Tags}".ToLowerInvariant();
                return (Skill: s, Score: terms.Count(hay.Contains));
            })
            .Where(x => x.Score > 0)
            .OrderByDescending(x => x.Score)
            .ThenByDescending(x => x.Skill.Uses)
            .ThenByDescending(x => x.Skill.LastUsed)
            .Take(limit)
            .Select(x => x.Skill)
            .ToList();
    }

    public IReadOnlyList<Skill> AllSkills() =>
        Query($"SELECT {SkillCols} FROM skills ORDER BY uses DESC, last_used DESC", MapSkill);

    /// <summary>Record that a skill was used (bumps its use count + recency, so proven skills rank first).</summary>
    public void MarkSkillUsed(string name)
    {
        Execute("UPDATE skills SET uses = uses + 1, last_used = $2 WHERE name = $1 COLLATE NOCASE",
            name.Trim(), DateTime.UtcNow.ToString("o"));
    }

    public IReadOnlyList<string> RemoveSkills(string nameNeedle)
    {
        var n = nameNeedle.Trim();
        if (n.Length == 0) return [];
        var matches = Query("SELECT id, name FROM skills WHERE name LIKE $1 COLLATE NOCASE",
            r => (r.GetInt64(0), r.GetString(1)), $"%{n}%");
        foreach (var (id, _) in matches) ExecuteCount("DELETE FROM skills WHERE id = $1", id);
        if (matches.Count > 0) Bump();
        return matches.Select(m => m.Item2).ToList();
    }

    public int SkillCount() => Query("SELECT COUNT(*) FROM skills", r => r.GetInt32(0))[0];
}
