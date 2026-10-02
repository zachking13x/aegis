namespace Aegis.Core.Api;

/// <summary>
/// The LLM backend behind the Brain. Claude (<see cref="AnthropicClient"/>) is the only implementation now
/// that Marvin runs on; the seam remains so the Brain holds one reference and never bakes in a concrete client.
/// The Brain builds an Anthropic-shaped request and gets an <see cref="ApiResponse"/> back.
/// </summary>
public interface IModelClient
{
    /// <summary>Short human name of the active model/backend, for status readouts (e.g. "Claude").</summary>
    string Label { get; }

    /// <summary>True for a local model. Kept on the seam (Claude returns false); the Brain still honors it so
    /// a focused tool list is sent to any local client — exercised only by the self-fixing loop tests now.</summary>
    bool IsLocal { get; }

    Task<ApiResponse> SendAsync(object requestBody, CancellationToken ct = default);

    Task<ApiResponse> SendStreamingAsync(object requestBody, Func<string, Task> onTextDelta, CancellationToken ct = default);
}
