using System.Diagnostics;
using System.Net.Http.Headers;
using System.Text.Json;
using Aegis.Core.Secrets;
using Aegis.Core.Store;

namespace Aegis.Core.Wall;

/// <summary>One repo's state for the Command Center.</summary>
public sealed record RepoStatus(string Name, string Branch, int Dirty, int Ahead, int Behind, string LastSubject, DateTimeOffset? LastAt);

/// <summary>Live app telemetry from Application Insights (last 24h).</summary>
public sealed record TelemetryPulse(string App, long Sessions, long Users, long Exceptions);

/// <summary>Everything the Command Center scene draws. Missing pieces stay null/empty with a reason.</summary>
public sealed record BusinessSnapshot(IReadOnlyList<RepoStatus> Repos, IReadOnlyList<string> Store, TelemetryPulse? Telemetry,
    string? StoreNote, string? TelemetryNote, DateTime TakenAt);

/// <summary>
/// The Command Center's data: your repos (local git — branch, uncommitted, unpushed, last commit), Store numbers
/// (the existing Partner Center analytics, when connected) and app telemetry (App Insights query API, when a key is
/// set). Each source fails on its own — a missing Store key doesn't blank the repo list. Read-only throughout.
/// </summary>
public static class BusinessPulse
{
    public const string AppInsightsIdKey = "appinsights_app_id";
    public const string AppInsightsKeyKey = "appinsights_api_key";

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(20) };

    /// <summary>Where Zach's projects live. A folder counts if it's a git repo.</summary>
    public static IEnumerable<string> RepoRoots()
    {
        var repos = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "source", "repos");
        if (Directory.Exists(repos))
            foreach (var d in Directory.EnumerateDirectories(repos)) yield return d;
        foreach (var extra in new[] { @"D:\Projects\SunderedRealm", Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "StreamCommandWPF") })
            if (Directory.Exists(extra)) yield return extra;
    }

    public static async Task<BusinessSnapshot> TakeAsync(CancellationToken ct = default)
    {
        var repoTask = Task.Run(() => RepoRoots().Where(d => Directory.Exists(Path.Combine(d, ".git")))
            .Select(d => Repo(d)).OfType<RepoStatus>()
            .OrderByDescending(r => r.LastAt ?? DateTimeOffset.MinValue).Take(8).ToList(), ct);

        var (store, storeNote) = await StoreAsync();
        var (tele, teleNote) = await TelemetryAsync(ct);
        return new BusinessSnapshot(await repoTask, store, tele, storeNote, teleNote, DateTime.Now);
    }

    private static async Task<(IReadOnlyList<string>, string?)> StoreAsync()
    {
        var apps = StoreReportTool.ConfiguredApps();
        if (apps.Count == 0) return ([], "Store analytics not connected (see STORE_ANALYTICS_SETUP.md).");
        var tool = new StoreReportTool();
        var lines = new List<string>();
        foreach (var app in apps.Take(4))
        {
            using var doc = JsonDocument.Parse(JsonSerializer.Serialize(new { app, period = "week" }));
            var s = await tool.ExecuteAsync(doc.RootElement);
            lines.Add(s.Split('\n')[0]);
        }
        return (lines, null);
    }

    private static async Task<(TelemetryPulse?, string?)> TelemetryAsync(CancellationToken ct)
    {
        var id = SecretStore.Get(AppInsightsIdKey);
        var key = SecretStore.Get(AppInsightsKeyKey);
        if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(key))
            return (null, "Telemetry not connected — say \"set app insights key <app id> <api key>\".");
        try
        {
            const string kql =
                "union (customEvents | summarize s=dcount(session_Id), u=dcount(user_Id) | extend k='e'), " +
                "(exceptions | summarize s=count(), u=0 | extend k='x')";
            using var req = new HttpRequestMessage(HttpMethod.Get,
                $"https://api.applicationinsights.io/v1/apps/{Uri.EscapeDataString(id)}/query?timespan=P1D&query={Uri.EscapeDataString(kql)}");
            req.Headers.Add("x-api-key", key);
            req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            using var resp = await Http.SendAsync(req, ct);
            if (!resp.IsSuccessStatusCode) return (null, $"Telemetry query failed ({(int)resp.StatusCode}).");
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
            return (ParseTelemetry(doc.RootElement), null);
        }
        catch (Exception ex) { return (null, $"Telemetry unavailable ({ex.Message.Trim()})."); }
    }

    internal static TelemetryPulse ParseTelemetry(JsonElement root)
    {
        long sessions = 0, users = 0, exceptions = 0;
        var rows = root.GetProperty("tables")[0].GetProperty("rows");
        foreach (var r in rows.EnumerateArray())
        {
            var s = r[0].GetInt64(); var u = r[1].GetInt64(); var k = r[2].GetString();
            if (k == "e") { sessions = s; users = u; } else exceptions = s;
        }
        return new TelemetryPulse("Clean Aim Trainer", sessions, users, exceptions);
    }

    private static RepoStatus? Repo(string dir)
    {
        var status = Git(dir, "status --porcelain --branch");
        if (status is null) return null;
        var log = Git(dir, "log -1 --format=%cI%x1f%s") ?? "";
        var parts = log.Trim().Split('\u001f');
        DateTimeOffset? at = parts.Length > 1 && DateTimeOffset.TryParse(parts[0], out var t) ? t : null;
        var (branch, dirty, ahead, behind) = ParseStatus(status);
        return new RepoStatus(Path.GetFileName(dir.TrimEnd('\\')), branch, dirty, ahead, behind, parts.Length > 1 ? parts[1] : "", at);
    }

    /// <summary>Parse <c>git status --porcelain --branch</c>: "## main...origin/main [ahead 2, behind 1]" + one line per change.</summary>
    public static (string Branch, int Dirty, int Ahead, int Behind) ParseStatus(string output)
    {
        var lines = output.Replace("\r", "").Split('\n', StringSplitOptions.RemoveEmptyEntries);
        string branch = "?"; int ahead = 0, behind = 0;
        if (lines.Length > 0 && lines[0].StartsWith("## "))
        {
            var head = lines[0][3..];
            var dots = head.IndexOf("...", StringComparison.Ordinal);
            var sp = head.IndexOf(' ');
            branch = dots > 0 ? head[..dots] : sp > 0 ? head[..sp] : head;
            if (branch.StartsWith("No commits yet on ")) branch = branch[18..];
            var a = System.Text.RegularExpressions.Regex.Match(head, @"ahead (\d+)");
            var b = System.Text.RegularExpressions.Regex.Match(head, @"behind (\d+)");
            if (a.Success) ahead = int.Parse(a.Groups[1].Value);
            if (b.Success) behind = int.Parse(b.Groups[1].Value);
        }
        return (branch, lines.Count(l => !l.StartsWith("## ")), ahead, behind);
    }

    private static string? Git(string dir, string args)
    {
        try
        {
            var psi = new ProcessStartInfo("git", $"-C \"{dir}\" {args}")
            {
                RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true,
                StandardOutputEncoding = System.Text.Encoding.UTF8, // commit messages carry em dashes; the OEM codepage mangles them
            };
            using var p = Process.Start(psi);
            if (p is null) return null;
            var output = p.StandardOutput.ReadToEnd();
            if (!p.WaitForExit(8000)) { try { p.Kill(); } catch { } return null; }
            return p.ExitCode == 0 ? output : null;
        }
        catch { return null; }
    }
}
