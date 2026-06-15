using System.Globalization;
using System.Text;

namespace Aegis.Core.Store;

public sealed record ReviewSummary(int Rating, string Title, string Text, string Reviewer, string Date);

/// <summary>
/// TASK-46: a Store analytics snapshot for one app over one period. Read-only data —
/// there is no destructive surface here, so the confirmation gate is never involved.
/// </summary>
public sealed record StoreReport(
    string App,
    string Period,
    int Installs,
    int FreeAcquisitions,
    int PaidAcquisitions,
    int TrialAcquisitions,
    double? TrialToPaidPercent,
    double? AverageRating,
    int RatingCount,
    decimal GrossRevenueUsd,
    IReadOnlyList<ReviewSummary> RecentReviews)
{
    /// <summary>Compact spoken/printed summary for the brain to relay.</summary>
    public string ToSummary()
    {
        var sb = new StringBuilder();
        sb.Append(CultureInfo.InvariantCulture, $"{App} — {Period}: {Installs} acquisitions");
        if (PaidAcquisitions > 0 || TrialAcquisitions > 0)
            sb.Append(CultureInfo.InvariantCulture, $" ({FreeAcquisitions} free, {TrialAcquisitions} trial, {PaidAcquisitions} paid)");
        if (TrialToPaidPercent is { } conv)
            sb.Append(CultureInfo.InvariantCulture, $", trial→paid {conv:0.#}%");
        if (AverageRating is { } avg)
            sb.Append(CultureInfo.InvariantCulture, $", rating {avg:0.0}★ ({RatingCount})");
        if (GrossRevenueUsd > 0)
            sb.Append(CultureInfo.InvariantCulture, $", gross ${GrossRevenueUsd:0.00}");
        sb.Append('.');

        if (RecentReviews.Count > 0)
        {
            sb.Append("\nRecent reviews:");
            foreach (var r in RecentReviews.Take(5))
                sb.Append(CultureInfo.InvariantCulture,
                    $"\n  {r.Rating}★ {(string.IsNullOrWhiteSpace(r.Title) ? "" : r.Title + " — ")}{Trunc(r.Text, 140)} ({r.Date})");
        }
        return sb.ToString();
    }

    private static string Trunc(string s, int max) =>
        string.IsNullOrEmpty(s) ? "" : s.Length <= max ? s : s[..max] + "…";
}
