namespace Aegis.Core.Gestures;

/// <summary>
/// The 1€ (One-Euro) filter — the standard low-latency smoothing for noisy interactive signals (Casiez et al.).
/// It's the difference between a hand cursor that feels instant and one that lags: it smooths hard when the
/// pointer is nearly still (kills jitter) and barely at all when it's moving fast (no lag on quick motion), by
/// raising the cutoff frequency with speed. Tunable: <paramref name="minCutoff"/> lower = smoother-but-laggier
/// at rest; <paramref name="beta"/> higher = snappier on fast moves.
/// </summary>
public sealed class OneEuroFilter(double minCutoff = 1.2, double beta = 0.6, double dCutoff = 1.0)
{
    private double _xPrev, _dxPrev;
    private double _tPrev;
    private bool _has;

    public void Reset() => _has = false;

    public double Filter(double x, double tSeconds)
    {
        if (!_has) { _has = true; _tPrev = tSeconds; _xPrev = x; _dxPrev = 0; return x; }

        var dt = tSeconds - _tPrev;
        if (dt <= 0) dt = 1.0 / 60; // guard against equal/decreasing timestamps
        _tPrev = tSeconds;

        // Derivative, low-pass filtered, then a speed-adaptive cutoff for the value itself.
        var dx = (x - _xPrev) / dt;
        var dxHat = Lerp(_dxPrev, dx, Alpha(dCutoff, dt));
        var cutoff = minCutoff + beta * Math.Abs(dxHat);
        var xHat = Lerp(_xPrev, x, Alpha(cutoff, dt));

        _xPrev = xHat;
        _dxPrev = dxHat;
        return xHat;
    }

    private static double Alpha(double cutoff, double dt)
    {
        var tau = 1.0 / (2 * Math.PI * cutoff);
        return 1.0 / (1.0 + tau / dt);
    }

    private static double Lerp(double prev, double cur, double a) => prev + a * (cur - prev);
}
