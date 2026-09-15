using System.Reflection;
using Aegis.Core.Confirm;
using Aegis.Core.Tools;

namespace Aegis.Tests;

/// <summary>
/// The durable defense against the desktop-confirmation hole recurring. These don't
/// test a behaviour once — they enforce that a destructive primitive CANNOT exist
/// without requiring the gate's approval token, and fail loudly if anyone adds one
/// that does, or reintroduces a raw destructive syscall outside the gated facade.
/// </summary>
public class DestructiveActionsGuardTests
{
    [Fact]
    public void ApprovalToken_cannot_be_minted_outside_the_gate()
    {
        // No public constructor ⇒ only ConfirmationGate (internal) can produce proof of
        // approval. Without this, a tool could forge a token and bypass confirmation.
        var publicCtors = typeof(ApprovalToken).GetConstructors(BindingFlags.Public | BindingFlags.Instance);
        Assert.Empty(publicCtors);
    }

    [Fact]
    public void Every_destructive_primitive_requires_an_approval_token()
    {
        // If someone adds a new method to DestructiveActions and forgets the token,
        // this fails — the primitive would be invokable without confirmation.
        var methods = typeof(DestructiveActions)
            .GetMethods(BindingFlags.Public | BindingFlags.Static)
            .Where(m => m.DeclaringType == typeof(DestructiveActions))
            .ToList();

        Assert.NotEmpty(methods);
        foreach (var m in methods)
            Assert.True(
                m.GetParameters().Any(p => p.ParameterType == typeof(ApprovalToken)),
                $"DestructiveActions.{m.Name} must take an ApprovalToken — it's a destructive primitive and " +
                "must be impossible to call without passing the confirmation gate.");
    }

    [Fact]
    public void Installing_an_update_requires_an_approval_token()
    {
        var apply = typeof(WingetUpdates).GetMethod(nameof(WingetUpdates.ApplyAsync));
        Assert.NotNull(apply);
        Assert.Contains(apply!.GetParameters(), p => p.ParameterType == typeof(ApprovalToken));
    }

    [Fact]
    public void Installing_a_new_app_requires_an_approval_token()
    {
        // TASK-T2: winget install is just as consequential as an update — same gate.
        var install = typeof(WingetUpdates).GetMethod(nameof(WingetUpdates.InstallAsync));
        Assert.NotNull(install);
        Assert.Contains(install!.GetParameters(), p => p.ParameterType == typeof(ApprovalToken));
    }

    [Fact]
    public void Every_file_mutation_requires_an_approval_token()
    {
        // SEC2/SEC3: a future file tool that deletes/writes must route through FileActions, and
        // FileActions can't act without a gate token — so it fails CLOSED, not open.
        var methods = typeof(FileActions)
            .GetMethods(BindingFlags.Public | BindingFlags.Static)
            .Where(m => m.DeclaringType == typeof(FileActions))
            .ToList();

        Assert.NotEmpty(methods);
        foreach (var m in methods)
            Assert.True(
                m.GetParameters().Any(p => p.ParameterType == typeof(ApprovalToken)),
                $"FileActions.{m.Name} must take an ApprovalToken — a file mutation must be impossible without the gate.");
    }

    [Fact]
    public void File_actions_refuse_a_null_token_before_touching_disk()
    {
        Assert.Throws<ArgumentNullException>(() => FileActions.Write(null!, "x.txt", "y"));
        Assert.Throws<ArgumentNullException>(() => FileActions.RecycleDelete(null!, "x.txt"));
        Assert.Throws<ArgumentNullException>(() => FileActions.Move(null!, "a", "b"));
    }

    [Fact]
    public void Power_action_refuses_a_null_token_before_any_side_effect()
    {
        // The type system forbids a missing token; this proves the runtime guard fires
        // FIRST (before Process.Start), so even a null!-forced call can't shut down.
        Assert.Throws<ArgumentNullException>(() => DestructiveActions.Power(null!, "shutdown"));
        Assert.Throws<ArgumentNullException>(() => DestructiveActions.ForceKill(null!, [1234]));
    }

    [Fact]
    public void No_raw_destructive_syscall_lives_outside_the_gated_facade()
    {
        // Catches a tool reintroducing a direct shutdown/kill that skips DestructiveActions
        // (and therefore the gate) entirely.
        var coreSrc = LocateCoreSource();
        string[] forbidden = ["/s /t", "/r /t", "SetSuspendState", "entireProcessTree: true"];

        // Documented, reviewed exceptions: NOT user-facing destructive actions.
        // WingetUpdates kills the winget CHILD PROCESS IT SPAWNED to enforce a timeout —
        // process-management cleanup, not an action on the user's apps/session.
        var allowed = new HashSet<(string File, string Pattern)>
        {
            ("WingetUpdates.cs", "entireProcessTree: true"),
            // The shared dev/coding process runner kills the dotnet/npm/cargo/… CHILD IT SPAWNED on a
            // build/test timeout — process cleanup of its own child, not a destructive action on Zach's
            // apps/session. DevTool and CodeTool both go through it.
            ("ProcessRunner.cs", "entireProcessTree: true"),
        };

        var offenders = new List<string>();
        foreach (var file in Directory.EnumerateFiles(coreSrc, "*.cs", SearchOption.AllDirectories))
        {
            var fileName = Path.GetFileName(file);
            if (fileName == "DestructiveActions.cs") continue; // the one sanctioned home
            var text = File.ReadAllText(file);
            foreach (var f in forbidden)
                if (text.Contains(f) && !allowed.Contains((fileName, f)))
                    offenders.Add($"{fileName} contains raw '{f}'");
        }

        Assert.True(offenders.Count == 0,
            "Destructive syscalls must only live in DestructiveActions (which requires a gate token):\n  "
            + string.Join("\n  ", offenders));
    }

    private static string LocateCoreSource()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var core = Path.Combine(dir.FullName, "Aegis.Core");
            if (File.Exists(Path.Combine(core, "Aegis.Core.csproj"))) return core;
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("Could not locate Aegis.Core source for the destructive-syscall scan.");
    }
}
