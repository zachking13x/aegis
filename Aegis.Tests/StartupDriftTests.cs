using Aegis.Core.Memory;
using Xunit;

namespace Aegis.Tests;

public class StartupDriftTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"aegis-drift-{Guid.NewGuid():N}.db");
    private readonly MemoryStore _memory;

    public StartupDriftTests()
    {
        _memory = new MemoryStore(_path);
        _memory.SaveRoutine("startup", ["open claude", "open visual studio"]);
        // 3 days of boots where a NEW app (Discord) shows up consistently alongside a routine app.
        for (var i = 0; i < 3; i++)
            _memory.RecordBootCluster(DateTime.UtcNow.AddDays(-i).ToString("yyyy-MM-dd"), ["claude", "Discord"]);
    }

    [Fact]
    public void Offers_to_add_a_newly_habitual_app_and_merges_on_accept()
    {
        var learner = new StartupLearner(_memory);
        var offer = learner.TryGetSuggestion(proactiveEnabled: true);

        Assert.NotNull(offer);
        Assert.Contains("Discord", offer!);
        Assert.Contains("add", offer, StringComparison.OrdinalIgnoreCase);

        var result = learner.Accept();
        Assert.Contains("Discord", result);

        var routine = _memory.GetRoutine("startup");
        Assert.Contains("open Discord", routine!);          // MERGED — friendly steps preserved
        Assert.Contains("open claude", routine);
        Assert.Contains("open visual studio", routine);
    }

    [Fact]
    public void Already_covered_apps_do_not_trigger_an_offer()
    {
        // Discord already in the routine → no drift.
        _memory.SaveRoutine("startup", ["open claude", "open visual studio", "open Discord"]);
        var learner = new StartupLearner(_memory);
        Assert.Null(learner.TryGetSuggestion(proactiveEnabled: true));
    }

    [Fact]
    public void Decline_mutes_that_specific_set()
    {
        new StartupLearner(_memory).Let(l => { l.TryGetSuggestion(true); l.Decline(); });
        // A fresh session must not re-offer the same set during the cooldown.
        Assert.Null(new StartupLearner(_memory).TryGetSuggestion(proactiveEnabled: true));
    }

    [Fact]
    public void Off_when_proactive_disabled()
    {
        Assert.Null(new StartupLearner(_memory).TryGetSuggestion(proactiveEnabled: false));
    }

    public void Dispose() { _memory.Dispose(); try { File.Delete(_path); } catch { } }
}

internal static class TestExt
{
    public static void Let<T>(this T self, Action<T> act) => act(self);
}
