using System.Diagnostics;

namespace Aegis.Core.Activation;

/// <summary>
/// TASK-33: "hey jarvis" wake word, fully local via openWakeWord (no key, no account).
/// Mic audio never leaves the box until the wake word fires. Suppression decided
/// per-frame by the owner via the callback (DND, fullscreen game, Speaking state).
/// Same surface as before — only the detection engine changed (Porcupine → openWakeWord).
/// </summary>
public sealed class WakeWordSource : IDisposable
{
    public const float DefaultThreshold = 0.5f;
    private static readonly TimeSpan Refractory = TimeSpan.FromSeconds(2); // no double-fire

    public event Action? WakeDetected;

    /// <summary>TASK-L1: detection threshold (0..1), live-adjustable from the VoiceView slider.
    /// Lower = fires on a quieter/normal voice but more false positives.</summary>
    public float Threshold { get; set; }

    private readonly OpenWakeWordDetector _detector;
    private readonly Func<bool> _isSuppressed;
    private long _lastFire;

    public WakeWordSource(Func<bool> isSuppressed, float threshold = DefaultThreshold)
    {
        if (!OpenWakeWordModels.Exist)
            throw new InvalidOperationException(
                "openWakeWord models missing — download them before enabling the wake word.");
        _isSuppressed = isSuppressed;
        Threshold = threshold;
        _detector = new OpenWakeWordDetector(
            OpenWakeWordModels.MelPath, OpenWakeWordModels.EmbPath, OpenWakeWordModels.WakePath);
    }

    /// <summary>Feed 16kHz mono float [-1,1] frames from the shared MicCapture.</summary>
    public void ProcessSamples(float[] samples)
    {
        if (_isSuppressed())
        {
            _detector.Reset(); // drop in-flight context so stale audio can't trigger post-suppression
            return;
        }

        var score = _detector.Accept(samples);
        if (score < Threshold) return;

        // Refractory window so one utterance fires exactly once.
        var now = Stopwatch.GetTimestamp();
        if (_lastFire != 0 && Stopwatch.GetElapsedTime(_lastFire, now) < Refractory) return;
        _lastFire = now;
        _detector.Reset();
        WakeDetected?.Invoke();
    }

    public void Dispose() => _detector.Dispose();
}
