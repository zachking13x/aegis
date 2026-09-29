using System.Text.Json;
using Microsoft.Win32;

namespace Aegis.Core.Tools;

/// <summary>
/// Discovers the games actually installed via Epic and Steam and maps each display name to its launch URI, so
/// "open &lt;game&gt;" works for the WHOLE library instead of a hand-maintained list. Epic games come from its
/// per-game manifests (DisplayName + AppName); Steam games from each library's appmanifest_*.acf (name + appid).
/// Best-effort: a missing launcher / unreadable file is just skipped. <see cref="KnownGames"/> merges this in.
/// </summary>
public static class InstalledGames
{
    private const string Epic = "com.epicgames.launcher://apps/";
    private const string EpicTail = "?action=launch&silent=true";

    /// <summary>(displayName, launchUri) for every installed Epic + Steam game we can find.</summary>
    public static IEnumerable<(string Name, string Uri)> Scan()
    {
        foreach (var g in ScanEpic()) yield return g;
        foreach (var g in ScanSteam()) yield return g;
    }

    private static IEnumerable<(string, string)> ScanEpic()
    {
        var dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "Epic", "EpicGamesLauncher", "Data", "Manifests");
        string[] files;
        try { files = Directory.Exists(dir) ? Directory.GetFiles(dir, "*.item") : []; }
        catch { yield break; }
        foreach (var f in files)
        {
            (string name, string appName)? parsed = null;
            try { parsed = ParseEpicItem(File.ReadAllText(f)); } catch { }
            if (parsed is { } p && p.name.Length > 0 && p.appName.Length > 0)
                yield return (p.name, $"{Epic}{p.appName}{EpicTail}");
        }
    }

    /// <summary>An Epic manifest .item is JSON with DisplayName + AppName (and a bIsApplication flag). Public.</summary>
    public static (string name, string appName)? ParseEpicItem(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var r = doc.RootElement;
            // Skip DLC/plugins — only real launchable apps.
            if (r.TryGetProperty("bIsApplication", out var app) && app.ValueKind == JsonValueKind.False) return null;
            var name = r.TryGetProperty("DisplayName", out var d) ? d.GetString() ?? "" : "";
            var an = r.TryGetProperty("AppName", out var a) ? a.GetString() ?? "" : "";
            return (name, an);
        }
        catch { return null; }
    }

    private static IEnumerable<(string, string)> ScanSteam()
    {
        string? steam;
        try { steam = (Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam")?.GetValue("SteamPath") as string); }
        catch { yield break; }
        if (string.IsNullOrWhiteSpace(steam)) yield break;
        steam = steam.Replace('/', '\\');

        var libs = new List<string> { steam };
        try
        {
            var vdf = Path.Combine(steam, "steamapps", "libraryfolders.vdf");
            if (File.Exists(vdf))
                foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(
                    File.ReadAllText(vdf), "\"path\"\\s+\"(.+?)\""))
                    libs.Add(m.Groups[1].Value.Replace("\\\\", "\\"));
        }
        catch { }

        foreach (var lib in libs.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            string[] acfs;
            try { var sa = Path.Combine(lib, "steamapps"); acfs = Directory.Exists(sa) ? Directory.GetFiles(sa, "appmanifest_*.acf") : []; }
            catch { continue; }
            foreach (var acf in acfs)
            {
                (string name, string id)? parsed = null;
                try { parsed = ParseSteamAcf(File.ReadAllText(acf)); } catch { }
                if (parsed is { } p && p.name.Length > 0 && p.id.Length > 0)
                    yield return (p.name, $"steam://rungameid/{p.id}");
            }
        }
    }

    /// <summary>A Steam appmanifest .acf is Valve KeyValues text with "appid" and "name". Public for testing.</summary>
    public static (string name, string id)? ParseSteamAcf(string acf)
    {
        var id = System.Text.RegularExpressions.Regex.Match(acf, "\"appid\"\\s+\"(\\d+)\"");
        var name = System.Text.RegularExpressions.Regex.Match(acf, "\"name\"\\s+\"(.+?)\"");
        if (!id.Success || !name.Success) return null;
        return (name.Groups[1].Value, id.Groups[1].Value);
    }
}
