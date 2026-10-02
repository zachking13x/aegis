using System.Diagnostics;
using System.Text;

namespace Aegis.Core.Tools;

/// <summary>
/// TASK-39: queries winget for upgradable desktop apps. Games are explicitly excluded —
/// you never want Marvin kicking off a 40GB launcher patch. This class only CHECKS and
/// APPLIES on demand; it never auto-elevates (winget/installers raise their own UAC).
/// </summary>
public sealed class WingetUpdates
{
    public sealed record Update(string Name, string Id, string Current, string Available);

    // Game launchers / stores — filtered out of every result (match on id or name).
    private static readonly string[] GameMarkers =
    [
        "steam", "epicgames", "epic games", "riot", "battle.net", "blizzard",
        "electronic arts", "ea app", "ea desktop", "gog", "ubisoft", "uplay", "rockstar",
        "playgames", "play games", "xbox",
    ];

    public async Task<IReadOnlyList<Update>> CheckAsync(CancellationToken ct = default)
    {
        var output = await RunAsync("upgrade --include-unknown --accept-source-agreements",
            TimeSpan.FromSeconds(60), ct);
        return ExcludeGames(Parse(output));
    }

    /// <summary>TASK-39: games are never reported. Pure + testable.</summary>
    public static IReadOnlyList<Update> ExcludeGames(IEnumerable<Update> updates) =>
        updates.Where(u => !IsGame(u)).ToList();

    // ---- TASK-T2: search + install a new app ----

    public async Task<IReadOnlyList<(string Name, string Id)>> SearchAsync(string query, CancellationToken ct = default)
    {
        var output = await RunAsync($"search \"{query}\" --accept-source-agreements", TimeSpan.FromSeconds(45), ct);
        return ParseSearch(output);
    }

