using Aegis.Core.Dev;
using Xunit;

namespace Aegis.Tests;

/// <summary>
/// The coding agent must find its toolchains even from a shell with a minimal PATH. These cover the
/// deterministic contract; actual per-machine resolution (e.g. dotnet under Program Files) is exercised
/// live, not pinned to one environment.
/// </summary>
public class ExecutableResolverTests
{
    [Fact]
    public void An_explicit_path_is_returned_as_is()
    {
        const string p = @"C:\tools\thing\mytool.exe";
        Assert.Equal(p, ExecutableResolver.Resolve(p));
    }

    [Fact]
    public void An_unknown_bare_name_falls_back_to_itself_never_null()
    {
        // A tool we don't know and isn't on PATH still returns the bare name so the OS can try — never null,
        // so the caller gets a real "couldn't run" from the process, not a crash.
        var resolved = ExecutableResolver.Resolve("totally-not-a-real-tool-zzz");
        Assert.Equal("totally-not-a-real-tool-zzz", resolved);
    }

    [Fact]
    public void Dotnet_resolves_since_the_sdk_is_installed_here()
    {
        // This project is built with the .NET SDK, so dotnet must be resolvable (PATH or Program Files).
        var resolved = ExecutableResolver.Resolve("dotnet");
        Assert.NotNull(resolved);
        Assert.Contains("dotnet", resolved!, StringComparison.OrdinalIgnoreCase);
    }
}
