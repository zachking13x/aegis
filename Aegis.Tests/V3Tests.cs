using System.Text.Json;
using Aegis.Core;
using Aegis.Core.Memory;
using Aegis.Core.Tools;

namespace Aegis.Tests;

// ---------- TASK-37: web navigation ----------

public class OpenUrlToolTests : IDisposable
{
    private readonly string _dbPath = Path.Combine(Path.GetTempPath(), $"aegis-url-{Guid.NewGuid():N}.db");
    private readonly MemoryStore _memory;
    private readonly OpenUrlTool _tool;

    public OpenUrlToolTests()
    {
        _memory = new MemoryStore(_dbPath);
        _tool = new OpenUrlTool(_memory);
    }

    [Fact]
    public void Taught_url_alias_resolves_to_the_exact_url()
    {
        _memory.SetAlias("my repo", "https://github.com/zachking13x/aegis");
        Assert.Equal("https://github.com/zachking13x/aegis", _tool.Resolve("my repo"));
    }

    [Fact]
    public void Bare_domain_gets_https()
    {
        Assert.Equal("https://github.com", _tool.Resolve("github.com"));
    }

    [Fact]
    public void Full_url_passes_through()
    {
        Assert.Equal("https://example.com/x", _tool.Resolve("https://example.com/x"));
    }

    [Fact]
    public void Single_unknown_word_falls_back_to_dotcom()
    {
        Assert.Equal("https://spotify.com", _tool.Resolve("spotify"));
    }

    [Fact]
    public void Multiword_unknown_is_not_guessable_returns_null()
    {
        Assert.Null(_tool.Resolve("the new destiny raid"));
    }

    public void Dispose()
    {
        _memory.Dispose();
        if (File.Exists(_dbPath)) File.Delete(_dbPath);
    }
}

// ---------- TASK-38: learned startup routine ----------

public class StartupLearnerTests : IDisposable
{
    private readonly string _dbPath = Path.Combine(Path.GetTempPath(), $"aegis-sl-{Guid.NewGuid():N}.db");
    private readonly MemoryStore _memory;
    private readonly StartupLearner _learner;

    public StartupLearnerTests()
    {
        _memory = new MemoryStore(_dbPath);
        _learner = new StartupLearner(_memory);
        // Three separate RECENT days with the same cluster (relative to today so the 14-day lookback
        // window always covers them — hardcoded dates rot once the calendar moves past the window).
        _memory.RecordBootCluster(Day(-1), ["Spotify", "Code", "Discord"]);
        _memory.RecordBootCluster(Day(-2), ["Spotify", "Code", "Discord"]);
        _memory.RecordBootCluster(Day(-3), ["Spotify", "Code", "Discord"]);
    }

    private static string Day(int offset) => DateTime.UtcNow.AddDays(offset).ToString("yyyy-MM-dd");

    [Fact]
    public void Proactive_off_never_suggests()
    {
        Assert.Null(_learner.TryGetSuggestion(proactiveEnabled: false));
    }

    [Fact]
    public void Suggests_once_then_goes_quiet_for_the_session()
    {
        var first = _learner.TryGetSuggestion(proactiveEnabled: true);
        Assert.NotNull(first);
        Assert.Contains("Spotify", first);
        Assert.Null(_learner.TryGetSuggestion(proactiveEnabled: true)); // once per session
    }

    [Fact]
    public void Accept_writes_an_editable_named_routine()
    {
        var msg = _learner.Accept();
        Assert.Contains("startup", msg);
        var steps = _memory.GetRoutine("startup");
        Assert.NotNull(steps);
        Assert.Contains("open Spotify", steps!);
        // Once it's a routine, no more suggestions.
        Assert.Null(new StartupLearner(_memory).TryGetSuggestion(proactiveEnabled: true));
    }

    [Fact]
    public void Decline_goes_quiet_under_cooldown()
    {
        _learner.Decline();
        Assert.Null(new StartupLearner(_memory).TryGetSuggestion(proactiveEnabled: true));
    }

    [Fact]
    public void Two_days_is_not_enough()
    {
        using var fresh = new MemoryStore(Path.Combine(Path.GetTempPath(), $"aegis-sl2-{Guid.NewGuid():N}.db"));
        fresh.RecordBootCluster(Day(-1), ["Spotify", "Code"]);
        fresh.RecordBootCluster(Day(-2), ["Spotify", "Code"]);
        Assert.Null(new StartupLearner(fresh).TryGetSuggestion(proactiveEnabled: true));
    }

    public void Dispose()
    {
        _memory.Dispose();
        if (File.Exists(_dbPath)) File.Delete(_dbPath);
    }
}

// ---------- TASK-39: update checking ----------

public class WingetParseTests
{
    private const string Sample = """
        Name                          Id                       Version      Available    Source
        ----------------------------------------------------------------------------------------
        7-Zip                         7zip.7zip                24.08        24.09        winget
        PowerToys (Preview)           Microsoft.PowerToys      0.85.0       0.86.0       winget
        Steam                         Valve.Steam              1.0          1.1          winget
        Epic Games Launcher           EpicGames.EpicGamesLauncher 1.0       1.2          winget
        3 upgrades available.
        """;

    [Fact]
    public void Parses_fixed_width_table()
    {
        var updates = WingetUpdates.Parse(Sample);
        Assert.Contains(updates, u => u.Id == "7zip.7zip" && u.Available == "24.09");
        Assert.Contains(updates, u => u.Id == "Microsoft.PowerToys");
    }

    [Fact]
    public void Excludes_games()
    {
        var clean = WingetUpdates.ExcludeGames(WingetUpdates.Parse(Sample));
        Assert.DoesNotContain(clean, u => u.Id.Contains("Steam"));
        Assert.DoesNotContain(clean, u => u.Id.Contains("Epic"));
        Assert.Contains(clean, u => u.Id == "7zip.7zip"); // non-games stay
    }

    [Fact]
    public void Empty_output_yields_nothing()
    {
        Assert.Empty(WingetUpdates.Parse("No installed package found matching input criteria."));
    }
}

public class ApplyUpdateGateTests : IDisposable
{
    private readonly string _dbPath = Path.Combine(Path.GetTempPath(), $"aegis-au-{Guid.NewGuid():N}.db");
    private readonly Aegis.Core.Memory.MemoryStore _memory;

    public ApplyUpdateGateTests() => _memory = new Aegis.Core.Memory.MemoryStore(_dbPath);

    [Fact]
    public async Task Remote_apply_requires_confirm_before_touching_winget()
    {
        var tool = new ApplyUpdateTool(new WingetUpdates(),
            new Aegis.Core.Confirm.ConfirmationGate(_memory));
        using (RemoteGuard.Begin(confirmed: false))
        {
            var input = JsonSerializer.SerializeToElement(new { item = "7zip.7zip" });
            var result = await tool.ExecuteAsync(input);
            Assert.StartsWith("CONFIRM_REQUIRED", result); // gated BEFORE winget runs
        }
    }

    public void Dispose()
    {
        _memory.Dispose();
        if (File.Exists(_dbPath)) File.Delete(_dbPath);
    }
}
