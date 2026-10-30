using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Aegis.Core.Security;

namespace Aegis.Core.Tools;

/// <summary>
/// web_search for the LOCAL brain. Claude's web_search is an Anthropic SERVER tool, so moving to Ollama silently took
/// away Marvin's ability to look anything up (live 2026-10-30: "when does trick-or-treating start in Winchester" →
/// "I don't have that information", twice). This is a free, keyless client-side replacement: DuckDuckGo's HTML
/// results + the readable text of the top pages, trimmed to the passages that mention the query (a 14B at 8k ctx
/// can't swallow whole pages). Everything returned is wrapped as untrusted data. Claude turns keep the server tool.
/// </summary>
public sealed class WebSearchTool : ITool
{
    private const string SearchUrl = "https://html.duckduckgo.com/html/";
    private const int MaxResults = 4, PagesToRead = 2, PageBudget = 900, MaxPageBytes = 1_500_000;
    private readonly HttpClient _http;
    private readonly Func<string, string>? _open;

    /// <param name="open">Opens a URL on screen (OpenUrlTool.Open) — for "open the page for X", where a 14B reliably
    /// searches but then stops instead of chaining open_url (live 2026-10-30).</param>
    public WebSearchTool(Func<string, string>? open = null)
        : this(new HttpClientHandler { AutomaticDecompression = DecompressionMethods.All }, open) { }

    internal WebSearchTool(HttpMessageHandler handler, Func<string, string>? open = null)
    {
        _open = open;
        _http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(10) };
        // DDG's HTML endpoint serves a bot wall to an empty UA.
        _http.DefaultRequestHeaders.UserAgent.ParseAdd(
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/130.0 Safari/537.36");
    }

    public string Name => "web_search";
    public string Description =>
        "Search the web and READ the top results — for anything current or local you don't know for sure (event " +
        "times, store hours, news, prices, scores, facts). Then answer Zach aloud from what it returns, naming the " +
        "source. Set open=true when he asked to OPEN / pull up / show the page — the best result opens in his browser.";
    public object InputSchema => new
    {
        type = "object",
        properties = new
        {
            query = new { type = "string", description = "What to search for — include the place/date when it matters" },
            open = new { type = "boolean", description = "true when he wants the page OPENED on screen, not just an answer" },
        },
        required = new[] { "query" },
    };

