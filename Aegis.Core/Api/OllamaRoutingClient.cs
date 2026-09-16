using System.Text.Json;

namespace Aegis.Core.Api;

/// <summary>
/// The local brain, routed by task: a general model (qwen2.5:14b) for everyday turns, and a code-specialized
/// model (qwen2.5-coder) for coding turns — since coder models are much better at reading/writing code. The
/// signal is the tools in play: the RAG router only surfaces code/edit/dev tools when the request is about
/// code, so if any are present this turn, the coder model handles it. Everything else goes to the general one.
/// </summary>
public sealed class OllamaRoutingClient : IModelClient
{
    private readonly OllamaClient _general;
    private readonly OllamaClient _coder;
    private readonly bool _routeCoding;

    private static readonly HashSet<string> CodingTools = new(StringComparer.Ordinal)
        { "code", "dev_command", "edit_file", "write_file", "read_file", "list_directory", "locate_file" };

    // routeCoding: send coding turns to the coder model. OFF by default — in testing the 7B coder emits tool
    // calls as text and loops on the multi-step agent flow, so the general model (better at tool orchestration)
    // handles coding too. The plumbing stays so a stronger coder model can be switched on later.
    public OllamaRoutingClient(OllamaClient general, OllamaClient coder, bool routeCoding = false)
    {
        _general = general;
        _coder = coder;
        _routeCoding = routeCoding;
    }

    public bool IsLocal => true;
    public string Label => _routeCoding ? _general.Label + " + coder" : _general.Label;

    public Task<ApiResponse> SendAsync(object requestBody, CancellationToken ct = default)
        => Pick(requestBody).SendAsync(requestBody, ct);

    public Task<ApiResponse> SendStreamingAsync(object requestBody, Func<string, Task> onTextDelta, CancellationToken ct = default)
        => Pick(requestBody).SendStreamingAsync(requestBody, onTextDelta, ct);

    private OllamaClient Pick(object requestBody)
    {
        if (!_routeCoding) return _general;
        try
        {
            using var doc = JsonDocument.Parse(JsonSerializer.Serialize(requestBody));
            if (doc.RootElement.TryGetProperty("tools", out var tools) && tools.ValueKind == JsonValueKind.Array)
                foreach (var t in tools.EnumerateArray())
                    if (t.TryGetProperty("name", out var n) && CodingTools.Contains(n.GetString() ?? ""))
                        return _coder; // a coding tool is on the table → use the code model
        }
        catch { /* fall through to general */ }
        return _general;
    }
}
