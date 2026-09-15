using System.Text;
using System.Text.Json;

namespace Aegis.Core.Tools;

/// <summary>
/// Weather, resolved by AEGIS itself — it already knows the location (coarse IP geolocation, no permission,
/// no key), so it NEVER asks Zach where he is. Returns current conditions plus a multi-day forecast in °F
/// (US), so "what's it like this weekend / tomorrow / this week?" is answered from real data, not by opening
/// a browser. The model reads the days and picks out the ones the question is about.
/// </summary>
public sealed class WeatherTool(WeatherService weather) : ITool
{
    public string Name => "get_weather";
    public string Description =>
        "Get the weather for Zach's current location (auto-detected — NEVER ask him where he is) and a forecast. " +
        "Returns current temp/conditions and a day-by-day forecast (date, high/low °F, conditions, chance of " +
        "precip). Use it for 'what's the weather', 'weather this weekend', 'do I need a jacket tomorrow', etc. " +
        "'days' is how many forecast days to include (default 7, enough for 'this weekend'/'this week').";
    public object InputSchema => new
    {
        type = "object",
        properties = new
        {
            days = new { type = "integer", description = "How many forecast days to return (default 7, max 16)." },
        },
    };

    public async Task<string> ExecuteAsync(JsonElement input)
    {
        var days = input.TryGetProperty("days", out var d) && d.TryGetInt32(out var n) ? n : 7;

        var forecast = await weather.GetForecastAsync(days);
        if (forecast is not { } f)
            return "I couldn't reach the weather service just now (network). Try again in a moment.";

        var sb = new StringBuilder();
        var where = string.IsNullOrWhiteSpace(f.City) ? "your area" : f.City;

        var current = await weather.GetAsync();
        if (current is { } cur)
            sb.AppendLine($"Now in {where}: {WeatherService.ToF(cur.TempC):0}°F, {cur.Description}"
                + (cur.HighC is { } h ? $" (today {WeatherService.ToF(cur.LowC ?? cur.TempC):0}–{WeatherService.ToF(h):0}°F)" : ""));
        else
            sb.AppendLine($"Forecast for {where}:");

        foreach (var day in f.Days)
        {
            var label = day.Date == DateOnly.FromDateTime(DateTime.Today) ? "Today"
                : day.Date == DateOnly.FromDateTime(DateTime.Today.AddDays(1)) ? "Tomorrow"
                : day.Date.ToString("ddd MMM d");
            var precip = day.PrecipChancePct is { } pc && pc > 0 ? $", {pc}% precip" : "";
            sb.AppendLine($"{label}: {WeatherService.ToF(day.LowC):0}–{WeatherService.ToF(day.HighC):0}°F, {day.Description}{precip}");
        }
        return sb.ToString().TrimEnd();
    }
}
