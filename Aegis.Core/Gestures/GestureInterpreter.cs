namespace Aegis.Core.Gestures;

/// <summary>How a "click" is expressed by hand. Air-tap is the default; pinch is the reliable fallback.</summary>
public enum ClickMode { AirTap, Pinch, Dwell }

/// <summary>One landmark from MediaPipe HandLandmarker — normalized image coords (X,Y in 0..1) + relative depth
/// Z (roughly 0 at the wrist, more negative toward the camera).</summary>
public readonly record struct HandPoint(double X, double Y, double Z);

/// <summary>The interpreter's per-frame output: where the cursor should be (normalized 0..1, smoothed) and
/// whether a click fired THIS frame. Null from <see cref="GestureInterpreter.Feed"/> means no hand is visible.</summary>
public readonly record struct GestureFrame(double X, double Y, bool Click);

/// <summary>
/// Turns a stream of hand-landmark frames into a smoothed pointer + click events — the pure, testable heart of
/// hand control (no camera, no WebView2, no OS calls here; the App feeds it landmarks and drives the cursor).
/// Cursor = the index fingertip (landmark 8), 1€-smoothed so it's steady but never laggy. Click depends on the
/// mode: AIR-TAP (fingertip pokes toward the camera — a sharp negative Z step), PINCH (thumb tip meets index
/// tip), or DWELL (hold still ~0.8s). A short cooldown prevents double-fires. Gesture-lock suppresses clicks
/// so you don't fire during a call.
///
/// MediaPipe landmark indices used: 8 = index fingertip, 4 = thumb tip, 5 = index MCP (knuckle, a hand-scale
/// reference so the pinch threshold is distance-independent).
/// </summary>
public sealed class GestureInterpreter
{
    public ClickMode Mode { get; set; } = ClickMode.AirTap;
    public bool Locked { get; set; } // gesture-lock: keep tracking the cursor, but swallow clicks

    // Tunables (dialed in live). Kept modest so nothing over-smooths or mis-fires by default.
    private const double AirTapZStep = 0.06;     // per-frame toward-camera Z drop that counts as a poke
    private const double PinchClickRatio = 0.6;  // thumb–index distance < this * hand-scale = a pinch (loose = easy to register)
    private const double PinchReleaseRatio = 0.85; // must reopen past this before another pinch arms (hysteresis)
    private const double DwellSeconds = 0.8;
    private const double DwellMove = 0.012;      // movement (normalized) that resets the dwell timer
    private const double ClickCooldown = 0.5;    // min seconds between clicks (any mode)

    // Light smoothing only — precision comes from the velocity gain below, not from heavy low-pass (which just
    // adds lag). 1€ still kills high-frequency tracker noise; the gain damps residual tremor at low speed.
    private readonly OneEuroFilter _fx = new(minCutoff: 1.3, beta: 0.5);
    private readonly OneEuroFilter _fy = new(minCutoff: 1.3, beta: 0.5);

    // Velocity-adaptive gain (control-display gain), the standard fix for "precise AND responsive": move slowly →
    // small gain → fine control to land tiny targets like a scrollbar; move fast → big gain → cross the screen with
    // no lag. Mapping is RELATIVE (integrates hand motion) rather than 1:1 absolute, so tremor never maps at full
    // scale. (Absolute point-at-the-wall mapping returns for projector "wall mode".)
    private const double LowGain = 0.4, HighGain = 2.2, SpeedLo = 0.2, SpeedHi = 1.4;

    private double? _zPrev;
    private double _cooldownUntil = double.NegativeInfinity;
    private bool _pinchDown;
    private double _curX, _curY, _lastSx, _lastSy, _lastT;
    private bool _haveCursor;
    private double _dwellX, _dwellY, _dwellSince;
    private bool _dwellArmed;

