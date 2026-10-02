using System.Text;
using System.Text.Json;
using Aegis.Core.Memory;

namespace Aegis.Core.Tools;

/// <summary>
/// Weather, resolved by Marvin itself. It knows the location — a pinned home town if Zach set one, else coarse
/// IP geolocation — so it NEVER asks where he is. If he names/corrects a place ("weather in Winchester",
/// "I'm in Winchester not Louisville"), pass 'location' and it PINS that town for good (fixing the cockpit and
/// briefing too). Returns current conditions + a multi-day °F forecast.
/// </summary>
public sealed class WeatherTool(WeatherService weather, MemoryStore memory) : ITool
{
    private const string LocationKey = "weather location";

    public WeatherTool(WeatherService weather) : this(weather, null!) { } // memory optional (Console)

    public string Name => "get_weather";
    public string Description =>
        "Get the weather for Zach's location (a pinned home town if set, else auto-detected — NEVER ask where he " +
        "is) plus a forecast, in °F. Use for 'what's the weather', 'weather this weekend', 'jacket tomorrow?'. " +
        "'days' = forecast days (default 7). Pass 'location' ONLY when he names or corrects a place (e.g. " +
        "'weather in Winchester', 'I live in Winchester KY not Louisville') — that pins the town for next time.";
    public object InputSchema => new
    {
        type = "object",
        properties = new
        {
            days = new { type = "integer", description = "How many forecast days to return (default 7, max 16)." },
            location = new { type = "string", description = "A town to use AND pin as home, e.g. 'Winchester, KY'. Only when he names/corrects it." },
        },
    };

    public async Task<string> ExecuteAsync(JsonElement input)
    {
        var days = input.TryGetProperty("days", out var d) && d.TryGetInt32(out var n) ? n : 7;
        var place = (input.TryGetProperty("location", out var l) ? l.GetString() : null)?.Trim() ?? "";

        // A named location pins the home town (geocode → set the shared pin + persist).
        if (place.Length > 0)
        {
            var geo = await weather.GeocodeAsync(place);
            if (geo is { } g)
            {
                WeatherLocation.Pinned = g;
                memory?.SetPreference(LocationKey, place);
            }
            else
                return $"I couldn't find '{place}' on the map — try 'City, State' (e.g. 'Winchester, KY').";
        }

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
