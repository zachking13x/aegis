using System.Globalization;
using System.Text.RegularExpressions;
using Aegis.Core.Panels;

namespace Aegis.Core.Wall;

/// <summary>One numbered thing on the wall. <paramref name="Url"/> makes "open 3" deterministic.</summary>
public sealed record WallItem(string Text, string? Detail = null, string? Url = null, double? Value = null);

/// <summary>
/// What Marvin is showing on the wall right now. Kinds: text, list, pairs, metric, chart (label: number bars),
/// diagram (Mermaid source in <see cref="Diagram"/>), image (<see cref="ImageUrl"/>). Items are numbered on the
/// wall so "open 3" / "more on the second one" can point at them from the couch.
/// </summary>
public sealed record WallCard(string Title, string Kind, IReadOnlyList<WallItem> Items,
    string? Diagram = null, string? ImageUrl = null)
{
    private static readonly Regex TrailingUrl = new(@"\s*[-–—|(]?\s*<?(?<u>https?://[^\s<>)]+)>?\)?\s*$", RegexOptions.Compiled);
    private static readonly Regex Number = new(@"-?\d[\d,]*(\.\d+)?", RegexOptions.Compiled);

    public static readonly string[] Kinds = ["text", "list", "pairs", "metric", "chart", "diagram", "image"];

    /// <summary>
    /// Build a card from the brain's plain text — the same "write text, we lay it out" deal as panels. A line
    /// ending in a URL becomes an openable item; chart rows are "label: number".
    /// </summary>
    public static WallCard From(string title, string? kind, string? content, string? diagram = null, string? imageUrl = null)
    {
        var k = (kind ?? "").Trim().ToLowerInvariant();
        if (!Kinds.Contains(k)) k = diagram is { Length: > 0 } ? "diagram" : imageUrl is { Length: > 0 } ? "image" : "text";
        if (k == "diagram" || k == "image")
            return new WallCard(title, k, Lines(content).Select(l => new WallItem(l)).ToList(), diagram?.Trim(), imageUrl?.Trim());

        if (k == "chart")
        {
            var bars = PanelContent.Rows(PanelKind.Pairs, content)
                .Select(r => new WallItem(r.Left, r.Right, null, ParseNumber(r.Right ?? r.Left)))
                .Where(i => i.Value is not null).ToList();
            return new WallCard(title, bars.Count > 0 ? "chart" : "list", bars.Count > 0 ? bars : ListItems(content));
        }

        var shape = PanelContent.Kind(k);
        if (shape == PanelKind.List) return new WallCard(title, "list", ListItems(content));
        var rows = PanelContent.Rows(shape, content);
        return new WallCard(title, k is "pairs" or "metric" ? k : "text",
            rows.Select(r => { var (t, u) = SplitUrl(r.Left); return new WallItem(t, r.Right, u); }).ToList());
    }

    private static List<WallItem> ListItems(string? content) =>
        PanelContent.Rows(PanelKind.List, content).Select(r =>
        {
            var (text, url) = SplitUrl(r.Left);
            // "Thing — why it matters" reads as a headline + a dimmer detail line on the wall.
            var dash = text.IndexOf(" — ", StringComparison.Ordinal);
            if (dash < 0) dash = text.IndexOf(" - ", StringComparison.Ordinal);
            return dash > 0 ? new WallItem(text[..dash].Trim(), text[(dash + 3)..].Trim(), url) : new WallItem(text, null, url);
        }).ToList();

    internal static (string Text, string? Url) SplitUrl(string line)
    {
        var m = TrailingUrl.Match(line);
        if (!m.Success) return (line, null);
        var text = line[..m.Index].Trim().TrimEnd(':', '-', '–', '—', '|').Trim();
        return (text.Length > 0 ? text : m.Groups["u"].Value, m.Groups["u"].Value);
    }

    internal static double? ParseNumber(string s)
    {
        var m = Number.Match(s);
        return m.Success && double.TryParse(m.Value.Replace(",", ""), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : null;
    }

    private static List<string> Lines(string? content) =>
        (content ?? "").Replace("\r\n", "\n").Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToList();

    /// <summary>One-line summary for the brain's per-turn context, so "the second one" resolves.</summary>
    public string Describe(int maxChars = 320)
    {
        var parts = Items.Select((it, i) => $"{i + 1}. {it.Text}");
        var s = $"'{Title}' ({Kind}): {string.Join("; ", parts)}";
        return s.Length <= maxChars ? s : s[..(maxChars - 1)] + "…";
    }
}
