namespace Aegis.Core.Voice;

/// <summary>
/// TASK-27. Implementations: WindowsTts (free, validates plumbing), ElevenLabsTts (TASK-29,
/// gated on the latency metric passing — same interface, that's the point).
/// </summary>
public interface ITtsEngine
{
    /// <summary>
    /// Speak sentences as they arrive. Cancellation stops mid-sentence.
    /// Fires <see cref="SpeakingStarted"/> when the first audio actually starts.
    /// </summary>
    Task SpeakAsync(IAsyncEnumerable<string> sentences, CancellationToken ct);

    event Action? SpeakingStarted;

    /// <summary>Playback amplitude 0..1 while speaking — drives the HUD glow (TASK-35).</summary>
    event Action<float>? Amplitude;
}
