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

    // WakeDiag heartbeat counters (capture thread only)
    private long _hbStart = Stopwatch.GetTimestamp(), _lastNote;
    private int _hbFrames, _hbSuppressed;
    private float _hbPeakRms, _hbMaxScore;

    public WakeWordSource(Func<bool> isSuppressed, float threshold = DefaultThreshold)
    {
        if (!OpenWakeWordModels.Exist)
            throw new InvalidOperationException(
                "openWakeWord models missing — download them before enabling the wake word.");
        _isSuppressed = isSuppressed;
        Threshold = threshold;
        _detector = new OpenWakeWordDetector(
            OpenWakeWordModels.MelPath, OpenWakeWordModels.EmbPath, OpenWakeWordModels.WakePath);
        WakeDiag.Log($"wake listener started: '{OpenWakeWordModels.Phrase}' ({Path.GetFileName(OpenWakeWordModels.WakePath)}, " +
                     $"window {_detector.Window}), threshold {Threshold:0.00}");
    }

    /// <summary>Feed 16kHz mono float [-1,1] frames from the shared MicCapture.</summary>
    public void ProcessSamples(float[] samples)
    {
        Heartbeat(samples);
        if (_isSuppressed())
        {
            _hbSuppressed++;
            _detector.Reset(); // drop in-flight context so stale audio can't trigger post-suppression
            return;
        }

        var score = _detector.Accept(samples);
        if (score > _hbMaxScore) _hbMaxScore = score;
        // Near-misses are the useful signal ("I said it and nothing happened") — note them, at most 1/s.
        if (score >= 0.15f && Stopwatch.GetElapsedTime(_lastNote).TotalSeconds >= 1)
        {
            _lastNote = Stopwatch.GetTimestamp();
            WakeDiag.Log($"score {score:0.000}{(score >= Threshold ? "  -> FIRE" : "  (below threshold)")}");
        }
        if (score < Threshold) return;

        // Refractory window so one utterance fires exactly once.
        var now = Stopwatch.GetTimestamp();
        if (_lastFire != 0 && Stopwatch.GetElapsedTime(_lastFire, now) < Refractory) return;
        _lastFire = now;
        _detector.Reset();
        WakeDetected?.Invoke();
    }

    private void Heartbeat(float[] samples)
    {
        _hbFrames++;
        if (samples.Length > 0)
        {
            double sum = 0;
            foreach (var s in samples) sum += s * s;
            var rms = (float)Math.Sqrt(sum / samples.Length);
            if (rms > _hbPeakRms) _hbPeakRms = rms;
        }
        if (Stopwatch.GetElapsedTime(_hbStart).TotalSeconds < 30) return;
        WakeDiag.Log($"heartbeat: {_hbFrames} frames, peak level {_hbPeakRms:0.000}, top score {_hbMaxScore:0.000}, " +
                     $"suppressed {_hbSuppressed}/{_hbFrames}");
        _hbStart = Stopwatch.GetTimestamp();
        _hbFrames = _hbSuppressed = 0;
        _hbPeakRms = _hbMaxScore = 0;
    }

    public void Dispose() => _detector.Dispose();
}
