using Aegis.Core.Tools;

namespace Aegis.Core.Routing;

/// <summary>
/// Layer 1 of the local brain: choose the handful of tools a LOCAL model sees this turn. A 9–14B model calls tools
/// cleanly from ~10 but mis-picks and fakes completions from ~100 (measured Sept 2026: 100 broken, 32 broken, 15
/// reliable) — so every tool stays reachable, just not all at once. Claude never uses a picker; it sees everything.
/// </summary>
public interface IToolPicker
{
    Task<IReadOnlySet<string>> PickAsync(string utterance, IReadOnlyList<ITool> all, CancellationToken ct);
}