    /// <summary>Feed one frame (21 landmarks + a timestamp in seconds). Returns the cursor + click, or null when
    /// no hand is present (fewer than 21 points).</summary>
    public GestureFrame? Feed(IReadOnlyList<HandPoint> lm, double tSeconds)
    {
        if (lm is null || lm.Count < 21)
        { _zPrev = null; _dwellArmed = false; _pinchDown = false; _haveCursor = false; return null; }

        var tip = lm[8];
        var sx = _fx.Filter(tip.X, tSeconds);
        var sy = _fy.Filter(tip.Y, tSeconds);
        if (!_haveCursor) { _curX = sx; _curY = sy; _lastSx = sx; _lastSy = sy; _lastT = tSeconds; _haveCursor = true; }

        var click = false;
        var hold = false; // pinch freeze: hold the cursor still while pinched so the click stays on target
        switch (Mode)
        {
            case ClickMode.Pinch: click = PinchClick(lm, tSeconds); hold = _pinchDown; break;
            case ClickMode.Dwell: click = DwellClick(_curX, _curY, tSeconds); break;
            default: click = AirTapClick(tip.Z, tSeconds); break;
        }

        var dt = Math.Max(1e-3, tSeconds - _lastT); _lastT = tSeconds;
        double dx = sx - _lastSx, dy = sy - _lastSy; _lastSx = sx; _lastSy = sy; // track every frame so a hold has no pent-up jump
        if (!hold)
        {
            var speed = Math.Sqrt(dx * dx + dy * dy) / dt;
            var gain = Gain(speed);
            _curX = Math.Clamp(_curX + dx * gain, 0, 1);
            _curY = Math.Clamp(_curY + dy * gain, 0, 1);
        }

        if (Locked) click = false;
        return new GestureFrame(_curX, _curY, click);
    }

    private static double Gain(double speed)
    {
        var u = Math.Clamp((speed - SpeedLo) / (SpeedHi - SpeedLo), 0, 1);
        u = u * u * (3 - 2 * u); // smoothstep between fine and coarse
        return LowGain + (HighGain - LowGain) * u;
    }

    private bool AirTapClick(double z, double t)
    {
        var fired = false;
        if (_zPrev is { } zp && z - zp < -AirTapZStep && t >= _cooldownUntil)
        {
            fired = true;
            _cooldownUntil = t + ClickCooldown;
        }
        _zPrev = z;
        return fired;
    }

    private bool PinchClick(IReadOnlyList<HandPoint> lm, double t)
    {
        var scale = Dist(lm[0], lm[5]);                 // wrist→index-knuckle = the hand's on-screen size
        var ratio = scale > 0 ? Dist(lm[4], lm[8]) / scale : double.MaxValue;

        if (!_pinchDown && ratio < PinchClickRatio && t >= _cooldownUntil)
        {
            _pinchDown = true;                          // Feed holds the cursor while down → click stays on the aim point
            _cooldownUntil = t + ClickCooldown;
            return true;
        }
        // Latched until the hand clearly reopens — jitter around the threshold can't double-fire or drop the edge.
        if (_pinchDown && ratio > PinchReleaseRatio) _pinchDown = false;
        return false;
    }

    private bool DwellClick(double x, double y, double t)
    {
        if (!_dwellArmed || Math.Abs(x - _dwellX) + Math.Abs(y - _dwellY) > DwellMove)
        {
            _dwellArmed = true; _dwellX = x; _dwellY = y; _dwellSince = t; // moved → restart the dwell timer
            return false;
        }
        if (t - _dwellSince >= DwellSeconds && t >= _cooldownUntil)
        {
            _cooldownUntil = t + ClickCooldown;
            _dwellSince = t + 1e9; // one click per settle; a real move re-arms it
            return true;
        }
        return false;
    }

    private static double Dist(HandPoint a, HandPoint b)
    {
        double dx = a.X - b.X, dy = a.Y - b.Y;
        return Math.Sqrt(dx * dx + dy * dy);
    }
}
