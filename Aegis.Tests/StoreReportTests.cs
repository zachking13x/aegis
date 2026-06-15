using System.Text.Json;
using Aegis.Core.Store;

namespace Aegis.Tests;

public class StoreReportTests
{
    [Theory]
    [InlineData("week", 7)]
    [InlineData("this week", 7)]
    [InlineData("month", 30)]
    [InlineData("today", 1)]
    [InlineData("14 days", 14)]
    [InlineData("90 days", 90)]
    [InlineData("gibberish", 30)] // default
    public void ParsePeriod_maps_to_the_right_window(string input, int expectedDays)
    {
        var (_, start, end) = StoreReportTool.ParsePeriod(input);
        Assert.Equal(expectedDays, end.DayNumber - start.DayNumber);
    }

    [Fact]
    public async Task Not_configured_degrades_gracefully_without_throwing()
    {
        // No credentials in SecretStore on a clean machine ⇒ a clear message, not a crash.
        var result = await new StoreReportTool().ExecuteAsync(
            JsonSerializer.SerializeToElement(new { app = "cat", period = "week" }));
        Assert.True(
            result.Contains("isn't connected", StringComparison.OrdinalIgnoreCase)
            || result.Contains("No Store apps", StringComparison.OrdinalIgnoreCase)
            || result.Contains("Couldn't pull", StringComparison.OrdinalIgnoreCase),
            $"unexpected: {result}");
    }

    [Fact]
    public void ParseAcquisitions_sums_installs_types_and_gross_revenue()
    {
        // Representative Dev Center appacquisitions envelope.
        using var doc = JsonDocument.Parse("""
        {
          "Value": [
            { "acquisitionType": "Free",  "acquisitionQuantity": 90, "purchasePriceUSDAmount": 0 },
            { "acquisitionType": "Trial", "acquisitionQuantity": 18, "purchasePriceUSDAmount": 0 },
            { "acquisitionType": "Paid",  "acquisitionQuantity": 12, "purchasePriceUSDAmount": 47.88 }
          ],
          "TotalCount": 3
        }
        """);
        var (installs, free, paid, trial, gross) = StoreAnalyticsClient.ParseAcquisitions(doc.RootElement);
        Assert.Equal(120, installs);
        Assert.Equal(90, free);
        Assert.Equal(12, paid);
        Assert.Equal(18, trial);
        Assert.Equal(47.88m, gross);
    }

    [Fact]
    public void ParseRatings_weights_star_buckets()
    {
        using var doc = JsonDocument.Parse("""
        { "Value": [ { "fiveStarRatingCount": 40, "fourStarRatingCount": 8, "oneStarRatingCount": 5 } ] }
        """);
        var (avg, count) = StoreAnalyticsClient.ParseRatings(doc.RootElement);
        Assert.Equal(53, count);
        Assert.NotNull(avg);
        Assert.Equal((40 * 5 + 8 * 4 + 5 * 1) / 53.0, avg!.Value, 3); // weighted mean
    }

    [Fact]
    public void ToSummary_renders_the_real_fields()
    {
        var report = new StoreReport(
            App: "Clean Aim Tracker", Period: "the last week",
            Installs: 120, FreeAcquisitions: 90, PaidAcquisitions: 12, TrialAcquisitions: 18,
            TrialToPaidPercent: 40.0, AverageRating: 4.6, RatingCount: 53,
            GrossRevenueUsd: 47.88m,
            RecentReviews: [new ReviewSummary(5, "Love it", "Best aim trainer", "Zed", "2026-06-12")]);

        var s = report.ToSummary();
        Assert.Contains("120 acquisitions", s);
        Assert.Contains("12 paid", s);
        Assert.Contains("trial→paid 40", s);
        Assert.Contains("4.6", s);
        Assert.Contains("47.88", s);
        Assert.Contains("Best aim trainer", s);
    }
}
