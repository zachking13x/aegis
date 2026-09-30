namespace Aegis.Core.Api;

/// <summary>
/// "Look at this image and describe it." Backs look_at_screen — Claude does it in the cloud (the only vision
/// backend now that the local Ollama VL model was removed). The description is treated as UNTRUSTED by the caller.
/// </summary>
public interface IVisionClient
{
    Task<string> DescribeAsync(byte[] image, string prompt, string mediaType = "image/jpeg", CancellationToken ct = default);
}