    /// <summary>Best-effort installer size in GB from `winget show` (many manifests omit it → null).</summary>
    public async Task<double?> SizeGbAsync(string id, CancellationToken ct = default)
    {
        try
        {
            var output = await RunAsync($"show --id {id} --exact --accept-source-agreements", TimeSpan.FromSeconds(40), ct);
            foreach (var line in output.Replace("\r", "").Split('\n'))
            {
                if (!line.Contains("Size", StringComparison.OrdinalIgnoreCase)) continue;
                var m = System.Text.RegularExpressions.Regex.Match(line, @"([\d.]+)\s*(GB|MB|KB)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                if (!m.Success) continue;
                var v = double.Parse(m.Groups[1].Value);
                return m.Groups[2].Value.ToUpperInvariant() switch { "GB" => v, "MB" => v / 1024, _ => v / 1_048_576 };
            }
        }
        catch { /* size is a nicety, never block on it */ }
        return null;
    }

    public async Task<string> InstallAsync(Confirm.ApprovalToken approval, string id, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(approval); // installing software requires gate approval
        // No --silent: installers raise their own UAC visibly if they need elevation.
        var output = await RunAsync(
            $"install --id {id} --exact --accept-source-agreements --accept-package-agreements",
            TimeSpan.FromMinutes(30), ct);
        var tail = string.Join("\n", output.Split('\n')
            .Select(l => l.TrimEnd()).Where(l => l.Length > 0).TakeLast(4));
        return tail.Length > 0 ? tail : "winget finished.";
    }

    /// <summary>Uninstall an installed app by winget id. Requires gate approval (removing software is a
    /// state change). Reversible in practice — it can be reinstalled — but still confirmed every time.</summary>
    public async Task<string> UninstallAsync(Confirm.ApprovalToken approval, string id, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(approval); // removing software requires gate approval
        var output = await RunAsync(
            $"uninstall --id {id} --exact --accept-source-agreements",
            TimeSpan.FromMinutes(15), ct);
        var tail = string.Join("\n", output.Split('\n')
            .Select(l => l.TrimEnd()).Where(l => l.Length > 0).TakeLast(4));
        return tail.Length > 0 ? tail : "winget finished.";
    }

    /// <summary>Search INSTALLED apps (winget list) for a name → (Name, Id) rows, so an uninstall targets a
    /// real installed package by exact id rather than a guess.</summary>
    public async Task<IReadOnlyList<(string Name, string Id)>> ListInstalledAsync(string query, CancellationToken ct = default)
    {
        var output = await RunAsync($"list --query \"{query}\" --accept-source-agreements", TimeSpan.FromSeconds(60), ct);
        return ParseSearch(output);
    }

    /// <summary>Parse winget's fixed-width search table → (Name, Id) rows. Pure + testable.</summary>
    public static IReadOnlyList<(string Name, string Id)> ParseSearch(string output)
    {
        var lines = output.Replace("\r", "").Split('\n');
        var headerIdx = Array.FindIndex(lines, l => l.Contains("Name") && l.Contains("Id") && l.Contains("Version"));
        if (headerIdx < 0) return [];

        var header = lines[headerIdx];
        int cName = header.IndexOf("Name", StringComparison.Ordinal);
        int cId = header.IndexOf("Id", StringComparison.Ordinal);
        int cVer = header.IndexOf("Version", StringComparison.Ordinal);
        if (cId < 0 || cVer < 0) return [];

        var results = new List<(string, string)>();
        for (var i = headerIdx + 1; i < lines.Length; i++)
        {
            var line = lines[i];
            if (line.Length == 0 || line.StartsWith("---", StringComparison.Ordinal)) continue;
            var name = Slice(line, cName, cId).Trim();
            var id = Slice(line, cId, cVer).Trim();
            if (id.Length == 0 || name.Length == 0) continue;
            results.Add((name, id));
        }
        return results;
    }

    public async Task<string> ApplyAsync(Confirm.ApprovalToken approval, string id, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(approval); // installing software requires gate approval
        // No --silent: let installers behave and raise UAC visibly if they need it.
        var output = await RunAsync(
            $"upgrade --id {id} --exact --accept-source-agreements --accept-package-agreements",
            TimeSpan.FromMinutes(10), ct);
        var tail = string.Join("\n", output.Split('\n')
            .Select(l => l.TrimEnd())
            .Where(l => l.Length > 0)
            .TakeLast(4));
        return tail.Length > 0 ? tail : "winget finished.";
    }

    private static bool IsGame(Update u)
    {
        var hay = (u.Id + " " + u.Name).ToLowerInvariant();
        return GameMarkers.Any(hay.Contains);
    }

    /// <summary>Parse winget's fixed-width upgrade table by header column offsets.</summary>
    public static IReadOnlyList<Update> Parse(string output)
    {
        var lines = output.Replace("\r", "").Split('\n');
        var headerIdx = Array.FindIndex(lines, l =>
            l.Contains("Name") && l.Contains("Id") && l.Contains("Available"));
        if (headerIdx < 0) return [];

        var header = lines[headerIdx];
        int cName = header.IndexOf("Name", StringComparison.Ordinal);
        int cId = header.IndexOf("Id", StringComparison.Ordinal);
        int cVer = header.IndexOf("Version", StringComparison.Ordinal);
        int cAvail = header.IndexOf("Available", StringComparison.Ordinal);
        int cSrc = header.IndexOf("Source", StringComparison.Ordinal);
        if (cId < 0 || cVer < 0 || cAvail < 0) return [];

        var updates = new List<Update>();
        for (var i = headerIdx + 1; i < lines.Length; i++)
        {
            var line = lines[i];
            if (line.Length == 0) continue;
            if (line.StartsWith("---", StringComparison.Ordinal)) continue;
            // Footer: "N upgrades available." / "No installed package found..."
            if (line.Contains("upgrade", StringComparison.OrdinalIgnoreCase)
                && (line.Contains("available", StringComparison.OrdinalIgnoreCase)
                    || line.Contains("No ", StringComparison.Ordinal))) break;

            var name = Slice(line, cName, cId).Trim();
            var id = Slice(line, cId, cVer).Trim();
            var current = Slice(line, cVer, cAvail).Trim();
            var available = Slice(line, cAvail, cSrc < 0 ? line.Length : cSrc).Trim();

            // A real upgrade row has an id and a distinct available version.
            if (id.Length == 0 || available.Length == 0 || name.Length == 0) continue;
            updates.Add(new Update(name, id, current, available));
        }
        return updates;
    }

    private static string Slice(string line, int start, int end)
    {
        if (start >= line.Length) return "";
        end = Math.Min(end, line.Length);
        if (end <= start) return "";
        return line[start..end];
    }

    private static async Task<string> RunAsync(string args, TimeSpan timeout, CancellationToken ct)
    {
        var psi = new ProcessStartInfo("winget", args)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
        };
        using var proc = new Process { StartInfo = psi };
        var stdout = new StringBuilder();
        proc.OutputDataReceived += (_, e) => { if (e.Data is not null) stdout.AppendLine(e.Data); };

        proc.Start();
        proc.BeginOutputReadLine();

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(timeout);
        try
        {
            await proc.WaitForExitAsync(timeoutCts.Token);
        }
        catch (OperationCanceledException)
        {
            try { proc.Kill(entireProcessTree: true); } catch { }
            throw new TimeoutException("winget took too long.");
        }
        return stdout.ToString();
    }
}
