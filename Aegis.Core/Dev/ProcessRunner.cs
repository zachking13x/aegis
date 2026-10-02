using System.Diagnostics;
using System.IO;

namespace Aegis.Core.Dev;

/// <summary>
/// Shared child-process runner for the dev/coding tools: launches a build/test/git command with output
/// captured, no window, and a hard timeout. On timeout it kills the CHILD TREE IT SPAWNED (dotnet/npm/cargo
/// often fork compilers) — process cleanup of Marvin's own child, never a destructive action on Zach's apps
/// or session (that lives only in the gated DestructiveActions). Callers wrap the output as untrusted data.
///
/// Toolchain executables are RESOLVED before launch (PATH + well-known install locations) so a build works
/// even when Marvin was started from a shell with a minimal PATH — a versatile coding agent must find dotnet/
/// git/npm/cargo/… on its own. Batch-based tools (.cmd/.bat like npm, yarn, gradlew) are run via cmd.exe /c,
/// which is how Windows actually launches them.
/// </summary>
public static class ProcessRunner
{
    public static (int Code, string Output) Run(string file, string args, string workdir, int timeoutMs = 120_000)
    {
        try
        {
            var resolved = ExecutableResolver.Resolve(file);
            if (resolved is null)
                return (-1, $"(couldn't find '{file}' — is it installed and on PATH?)");

            var isBatch = resolved.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase)
                       || resolved.EndsWith(".bat", StringComparison.OrdinalIgnoreCase);
            var psi = isBatch
                ? new ProcessStartInfo("cmd.exe", $"/c \"\"{resolved}\" {args}\"")
                : new ProcessStartInfo(resolved, args);
            psi.WorkingDirectory = workdir;
            psi.RedirectStandardOutput = true;
            psi.RedirectStandardError = true;
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;

            using var proc = Process.Start(psi);
            if (proc is null) return (-1, "(couldn't start the process)");
            var so = proc.StandardOutput.ReadToEndAsync();
            var se = proc.StandardError.ReadToEndAsync();
            if (!proc.WaitForExit(timeoutMs))
            {
                try { proc.Kill(entireProcessTree: true); } catch { /* already gone */ }
                return (-1, $"(timed out after {timeoutMs / 1000}s — killed)");
            }
            return (proc.ExitCode, (so.Result + se.Result).Trim());
        }
        catch (Exception ex) { return (-1, $"(failed to run {file}: {ex.Message})"); }
    }
}

/// <summary>
/// Finds a toolchain executable by name, whether or not it's on the current PATH: PATH search first (honoring
/// PATHEXT), then well-known per-tool install locations (dotnet, git, node/npm, cargo, go, python). Results
/// are cached. Returns null only when nothing plausible is found. An already-qualified path is returned as-is.
/// </summary>
public static class ExecutableResolver
{
    private static readonly Dictionary<string, string?> _cache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly object _lock = new();

    public static string? Resolve(string file)
    {
        if (file.Contains('\\') || file.Contains('/'))
            return File.Exists(file) ? file : file; // explicit path — trust the caller

        lock (_lock)
        {
            if (_cache.TryGetValue(file, out var cached)) return cached;
            var found = SearchPath(file) ?? KnownLocation(file);
            _cache[file] = found ?? file; // fall back to the bare name (let the OS try) rather than null-forever
            return _cache[file];
        }
    }

    private static string? SearchPath(string file)
    {
        var exts = new[] { "", ".exe", ".cmd", ".bat", ".com" };
        var path = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (var dir in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            foreach (var ext in exts)
            {
                string candidate;
                try { candidate = Path.Combine(dir, file + ext); } catch { continue; }
                if (File.Exists(candidate)) return candidate;
            }
        }
        return null;
    }

    private static string? KnownLocation(string file)
    {
        var pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var pfx86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var user = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        var candidates = file.ToLowerInvariant() switch
        {
            "dotnet" => new[] { Path.Combine(pf, "dotnet", "dotnet.exe"), Path.Combine(pfx86, "dotnet", "dotnet.exe"), Path.Combine(local, "Microsoft", "dotnet", "dotnet.exe") },
            "git" => new[] { Path.Combine(pf, "Git", "cmd", "git.exe"), Path.Combine(pf, "Git", "bin", "git.exe"), Path.Combine(pfx86, "Git", "cmd", "git.exe") },
            "node" => new[] { Path.Combine(pf, "nodejs", "node.exe") },
            "npm" => new[] { Path.Combine(pf, "nodejs", "npm.cmd") },
            "npx" => new[] { Path.Combine(pf, "nodejs", "npx.cmd") },
            "yarn" => new[] { Path.Combine(pf, "nodejs", "yarn.cmd"), Path.Combine(user, "AppData", "Roaming", "npm", "yarn.cmd") },
            "pnpm" => new[] { Path.Combine(pf, "nodejs", "pnpm.cmd"), Path.Combine(user, "AppData", "Roaming", "npm", "pnpm.cmd") },
            "cargo" => new[] { Path.Combine(user, ".cargo", "bin", "cargo.exe") },
            "go" => new[] { Path.Combine(pf, "Go", "bin", "go.exe"), Path.Combine(local, "Programs", "Go", "bin", "go.exe") },
            "python" => new[] { Path.Combine(local, "Programs", "Python", "python.exe"), Path.Combine(user, "AppData", "Local", "Programs", "Python", "python.exe") },
            _ => [],
        };
        return candidates.FirstOrDefault(File.Exists);
    }
}
