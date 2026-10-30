namespace Aegis.Core.Memory;

/// <summary>
/// The wall's task board — a voice-driven kanban (to do / doing / done). Real data, not a drawing: "add X to
/// the board" from the couch, the phone or chat lands in the same three columns the wall draws.
/// </summary>
public sealed partial class MemoryStore
{
    public sealed record BoardCard(long Id, string Text, string Column, DateTime Updated);

    public static readonly string[] BoardColumns = ["todo", "doing", "done"];

    /// <summary>"in progress" / "to-do" / "finished" → the column key, or null.</summary>
    public static string? BoardColumn(string? spoken) => spoken?.Trim().ToLowerInvariant().Replace("-", " ") switch
    {
        "todo" or "to do" or "backlog" or "later" or "next" or "up next" => "todo",
        "doing" or "in progress" or "progress" or "now" or "active" or "working" or "working on" or "current" => "doing",
        "done" or "finished" or "complete" or "completed" or "shipped" => "done",
        _ => null,
    };

    public long BoardAdd(string text, string column = "todo")
    {
        var t = text.Trim();
        if (t.Length == 0) return 0;
        if (t.Length > 120) t = t[..120];
        Execute("INSERT INTO board(text, col, updated) VALUES($1, $2, $3)", t, BoardColumn(column) ?? "todo", DateTime.UtcNow.ToString("o"));
        return Query("SELECT last_insert_rowid()", r => r.GetInt64(0))[0];
    }

    public IReadOnlyList<BoardCard> BoardCards() =>
        Query("SELECT id, text, col, updated FROM board ORDER BY updated", r => new BoardCard(r.GetInt64(0), r.GetString(1),
            r.GetString(2), DateTime.Parse(r.GetString(3), null, System.Globalization.DateTimeStyles.RoundtripKind)));

    /// <summary>The card a spoken phrase means: exact text first, then the shortest card containing it (so
    /// "the wall" picks "build the wall", not "build the wall touch calibration").</summary>
    public BoardCard? BoardFind(string term)
    {
        var t = term.Trim().ToLowerInvariant();
        if (t.Length == 0) return null;
        var cards = BoardCards();
        return cards.FirstOrDefault(c => c.Text.Equals(t, StringComparison.OrdinalIgnoreCase))
            ?? cards.Where(c => c.Text.Contains(t, StringComparison.OrdinalIgnoreCase)).OrderBy(c => c.Text.Length).FirstOrDefault();
    }

    public BoardCard? BoardMove(string term, string column)
    {
        var col = BoardColumn(column);
        if (col is null || BoardFind(term) is not { } card) return null;
        Execute("UPDATE board SET col = $1, updated = $2 WHERE id = $3", col, DateTime.UtcNow.ToString("o"), card.Id);
        return card with { Column = col };
    }

    public BoardCard? BoardRemove(string term)
    {
        if (BoardFind(term) is not { } card) return null;
        Execute("DELETE FROM board WHERE id = $1", card.Id);
        return card;
    }

    /// <summary>Sweep the done column. Returns how many cards went.</summary>
    public int BoardClearDone() => ExecuteCount("DELETE FROM board WHERE col = 'done'");
}
