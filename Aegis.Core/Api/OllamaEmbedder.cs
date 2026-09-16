using System.Text;
using System.Text.Json;

namespace Aegis.Core.Api;

/// <summary>
/// Local text embeddings via Ollama (e.g. nomic-embed-text) for the tool retriever. One small vector per
/// call; tool vectors are computed once and cached, only the per-turn query is embedded live (~tens of ms).
/// Returns null on any failure so the caller can fall back to the static tool set rather than break a turn.
/// </summary>
public sealed class OllamaEmbedder
{
    private readonly HttpClient _http;
    private readonly string _model;
    private readonly Uri _endpoint;

    public OllamaEmbedder(string model, string baseUrl = "http://localhost:11434")
    {
        _model = model;
        _endpoint = new Uri(new Uri(baseUrl), "/api/embeddings");
        _http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
    }

    public async Task<float[]?> EmbedAsync(string text, CancellationToken ct = default)
    {
        try
        {
            var req = JsonSerializer.Serialize(new { model = _model, prompt = text });
            using var content = new StringContent(req, Encoding.UTF8, "application/json");
            using var resp = await _http.PostAsync(_endpoint, content, ct);
            if (!resp.IsSuccessStatusCode) return null;
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
            if (!doc.RootElement.TryGetProperty("embedding", out var arr) || arr.ValueKind != JsonValueKind.Array)
                return null;
            var vec = new float[arr.GetArrayLength()];
            var i = 0;
            foreach (var v in arr.EnumerateArray()) vec[i++] = (float)v.GetDouble();
            return vec;
        }
        catch { return null; }
    }
}
