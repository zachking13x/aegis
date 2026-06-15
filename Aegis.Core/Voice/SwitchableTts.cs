namespace Aegis.Core.Voice;

/// <summary>
/// Lets the active TTS engine be swapped at runtime (free Windows voice ↔ ElevenLabs)
/// without rebuilding the controller. Forwards the inner engine's events so existing
/// subscribers (HUD glow, SpeakingStarted timing) keep working across a swap.
/// </summary>
public sealed class SwitchableTts : ITtsEngine, IDisposable
{
    private ITtsEngine _inner;

    public event Action? SpeakingStarted;
    public event Action<float>? Amplitude;

    public SwitchableTts(ITtsEngine initial)
    {
        _inner = initial;
        _inner.SpeakingStarted += RaiseStarted;
        _inner.Amplitude += RaiseAmplitude;
    }

    public string ActiveName => _inner is ElevenLabsTts ? "ElevenLabs" : "Windows";

    public Task SpeakAsync(IAsyncEnumerable<string> sentences, CancellationToken ct) =>
        _inner.SpeakAsync(sentences, ct);

    /// <summary>Swap the engine; disposes the one being replaced.</summary>
    public void Use(ITtsEngine next)
    {
        if (ReferenceEquals(next, _inner)) return;
        var old = _inner;
        old.SpeakingStarted -= RaiseStarted;
        old.Amplitude -= RaiseAmplitude;
        _inner = next;
        _inner.SpeakingStarted += RaiseStarted;
        _inner.Amplitude += RaiseAmplitude;
        (old as IDisposable)?.Dispose();
    }

    private void RaiseStarted() => SpeakingStarted?.Invoke();
    private void RaiseAmplitude(float a) => Amplitude?.Invoke(a);

    public void Dispose() => (_inner as IDisposable)?.Dispose();
}
