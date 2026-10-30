using System.IO;
using System.Text.Json;

namespace Aegis.Core.Dev;

/// <summary>
/// How to build and test a project, worked out from what's actually on disk — this is what makes the coding
/// agent versatile across languages instead of hard-wired to .NET. Detect(dir) inspects a repo's marker
/// files (*.sln/*.csproj, package.json, Cargo.toml, go.mod, pyproject.toml, pom.xml, build.gradle, Makefile,
/// CMakeLists.txt, …) and returns the language + the concrete build/test commands to run. Returns null when
/// nothing is recognized, so the caller reports what it saw rather than guessing a command.
/// </summary>
public sealed record Toolchain(
    string Language,     // human name, e.g. "C#/.NET", "Node.js", "Rust", "Go", "Python"
    string Marker,       // the file that identified it (what the agent should trust it saw)
    string? BuildFile,   // executable for build, or null if the language has no separate build step
    string BuildArgs,
    string? TestFile,    // executable for test, or null if no standard test runner was detected
    string TestArgs)
{
    public bool CanBuild => BuildFile is not null;
    public bool CanTest => TestFile is not null;
}

public static class ProjectToolchain
{
    /// <summary>Marvin building ITS OWN repo: a full solution build fails on the live app's locked DLLs ("file in
    /// use"), so target just the test project — it compiles the core logic + runs the suite without touching the
    /// running exe. The new code goes live on Marvin's next restart. Any other repo is returned unchanged.</summary>
    public static Toolchain AvoidSelfLock(Toolchain tc, string repoDir, string runningFrom)
    {
        if (tc.Language != "C#/.NET") return tc;
        var root = Path.GetFullPath(repoDir).TrimEnd('\\') + "\\";
        if (!Path.GetFullPath(runningFrom).StartsWith(root, StringComparison.OrdinalIgnoreCase)) return tc;
        var tests = Directory.EnumerateFiles(repoDir, "*.Tests.csproj",
            new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 1 }).FirstOrDefault();
        if (tests is null) return tc;
        var rel = Path.GetRelativePath(repoDir, tests);
        return tc with { Marker = rel, BuildArgs = $"build \"{rel}\" -clp:ErrorsOnly", TestArgs = $"test \"{rel}\" --nologo" };
    }

    /// <summary>Identify the build/test toolchain for a repo directory, or null if unrecognized.</summary>
    public static Toolchain? Detect(string dir)
    {
        if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) return null;

        // .NET — a solution or any project file (top level or one folder deep for src/ layouts).
        var dotnetMarker = FirstMatch(dir, "*.slnx") ?? FirstMatch(dir, "*.sln")
            ?? FirstMatch(dir, "*.csproj") ?? FirstMatch(dir, "*.fsproj") ?? FirstMatch(dir, "*.vbproj")
            ?? FirstMatchShallow(dir, "*.csproj") ?? FirstMatchShallow(dir, "*.fsproj");
        if (dotnetMarker is not null)
            return new Toolchain("C#/.NET", Path.GetFileName(dotnetMarker),
                "dotnet", "build -clp:ErrorsOnly", "dotnet", "test --nologo");

        // Node.js — package.json drives it; the package manager comes from the lockfile, the
        // build/test commands from whether those scripts exist.
        var pkgJson = Path.Combine(dir, "package.json");
        if (File.Exists(pkgJson))
            return NodeToolchain(dir, pkgJson);

        // Rust
        if (File.Exists(Path.Combine(dir, "Cargo.toml")))
            return new Toolchain("Rust", "Cargo.toml", "cargo", "build", "cargo", "test");

        // Go
        if (File.Exists(Path.Combine(dir, "go.mod")))
            return new Toolchain("Go", "go.mod", "go", "build ./...", "go", "test ./...");

        // Python — no universal build step; pytest is the de-facto test runner (run via the module so
        // it works whether or not the `pytest` shim is on PATH).
        var pyMarker = FirstExisting(dir, "pyproject.toml", "setup.py", "setup.cfg", "requirements.txt", "pytest.ini", "tox.ini");
        if (pyMarker is not null)
            return new Toolchain("Python", Path.GetFileName(pyMarker), null, "", "python", "-m pytest -q");

        // Java / Kotlin — Maven then Gradle (prefer the wrapper when present).
        if (File.Exists(Path.Combine(dir, "pom.xml")))
            return new Toolchain("Java (Maven)", "pom.xml", "mvn", "-q -B compile", "mvn", "-q -B test");
        var gradle = FirstExisting(dir, "build.gradle", "build.gradle.kts");
        if (gradle is not null)
        {
            var wrapper = File.Exists(Path.Combine(dir, "gradlew.bat")) ? "gradlew.bat"
                        : File.Exists(Path.Combine(dir, "gradlew")) ? "gradlew" : "gradle";
            return new Toolchain("Java/Kotlin (Gradle)", Path.GetFileName(gradle), wrapper, "build -q", wrapper, "test -q");
        }

        // C/C++ build orchestrators.
        if (File.Exists(Path.Combine(dir, "CMakeLists.txt")))
            return new Toolchain("C/C++ (CMake)", "CMakeLists.txt", "cmake", "--build build", "ctest", "--test-dir build");
        var make = FirstExisting(dir, "Makefile", "makefile", "GNUmakefile");
        if (make is not null)
            return new Toolchain("Make", Path.GetFileName(make), "make", "", "make", "test");

        return null;
    }

    private static Toolchain NodeToolchain(string dir, string pkgJson)
    {
        var (mgr, runPrefix) =
            File.Exists(Path.Combine(dir, "pnpm-lock.yaml")) ? ("pnpm", "run") :
            File.Exists(Path.Combine(dir, "yarn.lock")) ? ("yarn", "") :          // `yarn build` / `yarn test`
            ("npm", "run");                                                        // `npm run build` / `npm test`

        bool hasBuild = false, hasTest = false;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(pkgJson));
            if (doc.RootElement.TryGetProperty("scripts", out var scripts) && scripts.ValueKind == JsonValueKind.Object)
            {
                hasBuild = scripts.TryGetProperty("build", out _);
                hasTest = scripts.TryGetProperty("test", out _);
            }
        }
        catch { /* malformed package.json — treat as no scripts, still recognized as Node */ }

        // `npm test` / `yarn test` are first-class; a custom "build" script goes through `run` (npm/pnpm).
        var buildArgs = mgr == "yarn" ? "build" : $"{runPrefix} build";
        var testArgs = mgr == "yarn" ? "test" : "test";
        return new Toolchain("Node.js", "package.json",
            hasBuild ? mgr : null, buildArgs,
            hasTest ? mgr : null, testArgs);
    }

    private static string? FirstExisting(string dir, params string[] names)
    {
        foreach (var n in names)
        {
            var p = Path.Combine(dir, n);
            if (File.Exists(p)) return p;
        }
        return null;
    }

    private static string? FirstMatch(string dir, string pattern)
    {
        try { return Directory.EnumerateFiles(dir, pattern, SearchOption.TopDirectoryOnly).FirstOrDefault(); }
        catch { return null; }
    }

    // Up to two levels deep (covers src/Foo.csproj and the common src/Foo/Foo.csproj layout) — bounded,
    // skipping build/vendor dirs, so a huge tree can't stall detection.
    private static string? FirstMatchShallow(string dir, string pattern)
    {
        try
        {
            foreach (var sub in Directory.EnumerateDirectories(dir))
            {
                if (IsIgnored(Path.GetFileName(sub))) continue;
                var hit = Directory.EnumerateFiles(sub, pattern, SearchOption.TopDirectoryOnly).FirstOrDefault();
                if (hit is not null) return hit;
                foreach (var sub2 in Directory.EnumerateDirectories(sub))
                {
                    if (IsIgnored(Path.GetFileName(sub2))) continue;
                    var hit2 = Directory.EnumerateFiles(sub2, pattern, SearchOption.TopDirectoryOnly).FirstOrDefault();
                    if (hit2 is not null) return hit2;
                }
            }
        }
        catch { /* unreadable dir */ }
        return null;
    }

    internal static bool IsIgnored(string name) => name is
        "bin" or "obj" or "node_modules" or ".git" or ".vs" or "target" or "dist" or "build" or ".idea" or "__pycache__";
}