    public async Task<string> ExecuteAsync(JsonElement input)
    {
        var query = (input.TryGetProperty("query", out var q) ? q.GetString() : null)?.Trim() ?? "";
        if (query.Length == 0) return "What should I search for?";

        List<Result> results;
        try
        {
            using var resp = await _http.PostAsync(SearchUrl, new FormUrlEncodedContent([new("q", query)]));
            resp.EnsureSuccessStatusCode();
            results = ParseResults(await resp.Content.ReadAsStringAsync()).Take(MaxResults).ToList();
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return $"The web search failed ({ex.GetType().Name}) — I couldn't reach the search engine. Tell Zach plainly.";
        }
        if (results.Count == 0) return $"No web results for \"{query}\".";

        // Opening a page is the same un-gated action as open_url; the URL is a search result, never page text.
        var opened = input.TryGetProperty("open", out var o) && o.ValueKind == JsonValueKind.True && _open is not null
            ? _open(results[0].Url) + $" (\"{results[0].Title}\")\n"
            : "";

        // Read the top pages in parallel; a slow or broken page just falls back to its snippet.
        var pages = await Task.WhenAll(results.Take(PagesToRead).Select(r => ReadPageAsync(r.Url, query)));

        var sb = new StringBuilder();
        for (var i = 0; i < results.Count; i++)
        {
            var r = results[i];
            sb.Append(i + 1).Append(". ").Append(r.Title).Append(" — ").Append(r.Url).Append('\n');
            if (r.Snippet.Length > 0) sb.Append("   ").Append(r.Snippet).Append('\n');
            if (i < pages.Length && pages[i] is { Length: > 0 } page) sb.Append("   From the page: ").Append(page).Append('\n');
        }
        return opened + UntrustedContent.Wrap("web", $"query=\"{query.Replace("\"", "'")}\"", sb.ToString().TrimEnd()) +
               "\nAnswer from these results in 1–2 sentences and name the site. Check they're about the right " +
               "place/date; if none actually answers it, say so instead of guessing — and don't point him to a " +
               "source unless its text above clearly matches his town AND state (same-named towns elsewhere are common)." +
               // Live 2026-10-30: "when is the super bowl" → a Feb 2026 date from a stale page; the model doesn't know today.
               $" Today is {DateTime.Today:dddd, MMMM d, yyyy}: a date that has already passed is NOT the upcoming one — say " +
               "so, or search again with next year in the query.";
    }

    private async Task<string> ReadPageAsync(string url, string query)
    {
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(6));
            using var resp = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cts.Token);
            if (!resp.IsSuccessStatusCode || resp.Content.Headers.ContentType?.MediaType is not ("text/html" or "text/plain"))
                return "";
            await using var stream = await resp.Content.ReadAsStreamAsync(cts.Token);
            var buf = new byte[MaxPageBytes];
            int read = 0, n;
            while (read < buf.Length && (n = await stream.ReadAsync(buf.AsMemory(read), cts.Token)) > 0) read += n;
            return Relevant(PageText(Encoding.UTF8.GetString(buf, 0, read)), query, PageBudget);
        }
        catch { return ""; } // page unreachable/slow — the snippet still stands
    }

    internal sealed record Result(string Title, string Url, string Snippet);

    private static readonly Regex ResultLink = new(@"class=""result__a""[^>]*href=""(?<href>[^""]+)""[^>]*>(?<title>.*?)</a>|href=""(?<href>[^""]+)""[^>]*class=""result__a""[^>]*>(?<title>.*?)</a>",
        RegexOptions.Singleline | RegexOptions.Compiled);
    private static readonly Regex ResultSnippet = new(@"class=""result__snippet""[^>]*>(?<s>.*?)</a>", RegexOptions.Singleline | RegexOptions.Compiled);

    /// <summary>DuckDuckGo HTML → results, ads dropped, redirect links unwrapped to the real URL.</summary>
    internal static List<Result> ParseResults(string html)
    {
        var links = ResultLink.Matches(html);
        var snippets = ResultSnippet.Matches(html);
        var list = new List<Result>();
        for (var i = 0; i < links.Count; i++)
        {
            var url = RealUrl(WebUtility.HtmlDecode(links[i].Groups["href"].Value));
            if (url is null) continue;
            var title = Clean(links[i].Groups["title"].Value);
            // Snippets line up with links on the page; pair by the next snippet after this link.
            var snip = snippets.FirstOrDefault(s => s.Index > links[i].Index && (i + 1 >= links.Count || s.Index < links[i + 1].Index));
            list.Add(new Result(title, url, snip is null ? "" : Clean(snip.Groups["s"].Value)));
        }
        return list.DistinctBy(r => r.Url).ToList();
    }

    private static string? RealUrl(string href)
    {
        if (href.StartsWith("//")) href = "https:" + href;
        if (!Uri.TryCreate(href, UriKind.Absolute, out var uri)) return null;
        if (uri.Host.EndsWith("duckduckgo.com", StringComparison.OrdinalIgnoreCase))
        {
            if (uri.AbsolutePath.StartsWith("/y.js")) return null; // sponsored result
            var target = System.Web.HttpUtility.ParseQueryString(uri.Query)["uddg"];
            return target is not null && Uri.TryCreate(target, UriKind.Absolute, out var t) && t.Scheme is "http" or "https" ? t.ToString() : null;
        }
        return uri.Scheme is "http" or "https" ? uri.ToString() : null;
    }

    private static readonly Regex Junk = new(@"<(script|style|noscript|svg|head|nav|footer|form|iframe)\b.*?</\1\s*>",
        RegexOptions.Singleline | RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex Block = new(@"<(br|p|div|li|tr|h[1-6]|section|article)\b[^>]*>", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex Tag = new(@"<[^>]+>", RegexOptions.Compiled);

    /// <summary>Readable text of a page: scripts/nav/footer gone, one line per block element.</summary>
    internal static string PageText(string html)
    {
        var text = Block.Replace(Junk.Replace(html, " "), "\n");
        text = WebUtility.HtmlDecode(Tag.Replace(text, " "));
        var lines = text.Split('\n').Select(l => Regex.Replace(l, @"\s+", " ").Trim()).Where(l => l.Length > 0);
        return string.Join("\n", lines);
    }

    private static readonly HashSet<string> Stop = new(StringComparer.OrdinalIgnoreCase)
    { "the", "and", "for", "what", "when", "where", "who", "how", "does", "did", "is", "are", "was", "time", "in", "on", "of", "to", "a", "an", "do", "you", "know", "can", "find" };

    /// <summary>The lines of a page that mention the most query words, kept in page order, up to a budget.</summary>
    internal static string Relevant(string text, string query, int budget, DateTime? today = null)
    {
        var words = Regex.Matches(query.ToLowerInvariant(), @"[a-z0-9]+").Select(m => m.Value)
            .Where(w => w.Length > 1 && !Stop.Contains(w)).Distinct().ToList();
        if (words.Count == 0) return "";
        // Live 2026-10-30: "when is the super bowl" kept the 2030 Nashville paragraph over next February's game and the
        // model blended them. A line naming this year or next is about what's current — it wins ties over history.
        var year = (today ?? DateTime.Today).Year;
        var current = new Regex($@"\b({year}|{year + 1})\b");
        var lines = text.Split('\n').Where(l => l.Length >= 20).ToList();
        var picked = lines
            .Select((l, i) => (i, l, hits: words.Count(w => l.Contains(w, StringComparison.OrdinalIgnoreCase))))
            .Where(x => x.hits >= Math.Min(2, words.Count))
            .Select(x => (x.i, x.l, score: x.hits + (current.IsMatch(x.l) ? 1 : 0)))
            .OrderByDescending(x => x.score).ThenBy(x => x.i)
            .ToList();
        var keep = new List<(int i, string l)>();
        var used = 0;
        foreach (var (i, l, _) in picked)
        {
            var line = l.Length > 300 ? l[..300] + "…" : l;
            if (used + line.Length > budget) continue;
            keep.Add((i, line));
            used += line.Length + 3;
        }
        return string.Join(" … ", keep.OrderBy(k => k.i).Select(k => k.l));
    }

    private static string Clean(string html) =>
        Regex.Replace(WebUtility.HtmlDecode(Tag.Replace(html, "")), @"\s+", " ").Trim();
}
