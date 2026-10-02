namespace Aegis.Core.Voice;

/// <summary>
/// True voice barge-in: decides when the user is TALKING OVER a spoken reply so Marvin should stop and listen —
/// with no wake word and no key. Fed one mic frame at a time WHILE Marvin is speaking (the frame's RMS plus
/// Marvin's own current TTS output amplitude); fires once when it's confident the user cut in.
///
/// The hard part is self-echo — Marvin's voice leaks back into the mic. Two guards handle it:
/// 1. The user must be LOUDER than Marvin's own playback (frameRms &gt; ttsAmplitude * ratio). On open speakers
///    that's what separates "the user cut in" from "the mic hearing us"; on a headset the earcups never reach
///    the mic, so plain loudness already works and this guard is just harmless headroom.
/// 2. An onset grace ignores the first moments of a reply, and the speech must be SUSTAINED for a minimum —
///    a cough, a click, or one leaked syllable won't trip it.
///
/// This is the pragmatic PRE-AEC design: rock-solid on a headset, best-effort on open speakers (reliable
/// open-speaker barge-in ultimately wants acoustic echo cancellation — a later, room-mic concern). Pure and
/// deterministic so it's unit-testable; the controller owns the mic wiring.
/// </summary>
public sealed class BargeInDetector(
    float rmsThreshold = 0.02f, float ttsRatio = 1.6f,
    TimeSpan? onsetGrace = null, TimeSpan? minVoice = null)
{
    private readonly TimeSpan _grace = onsetGrace ?? TimeSpan.FromMilliseconds(350);
    private readonly TimeSpan _minVoice = minVoice ?? TimeSpan.FromMilliseconds(350);
    private TimeSpan _voiceRun;   // consecutive "user is talking" time
    private bool _fired;

    /// <summary>Call when Marvin starts (or stops) a spoken reply — re-arms for the next one.</summary>
    public void Reset() { _voiceRun = TimeSpan.Zero; _fired = false; }

    /// <summary>
    /// Feed one mic frame captured while speaking. Returns true EXACTLY ONCE, the moment barge-in should fire.
    /// </summary>
    /// <param name="frameRms">RMS (0..1) of this mic frame.</param>
    /// <param name="ttsAmplitude">Marvin's current TTS playback amplitude (0..1), 0 if unknown.</param>
    /// <param name="sinceSpeakingStart">How long the current reply has been speaking.</param>
    /// <param name="dt">Duration this frame represents.</param>
    public bool Feed(float frameRms, float ttsAmplitude, TimeSpan sinceSpeakingStart, TimeSpan dt)
    {
        if (_fired) return false;
        if (sinceSpeakingStart < _grace) return false; // don't trip on the reply's own onset

        var floor = Math.Max(rmsThreshold, ttsAmplitude * ttsRatio);
        if (frameRms > floor)
        {
            _voiceRun += dt;
            if (_voiceRun >= _minVoice) { _fired = true; return true; }
        }
        else
        {
            _voiceRun = TimeSpan.Zero; // must be CONTINUOUS — a blip resets the run
        }
        return false;
    }
}
