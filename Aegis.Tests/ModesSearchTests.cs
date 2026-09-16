using Aegis.Core.Memory;
using Aegis.Core.Routing;
using Aegis.Core.Tools;

namespace Aegis.Tests;

/// <summary>
/// TASK-MODE1/2, TASK-SEARCH1, TASK-CLIP1: modes ride routines (run/show/edit + exit), the file
/// index fuzzy-matches with the same winner/ambiguous contract as the launcher, and captures persist
/// + prune. Each assertion is a guard that bites if the behavior regresses.
/// </summary>
public class ModesSearchTests : IDisposable
{
    private readonly string _dbPath = Path.Combine(Path.GetTempPath(), $"aegis-ms-{Guid.NewGuid():N}.db");
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"aegis-idx-{Guid.NewGuid():N}");
    private readonly MemoryStore _memory;

    public ModesSearchTests()
    {
        _memory = new MemoryStore(_dbPath);
        Directory.CreateDirectory(_root);
    }

    // ---- MODES ----

    [Fact]
    public void Routine_modes_seed_work_and_school()
    {
        _ = new ModeManager(_memory, Ok);
        Assert.NotNull(_memory.GetRoutine("school mode"));
        Assert.NotNull(_memory.GetRoutine("work mode"));
        // Game mode is NOT a static routine — it's a brain-orchestrated procedure (see routing tests).
        Assert.Null(_memory.GetRoutine("gaming mode"));
    }

    [Fact]
    public void School_mode_opens_the_snhu_page_but_never_logs_in()
    {
        _ = new ModeManager(_memory, Ok);
        var steps = _memory.GetRoutine("school mode")!;
        // OPENS the portal — the boundary is that no step authenticates.
        Assert.Contains(steps, s => s.Contains("snhu", StringComparison.OrdinalIgnoreCase) && s.StartsWith("open"));
        Assert.DoesNotContain(steps, s =>
            s.Contains("log in", StringComparison.OrdinalIgnoreCase) ||
            s.Contains("password", StringComparison.OrdinalIgnoreCase) ||
            s.Contains("sign in", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Enter_runs_every_step_through_the_runner()
    {
        var ran = new List<string>();
        var modes = new ModeManager(_memory, cmd => { ran.Add(cmd); return (true, ""); });
        modes.Define("focus", new[] { "do not disturb on", "open https://example.com" });

        var msg = modes.Enter("focus");

        Assert.Equal(new[] { "do not disturb on", "open https://example.com" }, ran);
        Assert.Contains("Focus mode on", msg);
    }

    [Fact]
    public void Enter_names_the_steps_the_runner_rejects()
    {
        var modes = new ModeManager(_memory, cmd => (cmd != "bogus step", ""));
        modes.Define("flaky", new[] { "do not disturb on", "bogus step" });

        var msg = modes.Enter("flaky");

        Assert.Contains("couldn't", msg);
        Assert.Contains("bogus step", msg);
    }

    [Fact]
    public void Add_step_appends_and_show_reflects_it()
    {
        var modes = new ModeManager(_memory, Ok);
        modes.AddStep("school", "open https://brightspace.example");

        var shown = modes.Show("school");
        Assert.Contains("brightspace.example", shown);
        Assert.Contains(_memory.GetRoutine("school mode")!, s => s.Contains("brightspace.example"));
    }

    [Fact]
    public void Exit_runs_the_exit_routine_when_present_and_says_so_when_not()
    {
        var ran = new List<string>();
        var modes = new ModeManager(_memory, cmd => { ran.Add(cmd); return (true, ""); });
        modes.Define("focus", new[] { "do not disturb off" }, isExit: true);

        var focus = modes.Exit("focus");
        Assert.Contains("restored", focus);
        Assert.Contains("do not disturb off", ran);

        var work = modes.Exit("work"); // no exit routine
        Assert.Contains("no exit", work);
    }

    [Fact]
    public void Canon_accepts_mode_suffix()
    {
        var modes = new ModeManager(_memory, Ok);
        // "work mode" and "work" resolve to the same mode.
        Assert.Contains("does", modes.Show("work mode"));
        Assert.Contains("does", modes.Show("work"));
    }

    // ---- GAME MODE routing ----

    [Fact]
    public void Launch_game_mode_is_not_treated_as_an_app_launch()
    {
        var router = new LocalIntentRouter(
            new AppResolver(), new SetVolumeTool(), new MediaControlTool(),
            new SystemStatsTool(new HardwareMonitor()), _memory, new WindowTool());

        // Must fall through to the brain (false) — never the app launcher listing "did you mean".
        Assert.False(router.TryMatch("launch game mode", out _));
        Assert.False(router.TryMatch("go to game mode", out _));
        Assert.False(router.TryMatch("game mode", out _));
    }

    [Fact]
    public void Game_mode_is_not_seeded_as_a_static_routine()
    {
        _ = new ModeManager(_memory, Ok);
        Assert.Null(_memory.GetRoutine("gaming mode")); // game mode is brain-driven, not a routine
    }

    // ---- HAND1 phone hand-off routing ----

    [Fact]
    public void Continue_on_phone_routes_to_the_handoff_delegate()
    {
        var called = 0;
        var router = new LocalIntentRouter(
            new AppResolver(), new SetVolumeTool(), new MediaControlTool(),
            new SystemStatsTool(new HardwareMonitor()), _memory, new WindowTool(),
            handoffToPhone: () => { called++; return "Sent to your phone — keep going there."; });

        Assert.True(router.TryMatch("continue on my phone", out var r1));
        Assert.True(router.TryMatch("move this to my phone", out _));
        Assert.True(router.TryMatch("send it over to my phone", out _));
        Assert.Equal(3, called);
        Assert.Contains("phone", r1);
    }

    // ---- VIS1 screen-read cost guard ----

    [Fact]
    public async Task Screen_reads_are_capped_per_day_and_the_cap_blocks_before_spending()
    {
        var diagPath = Path.Combine(Path.GetTempPath(), $"aegis-diag-{Guid.NewGuid():N}.db");
        using var diag = new Aegis.Core.Diag.DiagnosticsStore(diagPath);
        var captured = false;

        var client = new Aegis.Core.Api.AnthropicClient("unused", new Aegis.Core.Api.UsageLogger(Path.GetTempPath()));
        var tool = new LookAtScreenTool(
            () => client,
            diag,
            _ => { captured = true; return new byte[] { 1 }; }, // must NOT be called once capped
            () => 2);

        diag.RecordScreenRead();
        diag.RecordScreenRead();
        Assert.Equal(2, diag.ScreenReadsToday());

        var msg = await tool.ExecuteAsync(JsonDoc("{}"));
        Assert.Contains("limit", msg);
        Assert.False(captured); // capped → never captured the screen, never called the API
    }

    private static System.Text.Json.JsonElement JsonDoc(string json) =>
        System.Text.Json.JsonDocument.Parse(json).RootElement;

    // ---- FILE SEARCH ----

    [Fact]
    public void File_index_returns_a_clear_winner_to_open()
    {
        File.WriteAllText(Path.Combine(_root, "quarterly-budget.xlsx"), "x");
        File.WriteAllText(Path.Combine(_root, "vacation-photos-notes.txt"), "x");
        var idx = new FileIndex(() => new[] { _root });
        idx.Rebuild();

        var m = idx.Match("budget");
        Assert.NotNull(m.Winner);
        Assert.Equal("quarterly-budget.xlsx", m.Winner!.Name);
    }

    [Fact]
    public void File_index_asks_when_two_matches_are_comparable()
    {
        File.WriteAllText(Path.Combine(_root, "report-2024.pdf"), "x");
        File.WriteAllText(Path.Combine(_root, "report-2025.pdf"), "x");
        var idx = new FileIndex(() => new[] { _root });
        idx.Rebuild();

        var m = idx.Match("report");
        Assert.Null(m.Winner);
        Assert.True(m.IsAmbiguous);
        Assert.True(m.Candidates.Count >= 2);
    }

    [Fact]
    public void File_index_indexes_folders_and_skips_noise_dirs()
    {
        Directory.CreateDirectory(Path.Combine(_root, "Screenshots"));
        Directory.CreateDirectory(Path.Combine(_root, "node_modules"));
        File.WriteAllText(Path.Combine(_root, "node_modules", "buried.txt"), "x");
        var idx = new FileIndex(() => new[] { _root });
        idx.Rebuild();

        Assert.NotNull(idx.Match("screenshots").Winner);
        Assert.Empty(idx.Match("buried").Candidates); // node_modules wasn't walked
    }

    // ---- CLIPBOARD CAPTURE ----

    [Fact]
    public void Captures_persist_newest_first_and_prune_by_age()
    {
        _memory.SaveCapture("first thing");
        _memory.SaveCapture("second thing");

        var recent = _memory.RecentCaptures(10);
        Assert.Equal("second thing", recent[0].Content);
        Assert.Equal(2, recent.Count);

        Assert.Equal(0, _memory.PruneCaptures(30)); // nothing older than 30 days
    }

    private static (bool, string) Ok(string _) => (true, "");

    public void Dispose()
    {
        _memory.Dispose();
        if (File.Exists(_dbPath)) File.Delete(_dbPath);
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }
}
