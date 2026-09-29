namespace Aegis.Core.Tools;

/// <summary>
/// Games can't be booted as a bare exe — launching the launcher just opens the store.
/// They need the launcher's URI scheme: Epic com.epicgames.launcher://apps/&lt;AppName&gt;,
/// Steam steam://rungameid/&lt;id&gt;. This map is checked BEFORE the generic app resolver
/// so "open Fortnite" boots the game. Extend it here, or teach any game via an alias
/// whose meaning is a launch URI (anything containing "://" is launched as a protocol).
/// </summary>
public static class KnownGames
{
    private const string Epic = "com.epicgames.launcher://apps/";
    private const string EpicTail = "?action=launch&silent=true";

    // Keys are normalized (lowercase, punctuation→space). Values are launch URIs.
    private static readonly Dictionary<string, string> Map = new(StringComparer.OrdinalIgnoreCase)
    {
        // Epic
        ["fortnite"] = $"{Epic}Fortnite{EpicTail}",
        ["rocket league"] = $"{Epic}Sugar{EpicTail}",          // Epic AppName for Rocket League is "Sugar"
        // Steam (rungameid app ids are public + stable)
        ["counter strike 2"] = "steam://rungameid/730",
        ["cs2"] = "steam://rungameid/730",
        ["dota 2"] = "steam://rungameid/570",
        ["team fortress 2"] = "steam://rungameid/440",
        ["tf2"] = "steam://rungameid/440",
        ["apex legends"] = "steam://rungameid/1172470",
        ["grand theft auto v"] = "steam://rungameid/271590",
        ["gta v"] = "steam://rungameid/271590",
        ["gta 5"] = "steam://rungameid/271590",
        ["elden ring"] = "steam://rungameid/1245620",
        ["baldurs gate 3"] = "steam://rungameid/1086940",
        ["bg3"] = "steam://rungameid/1086940",
        ["cyberpunk 2077"] = "steam://rungameid/1091500",
        ["cyberpunk"] = "steam://rungameid/1091500",
        ["destiny 2"] = $"{Epic}592c359fb0e0413fb46dee2d24448eb4{EpicTail}",
        ["destiny"] = $"{Epic}592c359fb0e0413fb46dee2d24448eb4{EpicTail}",
    };

    // Hardcoded aliases + every game actually installed via Epic/Steam (scanned once, cached). So "open X" works
    // for the whole library, not just the curated names. Hardcoded entries win (keep short aliases like "cs2").
    private static IReadOnlyDictionary<string, string>? _all;
    private static IReadOnlyDictionary<string, string> All()
    {
        if (_all is not null) return _all;
        var d = new Dictionary<string, string>(Map, StringComparer.OrdinalIgnoreCase);
        try { foreach (var (name, uri) in InstalledGames.Scan()) d.TryAdd(FuzzyMatcher.Normalize(name), uri); } catch { }
        return _all = d;
    }

    /// <summary>Resolve a spoken game name to its launch URI. Exact, then fuzzy, over hardcoded + installed games.</summary>
    public static bool TryResolve(string query, out string name, out string uri)
    {
        var all = All();
        var normalized = FuzzyMatcher.Normalize(query);
        if (all.TryGetValue(normalized, out var direct))
        {
            name = Title(normalized);
            uri = direct;
            return true;
        }

        var result = FuzzyMatcher.Resolve(normalized, all.Keys);
        if (result.Winner is not null)
        {
            name = Title(result.Winner.Name);
            uri = all[result.Winner.Name];
            return true;
        }

        name = "";
        uri = "";
        return false;
    }

    private static string Title(string key) =>
        string.Join(' ', key.Split(' ').Select(w => w.Length == 0 ? w : char.ToUpperInvariant(w[0]) + w[1..]));
}
