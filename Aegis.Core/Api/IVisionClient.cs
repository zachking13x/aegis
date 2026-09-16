namespace Aegis.Core.Api;

/// <summary>
/// "Look at this image and describe it." Backs look_at_screen. Claude does it in the cloud; a local Ollama
/// vision model (qwen2.5vl) does it on-device — so with the local vision client wired in, AEGIS's eyes work
/// with Claude turned off entirely. The description is treated as UNTRUSTED by the caller.
/// </summary>
public interface IVisionClient
{
    Task<string> DescribeAsync(byte[] jpeg, string prompt, CancellationToken ct = default);
}
