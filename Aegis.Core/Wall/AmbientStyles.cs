namespace Aegis.Core.Wall;

/// <summary>The ambient scene's art styles (drawn by wall.html — the names must match its painters).</summary>
public static class AmbientStyles
{
    public static readonly string[] All = ["flow", "aurora", "stars", "waves", "embers"];

    /// <summary>"northern lights" → aurora, "space" → stars… Null if it isn't one of them.</summary>
    public static string? Parse(string? spoken) => spoken?.Trim().ToLowerInvariant() switch
    {
        "flow" or "flow field" or "lines" or "swirls" or "swirl" or "threads" => "flow",
        "aurora" or "northern lights" or "aurora borealis" or "lights" => "aurora",
        "stars" or "starfield" or "star field" or "space" or "galaxy" or "warp" => "stars",
        "waves" or "wave" or "ocean" or "sea" or "water" => "waves",
        "embers" or "fire" or "fireplace" or "sparks" or "campfire" => "embers",
        _ => null,
    };

    public static string Label(string style) => style switch
    {
        "flow" => "flow field", "aurora" => "aurora", "stars" => "starfield", "waves" => "waves", "embers" => "embers",
        _ => style,
    };
}
