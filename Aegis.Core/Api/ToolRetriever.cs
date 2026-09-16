namespace Aegis.Core.Api;

/// <summary>
/// Dynamic tool selection for a LOCAL model: instead of handing a 14B all ~100 tools (which makes it mis-pick
/// and hallucinate), embed every tool once and, per turn, return only the handful most relevant to what Zach
/// actually said — plus a small always-include core so memory/continuity never gets retrieved out. This is
/// the RAG-router that lets local reach ANY tool while only ever SEEING the few it needs. Falls back to null
/// (→ caller uses its static set) if the embed model isn't available, so a turn never breaks.
/// </summary>
public sealed class ToolRetriever(OllamaEmbedder embedder, IEnumerable<string> alwaysInclude)
{
    private readonly string[] _core = alwaysInclude.ToArray();
    private readonly SemaphoreSlim _initLock = new(1, 1);
    private (string Name, float[] Vec)[]? _toolVecs;
    private bool _initFailed;

    /// <summary>Top-k tools for the query (by cosine similarity) unioned with the always-include core, or null
    /// if embeddings aren't available (caller then falls back to its static allowlist).</summary>
    public async Task<HashSet<string>?> SelectAsync(
        IReadOnlyList<(string Name, string Text)> tools, string query, int k, CancellationToken ct = default)
    {
        await EnsureEmbeddedAsync(tools, ct);
        if (_toolVecs is null) return null;

        var q = await embedder.EmbedAsync(query, ct);
        if (q is null) return null;

        var set = _toolVecs
            .Select(t => (t.Name, Score: Cosine(q, t.Vec)))
            .OrderByDescending(x => x.Score)
            .Take(Math.Max(1, k))
            .Select(x => x.Name)
            .ToHashSet(StringComparer.Ordinal);

        foreach (var c in _core) set.Add(c);
        return set;
    }

    // Embed every tool once (name + description). Tools are fixed at startup, so this runs a single time.
    private async Task EnsureEmbeddedAsync(IReadOnlyList<(string Name, string Text)> tools, CancellationToken ct)
    {
        if (_toolVecs is not null || _initFailed) return;
        await _initLock.WaitAsync(ct);
        try
        {
            if (_toolVecs is not null || _initFailed) return;
            // Embed all tools in parallel (bounded) so the one-time warm-up is seconds, not a minute.
            using var gate = new SemaphoreSlim(8);
            var tasks = tools.Select(async t =>
            {
                await gate.WaitAsync(ct);
                try { return (t.Name, Vec: await embedder.EmbedAsync($"{t.Name}: {t.Text}", ct)); }
                finally { gate.Release(); }
            });
            var results = await Task.WhenAll(tasks);
            if (results.Any(r => r.Vec is null)) { _initFailed = true; return; } // embed model missing → fall back
            _toolVecs = results.Select(r => (r.Name, r.Vec!)).ToArray();
        }
        finally { _initLock.Release(); }
    }

    private static float Cosine(float[] a, float[] b)
    {
        var n = Math.Min(a.Length, b.Length);
        double dot = 0, na = 0, nb = 0;
        for (var i = 0; i < n; i++) { dot += a[i] * b[i]; na += a[i] * a[i]; nb += b[i] * b[i]; }
        return na == 0 || nb == 0 ? 0f : (float)(dot / (Math.Sqrt(na) * Math.Sqrt(nb)));
    }
}
