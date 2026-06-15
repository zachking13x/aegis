using Aegis.Core.Memory;
using Aegis.Core.Routing;
using Aegis.Core.Tools;

namespace Aegis.Tests;

/// <summary>
/// TASK-16: routines fire from the local router by name and continue on a failed step.
/// Steps used here are side-effect-free: "system stats" is read-only; the bogus step
/// matches no route (so it "fails") without touching audio/processes.
/// </summary>
public class RoutineRoutingTests : IDisposable
{
    private readonly string _dbPath = Path.Combine(Path.GetTempPath(), $"aegis-rt-{Guid.NewGuid():N}.db");
    private readonly MemoryStore _memory;
    private readonly HardwareMonitor _hw = new();
    private readonly SystemStatsTool _stats;
    private readonly LocalIntentRouter _router;

    public RoutineRoutingTests()
    {
        _memory = new MemoryStore(_dbPath);
        _stats = new SystemStatsTool(_hw);
        _router = new LocalIntentRouter(
            new AppResolver(), new SetVolumeTool(), new MediaControlTool(), _stats,
            _memory, new WindowTool(), setDnd: _ => { });
    }

    [Fact]
    public void Routine_fires_by_name_and_reports_failed_steps()
    {
        _memory.SaveRoutine("test routine", ["system stats", "frobnicate the gibbet"]);

        var hit = _router.TryMatch("test routine", out var response);

        Assert.True(hit);
        Assert.Contains("couldn't", response);
        Assert.Contains("frobnicate the gibbet", response); // failed step named
    }

    [Fact]
    public void Routine_triggers_through_set_up_my_prefix()
    {
        _memory.SaveRoutine("dev session", ["system stats"]);

        Assert.True(_router.TryMatch("set up my dev session", out var response));
        Assert.Contains("Dev session", response); // title-cased name, all steps ok
        Assert.DoesNotContain("couldn't", response);
    }

    [Fact]
    public void Unknown_phrase_still_falls_through_to_the_brain()
    {
        Assert.False(_router.TryMatch("what is the meaning of life", out _));
    }

    public void Dispose()
    {
        _hw.Dispose();
        _memory.Dispose();
        if (File.Exists(_dbPath)) File.Delete(_dbPath);
    }
}
