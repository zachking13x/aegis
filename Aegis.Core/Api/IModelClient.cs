namespace Aegis.Core.Api;

/// <summary>
/// The LLM backend behind the Brain. Both the cloud client (Anthropic/Claude) and the local one (Ollama)
/// implement this, so the Brain can be pointed at either without changing — it always builds an Anthropic-
/// shaped request and gets an <see cref="ApiResponse"/> back; the Ollama client translates to/from that shape
/// internally. Swap the active backend at runtime via <see cref="SwitchableModelClient"/>.
/// </summary>
public interface IModelClient
{
    /// <summary>Short human name of the active model/backend, for status readouts ("Claude", "Ollama: qwen2.5:14b").</summary>
    string Label { get; }

    /// <summary>True for a local model. Local models drown in ~100 tools (they misfire and hallucinate), but
    /// are accurate with a focused set — so the Brain sends only a curated tool list when this is true.</summary>
    bool IsLocal { get; }

    Task<ApiResponse> SendAsync(object requestBody, CancellationToken ct = default);

    Task<ApiResponse> SendStreamingAsync(object requestBody, Func<string, Task> onTextDelta, CancellationToken ct = default);
}
