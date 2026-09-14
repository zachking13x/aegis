using System.Text.RegularExpressions;
using Aegis.Core.Memory;
using Aegis.Core.Schedule;
using Aegis.Core.Tools;

namespace Aegis.Core.Routing;

/// <summary>
/// TASK-03 (D3): deterministic commands never hit the API. Normalized regex table,
/// ~50ms execution, zero tokens. V2 adds alias resolution (TASK-17) and routine
/// execution by name (TASK-16) on this same zero-token fast path.
///
/// INVARIANT (safety): this fast path BYPASSES the confirmation gate by design. Every
/// route here MUST be non-destructive — additive (launch) or reversible (volume, media,
/// window, dnd) or read-only (stats). NEVER add a send/modify/archive/delete/power/kill
/// route here. Destructive actions live only in ConfirmationGate-backed brain tools, so
/// they can't be served ungated. Routine steps run through this same table, so they
/// inherit the same guarantee.
/// </summary>
public sealed class LocalIntentRouter
{
    // A handler returning null means "not mine after all" — fall through to the brain.
    private sealed record Route(Regex Pattern, Func<Match, string?> Handler);

    private readonly List<Route> _routes = [];
    private readonly Random _rng = new();
    private readonly MemoryStore? _memory;

    public LocalIntentRouter(
        AppResolver resolver, SetVolumeTool volume, MediaControlTool media, SystemStatsTool stats,
        MemoryStore? memory = null, WindowTool? window = null, Action<bool>? setDnd = null,
        OpenUrlTool? openUrl = null, Action<bool>? setCockpit = null, Action<bool>? setOverlay = null,
        Func<string, string>? exitMode = null, Func<string>? handoffToPhone = null,
        Func<string, string?>? setTheme = null, Action? showSchedule = null)
    {
        _memory = memory;

        // "show me my schedule" — deterministic, zero-token: pop the cockpit's Schedule tab.
        if (showSchedule is not null)
            Add(@"^(show|open|pull up|bring up|see|view)( me)?( my| the)? (schedule|calendar|week|agenda)$",
                _ => { showSchedule(); return "Here's your schedule."; });

        // TASK-THEME0: "switch to <theme> theme" changes the look by voice (returns null → brain if it
        // isn't actually a known theme, so it doesn't swallow unrelated "theme" talk).
        if (setTheme is not null)
        {
            Add(@"^(switch to|use|set|change to|go to|activate)?\s*(the )?(?<t>.+?) (theme|skin)$",
                m => setTheme(m.Groups["t"].Value));
        }

        // TASK-HAND1: "continue on my phone" pushes the last reply to the phone (which speaks it);
        // the conversation continues there. Graceful if the phone isn't connected.
        if (handoffToPhone is not null)
        {
            Add(@"^(continue|carry on|keep going|pick (this|it) up|resume)( the (conversation|convo|chat))? (on|to)( my)? phone$",
                _ => handoffToPhone());
            Add(@"^(move|send|push|hand|throw|put)( this| it| that| the (conversation|convo|chat))?( over| off)? (to|onto|on)( my)? phone$",
                _ => handoffToPhone());
        }

        // TASK-ANNA1: "Anna's home" fires the warm arrival DETERMINISTICALLY (zero tokens, always speaks the
        // full greeting) — the trigger was chosen for reliability, so it must not depend on the model relaying
        // a tool result. The brain's anna_home tool stays as a fallback for unusual phrasings.
        if (memory is not null)
        {
            Add(@"^anna('?s| is)? (just )?((got|came|walked) (in|home)|home|back|in)$",
                _ => Aegis.Core.Household.Anna.ArrivalScript(memory));
        }

        // Deterministic schedule QUESTIONS — answered straight from SQLite, zero tokens, no model call.
        // READ-ONLY, so they honor the router invariant (schedule EDITS stay in the gated/undoable tool).
        // A shared `(?<day>…)` fragment (leading space, trimmed in the handler) makes "today/tomorrow/<weekday>"
        // optional; when absent the answer defaults to today.
        if (memory is not null)
        {
            const string Day = @"(?<day> today| tomorrow| monday| tuesday| wednesday| thursday| friday| saturday| sunday)?";
            string DayVal(Match m) => m.Groups["day"].Value.Trim();

            // "what's next" / "what's coming up next"
            Add(@"^what('s| is) (coming up |up )?next( up| on my schedule)?$|^what('s| is) coming up( next)?$",
                _ => ScheduleHelper.AnswerNext(memory));

            // "what does my week look like" / "how's my week" / "what's on this week" / "my week"
            Add(@"^(what('s| is) (on )?(this |the )?week('s schedule)?|what does my week look like|how('s| is) my week( look(ing)?)?|what('s| is) (on )?my week|my week( ahead)?)$",
                _ => ScheduleHelper.AnswerWeek(memory));

            // "what (time) do I work today/tomorrow/<weekday>" → work/shift events for that day
            Add(@"^what( time)? do i work( (on|this))?" + Day + "$",
                m => ScheduleHelper.AnswerDay(memory, DayVal(m), workOnly: true));

            // "what's on my schedule (today/…)", "what's my schedule (tomorrow)"
            Add(@"^(what('s| is)|whats)( on| going on| happening)?( my| the)? (schedule|agenda|calendar)" + Day + "$",
                m => ScheduleHelper.AnswerDay(memory, DayVal(m), workOnly: false));

            // "what do I have (today/on my schedule/<weekday>)", "what have I got tomorrow"
            Add(@"^(what do i have|what have i got)( (on|planned|scheduled|going on))?( my| the)?( schedule| agenda| calendar)?" + Day + "$",
                m => ScheduleHelper.AnswerDay(memory, DayVal(m), workOnly: false));

            // "what's on today/tomorrow/<weekday>" (explicit day required so it can't grab generic chit-chat)
            Add(@"^(what('s| is)|whats)( on| going on| happening)(?<day> today| tomorrow| monday| tuesday| wednesday| thursday| friday| saturday| sunday)$",
                m => ScheduleHelper.AnswerDay(memory, DayVal(m), workOnly: false));
        }

        // TASK-MODE1: "done gaming" / "exit gaming mode" runs the mode's exit actions (restore DND/overlay).
        if (exitMode is not null)
        {
            Add(@"^(done|finished|stop|out of)( with)? (?<m>gaming|working|school|studying)$", m =>
            {
                var word = m.Groups["m"].Value;
                var mode = word switch { "working" => "work", "studying" => "school", _ => word == "gaming" ? "gaming" : word };
                return exitMode(mode);
            });
            Add(@"^(exit|leave|end)( the)? (?<m>.+?) mode$", m => exitMode(m.Groups["m"].Value));
        }

        // TASK-MODE1: overlay on/off as a routable step (so a mode routine can carry "overlay off").
        if (setOverlay is not null)
        {
            Add(@"^(overlay|game overlay|hud)( mode)? on$|^(show|enable|turn on)( the)? (overlay|game overlay|hud)$", _ =>
            {
                setOverlay(true);
                return Ack("Overlay on.", "HUD up.");
            });
            Add(@"^(overlay|game overlay|hud)( mode)? off$|^(hide|disable|turn off)( the)? (overlay|game overlay|hud)$", _ =>
            {
                setOverlay(false);
                return Ack("Overlay off.", "HUD hidden.");
            });
        }

        // TASK-40: summon/dismiss the cockpit by voice, instantly.
        if (setCockpit is not null)
        {
            Add(@"^(open|show|bring up)( the)? (cockpit|dashboard|hud panel)$", _ =>
            {
                setCockpit(true);
                return Ack("Cockpit up.", "Dashboard's up.", "Here's the cockpit.");
            });
            Add(@"^(close|hide|dismiss)( the)? (cockpit|dashboard|hud panel)$", _ =>
            {
                setCockpit(false);
                return Ack("Cockpit down.", "Dashboard closed.", "Back to the overlay.");
            });
        }

        Add(@"^(launch|open|start|run|go to)\s+(?<app>.+)$", m =>
        {
            var app = m.Groups["app"].Value;
            // Multi-intent ("open X and ...") or long phrases go to the brain.
            if (app.Contains(" and ") || app.Split(' ').Length > 4) return null;

            // "launch/open/go to <X> mode" is a CONTEXT MODE, not an app — never try to launch an
            // app called "game mode". Hand it to the brain (game mode is an interactive procedure;
            // work/school enter via manage_modes). Plain "work mode"/"school mode" still fire as
            // routines above; this only catches the launch-verb phrasings.
            if (app.Trim().EndsWith("mode", StringComparison.OrdinalIgnoreCase)) return null;

            // TASK-17: resolve a taught alias ("the tracker" -> "Clean Aim Tracker") first.
            var target = memory?.ResolveAlias(app) ?? app;

            // TASK-37: a taught web alias or a bare domain opens locally, zero tokens.
            // (Distinguish from Windows paths, which contain '\' or a drive ':'.)
            if (openUrl is not null && IsWebTarget(target))
            {
                openUrl.Open(target);
                memory?.LogAction("open_url", target, true);
                return Ack($"Opening {app}.", $"{app}, coming up.", $"Pulling up {app}.");
            }

            var (launched, message, candidates) = resolver.Launch(target);
            memory?.LogAction("launch_app", target, launched);
            // Use the resolver's HONEST message — it only claims "X is up" when a window actually
            // appeared, else says it couldn't confirm. Never fake success with a generic ack.
            if (launched) return message;
            // Resolver knows similar apps: answer locally with "did you mean" (a question that
            // opens the follow-up mic). No candidates -> not a launch request, let the brain banter.
            return candidates.Count > 0 ? message : null;
        });

        Add(@"^(set )?volume( to)? (?<n>\d{1,3})( percent| %)?$", m =>
        {
            volume.Apply(level: int.Parse(m.Groups["n"].Value));
            return Ack($"Volume at {m.Groups["n"].Value}.",
                       $"{m.Groups["n"].Value} percent it is.",
                       "Adjusted.");
        });

        Add(@"^(turn (the )?)?volume up$|^louder$", _ =>
        {
            volume.Apply(change: 10);
            return Ack("Louder.", "Volume up.", $"Now at {volume.GetLevel()}.");
        });

        Add(@"^(turn (the )?)?volume down$|^quieter$", _ =>
        {
            volume.Apply(change: -10);
            return Ack("Quieter.", "Volume down.", $"Now at {volume.GetLevel()}.");
        });

        Add(@"^mute( (the )?(audio|sound|volume))?$", _ =>
        {
            volume.Apply(mute: true);
            return Ack("Muted.", "Silence achieved.", "Mic drop. Well — speaker drop.");
        });

        Add(@"^unmute( (the )?(audio|sound|volume))?$", _ =>
        {
            volume.Apply(mute: false);
            return Ack("Unmuted.", "Sound's back.", "And we're back.");
        });

        Add(@"^(play|pause|resume)( (the )?(music|song|track|media))?$", _ =>
        {
            media.Send("play_pause");
            return Ack("Done.", "Toggled.", "As you wish.");
        });

        Add(@"^(next|skip)( (the )?(track|song))?$|^skip( it)?$", _ =>
        {
            media.Send("next");
            return Ack("Skipped.", "Next one.", "Wasn't feeling it either.");
        });

        Add(@"^(previous|prev|last)( (track|song))?$|^go back( a (track|song))?$", _ =>
        {
            media.Send("previous");
            return Ack("Going back.", "Rewinding.", "One more time, then.");
        });

        Add(@"^(stop( the)? (music|media|playback))$", _ =>
        {
            media.Send("stop");
            return Ack("Stopped.", "Quiet restored.");
        });

        // TASK-16 dev-session steps: window snapping + DND, both local & instant.
        if (window is not null)
        {
            Add(@"^(snap |move |put )?(the )?windows?( to( the)?)? (?<dir>left|right)$|^(?<dir2>left|right) half$", m =>
            {
                var dir = m.Groups["dir"].Success ? m.Groups["dir"].Value : m.Groups["dir2"].Value;
                window.Snap(dir);
                return Ack($"Window {dir}.", $"Snapped {dir}.");
            });
            Add(@"^maximize( (the )?window)?$", _ => { window.Snap("maximize"); return "Maximized."; });
            Add(@"^minimize( (the )?window)?$", _ => { window.Snap("minimize"); return "Minimized."; });
        }

        if (setDnd is not null)
        {
            Add(@"^(dnd|do not disturb|do-not-disturb)( mode)? on$|^(enable|turn on) (dnd|do not disturb)$", _ =>
            {
                setDnd(true);
                return Ack("Do not disturb on.", "DND on — going quiet.");
            });
            Add(@"^(dnd|do not disturb|do-not-disturb)( mode)? off$|^(disable|turn off) (dnd|do not disturb)$", _ =>
            {
                setDnd(false);
                return Ack("Do not disturb off.", "DND off — listening again.");
            });
        }

        // Stats: the payload IS the response, no flavor needed.
        Add(@"^((system |pc )?(stats|status|temps|temperatures)|how('s| is) (the|my) (pc|system|machine)( doing)?|(cpu|gpu) temp(erature)?s?)$",
            _ => stats.GetStats());
    }

