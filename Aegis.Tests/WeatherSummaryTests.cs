using Aegis.Core;
using Xunit;
using Day = Aegis.Core.WeatherService.DayForecast;

namespace Aegis.Tests;

public class WeatherSummaryTests
{
    private static readonly DateOnly Today = new(2026, 9, 22); // a Tuesday

    // temps given in °F for readability; the forecast stores Celsius
    private static Day D(int offset, double hiF, double loF, int? rain) =>
        new(Today.AddDays(offset), (hiF - 32) * 5 / 9, (loF - 32) * 5 / 9, "Clear", rain);

    [Fact]
    public void Names_the_warmest_day_and_coolest_night()
    {
        var lines = WeatherSummary.Describe([D(0, 70, 55, 0), D(1, 78, 58, 0), D(5, 66, 49, 0)], Today);
        Assert.Equal("Warmest tomorrow at 78°F.", lines[0]);
        Assert.Equal("Coolest night Sunday at 49°F.", lines[1]);
    }

    [Fact]
    public void Lists_every_day_rain_is_likely()
    {
        var lines = WeatherSummary.Describe([D(0, 70, 55, 10), D(4, 70, 55, 70), D(5, 70, 55, 60)], Today);
        Assert.Equal("Rain likely Saturday (70%) and Sunday (60%).", lines[2]);
    }

    [Fact]
    public void Mentions_the_best_chance_when_nothing_is_likely()
    {
        var lines = WeatherSummary.Describe([D(0, 70, 55, 10), D(3, 70, 55, 40)], Today);
        Assert.Equal("Some chance of rain Friday (40%), otherwise dry.", lines[2]);
    }

    [Fact]
    public void Says_dry_when_every_day_is_low()
    {
        var lines = WeatherSummary.Describe([D(0, 70, 55, 5), D(1, 70, 55, 20)], Today);
        Assert.StartsWith("Dry all week", lines[2]);
    }

    [Fact]
    public void Says_nothing_about_rain_without_rain_data() =>
        Assert.Equal(2, WeatherSummary.Describe([D(0, 70, 55, null)], Today).Count);

    [Fact]
    public void Empty_forecast_gives_no_lines() => Assert.Empty(WeatherSummary.Describe([], Today));
}
