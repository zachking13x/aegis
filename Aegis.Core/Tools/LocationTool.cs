using System.Text.Json;

namespace Aegis.Core.Tools;

/// <summary>
/// get_location — hand back Zach's CURRENT location so Marvin never has to ask "where are you?". Uses his
/// pinned home town if set, else coarse IP geolocation (no key, no permission). The location is also injected
/// into every turn's context, so most of the time the model already knows it; this is the explicit tool for
/// "where am I", and the way it can always PULL the location whenever a task needs it.
/// </summary>
public sealed class LocationTool(LocationService location) : ITool
{
    public string Name => "get_location";

    public string Description =>
        "Get Zach's CURRENT location (city/region) yourself — NEVER ask him where he is. Uses his pinned home " +
        "town if set, otherwise his network (IP) location. Use for 'where am I', or whenever you need his " +
        "location to answer or do something. Returns the place name.";

    public object InputSchema => new { type = "object", properties = new { } };

    public async Task<string> ExecuteAsync(JsonElement input)
    {
        var loc = await location.CurrentAsync();
        if (loc is not { } l) return "I couldn't determine your location right now.";
        var where = string.Join(", ", new[] { l.City, l.Region, l.Country }.Where(s => s.Length > 0));
        var how = l.Pinned ? "your pinned home town" : "your network location";
        return where.Length > 0
            ? $"You're in {where} ({how})."
            : "I couldn't pin down a city for your location right now.";
    }
}
