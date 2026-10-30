namespace Aegis.Core.Memory;

/// <summary>
/// What Zach likes on the wall: scenery videos ("scene", keyed by YouTube id, labelled with what he asked for) and
/// ambient art styles ("ambient", keyed by style). +1 = a favorite, -1 = never show it again. One row per thing, so
/// changing his mind just flips the verdict.
/// </summary>
public sealed partial class MemoryStore
{
    public sealed record WallTaste(string Kind, string Id, int Verdict, string? Label);

    public void SetWallTaste(string kind, string id, int verdict, string? label = null) =>
        Execute("INSERT INTO wall_taste(kind, id, verdict, label, updated) VALUES($1, $2, $3, $4, $5) " +
                "ON CONFLICT(kind, id) DO UPDATE SET verdict = $3, label = COALESCE($4, label), updated = $5",
            kind, id, Math.Sign(verdict), (object?)label ?? DBNull.Value, DateTime.UtcNow.ToString("o"));

    public IReadOnlyList<WallTaste> WallTastes(string kind, int verdict) =>
        Query("SELECT kind, id, verdict, label FROM wall_taste WHERE kind = $1 AND verdict = $2 ORDER BY updated DESC",
            r => new WallTaste(r.GetString(0), r.GetString(1), r.GetInt32(2), r.IsDBNull(3) ? null : r.GetString(3)), kind, Math.Sign(verdict));

    public HashSet<string> WallDislikes(string kind) => WallTastes(kind, -1).Select(t => t.Id).ToHashSet();
}
