using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace Aegis.Core.Store;

/// <summary>
/// TASK-46: Microsoft Store analytics (Partner Center / Dev Center REST API). App-only
/// auth via Entra/Azure AD client credentials — no user sign-in (so no MFA), no redirect
/// URI. The registered app is linked under Partner Center → User management → Azure AD
/// applications with a role that includes Analytics. Token resource:
/// https://manage.devcenter.microsoft.com ; data base: .../v1.0/my/analytics/*.
/// </summary>
public sealed class StoreAnalyticsClient(string tenantId, string clientId, string clientSecret)
{
    private const string Resource = "https://manage.devcenter.microsoft.com";
    private const string ApiBase = "https://manage.devcenter.microsoft.com/v1.0/my/analytics";

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(45) };
    private readonly SemaphoreSlim _tokenLock = new(1, 1);
    private string? _token;
    private DateTime _tokenExpiresUtc;

    public async Task<string> GetTokenAsync(CancellationToken ct = default)
    {
        await _tokenLock.WaitAsync(ct);
        try
        {
            if (_token is not null && DateTime.UtcNow < _tokenExpiresUtc - TimeSpan.FromMinutes(2))
                return _token;

            using var req = new HttpRequestMessage(HttpMethod.Post,
                $"https://login.microsoftonline.com/{tenantId}/oauth2/token");
            req.Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "client_credentials",
                ["client_id"] = clientId,
                ["client_secret"] = clientSecret,
                ["resource"] = Resource,
            });
            using var resp = await Http.SendAsync(req, ct);
            var body = await resp.Content.ReadAsStringAsync(ct);
            if (!resp.IsSuccessStatusCode)
                throw new InvalidOperationException($"Entra token {(int)resp.StatusCode}: {body}");

            using var doc = JsonDocument.Parse(body);
            _token = doc.RootElement.GetProperty("access_token").GetString();
            var expiresIn = doc.RootElement.TryGetProperty("expires_in", out var e) && e.TryGetInt32(out var s) ? s
                : int.TryParse(e.GetString(), out var s2) ? s2 : 3600;
            _tokenExpiresUtc = DateTime.UtcNow.AddSeconds(expiresIn);
            return _token!;
        }
        finally { _tokenLock.Release(); }
    }

    /// <summary>Raw GET against an analytics endpoint — used by the diagnostic harness to
    /// confirm the live JSON shape before trusting the parser.</summary>
    public async Task<string> GetRawAsync(string endpoint, string storeId, DateOnly start, DateOnly end, CancellationToken ct = default)
    {
        var token = await GetTokenAsync(ct);
        var url = $"{ApiBase}/{endpoint}?applicationId={storeId}" +
                  $"&startDate={start:yyyy-MM-dd}&endDate={end:yyyy-MM-dd}&top=1000";
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var resp = await Http.SendAsync(req, ct);
        var body = await resp.Content.ReadAsStringAsync(ct);
        if (!resp.IsSuccessStatusCode)
            throw new InvalidOperationException($"{endpoint} {(int)resp.StatusCode}: {body}");
        return body;
    }

    public async Task<StoreReport> GetReportAsync(
        string app, string storeId, string period, DateOnly start, DateOnly end, CancellationToken ct = default)
    {
        var acquisitions = await FetchAsync("appacquisitions", storeId, start, end, ct);
        var ratings = await FetchAsync("ratings", storeId, start, end, ct);
        var reviews = await FetchAsync("reviews", storeId, start, end, ct);

        var (installs, free, paid, trial, gross) = ParseAcquisitions(acquisitions);
        double? trialToPaid = trial + paid > 0 ? 100.0 * paid / (trial + paid) : null;
        var (avgRating, ratingCount) = ParseRatings(ratings);
        var recent = ParseReviews(reviews);

        return new StoreReport(app, period, installs, free, paid, trial, trialToPaid,
            avgRating, ratingCount, gross, recent);
    }

    private async Task<JsonElement> FetchAsync(string endpoint, string storeId, DateOnly start, DateOnly end, CancellationToken ct)
    {
        var body = await GetRawAsync(endpoint, storeId, start, end, ct);
        return JsonDocument.Parse(body).RootElement.Clone();
    }

    // "Value"/"value" array of rows is the Dev Center response envelope.
    private static IEnumerable<JsonElement> Rows(JsonElement root)
    {
        if (root.ValueKind == JsonValueKind.Object)
            foreach (var name in new[] { "Value", "value" })
                if (root.TryGetProperty(name, out var arr) && arr.ValueKind == JsonValueKind.Array)
                    return arr.EnumerateArray();
        return [];
    }

    private static double Num(JsonElement row, string name) =>
        row.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : 0;

    private static string Str(JsonElement row, params string[] names)
    {
        foreach (var n in names)
            if (row.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String)
                return v.GetString() ?? "";
        return "";
    }

    internal static (int Installs, int Free, int Paid, int Trial, decimal Gross) ParseAcquisitions(JsonElement root)
    {
        int installs = 0, free = 0, paid = 0, trial = 0;
        decimal gross = 0;
        foreach (var row in Rows(root))
        {
            var qty = (int)Num(row, "acquisitionQuantity");
            installs += qty;
            gross += (decimal)Num(row, "purchasePriceUSDAmount");
            switch (Str(row, "acquisitionType").ToLowerInvariant())
            {
                case "free": free += qty; break;
                case "trial": trial += qty; break;
                case "paid": paid += qty; break;
                // promotionalcode, iap, etc. counted in installs total only
            }
        }
        return (installs, free, paid, trial, gross);
    }

    internal static (double? Average, int Count) ParseRatings(JsonElement root)
    {
        // Sum star-bucket counts across rows; weighted average. Field names vary by
        // API version, so accept several spellings defensively.
        long total = 0;
        double weighted = 0;
        foreach (var row in Rows(root))
        {
            for (var star = 1; star <= 5; star++)
            {
                var c = (long)Num(row, $"{Word(star)}StarRatingCount")
                      + (long)Num(row, $"{Word(star)}StarCount");
                total += c;
                weighted += c * star;
            }
        }
        return total > 0 ? (weighted / total, (int)total) : (null, 0);
    }

    private static string Word(int n) => n switch
    { 1 => "one", 2 => "two", 3 => "three", 4 => "four", _ => "five" };

    private static List<ReviewSummary> ParseReviews(JsonElement root)
    {
        var list = new List<ReviewSummary>();
        foreach (var row in Rows(root))
        {
            var date = Str(row, "submittedDateTime", "date");
            if (date.Length >= 10) date = date[..10];
            list.Add(new ReviewSummary(
                Rating: (int)Num(row, "rating"),
                Title: Str(row, "title", "reviewTitle"),
                Text: Str(row, "reviewText", "review"),
                Reviewer: Str(row, "reviewerName", "reviewer"),
                Date: date));
        }
        return list
            .OrderByDescending(r => r.Date)
            .Take(10)
            .ToList();
    }
}
