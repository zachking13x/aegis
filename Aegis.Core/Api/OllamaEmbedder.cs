using System.Text;
using System.Text.Json;

namespace Aegis.Core.Api;

/// <summary>
/// Local text embeddings via Ollama (nomic-embed-text) for the tool picker. Tool vectors are computed once and
/// cached; only the per-turn query is embedded live (~tens of ms). Returns null on any failure so the caller falls
/// back to trigger phrases alone rather than breaking a turn. (Restored from git cf15505^; now on /api/embed, which
/// batches, and with nomic's task prefixes, which noticeably sharpen query-vs-document matching.)
/// </summary>
public sealed class OllamaEmbedder(string model = "nomic-embed-text", string baseUrl = OllamaUrl.Default)
{
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(60) };
    private readonly Uri _endpoint = new(new Uri(OllamaUrl.Normalize(baseUrl)), "/api/embed");

    public Task<float[][]?> EmbedDocumentsAsync(IReadOnlyList<string> texts, CancellationToken ct = default) =>
        EmbedAsync(texts.Select(t => "search_document: " + t).ToList(), ct);

    public async Task<float[]?> EmbedQueryAsync(string text, CancellationToken ct = default) =>
        (await EmbedAsync(["search_query: " + text], ct))?[0];

    private async Task<float[][]?> EmbedAsync(IReadOnlyList<string> inputs, CancellationToken ct)
    {
        try
        {
            var req = JsonSerializer.Serialize(new { model, input = inputs, keep_alive = "30m" });
            using var content = new StringContent(req, Encoding.UTF8, "application/json");
            using var resp = await _http.PostAsync(_endpoint, content, ct);
            if (!resp.IsSuccessStatusCode) return null;
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
            if (!doc.RootElement.TryGetProperty("embeddings", out var arr) || arr.GetArrayLength() != inputs.Count) return null;
            return arr.EnumerateArray().Select(v => v.EnumerateArray().Select(x => (float)x.GetDouble()).ToArray()).ToArray();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception) { return null; } // embed model missing / Ollama down → caller degrades to triggers
    }

    public static float Cosine(float[] a, float[] b)
    {
        var n = Math.Min(a.Length, b.Length);
        double dot = 0, na = 0, nb = 0;
        for (var i = 0; i < n; i++) { dot += a[i] * b[i]; na += a[i] * a[i]; nb += b[i] * b[i]; }
        return na == 0 || nb == 0 ? 0f : (float)(dot / (Math.Sqrt(na) * Math.Sqrt(nb)));
    }
}
