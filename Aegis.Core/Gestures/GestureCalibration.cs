namespace Aegis.Core.Gestures;

/// <summary>
/// A per-hand fit for hand control, so pinch and cursor-reach are right for THIS hand at THIS camera distance
/// instead of hard-coded guesses. Pinch is two ratio thresholds (thumb–index distance / hand scale): below
/// <see cref="PinchDown"/> = grab, above <see cref="PinchRelease"/> = let go. The active region is the fraction
/// of the camera frame the fingertip actually sweeps, stretched to the whole screen (so every edge is reachable).
/// </summary>
public sealed record GestureCalibration(
    double PinchDown, double PinchRelease,
    double RegionX0, double RegionX1, double RegionY0, double RegionY1)
{
    /// <summary>Default reach box, set from a real recorded session of Zach sweeping his comfortable "screen
    /// width": his fingertip reaches x≈0.03–0.83, y≈0.12–0.80 in frame, so THAT band maps to the whole screen
    /// (the old 0.15–0.85/0.14–0.84 demanded he reach x≈0.92 on the right, which he can't — the right edge was
    /// unreachable). (Pinch fields kept but unused for reach; the interpreter's UseHand applies the region only.)</summary>
    public static readonly GestureCalibration Default = new(0.50, 0.65, 0.03, 0.83, 0.12, 0.80);

    /// <summary>Compute a fit from what the camera saw during calibration: the ratio while PINCHED, the ratio
    /// while OPEN, and the fingertip travel box. Down/release land inside the gap between pinched and open (with
    /// hysteresis); the active region is the swept box (a hair inset so the very extremes still reach 0/1).</summary>
    public static GestureCalibration FromSamples(
        double pinchRatio, double openRatio,
        double xMin, double xMax, double yMin, double yMax)
    {
        // Guard against a too-small or inverted gap (bad capture) — fall back to a usable spread.
        var lo = Math.Min(pinchRatio, openRatio);
        var span = Math.Max(0.12, Math.Abs(openRatio - pinchRatio));
        var down = lo + 0.35 * span;      // must clearly close past the pinched value to grab
        var release = lo + 0.70 * span;   // opens well before fully open so a normal release lets go

        // Active region: pull the swept box in ~6% so the corners are comfortably reachable, and never invert.
        var (rx0, rx1) = Inset(xMin, xMax);
        var (ry0, ry1) = Inset(yMin, yMax);
        return new GestureCalibration(down, release, rx0, rx1, ry0, ry1);
    }

    private static (double, double) Inset(double a, double b)
    {
        double lo = Math.Min(a, b), hi = Math.Max(a, b);
        if (hi - lo < 0.15) { var m = (lo + hi) / 2; lo = m - 0.15; hi = m + 0.15; } // too little travel → widen
        var pad = (hi - lo) * 0.06;
        return (Math.Clamp(lo + pad, 0, 1), Math.Clamp(hi - pad, 0, 1));
    }
}
