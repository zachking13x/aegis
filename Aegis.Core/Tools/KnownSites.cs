namespace Aegis.Core.Tools;

/// <summary>
/// Common consumer web services that people say "open X" about — YouTube, Netflix, Gmail — but that aren't
/// installed apps. The app resolver checks this AFTER it fails to find an installed app, so "open YouTube"
/// opens youtube.com in the browser instead of dead-ending on "there's no YouTube app". Only the entries whose
/// URL isn't simply name.com really need to be here (gmail, twitch, disney+, the Google apps, multi-word
/// names); the flagship single-words are listed too so they always win over a stray fuzzy app guess. Anything
/// not here still falls back to https://&lt;word&gt;.com for a single-word name.
/// </summary>
public static class KnownSites
{
    // Keys are normalized (lowercase; the resolver passes a trimmed query). Values are full URLs.
    private static readonly Dictionary<string, string> Map = new(StringComparer.OrdinalIgnoreCase)
    {
        ["youtube"] = "https://youtube.com",
        ["youtube music"] = "https://music.youtube.com",
        ["netflix"] = "https://netflix.com",
        ["hulu"] = "https://hulu.com",
        ["disney plus"] = "https://disneyplus.com",
        ["disney+"] = "https://disneyplus.com",
        ["disney"] = "https://disneyplus.com",
        ["hbo max"] = "https://max.com",
        ["max"] = "https://max.com",
        ["prime video"] = "https://primevideo.com",
        ["amazon"] = "https://amazon.com",
        ["twitch"] = "https://twitch.tv",
        ["reddit"] = "https://reddit.com",
        ["gmail"] = "https://mail.google.com",
        ["google"] = "https://google.com",
        ["google drive"] = "https://drive.google.com",
        ["drive"] = "https://drive.google.com",
        ["google docs"] = "https://docs.google.com",
        ["google calendar"] = "https://calendar.google.com",
        ["google maps"] = "https://maps.google.com",
        ["maps"] = "https://maps.google.com",
        ["github"] = "https://github.com",
        ["chatgpt"] = "https://chatgpt.com",
        ["twitter"] = "https://x.com",
        ["x"] = "https://x.com",
        ["facebook"] = "https://facebook.com",
        ["instagram"] = "https://instagram.com",
        ["espn"] = "https://espn.com",
    };

    /// <summary>Resolve a spoken site name to its URL. Returns the display name (title-cased) + the URL.</summary>
    public static bool TryResolve(string query, out string name, out string url)
    {
        if (Map.TryGetValue(query.Trim(), out var u))
        {
            url = u;
            name = Title(query.Trim());
            return true;
        }
        name = "";
        url = "";
        return false;
    }

    private static string Title(string s) =>
        string.Join(' ', s.Split(' ').Select(w => w.Length == 0 ? w : char.ToUpperInvariant(w[0]) + w[1..]));
}
