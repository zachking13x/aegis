using System.Text.Json;
using Aegis.Core.Confirm;
using Aegis.Core.Dev;
using Aegis.Core.Memory;
using Xunit;

#pragma warning disable xUnit1031

namespace Aegis.Tests;

/// <summary>
/// The coding agent's tool surface: scoped to known repos, read-only actions (overview/search) run freely,
/// build/test are gated and language-aware. Tests inject a temp repo as the project map so they're fast and
/// hermetic (no real build runs). Confirms the safety boundaries: unknown projects get no shell, an
/// unconfirmed build never executes, and an unrecognized toolchain is reported (not guessed).
/// </summary>
public class CodeToolTests : IDisposable
{
    private readonly string _db = Path.Combine(Path.GetTempPath(), $"aegis-code-{Guid.NewGuid():N}.db");
    private readonly string _repo = Path.Combine(Path.GetTempPath(), $"aegis-repo-{Guid.NewGuid():N}");
    private readonly MemoryStore _memory;
    private readonly Dictionary<string, string> _projects;

    public CodeToolTests()
    {
        Directory.CreateDirectory(_repo);
        _memory = new MemoryStore(_db);
        _projects = new(StringComparer.OrdinalIgnoreCase) { ["demo"] = _repo };
    }

    private static JsonElement In(object o) => JsonSerializer.SerializeToElement(o);
    private CodeTool Tool(ConfirmationGate? gate = null) => new(gate ?? new ConfirmationGate(_memory), _projects);

    [Fact]
    public async Task Refuses_a_project_that_is_not_a_known_repo()
    {
        var result = await Tool().ExecuteAsync(In(new { action = "build", project = "rm -rf /" }));
        Assert.Contains("I only work on code in", result);   // scoped — never arbitrary shell
    }

    [Fact]
    public async Task Overview_reports_language_and_structure()
    {
        File.WriteAllText(Path.Combine(_repo, "App.csproj"), "<Project/>");
        Directory.CreateDirectory(Path.Combine(_repo, "src"));
        var result = await Tool().ExecuteAsync(In(new { action = "overview", project = "demo" }));
        Assert.Contains("C#/.NET", result);
        Assert.Contains("dotnet", result);
        Assert.Contains("src", result);
    }

    [Fact]
    public async Task Search_finds_a_symbol_and_skips_ignored_dirs()
    {
        File.WriteAllText(Path.Combine(_repo, "thing.cs"), "class Widget { void Frobnicate() {} }");
        Directory.CreateDirectory(Path.Combine(_repo, "bin"));
        File.WriteAllText(Path.Combine(_repo, "bin", "noise.cs"), "Frobnicate everywhere");
        var result = await Tool().ExecuteAsync(In(new { action = "search", project = "demo", query = "Frobnicate" }));
        Assert.Contains("thing.cs:1", result);
        Assert.DoesNotContain("bin", result);               // build dir skipped
    }

    [Fact]
    public async Task Search_reports_no_matches_cleanly()
    {
        File.WriteAllText(Path.Combine(_repo, "a.txt"), "hello");
        var result = await Tool().ExecuteAsync(In(new { action = "search", project = "demo", query = "nonexistent_zzz" }));
        Assert.Contains("No matches", result);
    }

    [Fact]
    public async Task Build_is_blocked_when_not_confirmed_and_never_runs()
    {
        File.WriteAllText(Path.Combine(_repo, "App.csproj"), "<Project/>");
        var gate = new ConfirmationGate(_memory, desktopPrompt: null);  // fails safe → cancels
        var result = await Tool(gate).ExecuteAsync(In(new { action = "build", project = "demo" }));
        Assert.Contains("Cancelled", result);
        Assert.DoesNotContain("Build succeeded", result);   // dotnet never executed
    }

    [Fact]
    public async Task Build_reports_unrecognized_toolchain_instead_of_guessing()
    {
        File.WriteAllText(Path.Combine(_repo, "README.md"), "# docs only");
        // Even with an approving gate, an unknown toolchain must NOT run a command.
        var gate = new ConfirmationGate(_memory, (p, _) => Task.FromResult(new ConfirmOutcome(ConfirmDecision.Approved, p)));
        var result = await Tool(gate).ExecuteAsync(In(new { action = "build", project = "demo" }));
        Assert.Contains("couldn't tell how to build", result);
    }

    [Fact]
    public async Task Search_requires_a_query()
    {
        var result = await Tool().ExecuteAsync(In(new { action = "search", project = "demo" }));
        Assert.Contains("Search for what", result);
    }

    public void Dispose()
    {
        _memory.Dispose();
        try { File.Delete(_db); } catch { }
        try { Directory.Delete(_repo, recursive: true); } catch { }
    }
}
