namespace Aegis.Core.Gestures;

/// <summary>How a "click" is expressed by hand. Air-tap is the default; pinch is the reliable fallback.</summary>
public enum ClickMode { AirTap, Pinch, Dwell }

/// <summary>One landmark from MediaPipe HandLandmarker — normalized image coords (X,Y in 0..1) + relative depth
/// Z (roughly 0 at the wrist, more negative toward the camera).</summary>
public readonly record struct HandPoint(double X, double Y, double Z);

/// <summary>The interpreter's per-frame output: where the cursor should be (normalized 0..1, smoothed), whether
/// a one-shot click fired THIS frame (air-tap/dwell), and whether the left button should be HELD DOWN this frame
/// (pinch — held = the mouse is down, so pinch-and-move DRAGS windows/tabs). Null from <see
/// cref="GestureInterpreter.Feed"/> means no hand is visible.</summary>
public readonly record struct GestureFrame(double X, double Y, bool Click, bool Pressed = false);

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
    // Pinch thresholds: back to the responsive baseline (grab below 0.6, release above 0.85). Per-hand pinch
    // calibration proved unreliable when a hand's thumb–index range is narrow, so these stay FIXED for now while
    // we settle on the click gesture; only the REACH (active region) is calibrated per hand (see UseHand()).
    private double _pinchDownRatio = 0.60;
    private double _pinchReleaseRatio = 0.85;
    private readonly Dictionary<string, GestureCalibration> _cals = new(StringComparer.OrdinalIgnoreCase);
    private const double DwellSeconds = 0.8;     // hold still this long → click
    private const double DwellGrabSeconds = 1.5; // KEEP holding past the click → grab (button down) so you can drag
    private const double DwellMove = 0.012;      // movement (normalized) that resets the dwell timer
    // Dropping a dragged window is harder to hold still than an idle cursor, so the DROP is more forgiving: a
    // shorter, wobble-tolerant pause lets go. (You can also just lower your hand out of view to drop — the App
    // releases on hand-loss.)
    private const double DwellDropSeconds = 0.45;
    private const double DwellDropMove = 0.035;
    private const double ClickCooldown = 0.5;    // min seconds between clicks (any mode)

    // 1€ smoothing tuned to kill hand tremor without adding lag. Absolute mapping (below) amplifies motion, so
    // residual jitter is damped here; beta keeps fast moves crisp.
    private readonly OneEuroFilter _fx = new(minCutoff: 1.0, beta: 0.5);
    private readonly OneEuroFilter _fy = new(minCutoff: 1.0, beta: 0.5);

    // ABSOLUTE mapping through a calibrated ACTIVE REGION: the comfortable MIDDLE of the camera frame maps to the
    // WHOLE screen. So your hand position IS the cursor position (1:1 and smooth all the way across a big screen),
    // and you reach every edge while your hand stays in the well-tracked centre of the frame — moving your hand
    // to the frame edges is exactly where MediaPipe drops the track and it "stutters". (A 4-corner pinch
    // calibration can tune these bounds later via SetActiveRegion.)
    private double _amX0 = 0.15, _amX1 = 0.85, _amY0 = 0.14, _amY1 = 0.84;

    private const double DragThreshold = 0.03; // move this far (fraction of screen) while pinched → it's a drag, not a click

    private double? _zPrev;
    private double _cooldownUntil = double.NegativeInfinity;
    private bool _pinchDown, _dragging;
    private double _lastX, _lastY, _frozenX, _frozenY;
    private bool _haveLast;
    private double _dwellX, _dwellY, _dwellSince;
    private bool _dwellArmed, _dwellClicked, _dwellGrabbed;

    /// <summary>Set the active region — the camera-frame fractions (x0..x1, y0..y1) that map to the full screen.
    /// A smaller band = less hand travel to cross the screen.</summary>
    public void SetActiveRegion(double x0, double x1, double y0, double y1)
    { _amX0 = x0; _amX1 = x1; _amY0 = y0; _amY1 = y1; }

    /// <summary>Store a per-hand calibration (e.g. "Left"/"Right"), applied whenever that hand is in view.</summary>
    public void SetCalibration(string hand, GestureCalibration c) => _cals[hand] = c;

    /// <summary>Select the calibration for the hand currently in view (call before <see cref="Feed"/>). Falls back
    /// to the default fit if that hand hasn't been calibrated — never borrows the other hand's (different geometry).</summary>
    public void UseHand(string? hand)
    {
        var c = hand is not null && _cals.TryGetValue(hand, out var hc) ? hc : GestureCalibration.Default;
        // Apply only the calibrated REACH; pinch thresholds stay fixed (see fields above).
        _amX0 = c.RegionX0; _amX1 = c.RegionX1; _amY0 = c.RegionY0; _amY1 = c.RegionY1;
    }

    /// <summary>Feed one frame (21 landmarks + a timestamp in seconds). Returns the cursor + click, or null when
    /// no hand is present (fewer than 21 points).</summary>
    public GestureFrame? Feed(IReadOnlyList<HandPoint> lm, double tSeconds)
    {
        if (lm is null || lm.Count < 21)
        { _zPrev = null; _dwellArmed = false; _dwellGrabbed = false; _dwellClicked = false; _pinchDown = false; _dragging = false; _haveLast = false; return null; }

        var tip = lm[8];
        var sx = _fx.Filter(tip.X, tSeconds);
        var sy = _fy.Filter(tip.Y, tSeconds);
        // Absolute: hand position → cursor position, active region stretched to the whole screen.
        var x = Remap(sx, _amX0, _amX1);
        var y = Remap(sy, _amY0, _amY1);

        var click = false;
        var pressed = false;
        switch (Mode)
        {
            case ClickMode.Pinch:
                // Pinch = HOLD the left button. Pinch down anchors the grab point (frozen for a precise click);
                // move past DragThreshold while held and it becomes a DRAG (cursor follows → the window/tab
                // follows); open the hand to release. A quick pinch-release with no move is a plain click.
                var wasDown = _pinchDown;
                UpdatePinch(lm);
                if (!wasDown && _pinchDown) { _frozenX = _haveLast ? _lastX : x; _frozenY = _haveLast ? _lastY : y; _dragging = false; }
                if (_pinchDown)
                {
                    if (!_dragging && Math.Abs(x - _frozenX) + Math.Abs(y - _frozenY) > DragThreshold) _dragging = true;
                    if (!_dragging) { x = _frozenX; y = _frozenY; } // hold the grab anchor steady until a real drag begins
                    pressed = true;
                }
                break;
            case ClickMode.Dwell: (click, pressed) = DwellUpdate(x, y, tSeconds); break; // hover=click, keep holding=grab+drag
            default: click = AirTapClick(tip.Z, tSeconds); break;
        }

        if (Locked) { click = false; pressed = false; }
        _lastX = x; _lastY = y; _haveLast = true;
        return new GestureFrame(x, y, click, pressed);
    }

    private static double Remap(double v, double lo, double hi) =>
        hi > lo ? Math.Clamp((v - lo) / (hi - lo), 0, 1) : Math.Clamp(v, 0, 1);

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

    // Track the pinch as a HELD state (thumb tip meets index tip), with hysteresis so jitter around the threshold
    // can't flutter the button. Down while pinched, up once the hand clearly reopens.
    private void UpdatePinch(IReadOnlyList<HandPoint> lm)
    {
        var scale = Dist(lm[0], lm[5]);                 // wrist→index-knuckle = the hand's on-screen size
        var ratio = scale > 0 ? Dist(lm[4], lm[8]) / scale : double.MaxValue;
        if (!_pinchDown && ratio < _pinchDownRatio) _pinchDown = true;
        else if (_pinchDown && ratio > _pinchReleaseRatio) _pinchDown = false;
    }

    // Dwell = hover-still to act. Hold still ~0.8s → a one-shot CLICK (unchanged, fast). KEEP holding to ~1.5s →
    // GRAB (button held down); then moving your hand DRAGS, and holding still again drops it. Returns (click, held).
    private (bool click, bool pressed) DwellUpdate(double x, double y, double t)
    {
        var moved = Math.Abs(x - _dwellX) + Math.Abs(y - _dwellY) > DwellMove;

        if (!_dwellGrabbed)
        {
            if (!_dwellArmed || moved)
            {
                _dwellArmed = true; _dwellClicked = false; _dwellX = x; _dwellY = y; _dwellSince = t; // moving re-arms
                return (false, false);
            }
            var held = t - _dwellSince;
            var click = false;
            if (!_dwellClicked && held >= DwellSeconds) { _dwellClicked = true; click = true; } // click at ~0.8s
            if (held >= DwellGrabSeconds) { _dwellGrabbed = true; _dwellX = x; _dwellY = y; _dwellSince = t; } // grab if you keep holding
            return (click, _dwellGrabbed);
        }

        // Grabbed → dragging. Moving keeps it held and resets the drop timer; a brief, wobble-tolerant pause drops
        // it. (Lowering the hand out of view also drops it, via the App's release-on-hand-loss.)
        if (Math.Abs(x - _dwellX) + Math.Abs(y - _dwellY) > DwellDropMove) { _dwellX = x; _dwellY = y; _dwellSince = t; }
        else if (t - _dwellSince >= DwellDropSeconds) { _dwellGrabbed = false; _dwellArmed = false; }
        return (false, _dwellGrabbed);
    }

    private static double Dist(HandPoint a, HandPoint b)
    {
        double dx = a.X - b.X, dy = a.Y - b.Y;
        return Math.Sqrt(dx * dx + dy * dy);
    }
}
