using Aegis.Core.Dev;
using Xunit;

namespace Aegis.Tests;

/// <summary>
/// The versatility engine: ProjectToolchain.Detect must recognize each language's marker files and return
/// the right build/test commands — this is what lets the coding agent work beyond .NET. Each test lays down
/// a marker file in a temp repo and asserts the detected language + commands.
/// </summary>
public class ProjectToolchainTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"aegis-tc-{Guid.NewGuid():N}");

    public ProjectToolchainTests() => Directory.CreateDirectory(_dir);

    private void Put(string name, string content = "") => File.WriteAllText(Path.Combine(_dir, name), content);

    [Fact]
    public void Detects_dotnet_from_slnx()
    {
        Put("App.slnx");
        var tc = ProjectToolchain.Detect(_dir)!;
        Assert.Equal("C#/.NET", tc.Language);
        Assert.Equal("dotnet", tc.BuildFile);
        Assert.Equal("dotnet", tc.TestFile);
        Assert.True(tc.CanBuild && tc.CanTest);
    }

    [Fact]
    public void Detects_dotnet_from_csproj_one_level_deep()
    {
        Directory.CreateDirectory(Path.Combine(_dir, "src", "Thing"));
        File.WriteAllText(Path.Combine(_dir, "src", "Thing", "Thing.csproj"), "");
        var tc = ProjectToolchain.Detect(_dir)!;
        Assert.Equal("C#/.NET", tc.Language);
    }

    [Fact]
    public void Detects_node_npm_with_build_and_test_scripts()
    {
        Put("package.json", """{ "scripts": { "build": "tsc", "test": "vitest" } }""");
        var tc = ProjectToolchain.Detect(_dir)!;
        Assert.Equal("Node.js", tc.Language);
        Assert.Equal("npm", tc.BuildFile);
        Assert.Equal("run build", tc.BuildArgs);
        Assert.Equal("npm", tc.TestFile);
        Assert.Equal("test", tc.TestArgs);
    }

    [Fact]
    public void Node_without_scripts_is_recognized_but_has_no_commands()
    {
        Put("package.json", """{ "name": "x" }""");
        var tc = ProjectToolchain.Detect(_dir)!;
        Assert.Equal("Node.js", tc.Language);
        Assert.False(tc.CanBuild);   // no build script → no build command invented
        Assert.False(tc.CanTest);
    }

    [Fact]
    public void Node_pnpm_lockfile_selects_pnpm()
    {
        Put("package.json", """{ "scripts": { "build": "x", "test": "y" } }""");
        Put("pnpm-lock.yaml");
        var tc = ProjectToolchain.Detect(_dir)!;
        Assert.Equal("pnpm", tc.BuildFile);
    }

    [Fact]
    public void Node_yarn_lockfile_uses_bare_yarn_commands()
    {
        Put("package.json", """{ "scripts": { "build": "x", "test": "y" } }""");
        Put("yarn.lock");
        var tc = ProjectToolchain.Detect(_dir)!;
        Assert.Equal("yarn", tc.BuildFile);
        Assert.Equal("build", tc.BuildArgs);   // `yarn build`, not `yarn run build`
        Assert.Equal("test", tc.TestArgs);
    }

    [Fact]
    public void Detects_rust()
    {
        Put("Cargo.toml");
        var tc = ProjectToolchain.Detect(_dir)!;
        Assert.Equal("Rust", tc.Language);
        Assert.Equal("cargo", tc.BuildFile);
        Assert.Equal("test", tc.TestArgs);
    }

    [Fact]
    public void Detects_go()
    {
        Put("go.mod", "module x");
        var tc = ProjectToolchain.Detect(_dir)!;
        Assert.Equal("Go", tc.Language);
        Assert.Equal("build ./...", tc.BuildArgs);
        Assert.Equal("test ./...", tc.TestArgs);
    }

    [Fact]
    public void Detects_python_with_pytest_no_build_step()
    {
        Put("pyproject.toml");
        var tc = ProjectToolchain.Detect(_dir)!;
        Assert.Equal("Python", tc.Language);
        Assert.False(tc.CanBuild);              // Python has no separate build
        Assert.Equal("python", tc.TestFile);
        Assert.Contains("pytest", tc.TestArgs);
    }

    [Fact]
    public void Detects_maven_and_gradle()
    {
        Put("pom.xml");
        Assert.Equal("Java (Maven)", ProjectToolchain.Detect(_dir)!.Language);
        File.Delete(Path.Combine(_dir, "pom.xml"));
        Put("build.gradle");
        Assert.StartsWith("Java/Kotlin (Gradle)", ProjectToolchain.Detect(_dir)!.Language);
    }

    [Fact]
    public void Detects_make()
    {
        Put("Makefile");
        var tc = ProjectToolchain.Detect(_dir)!;
        Assert.Equal("Make", tc.Language);
        Assert.Equal("make", tc.TestFile);
    }

    [Fact]
    public void Dotnet_wins_over_a_stray_makefile()
    {
        Put("App.sln");
        Put("Makefile");   // some .NET repos ship a Makefile; .NET should still win
        Assert.Equal("C#/.NET", ProjectToolchain.Detect(_dir)!.Language);
    }

    [Fact]
    public void Unknown_project_returns_null()
    {
        Put("README.md", "# just docs");
        Assert.Null(ProjectToolchain.Detect(_dir));
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { /* temp */ }
    }
}
