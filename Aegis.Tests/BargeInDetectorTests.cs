using Aegis.Core.Voice;
using Xunit;

namespace Aegis.Tests;

/// <summary>
/// True voice barge-in detection: sustained user speech (louder than AEGIS's own playback, past the onset
/// grace) fires exactly once; AEGIS's own leaked voice, brief blips, and the reply's onset do NOT.
/// </summary>
public class BargeInDetectorTests
{
    private static readonly TimeSpan Frame = TimeSpan.FromMilliseconds(200);
    private static readonly TimeSpan PastGrace = TimeSpan.FromMilliseconds(400); // beyond the 350ms default grace

    [Fact]
    public void Sustained_loud_speech_fires_once()
    {
        var d = new BargeInDetector();
        // Two frames of clearly-user speech (loud, no TTS playing) → 400ms ≥ the 350ms minimum.
        Assert.False(d.Feed(0.20f, ttsAmplitude: 0f, PastGrace, Frame));
        Assert.True(d.Feed(0.20f, ttsAmplitude: 0f, PastGrace + Frame, Frame));
        // Fires only once — subsequent frames don't re-fire.
        Assert.False(d.Feed(0.20f, ttsAmplitude: 0f, PastGrace + Frame + Frame, Frame));
    }

    [Fact]
    public void Onset_grace_suppresses_early_frames()
    {
        var d = new BargeInDetector();
        var early = TimeSpan.FromMilliseconds(100); // within the grace window
        Assert.False(d.Feed(0.5f, 0f, early, Frame));
        Assert.False(d.Feed(0.5f, 0f, early + Frame, Frame));
    }

    [Fact]
    public void Aegis_own_voice_does_not_trip_it()
    {
        var d = new BargeInDetector();
        // The mic hears AEGIS at roughly its own playback level (echo). frameRms is NOT >> ttsAmplitude*ratio,
        // so it must never fire, however long it goes.
        for (var i = 0; i < 10; i++)
            Assert.False(d.Feed(frameRms: 0.30f, ttsAmplitude: 0.30f, PastGrace + Frame * i, Frame));
    }

    [Fact]
    public void User_louder_than_playback_fires_even_over_speakers()
    {
        var d = new BargeInDetector();
        // Open-speaker case: AEGIS is playing (ttsAmplitude 0.3) but the user is clearly louder (0.7).
        Assert.False(d.Feed(0.7f, 0.3f, PastGrace, Frame));
        Assert.True(d.Feed(0.7f, 0.3f, PastGrace + Frame, Frame));
    }

    [Fact]
    public void A_brief_blip_does_not_fire()
    {
        var d = new BargeInDetector();
        Assert.False(d.Feed(0.20f, 0f, PastGrace, Frame));          // one loud frame (200ms < 350ms min)...
        Assert.False(d.Feed(0.001f, 0f, PastGrace + Frame, Frame)); // ...then silence resets the run
        Assert.False(d.Feed(0.20f, 0f, PastGrace + Frame * 2, Frame)); // a single loud frame again — still short
    }

    [Fact]
    public void Reset_re_arms_for_the_next_reply()
    {
        var d = new BargeInDetector();
        Assert.False(d.Feed(0.20f, 0f, PastGrace, Frame));
        Assert.True(d.Feed(0.20f, 0f, PastGrace + Frame, Frame));
        d.Reset();
        Assert.False(d.Feed(0.20f, 0f, PastGrace, Frame));         // fresh run after reset
        Assert.True(d.Feed(0.20f, 0f, PastGrace + Frame, Frame));
    }
}
