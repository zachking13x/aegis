using Aegis.Core.Memory;

namespace Aegis.Core.Routing;

/// <summary>
/// TASK-MODE1/2: context modes (school / work / gaming, extensible). A mode is just a named routine
/// of router command steps — so "work mode" already fires instantly via the router's routine path,
/// it's inspectable (show), editable by voice (add a step), and a new mode is one save. Gaming carries
/// an "exit" routine so "done gaming" restores DND/overlay. Steps run through the same router table,
/// inheriting its non-destructive guarantee.
/// </summary>
public sealed class ModeManager
{
    private readonly MemoryStore _memory;
    private readonly Func<string, (bool ok, string response)> _run;

    public ModeManager(MemoryStore memory, Func<string, (bool ok, string response)> run)
    {
        _memory = memory;
        _run = run;
        SeedDefaults();
    }

    private void SeedDefaults()
    {
        // School: open SNHU's portal (OPEN only — Marvin never enters credentials) + go quiet.
        Seed("school mode", new[] { "do not disturb on", "open https://my.snhu.edu" });
        // Work: Partner Center dashboard + the GitHub repo + quiet. ("show me my analytics" → the
        // free Partner Center analytics page; the brain opens partner.microsoft.com/dashboard.)
        Seed("work mode", new[]
        {
            "do not disturb on",
            "open https://partner.microsoft.com/dashboard",
            "open https://github.com",
        });

        // GAME mode is NOT a static routine — it's a brain-orchestrated procedure (launch Clean Aim
        // Tracker + Apple Music, offer to close browser tabs + Claude with approval, then ask what to
        // play and launch it). Remove the old auto-seeded gaming routine so the router doesn't fire it
        // ("done", nothing opens). Only delete if it's still the old default — never clobber an edit.
        if (_memory.GetRoutine("gaming mode") is { } g && g.SequenceEqual(new[] { "do not disturb on", "overlay off" }))
            _memory.Forget("gaming mode");
        if (_memory.GetRoutine("gaming mode exit") is { } x && x.SequenceEqual(new[] { "do not disturb off", "overlay on" }))
            _memory.Forget("gaming mode exit");
    }

    private void Seed(string name, string[] steps)
    {
        if (_memory.GetRoutine(name) is null) _memory.SaveRoutine(name, steps);
    }

    public string Enter(string name)
    {
        var canon = Canon(name);
        var steps = Steps(canon, exit: false);
        if (steps is null) return $"There's no \"{canon}\" mode yet — want me to make one?";
        var failures = RunAll(steps);
        _memory.LogAction("mode.enter", canon, failures.Count == 0);
        return failures.Count == 0
            ? $"{Title(canon)} mode on — {steps.Count} steps done."
            : $"{Title(canon)} mode on — couldn't: {string.Join(", ", failures)}.";
    }

    public string Exit(string name)
    {
        var canon = Canon(name);
        var steps = Steps(canon, exit: true);
        if (steps is null) return $"\"{Title(canon)}\" mode has no exit set — nothing to undo.";
        var failures = RunAll(steps);
        _memory.LogAction("mode.exit", canon, failures.Count == 0);
        return failures.Count == 0
            ? $"Out of {Title(canon)} mode — restored."
            : $"Out of {Title(canon)} mode — couldn't: {string.Join(", ", failures)}.";
    }

    public string List()
    {
        var modes = _memory.ListRoutines()
            .Where(r => r.EndsWith(" mode", StringComparison.Ordinal))
            .Select(r => Title(Canon(r)))
            .Distinct()
            .ToList();
        return modes.Count == 0 ? "No modes defined yet." : "Modes: " + string.Join(", ", modes) + ".";
    }

    public string Show(string name)
    {
        var canon = Canon(name);
        var steps = Steps(canon, exit: false);
        if (steps is null) return $"There's no \"{canon}\" mode.";
        var body = $"{Title(canon)} mode does: {string.Join("; ", steps)}.";
        if (Steps(canon, exit: true) is { } exit) body += $" On exit: {string.Join("; ", exit)}.";
        return body;
    }

    public string Define(string name, IReadOnlyList<string> steps, bool isExit = false)
    {
        var canon = Canon(name);
        _memory.SaveRoutine(RoutineName(canon, isExit), steps);
        return $"{Title(canon)} mode {(isExit ? "exit " : "")}set: {string.Join("; ", steps)}.";
    }

    public string AddStep(string name, string step, bool isExit = false)
    {
        var canon = Canon(name);
        var steps = (Steps(canon, isExit) ?? new List<string>()).ToList();
        steps.Add(step.Trim());
        _memory.SaveRoutine(RoutineName(canon, isExit), steps);
        return $"Added to {Title(canon)} mode{(isExit ? " exit" : "")}: {step.Trim()}.";
    }

    private List<string> RunAll(IReadOnlyList<string> steps)
    {
        var failures = new List<string>();
        foreach (var step in steps)
            if (!_run(step).ok) failures.Add(step);
        return failures;
    }

    private IReadOnlyList<string>? Steps(string canon, bool exit) =>
        _memory.GetRoutine(RoutineName(canon, exit)) ?? (exit ? null : _memory.GetRoutine(canon));

    private static string RoutineName(string canon, bool exit) => exit ? $"{canon} mode exit" : $"{canon} mode";

    private static string Canon(string name)
    {
        var n = name.Trim().ToLowerInvariant();
        foreach (var s in new[] { "exit ", "leave ", "end " })
            if (n.StartsWith(s, StringComparison.Ordinal)) n = n[s.Length..];
        if (n.EndsWith(" mode exit", StringComparison.Ordinal)) n = n[..^10];
        else if (n.EndsWith(" mode", StringComparison.Ordinal)) n = n[..^5];
        return n.Trim();
    }

    private static string Title(string canon) =>
        canon.Length == 0 ? canon : char.ToUpperInvariant(canon[0]) + canon[1..];
}
