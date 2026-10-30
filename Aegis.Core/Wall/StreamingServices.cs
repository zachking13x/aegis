using System.Text.RegularExpressions;

namespace Aegis.Core.Wall;

/// <summary>A streaming service movie mode can open. <paramref name="TitleHint"/> finds its window afterwards.</summary>
public sealed record StreamingService(string Name, string Url, string TitleHint, string[] Aliases);

/// <summary>
/// Movie mode's "which service?" — what Zach might say → where it lives. The installed Store app is preferred when
/// there is one (App decides); otherwise the website in its own window, never a tab in his main browser.
/// </summary>
public static class StreamingServices
{
    public static readonly StreamingService[] All =
    [
        new("Netflix", "https://www.netflix.com/browse", "Netflix", ["netflix"]),
        new("Hulu", "https://www.hulu.com/hub/home", "Hulu", ["hulu"]),
        new("Disney+", "https://www.disneyplus.com/home", "Disney+", ["disney plus", "disney+", "disney"]),
        new("HBO Max", "https://play.hbomax.com", "Max", ["hbo max", "max", "hbo"]),
        new("Prime Video", "https://www.primevideo.com", "Prime Video", ["prime video", "amazon prime", "prime", "amazon"]),
        new("YouTube", "https://www.youtube.com", "YouTube", ["youtube", "you tube"]),
        new("YouTube TV", "https://tv.youtube.com", "YouTube TV", ["youtube tv"]),
        new("Peacock", "https://www.peacocktv.com", "Peacock", ["peacock"]),
        new("Paramount+", "https://www.paramountplus.com", "Paramount", ["paramount plus", "paramount+", "paramount"]),
        new("Apple TV", "https://tv.apple.com", "Apple TV", ["apple tv", "apple tv plus", "apple tv+"]),
        new("Crunchyroll", "https://www.crunchyroll.com", "Crunchyroll", ["crunchyroll", "crunchy roll"]),
        new("Plex", "https://app.plex.tv", "Plex", ["plex"]),
        new("Tubi", "https://tubitv.com", "Tubi", ["tubi", "tubi tv"]),
        new("Twitch", "https://www.twitch.tv", "Twitch", ["twitch"]),
    ];

    private static readonly Regex Filler = new(@"^(let'?s (do|go with|watch)|put on|open|pull up|go with|do|use|on|watch|how about|i want|try)\s+|\s+(please|thanks|then|i guess)$|^(the|um|uh)\s+",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>The service a short answer names ("netflix", "let's do hulu", "disney plus please"), or null.
    /// Longest alias wins so "youtube tv" isn't heard as YouTube.</summary>
    public static StreamingService? Parse(string spoken)
    {
        var s = spoken.Trim().TrimEnd('.', '!', '?').ToLowerInvariant();
        for (string prev = ""; prev != s;) { prev = s; s = Filler.Replace(s, "").Trim(); }
        return All.SelectMany(svc => svc.Aliases.Select(a => (svc, a)))
            .Where(x => s == x.a || s.Replace(" ", "") == x.a.Replace(" ", ""))
            .OrderByDescending(x => x.a.Length).Select(x => x.svc).FirstOrDefault();
    }

    public static string Menu => "Netflix, Hulu, Disney+, HBO Max, Prime Video, YouTube, Peacock, Paramount+, Apple TV…";
}

/// <summary>
/// Scenery for the wall: "put on a fall scene" → a YouTube scenery video playing full-bleed on the projector.
/// Search is the public results page (no API key); only 11-character video ids are taken from it — the page
/// itself is untrusted and nothing else from it is used.
/// </summary>
public static class Scenery
{
    private static readonly Regex VideoId = new("\"videoId\":\"(?<id>[A-Za-z0-9_-]{11})\"", RegexOptions.Compiled);
    // A real search result. Ads/promoted slots carry videoIds too and sit FIRST on the page, so "first videoId" put the
    // same promoted video on every tile (Books, Rainy cabin and the forests all showed one ad's thumbnail).
    private static readonly Regex ResultId = new("\"videoRenderer\":\\{\"videoId\":\"(?<id>[A-Za-z0-9_-]{11})\"", RegexOptions.Compiled);

    /// <summary>"fall" → "fall scenery 4k ambience". Adds the scenery words only if the ask doesn't have its own.</summary>
    public static string Query(string ask)
    {
        var q = Regex.Replace(ask.Trim().ToLowerInvariant(), @"\b(a|an|some|the|on the wall|on the projector)\b", " ");
        q = Regex.Replace(q, @"\s+", " ").Trim();
        if (!Regex.IsMatch(q, @"\b(scene|scenery|ambience|ambiance|view|walk|drive|4k)\b")) q += " scenery";
        if (!q.Contains("4k")) q += " 4k";
        return q + " ambience";
    }

    public static string SearchUrl(string query) =>
        // sp=EgIQAQ== → "videos only" (no channels/playlists/shorts shelves first).
        $"https://www.youtube.com/results?search_query={Uri.EscapeDataString(query)}&sp=EgIQAQ%253D%253D";

    /// <summary>Thumbnails darker than this (mean luminance 0..1) project as near-black on a wall.</summary>
    public const double TooDark = 0.2;

    /// <summary>
    /// Put bright-enough videos first. A projector washes out dim footage, and "cozy" scenery skews dark, so a video
    /// whose thumbnail is mostly black is moved behind the bright ones (never dropped — if everything's dark, play it).
    /// Unless he asked for dark ("rainy night", "midnight", "storm"): then the search order stands.
    /// </summary>
    public static IReadOnlyList<string> PreferBright(IReadOnlyList<string> ids, IReadOnlyDictionary<string, double> luminance, string ask)
    {
        if (WantsDark(ask)) return ids;
        bool Bright(string id) => !luminance.TryGetValue(id, out var l) || l >= TooDark;   // unknown = don't punish it
        return ids.Where(Bright).Concat(ids.Where(id => !Bright(id))).ToList();
    }

    public static bool WantsDark(string ask) =>
        Regex.IsMatch(ask, @"\b(night|nighttime|midnight|dark|storm|stormy|thunder|moon|moonlit|starry|stars|space|neon|candle ?lit|evening)\b", RegexOptions.IgnoreCase);

    /// <summary>Distinct video ids of the actual search results, in page order (any videoId only if the page has no
    /// result entries at all — a layout change shouldn't break scenery outright).</summary>
    public static IReadOnlyList<string> VideoIds(string html, int max = 8)
    {
        var results = ResultId.Matches(html).Select(m => m.Groups["id"].Value).Distinct().Take(max).ToList();
        return results.Count > 0 ? results : VideoId.Matches(html).Select(m => m.Groups["id"].Value).Distinct().Take(max).ToList();
    }
}
