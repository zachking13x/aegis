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
        // Absolute mapping: the centre of the active region maps to the centre of the screen.
        var g = new GestureInterpreter();
        GestureFrame f = default;
        for (var i = 0; i < 40; i++) f = g.Feed(Hand(0.50, 0.50), i * Fps)!.Value; // let the filter settle
        Assert.InRange(f.X, 0.48, 0.52);
        Assert.InRange(f.Y, 0.48, 0.52);
    }

    [Fact]
    public void Every_screen_edge_is_reachable_within_the_active_region()
    {
        // The default active region is the middle of the frame; its bounds must map to the full 0..1 screen so a
        // 32" screen's every edge is reachable without the hand leaving the well-tracked centre (the fix for
        // "can't track all the way across"). Feed the active-region corners and confirm the cursor hits 0 and 1.
        var g = new GestureInterpreter();
        g.SetActiveRegion(0.20, 0.80, 0.20, 0.80);
        GestureFrame lo = default, hi = default;
        for (var i = 0; i < 60; i++) lo = g.Feed(Hand(0.20, 0.20), i * Fps)!.Value;   // top-left corner of the band
        for (var i = 0; i < 60; i++) hi = g.Feed(Hand(0.80, 0.80), (60 + i) * Fps)!.Value; // bottom-right corner
        Assert.True(lo.X <= 0.02 && lo.Y <= 0.02, $"expected top-left ~0,0 got {lo.X:0.00},{lo.Y:0.00}");
        Assert.True(hi.X >= 0.98 && hi.Y >= 0.98, $"expected bottom-right ~1,1 got {hi.X:0.00},{hi.Y:0.00}");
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
    public void Pinch_holds_the_button_down_while_pinched()
    {
        var g = new GestureInterpreter { Mode = ClickMode.Pinch };
        var t = 0.0;
        // open hand: thumb far from index (ratio 1.33, above release 0.85) → not held
        Assert.False(g.Feed(Hand(0.5, 0.5, 0, thumbX: 0.5, thumbY: 0.9), t)!.Value.Pressed); t += Fps;
        // thumb meets index (ratio ~0.07 < 0.53) → button DOWN on the first frame (responsive, no debounce)
        Assert.True(g.Feed(Hand(0.5, 0.5, 0, thumbX: 0.5, thumbY: 0.52), t)!.Value.Pressed); t += Fps;
        // still pinched → STILL held (that's what lets a pinch-and-move drag)
        Assert.True(g.Feed(Hand(0.5, 0.5, 0, thumbX: 0.5, thumbY: 0.52), t)!.Value.Pressed); t += Fps;
        // hand reopens → released
        Assert.False(g.Feed(Hand(0.5, 0.5, 0, thumbX: 0.5, thumbY: 0.9), t)!.Value.Pressed);
    }

    [Fact]
    public void Pinch_in_place_holds_the_grab_anchor_for_a_precise_click()
    {
        var g = new GestureInterpreter { Mode = ClickMode.Pinch };
        var t = 0.0;
        // aim: settle with the fingertip centred (maps to cursor centre 0.5), open hand
        for (var i = 0; i < 40; i++) { g.Feed(Hand(0.50, 0.50, 0, thumbX: 0.5, thumbY: 0.9), t); t += Fps; }
        // pinch with only a tiny fingertip drift (under the drag threshold) → held AND frozen at the aim point
        var f = g.Feed(Hand(0.51, 0.51, 0, thumbX: 0.51, thumbY: 0.53), t)!.Value;
        Assert.True(f.Pressed);
        Assert.InRange(f.X, 0.48, 0.52); // grab anchor stays put (a click lands where he aimed), not dragged off
        Assert.InRange(f.Y, 0.48, 0.52);
    }

    [Fact]
    public void Pinch_then_move_drags_the_cursor_across()
    {
        var g = new GestureInterpreter { Mode = ClickMode.Pinch };
        var t = 0.0;
        for (var i = 0; i < 40; i++) { g.Feed(Hand(0.50, 0.50, 0, thumbX: 0.5, thumbY: 0.9), t); t += Fps; } // aim centre
        g.Feed(Hand(0.50, 0.50, 0, thumbX: 0.50, thumbY: 0.52), t); t += Fps;                                 // pinch (grab)
        GestureFrame f = default;
        for (var i = 0; i < 40; i++) { f = g.Feed(Hand(0.75, 0.50, 0, thumbX: 0.75, thumbY: 0.52), t)!.Value; t += Fps; } // move right, still pinched
        Assert.True(f.Pressed);           // button stays held through the move → it's a drag, not a click
        Assert.True(f.X > 0.6);           // and the cursor followed the hand across (window/tab would follow)
    }

    [Fact]
    public void Calibration_from_samples_puts_thresholds_between_pinch_and_open()
    {
        var c = GestureCalibration.FromSamples(pinchRatio: 0.30, openRatio: 0.90, xMin: 0.20, xMax: 0.80, yMin: 0.25, yMax: 0.75);
        Assert.True(c.PinchDown > 0.30 && c.PinchDown < c.PinchRelease && c.PinchRelease < 0.90);
        Assert.True(c.RegionX0 >= 0.20 && c.RegionX1 <= 0.80 && c.RegionX0 < c.RegionX1); // swept box, inset
    }

    [Fact]
    public void UseHand_applies_that_hands_reach_calibration()
    {
        // A hand calibrated with a narrow reach band: the fingertip only needs to reach that band's edge to hit
        // the screen edge. (Pinch thresholds are fixed for now; calibration tunes reach.)
        var g = new GestureInterpreter { Mode = ClickMode.Pinch };
        g.SetCalibration("Right", new GestureCalibration(0.60, 0.85, 0.30, 0.70, 0.30, 0.70));
        g.UseHand("Right");
        GestureFrame f = default;
        var t = 0.0;
        for (var i = 0; i < 40; i++) { f = g.Feed(Hand(0.70, 0.70), t)!.Value; t += Fps; } // band edge → screen edge
        Assert.True(f.X > 0.98 && f.Y > 0.98, $"expected ~1,1 got {f.X:0.00},{f.Y:0.00}");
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
    public void Dwell_hold_past_click_grabs_then_moving_drags_then_still_drops()
    {
        var g = new GestureInterpreter { Mode = ClickMode.Dwell };
        var t = 0.0;
        GestureFrame f = default;
        for (; t < 1.7; t += Fps) f = g.Feed(Hand(0.5, 0.5), t)!.Value; // hold past the grab time (~1.5s)
        Assert.True(f.Pressed);                                          // button now HELD (grab)
        for (var i = 0; i < 30; i++) { f = g.Feed(Hand(0.75, 0.5), t)!.Value; t += Fps; } // move → drag
        Assert.True(f.Pressed && f.X > 0.6);                            // still held, cursor followed
        for (var i = 0; i < 70; i++) { f = g.Feed(Hand(0.75, 0.5), t)!.Value; t += Fps; } // hold still → drop
        Assert.False(f.Pressed);                                        // released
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
