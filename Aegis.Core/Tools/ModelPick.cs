namespace Aegis.Core.Tools;

/// <summary>
/// Chooses WHICH 3D model to show. The search API ranks by its own relevance and the first hit is often a
/// diorama or a prop that merely mentions the subject ("dinosaur" → a jeep being chased), so taking result #1
/// blind is what makes a hologram arrive as the wrong thing. Scores the titles against what was asked for and
/// keeps the API's order as the tie-break.
/// </summary>
public static class ModelPick
{
    public sealed record Candidate(string Title, string Author, string Url);

    public static Candidate? Best(string query, IReadOnlyList<Candidate> candidates)
    {
        Candidate? best = null;
        var bestScore = int.MinValue;
        foreach (var c in candidates)                                   // first past the post: ties keep API order
        {
            var s = Score(query, c.Title);
            if (s > bestScore) { bestScore = s; best = c; }
        }
        return best;
    }

    /// <summary>How well a title answers the query. Higher is better; exposed for the tests.</summary>
    public static int Score(string query, string title)
    {
        var q = Words(query);
        var t = Words(title);
        if (q.Count == 0 || t.Count == 0) return 0;

        var score = 0;
        if (Same(q, t)) score += 100;                                   // "T-Rex" for "t rex" — exactly the thing
        var hits = q.Count(qw => t.Any(tw => Alike(qw, tw)));
        score += hits * 40;
        if (hits == q.Count && t.Count > q.Count) score += 10;          // all of it, plus a qualifier ("low poly")
        score -= Math.Max(0, t.Count - q.Count) * 3;                    // a long title is usually a scene, not the subject
        if (hits > 0 && Alike(q[0], t[0])) score += 8;                  // leads with the subject
        return score;
    }

    private static bool Same(List<string> a, List<string> b) =>
        a.Count == b.Count && !a.Where((w, i) => !Alike(w, b[i])).Any();

    // Loose enough for the plurals and spellings people actually type ("dinosaurs" ≈ "dinosaur").
    private static bool Alike(string a, string b) =>
        a == b || (a.Length > 3 && b == a.TrimEnd('s')) || (b.Length > 3 && a == b.TrimEnd('s'));

    private static List<string> Words(string s) =>
        new(string.Concat(s.Select(ch => char.IsLetterOrDigit(ch) ? char.ToLowerInvariant(ch) : ' '))
            .Split(' ', StringSplitOptions.RemoveEmptyEntries));
}
