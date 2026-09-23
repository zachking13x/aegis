using Aegis.Core.Gestures;
using Xunit;

namespace Aegis.Tests;

/// <summary>
/// The pure hand-control logic: the index fingertip drives a smoothed cursor, and a click fires only on the
/// intended gesture (air-tap poke / pinch / dwell) — never on ordinary lateral motion — with a cooldown and a
/// gesture-lock. No camera or OS involved.
/// </summary>
public class GestureInterpreterTests
{
    private const double Fps = 1.0 / 60;

    // A 21-point hand with the landmarks the interpreter reads set explicitly; the rest are filler.
    private static List<HandPoint> Hand(double ix, double iy, double iz = 0,
        double thumbX = 0.5, double thumbY = 0.9, double wristY = 0.9, double mcpY = 0.6)
    {
        var pts = new List<HandPoint>();
        for (var i = 0; i < 21; i++) pts.Add(new HandPoint(0.5, 0.5, 0));
        pts[0] = new HandPoint(0.5, wristY, 0);   // wrist
        pts[5] = new HandPoint(0.5, mcpY, 0);     // index knuckle (hand-scale reference)
        pts[4] = new HandPoint(thumbX, thumbY, 0);// thumb tip
        pts[8] = new HandPoint(ix, iy, iz);       // index fingertip → cursor
        return pts;
    }

    [Fact]
    public void No_hand_returns_null()
    {
        var g = new GestureInterpreter();
        Assert.Null(g.Feed(new List<HandPoint>(), 0));
        Assert.Null(g.Feed(Hand(0.5, 0.5).GetRange(0, 10), Fps)); // fewer than 21 points
    }

    [Fact]
    public void Cursor_follows_the_index_fingertip()
    {
        var g = new GestureInterpreter();
        GestureFrame f = default;
        for (var i = 0; i < 40; i++) f = g.Feed(Hand(0.30, 0.70), i * Fps)!.Value; // let the filter settle
        Assert.InRange(f.X, 0.28, 0.32);
        Assert.InRange(f.Y, 0.68, 0.72);
    }

    [Fact]
    public void Air_tap_fires_once_on_a_forward_poke()
    {
        var g = new GestureInterpreter(); // AirTap is the default
        var t = 0.0;
        Assert.False(g.Feed(Hand(0.5, 0.5, 0.00), t)!.Value.Click); t += Fps; // establish z
        Assert.True(g.Feed(Hand(0.5, 0.5, -0.10), t)!.Value.Click); t += Fps; // sharp poke toward camera → click
        Assert.False(g.Feed(Hand(0.5, 0.5, 0.00), t)!.Value.Click);           // release → no click
    }

    [Fact]
    public void Lateral_motion_does_not_air_tap()
    {
        var g = new GestureInterpreter();
        var t = 0.0;
        g.Feed(Hand(0.30, 0.30, 0.0), t); t += Fps;
        Assert.False(g.Feed(Hand(0.70, 0.70, 0.0), t)!.Value.Click); // big x/y move, z steady → no click
    }

    [Fact]
    public void Cooldown_prevents_a_double_air_tap()
    {
        var g = new GestureInterpreter();
        var t = 0.0;
        g.Feed(Hand(0.5, 0.5, 0.0), t); t += Fps;
        Assert.True(g.Feed(Hand(0.5, 0.5, -0.10), t)!.Value.Click); t += Fps; // first poke fires
        g.Feed(Hand(0.5, 0.5, 0.0), t); t += Fps;
        Assert.False(g.Feed(Hand(0.5, 0.5, -0.10), t)!.Value.Click);          // second poke within cooldown: suppressed
    }

    [Fact]
    public void Pinch_mode_clicks_on_the_pinch_down_edge()
    {
        var g = new GestureInterpreter { Mode = ClickMode.Pinch };
        var t = 0.0;
        // open hand: thumb far from index (dist 0.4 / hand-scale 0.3 = ratio 1.33, well above the release 0.85)
        Assert.False(g.Feed(Hand(0.5, 0.5, 0, thumbX: 0.5, thumbY: 0.9), t)!.Value.Click); t += Fps;
        // thumb meets index (ratio ~0.07 < 0.6) → pinch down → click
        Assert.True(g.Feed(Hand(0.5, 0.5, 0, thumbX: 0.5, thumbY: 0.52), t)!.Value.Click); t += Fps;
        // still pinched → latched, no repeat
        Assert.False(g.Feed(Hand(0.5, 0.5, 0, thumbX: 0.5, thumbY: 0.52), t)!.Value.Click);
    }

    [Fact]
    public void Pinch_freezes_the_cursor_at_the_aim_point()
    {
        var g = new GestureInterpreter { Mode = ClickMode.Pinch };
        var t = 0.0;
        // aim: settle the cursor on a target at 0.30,0.30 with an open hand
        for (var i = 0; i < 40; i++) { g.Feed(Hand(0.30, 0.30, 0, thumbX: 0.5, thumbY: 0.9), t); t += Fps; }
        // now pinch — and let the fingertip drift toward 0.50,0.50 as the pinch happens (what real hands do)
        var f = g.Feed(Hand(0.50, 0.50, 0, thumbX: 0.5, thumbY: 0.52), t)!.Value;
        Assert.True(f.Click);
        Assert.InRange(f.X, 0.28, 0.36); // clicked where he aimed, NOT dragged to 0.50 by the pinch
        Assert.InRange(f.Y, 0.28, 0.36);
    }

    [Fact]
    public void Dwell_mode_clicks_after_holding_still()
    {
        var g = new GestureInterpreter { Mode = ClickMode.Dwell };
        var clicked = false;
        for (var t = 0.0; t <= 1.0 && !clicked; t += Fps)
            clicked |= g.Feed(Hand(0.5, 0.5), t)!.Value.Click;
        Assert.True(clicked); // held still ~0.8s → auto-click
    }

    [Fact]
    public void Gesture_lock_suppresses_clicks_but_keeps_tracking()
    {
        var g = new GestureInterpreter { Locked = true };
        var t = 0.0;
        g.Feed(Hand(0.5, 0.5, 0.0), t); t += Fps; // establishes cursor at 0.5
        var f = g.Feed(Hand(0.4, 0.6, -0.10), t)!.Value; // a real poke, but locked
        Assert.False(f.Click);
        Assert.True(f.X < 0.5); // cursor still tracks — it moved toward the new hand position (relative mapping)
    }
}
