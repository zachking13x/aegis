namespace Aegis.Core.Panels;

/// <summary>What to put on a glass panel. The brain composes the content; the App draws it.</summary>
public sealed record PanelSpec(string Title, string Content, string? Where = null, string? Kind = null);

public enum PanelKind
{
    /// <summary>A paragraph — the default, and right for a short answer or a note.</summary>
    Text,
    /// <summary>One line per item, bulleted.</summary>
    List,
    /// <summary>One big number with a caption under it.</summary>
    Metric,
    /// <summary>Label/value rows, for a schedule or a set of readings.</summary>
    Pairs,
}

/// <summary>One drawn line. <paramref name="Right"/> is null unless the shape has two columns.</summary>
public sealed record PanelRow(string Left, string? Right = null);

/// <summary>
/// Turns the brain's plain text into the rows a panel draws. Panels are Marvin's glanceable output surface, so
/// "put my day on a panel" should come out as a readable list, not a paragraph of prose — but the brain should
/// only have to write text, hence the parsing here rather than a structured tool schema.
/// </summary>
public static class PanelContent
{
    public static PanelKind Kind(string? kind) => kind?.Trim().ToLowerInvariant() switch
    {
        "list" or "bullets" or "items" => PanelKind.List,
        "metric" or "number" or "stat" => PanelKind.Metric,
        "pairs" or "rows" or "table" or "schedule" => PanelKind.Pairs,
        _ => PanelKind.Text,
    };

    public static IReadOnlyList<PanelRow> Rows(PanelKind kind, string? content)
    {
        var lines = Lines(content);
        switch (kind)
        {
            case PanelKind.List:
                return lines.Select(l => new PanelRow(Debullet(l))).ToList();

            case PanelKind.Metric:
                // First line is the number, whatever follows is its caption ("72°F" / "feels like 70").
                if (lines.Count == 0) return [];
                return [new PanelRow(Debullet(lines[0]), lines.Count > 1 ? string.Join(' ', lines.Skip(1)) : null)];

            case PanelKind.Pairs:
                return lines.Select(l =>
                {
                    var i = SplitAt(l);
                    return i < 0 ? new PanelRow(Debullet(l))
                                 : new PanelRow(Debullet(l[..i]).Trim(), l[(i + 1)..].Trim());
                }).ToList();

            default:
                var text = string.Join("\n", lines);
                return text.Length == 0 ? [] : [new PanelRow(text)];
        }
    }

    private static List<string> Lines(string? content) =>
        (content ?? "").Replace("\r\n", "\n").Split('\n')
            .Select(l => l.Trim()).Where(l => l.Length > 0).ToList();

    // Split a "label: value" row on the FIRST colon, but not one inside a time ("9:30 standup" is one label).
    private static int SplitAt(string line)
    {
        for (var i = 0; i < line.Length; i++)
        {
            if (line[i] != ':') continue;
            var digitsAround = i > 0 && char.IsDigit(line[i - 1]) && i + 1 < line.Length && char.IsDigit(line[i + 1]);
            if (!digitsAround) return i;
        }
        return -1;
    }

    private static string Debullet(string line)
    {
        var s = line.TrimStart('-', '*', '•', '·', '–', '—', ' ', '\t');
        var dot = s.IndexOf('.');                                   // "1. thing" / "12. thing"
        if (dot > 0 && dot <= 2 && s[..dot].All(char.IsDigit)) s = s[(dot + 1)..];
        return s.Trim();
    }
}
