using System.Text.Json;

namespace Aegis.Core;

/// <summary>
/// Home location pinned by the user (so weather isn't at the mercy of coarse ISP geolocation — Zach's new
/// ISP geolocated to Louisville when he's in Winchester). When set, EVERY weather surface (cockpit vitals,
/// the brain's get_weather, the morning briefing) uses it. Null = fall back to IP geolocation.
/// </summary>
public static class WeatherLocation
{
    public static (double Lat, double Lon, string City)? Pinned { get; set; }
}

/// <summary>
/// TASK-41 live weather panel. Free, no API key: ip-api.com for coarse geolocation,
/// open-meteo.com for current conditions. Caller caches/refreshes (~15 min).
/// </summary>
public sealed class WeatherService
{
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(8) };

    public readonly record struct Weather(double TempC, string Description, string City, double? HighC = null,
        double? LowC = null, double? Humidity = null, double? WindKph = null, double? Uv = null);

    /// <summary>One day of the forecast. Temps in Celsius; F is derived when presenting.</summary>
    public readonly record struct DayForecast(DateOnly Date, double HighC, double LowC, string Description, int? PrecipChancePct);

    public static double ToF(double c) => Math.Round(c * 9 / 5 + 32);

    /// <summary>Resolve a place name ("Winchester, KY") to coordinates via open-meteo's free geocoder, so the
    /// user can pin their real town instead of trusting coarse IP geolocation. Null if it can't be found.</summary>
    public async Task<(double Lat, double Lon, string City)?> GeocodeAsync(string place, CancellationToken ct = default)
    {
        var name = place.Trim();
        if (name.Length == 0) return null;
        // Geocoder matches on the first token best; pass the city, keep any state as a hint in the name.
        var query = Uri.EscapeDataString(name.Split(',')[0].Trim());
        try
        {
            using var doc = JsonDocument.Parse(await _http.GetStringAsync(
                $"https://geocoding-api.open-meteo.com/v1/search?name={query}&count=5&language=en&format=json", ct));
            if (!doc.RootElement.TryGetProperty("results", out var results) || results.GetArrayLength() == 0)
                return null;
            // If the user gave a state/region, prefer a match whose admin1 matches it (e.g. "KY"/"Kentucky").
            var stateHint = name.Contains(',') ? name[(name.IndexOf(',') + 1)..].Trim() : "";
            JsonElement pick = results[0];
            if (stateHint.Length > 0)
                foreach (var r in results.EnumerateArray())
                    if (r.TryGetProperty("admin1", out var a1) && (a1.GetString() ?? "").Contains(stateHint, StringComparison.OrdinalIgnoreCase))
                    { pick = r; break; }
            var city = pick.TryGetProperty("name", out var nm) ? nm.GetString() ?? name : name;
            return (pick.GetProperty("latitude").GetDouble(), pick.GetProperty("longitude").GetDouble(), city);
        }
        catch { return null; }
    }

    private static readonly Dictionary<int, string> WmoCodes = new()
    {
        [0] = "Clear", [1] = "Mainly clear", [2] = "Partly cloudy", [3] = "Overcast",
        [45] = "Fog", [48] = "Rime fog", [51] = "Light drizzle", [53] = "Drizzle", [55] = "Heavy drizzle",
        [61] = "Light rain", [63] = "Rain", [65] = "Heavy rain", [71] = "Light snow", [73] = "Snow",
        [75] = "Heavy snow", [77] = "Snow grains", [80] = "Showers", [81] = "Showers", [82] = "Violent showers",
        [85] = "Snow showers", [86] = "Snow showers", [95] = "Thunderstorm", [96] = "Thunderstorm", [99] = "Thunderstorm",
    };

    public async Task<Weather?> GetAsync((double Lat, double Lon, string City)? at = null, CancellationToken ct = default)
    {
        try
        {
            at ??= WeatherLocation.Pinned; // caller's override, else the pinned home location, else IP below
            double lat, lon; string city;
            if (at is { } pin) { lat = pin.Lat; lon = pin.Lon; city = pin.City; }   // pinned home location
            else
            {
                // Coarse location from IP — no permissions, no key.
                using var geoDoc = JsonDocument.Parse(
                    await _http.GetStringAsync("http://ip-api.com/json/?fields=lat,lon,city", ct));
                var geo = geoDoc.RootElement;
                lat = geo.GetProperty("lat").GetDouble();
                lon = geo.GetProperty("lon").GetDouble();
                city = geo.TryGetProperty("city", out var c) ? c.GetString() ?? "" : "";
            }

            var url = $"https://api.open-meteo.com/v1/forecast?latitude={lat:0.00}&longitude={lon:0.00}" +
                      "&current=temperature_2m,weather_code,relative_humidity_2m,wind_speed_10m,uv_index" +
                      "&daily=temperature_2m_max,temperature_2m_min&timezone=auto&forecast_days=1";
            using var wxDoc = JsonDocument.Parse(await _http.GetStringAsync(url, ct));
            var root = wxDoc.RootElement;
            var current = root.GetProperty("current");
            var temp = current.GetProperty("temperature_2m").GetDouble();
            var code = current.GetProperty("weather_code").GetInt32();
            double? Cur(string k) => current.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : null;
            var humidity = Cur("relative_humidity_2m");
            var wind = Cur("wind_speed_10m");
            var uv = Cur("uv_index");

            double? high = null, low = null;
            if (root.TryGetProperty("daily", out var daily))
            {
                if (daily.TryGetProperty("temperature_2m_max", out var hi) && hi.GetArrayLength() > 0) high = hi[0].GetDouble();
                if (daily.TryGetProperty("temperature_2m_min", out var lo) && lo.GetArrayLength() > 0) low = lo[0].GetDouble();
            }

            return new Weather(temp, WmoCodes.GetValueOrDefault(code, "—"), city, high, low, humidity, wind, uv);
        }
        catch
        {
            return null; // panel shows "—" rather than failing the cockpit
        }
    }

    /// <summary>
    /// A multi-day forecast (auto-located by IP — no permission, no key), so the brain can answer "what's the
    /// weather this weekend?" itself instead of asking Zach where he is. Returns the city + one entry per day.
    /// </summary>
    public async Task<(string City, IReadOnlyList<DayForecast> Days)?> GetForecastAsync(
        int days = 7, (double Lat, double Lon, string City)? at = null, CancellationToken ct = default)
    {
        days = Math.Clamp(days, 1, 16);
        try
        {
            at ??= WeatherLocation.Pinned; // caller's override, else the pinned home location, else IP below
            double lat, lon; string city;
            if (at is { } pin) { lat = pin.Lat; lon = pin.Lon; city = pin.City; }   // pinned home location
            else
            {
                using var geoDoc = JsonDocument.Parse(
                    await _http.GetStringAsync("http://ip-api.com/json/?fields=lat,lon,city", ct));
                var geo = geoDoc.RootElement;
                lat = geo.GetProperty("lat").GetDouble();
                lon = geo.GetProperty("lon").GetDouble();
                city = geo.TryGetProperty("city", out var c) ? c.GetString() ?? "" : "";
            }

            var url = $"https://api.open-meteo.com/v1/forecast?latitude={lat:0.00}&longitude={lon:0.00}" +
                      "&daily=weather_code,temperature_2m_max,temperature_2m_min,precipitation_probability_max" +
                      $"&timezone=auto&forecast_days={days}";
            using var doc = JsonDocument.Parse(await _http.GetStringAsync(url, ct));
            var daily = doc.RootElement.GetProperty("daily");
            var dates = daily.GetProperty("time");
            var codes = daily.GetProperty("weather_code");
            var highs = daily.GetProperty("temperature_2m_max");
            var lows = daily.GetProperty("temperature_2m_min");
            var precip = daily.TryGetProperty("precipitation_probability_max", out var p) ? p : default;

            var list = new List<DayForecast>();
            for (var i = 0; i < dates.GetArrayLength(); i++)
            {
                var date = DateOnly.Parse(dates[i].GetString()!);
                int? pc = precip.ValueKind == JsonValueKind.Array && i < precip.GetArrayLength() && precip[i].ValueKind == JsonValueKind.Number
                    ? precip[i].GetInt32() : null;
                list.Add(new DayForecast(date, highs[i].GetDouble(), lows[i].GetDouble(),
                    WmoCodes.GetValueOrDefault(codes[i].GetInt32(), "—"), pc));
            }
            return (city, list);
        }
        catch
        {
            return null;
        }
    }
}
