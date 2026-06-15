namespace Aegis.Core.Tools;

/// <summary>
/// TASK-26b: plain string scoring ONLY — no ML, no embeddings, no clever.
/// Shared by the local router and launch_app (26d: same data, two consumers).
/// Contract: exactly one match above threshold (or a clear winner) launches;
/// multiple comparable matches return candidates so the caller asks which.
/// </summary>
public static class FuzzyMatcher
{
    public const int LaunchThreshold = 75;
    private const int DominanceMargin = 15; // top beats second by this much -> still a winner

    private static readonly HashSet<string> StopWords =
        ["the", "a", "an", "app", "application", "launcher", "my"];

    public sealed record Match(string Name, int Score);

    public sealed record Result(Match? Winner, IReadOnlyList<Match> Candidates)
    {
        public bool IsAmbiguous => Winner is null && Candidates.Count > 1;
    }

    public static Result Resolve(string query, IEnumerable<string> names)
    {
        var scored = names
            .Select(n => new Match(n, Score(query, n)))
            .Where(m => m.Score > 0)
            .OrderByDescending(m => m.Score)
            .ThenBy(m => m.Name.Length) // tie-break: shorter name is the closer fit
            .ToList();

        var above = scored.Where(m => m.Score >= LaunchThreshold).ToList();

        if (above.Count == 1)
            return new Result(above[0], above);
        if (above.Count > 1)
        {
            // An exact hit or a clear lead still wins ("word" -> Word, not a
            // which-one question because WordPad also cleared the bar).
            if (above[0].Score == 100 && above[1].Score < 100)
                return new Result(above[0], above);
            if (above[0].Score - above[1].Score >= DominanceMargin)
                return new Result(above[0], above);
            return new Result(null, above.Take(3).ToList());
        }

        return new Result(null, scored.Where(m => m.Score >= 30).Take(3).ToList());
    }

    public static int Score(string query, string name)
    {
        var q = Normalize(query);
        var n = Normalize(name);
        if (q.Length == 0 || n.Length == 0) return 0;

        // Score both raw and stop-word-stripped forms, take the best:
        // "the epic app" -> "epic" -> prefix of "epic games launcher".
        var qs = StripStopWords(q);
        var ns = StripStopWords(n);
        return Math.Max(ScoreCore(q, n), qs.Length > 0 && ns.Length > 0 ? ScoreCore(qs, ns) : 0);
    }

    private static int ScoreCore(string q, string n)
    {
        if (n == q) return 100;
        if (n.StartsWith(q, StringComparison.Ordinal)) return 90;
        if (n.Contains(q, StringComparison.Ordinal)) return 82;

        var queryTokens = q.Split(' ');
        var nameTokens = n.Split(' ');

        if (queryTokens.All(t => nameTokens.Any(w => w.StartsWith(t, StringComparison.Ordinal))))
            return 75;

        var overlap = queryTokens.Count(t => nameTokens.Any(w => w.StartsWith(t, StringComparison.Ordinal)));
        return overlap > 0 ? 30 + 30 * overlap / queryTokens.Length : 0;
    }

    public static string Normalize(string s) =>
        string.Join(' ', new string([.. s.ToLowerInvariant().Select(c => char.IsLetterOrDigit(c) ? c : ' ')])
            .Split(' ', StringSplitOptions.RemoveEmptyEntries));

    private static string StripStopWords(string normalized)
    {
        var kept = normalized.Split(' ').Where(t => !StopWords.Contains(t)).ToArray();
        return kept.Length > 0 ? string.Join(' ', kept) : normalized;
    }
}
