using Aegis.Core.Api;
using Aegis.Core.Tools;

namespace Aegis.Core.Routing;

public static class ToolPickers
{
    public static IToolPicker Default(string baseUrl = OllamaUrl.Default) =>
        new HybridToolPicker(new OllamaEmbedder(baseUrl: baseUrl));
}

/// <summary>
/// Layer 1 (until the fine-tuned picker lands): trigger phrases GUARANTEE the obvious tool gets in; local embeddings
/// rank everything by meaning to fill the rest; the result is capped so the model only ever sees a focused handful.
/// Score = trigger hits (strong, deterministic) + cosine similarity (soft). Embeddings down → triggers alone.
/// </summary>
public sealed class HybridToolPicker(OllamaEmbedder embedder, int maxTools = 8) : IToolPicker
{
    private const float TriggerWeight = 0.35f;  // one trigger hit ≈ a strong similarity edge, two clearly win
    private readonly SemaphoreSlim _init = new(1, 1);
    private Dictionary<string, float[]>? _vectors;
    private bool _embedFailed;
    private DateTime _failedAt;

    public async Task<IReadOnlySet<string>> PickAsync(string utterance, IReadOnlyList<ITool> all, CancellationToken ct)
    {
        var scores = all.ToDictionary(t => t.Name, _ => 0f, StringComparer.Ordinal);
        foreach (var (tool, n) in ToolTriggers.Hits(utterance))
            if (scores.ContainsKey(tool)) scores[tool] += TriggerWeight * Math.Min(n, 3);

        if (await VectorsAsync(all, ct) is { } vecs && await embedder.EmbedQueryAsync(utterance, ct) is { } q)
            foreach (var (name, v) in vecs)
                if (scores.ContainsKey(name)) scores[name] += OllamaEmbedder.Cosine(q, v);

        return scores.Where(kv => kv.Value > 0).OrderByDescending(kv => kv.Value)
            .Take(maxTools).Select(kv => kv.Key).ToHashSet(StringComparer.Ordinal);
    }

    // Embed every tool once (name + the opening of its description). A failed embed (Ollama still starting) is
    // retried after a minute rather than disabling similarity for the whole session.
    private async Task<Dictionary<string, float[]>?> VectorsAsync(IReadOnlyList<ITool> all, CancellationToken ct)
    {
        if (_vectors is not null && _vectors.Count == all.Count) return _vectors;
        if (_embedFailed && DateTime.UtcNow - _failedAt < TimeSpan.FromMinutes(1)) return null;
        await _init.WaitAsync(ct);
        try
        {
            if (_vectors is not null && _vectors.Count == all.Count) return _vectors;
            var docs = all.Select(t => $"{t.Name.Replace('_', ' ')}: {Opening(t.Description)}").ToList();
            var vecs = await embedder.EmbedDocumentsAsync(docs, ct);
            if (vecs is null) { (_embedFailed, _failedAt) = (true, DateTime.UtcNow); return null; }
            _embedFailed = false;
            return _vectors = all.Select((t, i) => (t.Name, vecs[i])).ToDictionary(x => x.Name, x => x.Item2, StringComparer.Ordinal);
        }
        finally { _init.Release(); }
    }

    private static string Opening(string d) => d.Length <= 400 ? d : d[..400];
}
