using System.Text.RegularExpressions;

namespace Aegis.Core.Wall;

/// <summary>
/// "open 3", "number two", "the third one", "play the second" → a 1-based item index. Numbered targets are how
/// you point at the wall from the couch without any hand tracking: the wall shows numbers, you say one.
/// </summary>
public static class WallTargets
{
    private static readonly Dictionary<string, int> Words = new()
    {
        ["one"] = 1, ["two"] = 2, ["three"] = 3, ["four"] = 4, ["five"] = 5, ["six"] = 6, ["seven"] = 7,
        ["eight"] = 8, ["nine"] = 9, ["ten"] = 10, ["eleven"] = 11, ["twelve"] = 12,
        ["first"] = 1, ["second"] = 2, ["third"] = 3, ["fourth"] = 4, ["fifth"] = 5, ["sixth"] = 6,
        ["seventh"] = 7, ["eighth"] = 8, ["ninth"] = 9, ["tenth"] = 10, ["eleventh"] = 11, ["twelfth"] = 12,
        ["1st"] = 1, ["2nd"] = 2, ["3rd"] = 3, ["4th"] = 4, ["5th"] = 5, ["6th"] = 6, ["7th"] = 7, ["8th"] = 8,
        ["to"] = 2, ["too"] = 2, ["for"] = 4, // what STT hears for a bare "open two" / "open four"
    };

    // Verb + target only. "tell me more about 3" deliberately does NOT match — that needs the brain.
    private static readonly Regex Open = new(
        @"^(open|go to|launch|play|pick|select|choose|click|show me|pull up|load)( up)? (the )?(number |item |option |link |#)?(?<n>\d{1,2}|[a-z0-9]+)( one| item| link| option)?( on the (wall|projector))?$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex Bare = new(@"^(number|item|#) ?(?<n>\d{1,2}|[a-z]+)$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>The 1-based index an "open N" utterance points at, or null if it isn't one.</summary>
    public static int? ParseOpen(string normalized)
    {
        var m = Open.Match(normalized);
        if (!m.Success) m = Bare.Match(normalized);
        return m.Success ? Index(m.Groups["n"].Value) : null;
    }

    public static int? Index(string token)
    {
        var t = token.Trim().ToLowerInvariant();
        if (int.TryParse(t, out var n)) return n is >= 1 and <= 99 ? n : null;
        return Words.TryGetValue(t, out var w) ? w : null;
    }
}