    public bool TryMatch(string utterance, out string response) =>
        TryMatchInternal(utterance, allowRoutines: true, out response);

    private bool TryMatchInternal(string utterance, bool allowRoutines, out string response)
    {
        var normalized = Normalize(utterance);

        // TASK-16: a stored routine fires by name, instantly, zero tokens. Checked
        // before regex routes; not re-entrant (a routine's steps can't be routines).
        if (allowRoutines && _memory is not null && TryRunRoutine(normalized, out response))
            return true;

        foreach (var route in _routes)
        {
            var match = route.Pattern.Match(normalized);
            if (!match.Success) continue;
            var handled = route.Handler(match);
            if (handled is null) continue; // handler declined — try later routes, then the brain
            response = handled;
            return true;
        }
        response = "";
        return false;
    }

    private bool TryRunRoutine(string normalized, out string response)
    {
        // Accept "dev session", "set up my dev session", "run dev session", etc.
        foreach (var name in RoutineNameCandidates(normalized))
        {
            var steps = _memory!.GetRoutine(name);
            if (steps is null) continue;

            var failures = new List<string>();
            foreach (var step in steps)
            {
                // continue-on-fail: a dud launch shouldn't strand the rest (TASK-16).
                if (!TryMatchInternal(step, allowRoutines: false, out _))
                    failures.Add(step);
            }

            _memory.LogAction("routine.run", name, failures.Count == 0); // TASK-17b episodic fact

            var title = char.ToUpperInvariant(name[0]) + name[1..];
            response = failures.Count == 0
                ? $"{title} up — {steps.Count} steps done."
                : $"{title} up — couldn't: {string.Join(", ", failures)}.";
            return true;
        }
        response = "";
        return false;
    }

