using System.Text.Json;
using Aegis.Core;
using Aegis.Core.Tools;
using Xunit;

#pragma warning disable xUnit1031

namespace Aegis.Tests;

/// <summary>
/// AEGIS can always pull Zach's location so it never has to ask. The pinned home town wins with no network
/// call; get_location reports it. (The IP fallback is exercised live, not in a unit test.) These save/restore
/// the shared pin so they don't disturb other tests.
/// </summary>
public class LocationTests
{
    [Fact]
    public async Task Pinned_home_town_wins_and_needs_no_network()
    {
        var prev = WeatherLocation.Pinned;
        try
        {
            WeatherLocation.Pinned = (38.0, -84.18, "Winchester");
            var svc = new LocationService();
            Assert.Equal("Winchester", svc.Label);               // ambient label, instant
            var loc = await svc.CurrentAsync();
            Assert.True(loc!.Value.Pinned);
            Assert.Equal("Winchester", loc.Value.City);
        }
        finally { WeatherLocation.Pinned = prev; }
    }

    [Fact]
    public void No_pin_and_no_fetch_yields_no_label()
    {
        var prev = WeatherLocation.Pinned;
        try
        {
            WeatherLocation.Pinned = null;
            Assert.Null(new LocationService().Label); // nothing cached yet, nothing pinned → omit from context
        }
        finally { WeatherLocation.Pinned = prev; }
    }

    [Fact]
    public async Task get_location_tool_reports_the_pinned_town_and_never_asks()
    {
        var prev = WeatherLocation.Pinned;
        try
        {
            WeatherLocation.Pinned = (38.0, -84.18, "Winchester");
            var reply = await new LocationTool(new LocationService())
                .ExecuteAsync(JsonSerializer.SerializeToElement(new { }));
            Assert.Contains("Winchester", reply);
            Assert.Contains("pinned", reply, StringComparison.OrdinalIgnoreCase);
        }
        finally { WeatherLocation.Pinned = prev; }
    }
}
