using System.Text.Json;
using System.Text.RegularExpressions;
using Aegis.Core.Secrets;
using Aegis.Core.Tools;

namespace Aegis.Core.Store;

/// <summary>
/// TASK-46: store_report(app, period). Read-only Microsoft Store analytics for CAT
/// (and FocusLens later). Credentials live in SecretStore (store_tenant_id /
/// store_client_id / store_client_secret); the app-name→Store-ID map lives in
/// store_apps (JSON). Degrades to a clear "not connected" message until the Azure AD
/// app is registered — built before credentials exist, on purpose.
/// </summary>
public sealed partial class StoreReportTool : ITool
{
    // SecretStore keys (set during S1-2 registration).
    public const string TenantKey = "store_tenant_id";
    public const string ClientIdKey = "store_client_id";
    public const string ClientSecretKey = "store_client_secret";
    public const string AppMapKey = "store_apps"; // JSON: {"cat":"9NBLGGH...","focuslens":"9N..."}

    public string Name => "store_report";
    public string Description =>
        "Microsoft Store analytics for one of Zach's apps (installs, acquisitions, ratings/reviews, " +
        "trial→paid conversion, gross revenue). Read-only. Call for 'how's CAT doing', 'store numbers', " +
        "'any new reviews'. Period like 'week', 'month', '7 days'.";
    public object InputSchema => new
    {
        type = "object",
        properties = new
        {
            app = new { type = "string", description = "App name, e.g. 'CAT' / 'Clean Aim Tracker' (default: the only configured app)" },
            period = new { type = "string", description = "'week', 'month', 'today', or 'N days' (default month)" },
        },
    };

    public async Task<string> ExecuteAsync(JsonElement input)
    {
        var tenant = SecretStore.Get(TenantKey);
        var clientId = SecretStore.Get(ClientIdKey);
        var secret = SecretStore.Get(ClientSecretKey);
        if (string.IsNullOrWhiteSpace(tenant) || string.IsNullOrWhiteSpace(clientId) || string.IsNullOrWhiteSpace(secret))
            return "Store analytics isn't connected yet — register the Azure AD app and add the credentials " +
                   "(see STORE_ANALYTICS_SETUP.md). I built the tool; it just needs the keys.";

        var apps = LoadAppMap();
        if (apps.Count == 0)
            return "No Store apps configured. Add a store_apps map (app name → Store ID) so I know which app to query.";

        var appArg = input.TryGetProperty("app", out var a) ? a.GetString() ?? "" : "";
        if (!TryResolveApp(apps, appArg, out var appName, out var storeId))
            return $"Which app? I have: {string.Join(", ", apps.Keys)}.";

        var periodArg = input.TryGetProperty("period", out var p) ? p.GetString() ?? "month" : "month";
        var (label, start, end) = ParsePeriod(periodArg);

        try
        {
            var client = new StoreAnalyticsClient(tenant, clientId, secret);
            var report = await client.GetReportAsync(appName, storeId, label, start, end);
            return report.ToSummary();
        }
        catch (Exception ex)
        {
            return $"Couldn't pull Store analytics: {ex.Message}";
        }
    }

    /// <summary>The app names Store analytics knows, or empty when it isn't connected (the wall's Business scene).</summary>
    public static IReadOnlyList<string> ConfiguredApps() =>
        string.IsNullOrWhiteSpace(SecretStore.Get(TenantKey)) || string.IsNullOrWhiteSpace(SecretStore.Get(ClientIdKey))
            || string.IsNullOrWhiteSpace(SecretStore.Get(ClientSecretKey)) ? [] : LoadAppMap().Keys.ToList();

    private static Dictionary<string, string> LoadAppMap()
    {
        var json = SecretStore.Get(AppMapKey);
        if (string.IsNullOrWhiteSpace(json)) return new(StringComparer.OrdinalIgnoreCase);
        try
        {
            return JsonSerializer.Deserialize<Dictionary<string, string>>(json)
                   is { } d ? new(d, StringComparer.OrdinalIgnoreCase) : new(StringComparer.OrdinalIgnoreCase);
        }
        catch { return new(StringComparer.OrdinalIgnoreCase); }
    }

    private static bool TryResolveApp(Dictionary<string, string> apps, string arg, out string name, out string storeId)
    {
        arg = arg.Trim();
        if (arg.Length == 0 && apps.Count == 1)
        {
            (name, storeId) = (apps.Keys.First(), apps.Values.First());
            return true;
        }
        // exact, then fuzzy contains either way ("cat" ↔ "clean aim tracker" if both keys present)
        var hit = apps.FirstOrDefault(kv =>
            kv.Key.Equals(arg, StringComparison.OrdinalIgnoreCase)
            || (arg.Length > 0 && (kv.Key.Contains(arg, StringComparison.OrdinalIgnoreCase)
                                   || arg.Contains(kv.Key, StringComparison.OrdinalIgnoreCase))));
        if (hit.Key is not null) { (name, storeId) = (hit.Key, hit.Value); return true; }
        name = ""; storeId = "";
        return false;
    }

    public static (string Label, DateOnly Start, DateOnly End) ParsePeriod(string period)
    {
        var end = DateOnly.FromDateTime(DateTime.UtcNow);
        period = period.Trim().ToLowerInvariant();

        int days = period switch
        {
            "today" or "day" => 1,
            "week" or "this week" or "last week" or "7 days" or "last 7 days" => 7,
            "month" or "this month" or "last month" or "30 days" => 30,
            "quarter" or "90 days" => 90,
            "year" or "365 days" => 365,
            _ => DaysRegex().Match(period) is { Success: true } m && int.TryParse(m.Groups[1].Value, out var n) ? n : 30,
        };

        var start = end.AddDays(-days);
        var label = days switch { 1 => "today", 7 => "the last week", 30 => "the last month", _ => $"the last {days} days" };
        return (label, start, end);
    }

    [GeneratedRegex(@"(\d+)\s*day")]
    private static partial Regex DaysRegex();
}
