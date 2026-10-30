namespace Aegis.Core.Wall;

/// <summary>
/// A hands-free step-by-step (a recipe in the kitchen, a set list for a workout): one huge step on the wall,
/// "next" / "back" by voice because your hands are covered in flour. Immutable — every move returns a new one.
/// </summary>
public sealed record StepsSession(string Title, IReadOnlyList<string> Steps, int Index, WallScene Scene)
{
    public string Current => Steps.Count == 0 ? "" : Steps[Math.Clamp(Index, 0, Steps.Count - 1)];
    public bool AtEnd => Index >= Steps.Count - 1;

    public StepsSession Next() => this with { Index = Math.Min(Index + 1, Math.Max(Steps.Count - 1, 0)) };
    public StepsSession Back() => this with { Index = Math.Max(Index - 1, 0) };
    public StepsSession Goto(int oneBased) => this with { Index = Math.Clamp(oneBased - 1, 0, Math.Max(Steps.Count - 1, 0)) };

    /// <summary>What to say for the current step — spoken so you don't have to look up.</summary>
    public string Spoken => Steps.Count == 0 ? "There are no steps." : $"Step {Index + 1} of {Steps.Count}: {Current}";

    /// <summary>"simmer for 10 minutes" → 10 min, so the wall can offer a one-word timer for the step.</summary>
    public static TimeSpan? DurationIn(string step)
    {
        var m = System.Text.RegularExpressions.Regex.Match(step,
            @"(?<n>\d+(\.\d+)?)(\s*(-|to|–)\s*(?<n2>\d+))?\s*(?<u>hours?|hrs?|minutes?|mins?|seconds?|secs?)\b",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        if (!m.Success) return null;
        // A range ("8-10 minutes") times the LOW end: checking early beats burning it.
        var n = double.Parse(m.Groups["n"].Value, System.Globalization.CultureInfo.InvariantCulture);
        var u = m.Groups["u"].Value.ToLowerInvariant();
        return u.StartsWith('h') ? TimeSpan.FromHours(n) : u.StartsWith('s') ? TimeSpan.FromSeconds(n) : TimeSpan.FromMinutes(n);
    }
}
