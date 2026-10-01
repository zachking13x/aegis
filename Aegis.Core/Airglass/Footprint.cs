namespace Aegis.Core.Airglass;

/// <summary>
/// Where the projection actually IS on screen. The hologram window fills its whole display, so asking "is the
/// hand over the hologram?" with the window rect answers yes for every pixel — which silently swallowed every
/// dwell-click and window grab the moment it went fullscreen. The subject only occupies a centred box, so
/// that's what the hand pipeline has to test.
/// </summary>
public static class Footprint
{
    /// <summary>Half-width of the subject as a fraction of the display's SHORT side, at scale 1.</summary>
    public const double HalfOfShortSide = 0.36;

    /// <summary>The subject rides slightly above centre — the emitter plate takes the bottom of the frame.</summary>
    public const double RiseOfHeight = 0.04;

    public static bool Contains(double left, double top, double width, double height, double scale, double px, double py)
    {
        if (width <= 0 || height <= 0) return false;
        var half = Math.Min(width, height) * HalfOfShortSide * Math.Clamp(scale, 0.25, 4);
        var cx = left + width / 2;
        var cy = top + height / 2 - height * RiseOfHeight;
        return Math.Abs(px - cx) <= half && Math.Abs(py - cy) <= half;
    }
}
