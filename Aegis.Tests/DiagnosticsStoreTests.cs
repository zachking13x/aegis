using Aegis.Core.Diag;

namespace Aegis.Tests;

public class DiagnosticsStoreTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), "aegis_diag_" + Guid.NewGuid().ToString("N") + ".db");
    private readonly DiagnosticsStore _diag;

    public DiagnosticsStoreTests() => _diag = new DiagnosticsStore(_path);

    public void Dispose()
    {
        _diag.Dispose();
        try { File.Delete(_path); } catch { }
    }

    [Fact]
    public void Summarize_aggregates_todays_turns_and_wakes()
    {
        _diag.RecordTurn("desktop", routed: true, sttMs: 200, brainMs: null, ttsMs: null, totalMs: 250, ok: true);
        _diag.RecordTurn("desktop", routed: false, sttMs: 300, brainMs: 900, ttsMs: 1100, totalMs: 1400, ok: true);
        _diag.RecordTurn("remote", routed: false, sttMs: null, brainMs: 800, ttsMs: null, totalMs: 850, ok: false);
        _diag.RecordWake(falsePositive: false);
        _diag.RecordWake(falsePositive: true);

        var s = _diag.Summarize(DateTime.UtcNow.Date);

        Assert.Equal(3, s.Turns);
        Assert.Equal(1, s.Failures);
        Assert.Equal(1, s.RouterHits);
        Assert.Equal(2, s.BrainTurns);
        Assert.Equal(1, s.Remote);
        Assert.Equal(2, s.Desktop);
        Assert.Equal(250.0, s.AvgSttMs);           // (200+300)/2, the null ignored
        Assert.Equal(2, s.WakeFires);
        Assert.Equal(1, s.WakeFalsePositives);
    }

    [Fact]
    public void HealthWarning_fires_only_when_a_metric_actually_degrades()
    {
        // A healthy day → no warning.
        for (var i = 0; i < 8; i++)
            _diag.RecordTurn("desktop", routed: false, 200, 500, 700, 900, ok: true);
        Assert.Null(_diag.HealthWarning());

        // High failure rate → a single inform-only flag.
        for (var i = 0; i < 6; i++)
            _diag.RecordTurn("desktop", routed: false, 200, 500, 700, 900, ok: false);
        Assert.NotNull(_diag.HealthWarning());
    }

    [Fact]
    public void Reporting_does_not_mutate_anything()
    {
        _diag.RecordTurn("desktop", routed: true, 100, null, null, 120, ok: true);
        var before = _diag.Summarize(DateTime.UtcNow.Date);
        _ = _diag.HealthWarning();
        _ = _diag.Summarize(DateTime.UtcNow.Date);
        var after = _diag.Summarize(DateTime.UtcNow.Date);
        Assert.Equal(before, after); // pure read — record-equality holds
    }
}
