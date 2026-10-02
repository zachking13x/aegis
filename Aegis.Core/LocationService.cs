using System.Text.Json;

namespace Aegis.Core;

/// <summary>
/// "Where is Zach right now?" — a cached, background-refreshed location Marvin can ALWAYS draw on, so it never
/// has to ask. Prefers the pinned home town (<see cref="WeatherLocation.Pinned"/>, which Zach set explicitly),
/// otherwise coarse IP geolocation (ip-api.com — no key, no permission prompt). Cached so the per-turn context
/// block and the get_location tool are instant; refreshed on a TTL. The only network hit is the free geo
/// lookup; nothing personal leaves the machine.
/// </summary>
public sealed class LocationService
{
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(8) };

    public readonly record struct Location(double Lat, double Lon, string City, string Region, string Country, bool Pinned);

    private Location? _cached;
    private DateTime _fetchedUtc = DateTime.MinValue;
    private static readonly TimeSpan Ttl = TimeSpan.FromMinutes(30);

    /// <summary>Most recent known location WITHOUT touching the network. Pinned home town always wins; else the
    /// last IP fetch (null before the first one).</summary>
    public Location? Cached => Pinned() ?? _cached;

    /// <summary>A short place label ("Winchester, Kentucky") for the per-turn context, or null if unknown.</summary>
    public string? Label => Cached is { } l ? Compose(l) : null;

    /// <summary>Current location, fetching from the network only when the cache is empty/stale. Pinned wins.</summary>
    public async Task<Location?> CurrentAsync(bool forceRefresh = false, CancellationToken ct = default)
    {
        if (Pinned() is { } p) return p;
        if (!forceRefresh && _cached is { } c && DateTime.UtcNow - _fetchedUtc < Ttl) return c;
        try
        {
            using var doc = JsonDocument.Parse(await _http.GetStringAsync(
                "http://ip-api.com/json/?fields=lat,lon,city,regionName,country", ct));
            var g = doc.RootElement;
            var loc = new Location(
                g.GetProperty("lat").GetDouble(), g.GetProperty("lon").GetDouble(),
                Str(g, "city"), Str(g, "regionName"), Str(g, "country"), Pinned: false);
            _cached = loc;
            _fetchedUtc = DateTime.UtcNow;
            return loc;
        }
        catch { return _cached; } // keep the last good value on a transient failure
    }

    /// <summary>Warm the cache in the background (startup + on a timer) so the ambient context always has it.</summary>
    public void WarmUp() => _ = CurrentAsync();

    private static Location? Pinned() =>
        WeatherLocation.Pinned is { } p ? new Location(p.Lat, p.Lon, p.City, "", "", Pinned: true) : null;

    private static string Compose(Location l) =>
        string.Join(", ", new[] { l.City, l.Region, l.Country }.Where(s => !string.IsNullOrWhiteSpace(s)));

    private static string Str(JsonElement e, string k) => e.TryGetProperty(k, out var v) ? v.GetString() ?? "" : "";
}