    private static IEnumerable<string> RoutineNameCandidates(string normalized)
    {
        yield return normalized;
        foreach (var prefix in new[] { "set up my", "set up", "run my", "run", "start my", "start", "do my", "do", "activate", "begin" })
        {
            if (normalized.StartsWith(prefix + " ", StringComparison.Ordinal))
                yield return normalized[(prefix.Length + 1)..].Trim();
        }
    }

    private void Add(string pattern, Func<Match, string?> handler) =>
        _routes.Add(new Route(
            new Regex(pattern, RegexOptions.IgnoreCase | RegexOptions.Compiled), handler));

    private static string Normalize(string s)
    {
        var normalized = s.Trim().ToLowerInvariant().TrimEnd('.', '!', '?');
        // Strip polite/wake prefixes so "hey aegis, mute" still routes locally.
        foreach (var prefix in new[] { "hey aegis,", "hey aegis", "aegis,", "aegis", "please", "can you", "could you" })
        {
            if (normalized.StartsWith(prefix + " ", StringComparison.Ordinal))
                normalized = normalized[(prefix.Length + 1)..].Trim();
        }
        return normalized;
    }

    private string Ack(params string[] variants) => variants[_rng.Next(variants.Length)];

    // A web target = explicit http(s), or a dotted token with no space, no '\' (path),
    // and no ':' (drive letter). Keeps "github.com" in, "C:\app.exe" and "vs code" out.
    private static bool IsWebTarget(string s) =>
        s.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
        || s.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
        || (s.Contains('.') && !s.Contains(' ') && !s.Contains('\\') && !s.Contains(':'));
}
