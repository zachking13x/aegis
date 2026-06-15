using System.Text.Json;

namespace Aegis.Core;

/// <summary>
/// TASK-41 live weather panel. Free, no API key: ip-api.com for coarse geolocation,
/// open-meteo.com for current conditions. Caller caches/refreshes (~15 min).
/// </summary>
public sealed class WeatherService
{
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(8) };

    public readonly record struct Weather(double TempC, string Description, string City);

    private static readonly Dictionary<int, string> WmoCodes = new()
    {
        [0] = "Clear", [1] = "Mainly clear", [2] = "Partly cloudy", [3] = "Overcast",
        [45] = "Fog", [48] = "Rime fog", [51] = "Light drizzle", [53] = "Drizzle", [55] = "Heavy drizzle",
        [61] = "Light rain", [63] = "Rain", [65] = "Heavy rain", [71] = "Light snow", [73] = "Snow",
        [75] = "Heavy snow", [77] = "Snow grains", [80] = "Showers", [81] = "Showers", [82] = "Violent showers",
        [85] = "Snow showers", [86] = "Snow showers", [95] = "Thunderstorm", [96] = "Thunderstorm", [99] = "Thunderstorm",
    };

    public async Task<Weather?> GetAsync(CancellationToken ct = default)
    {
        try
        {
            // Coarse location from IP — no permissions, no key.
            using var geoDoc = JsonDocument.Parse(
                await _http.GetStringAsync("http://ip-api.com/json/?fields=lat,lon,city", ct));
            var geo = geoDoc.RootElement;
            var lat = geo.GetProperty("lat").GetDouble();
            var lon = geo.GetProperty("lon").GetDouble();
            var city = geo.TryGetProperty("city", out var c) ? c.GetString() ?? "" : "";

            var url = $"https://api.open-meteo.com/v1/forecast?latitude={lat:0.00}&longitude={lon:0.00}" +
                      "&current=temperature_2m,weather_code";
            using var wxDoc = JsonDocument.Parse(await _http.GetStringAsync(url, ct));
            var current = wxDoc.RootElement.GetProperty("current");
            var temp = current.GetProperty("temperature_2m").GetDouble();
            var code = current.GetProperty("weather_code").GetInt32();

            return new Weather(temp, WmoCodes.GetValueOrDefault(code, "—"), city);
        }
        catch
        {
            return null; // panel shows "—" rather than failing the cockpit
        }
    }
}
