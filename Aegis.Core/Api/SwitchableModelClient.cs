namespace Aegis.Core.Api;

/// <summary>
/// Holds the ACTIVE brain backend and forwards to it, so the Brain keeps one reference while Zach flips
/// between Claude and Ollama at runtime (tray toggle). Same idea as SwitchableTts for voice.
/// </summary>
public sealed class SwitchableModelClient(IModelClient initial) : IModelClient
{
    private volatile IModelClient _inner = initial;

    public IModelClient Active => _inner;
    public string Label => _inner.Label;
    public bool IsLocal => _inner.IsLocal;

    public void Use(IModelClient client) => _inner = client;

    public Task<ApiResponse> SendAsync(object requestBody, CancellationToken ct = default)
        => _inner.SendAsync(requestBody, ct);

    public Task<ApiResponse> SendStreamingAsync(object requestBody, Func<string, Task> onTextDelta, CancellationToken ct = default)
        => _inner.SendStreamingAsync(requestBody, onTextDelta, ct);
}
