namespace Aegis.Core;

/// <summary>
/// The week's forecast in a few plain lines for the Weather screen: the warmest day, the coolest night, and
/// when rain is likely. Pure (no I/O) so it's unit-tested; the screen draws the per-day cards itself.
/// </summary>
public static class WeatherSummary
{
    public const int LikelyRainPct = 50;  // at or above: "rain likely"
    public const int SomeRainPct = 30;    // at or above: "some chance"

    public static IReadOnlyList<string> Describe(IReadOnlyList<WeatherService.DayForecast> days, DateOnly today)
    {
        if (days.Count == 0) return [];
        var lines = new List<string>();

        var warm = days.MaxBy(d => d.HighC);
        var cool = days.MinBy(d => d.LowC);
        lines.Add($"Warmest {Name(warm.Date, today)} at {WeatherService.ToF(warm.HighC):0}°F.");
        lines.Add($"Coolest night {Name(cool.Date, today)} at {WeatherService.ToF(cool.LowC):0}°F.");

        var withRain = days.Where(d => d.PrecipChancePct is not null).ToList();
        if (withRain.Count == 0) return lines; // no rain data: say nothing rather than guess "dry"

        var likely = withRain.Where(d => d.PrecipChancePct >= LikelyRainPct).ToList();
        var best = withRain.MaxBy(d => d.PrecipChancePct);
        if (likely.Count > 0)
            lines.Add("Rain likely " + Join(likely.Select(d => $"{Name(d.Date, today)} ({d.PrecipChancePct}%)")) + ".");
        else if (best.PrecipChancePct >= SomeRainPct)
            lines.Add($"Some chance of rain {Name(best.Date, today)} ({best.PrecipChancePct}%), otherwise dry.");
        else
            lines.Add($"Dry all week — no day above a {SomeRainPct}% chance of rain.");
        return lines;
    }

    public static string Name(DateOnly date, DateOnly today) =>
        date == today ? "today" : date == today.AddDays(1) ? "tomorrow" : date.DayOfWeek.ToString();

    private static string Join(IEnumerable<string> parts)
    {
        var p = parts.ToList();
        return p.Count <= 1 ? string.Concat(p) : string.Join(", ", p.Take(p.Count - 1)) + " and " + p[^1];
    }
}
