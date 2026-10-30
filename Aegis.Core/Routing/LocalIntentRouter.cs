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
    // The projector wall's commands ("next", "open 3", "wall to focus") — checked before every regex route so a
    // recipe's "next" beats the media "next track". Returns null when it isn't the wall's moment.
    private readonly Func<string, string, string?>? _wall;

    public LocalIntentRouter(
        AppResolver resolver, SetVolumeTool volume, MediaControlTool media, SystemStatsTool stats,
        MemoryStore? memory = null, WindowTool? window = null, Action<bool>? setDnd = null,
        OpenUrlTool? openUrl = null, Action<bool>? setCockpit = null, Action<bool>? setOverlay = null,
        Func<bool, bool>? setWall = null,
        Func<string, string>? exitMode = null, Func<string>? handoffToPhone = null,
        Func<string, string?>? setTheme = null, Action? showSchedule = null, Action? showKnowledge = null,
        Aegis.Core.Reminders.ReminderStore? reminders = null, Aegis.Core.Tools.BedtimeSleep? bedtime = null,
        Action? showStage = null, Action<bool>? handMode = null,
        Action? summonPanel = null, Action? clearPanels = null, Action<string>? contentPanel = null,
        Action<string>? windowAction = null, Action<bool>? showHologram = null, Action? clearHologram = null,
        Func<string>? enterStreamMode = null, Func<string, string, string?>? wall = null)
    {
        _memory = memory;
        _wall = wall;

        // "stream mode" / "let's stream" — deterministic setup (audio devices + Stream Command + Fortnite), so it
        // fires instantly and never gets mistaken for launching an app called "stream". Additive/reversible only.
        if (enterStreamMode is not null)
            Add(@"^((go|switch|get) (in)?to |enter |start |launch |activate |turn on )?(the )?stream(ing)? mode( on)?$|^let[’']?s (stream|go live|start streaming|start (the |a )?stream)$|^time to (stream|go live)$",
                _ => enterStreamMode());

        // Voice-cancel the bedtime auto-sleep countdown. Only fires WHILE a sleep is pending — otherwise it
        // returns null so "cancel"/"stop" fall through to their normal meaning.
        if (bedtime is not null)
        {
            Add(@"^(cancel|stop|nvm|never ?mind|stay awake|stay up|don'?t (go to )?sleep|cancel (the )?sleep|abort|i'?m up|hold on|changed my mind)$",
                _ => bedtime.Cancel() ? "Okay — staying up; cancelled the sleep." : null);
        }

        // Scheduling a phone push RELIABLY (zero-token): "push/notify my phone [that says X] at/in <time>".
        // The model kept flubbing this — claiming it scheduled a push that never persisted — so we handle it
        // deterministically. Additive/reversible (a cancellable reminder that pushes when due), so it honors
        // the router's non-destructive invariant. Falls through to the brain when it isn't clearly this.
        if (reminders is not null)
        {
            Add(@"^(?=.*\bphone\b)(?=.*\b(in \d|at \d|tomorrow|tonight)\b).*$", m =>
            {
                if (!Aegis.Core.Notify.PhonePushSchedule.TryParse(m.Value, DateTime.Now, out var msg, out var dueLocal))
                    return null; // not a phone-push schedule — let the brain handle it
                if (!Aegis.Core.Notify.PhonePush.Configured)
                    return "Phone notifications aren't set up yet — open the tray menu → \"Phone notifications\" and add your Pushover keys first.";
                reminders.Add(msg, dueLocal.ToUniversalTime());
                return $"Scheduled — I'll push \"{msg}\" to your phone {Aegis.Core.Reminders.SetReminderTool.FormatWhen(dueLocal)} (as long as the PC's on and online).";
            });
        }

        // "show me my schedule" — deterministic, zero-token: pop the cockpit's Schedule tab.
        if (showSchedule is not null)
            Add(@"^(show|open|pull up|bring up|see|view)( me)?( my| the)? (schedule|calendar|week|agenda)$",
                _ => { showSchedule(); return "Here's your schedule."; });

        // "open barehands / the stage / glass board" — deterministic, so it opens the Stage window instead of
        // being mistaken for an app or the barehands.com website.
        if (showStage is not null)
            Add(@"^(show|open|pull up|bring up|start|launch|fire up)( me)?( the)? (barehands|bare hands|stage|glass board|glass stage|glass wall)$",
                _ => { showStage(); return "Barehands on — make a fist over a window to grab it, move your hand to slide it, open to drop. Say \"hand mode off\" to stop."; });

        // "activate hand mode" → cursor control auto-on via the barehands engine (a corner hand-pad drives the
        // real cursor); "hand mode off" turns it back off. Deterministic so it never mis-routes.
        if (handMode is not null)
        {
            // Bare "hand mode on/off" too — it reached the model, which answered "Hand mode is off" with no tool call (live 2026-10-30).
            Add(@"^(activate|enable|turn on|start|begin)( the)? hand ?(mode|control|cursor|tracking)$|^hand ?(mode|control|cursor|tracking) on$",
                _ => { handMode(true); return "Hand mode on."; }); // Zach knows the gestures — no spoken tutorial (2026-10-30)
            Add(@"^(deactivate|disable|turn off|stop|end|exit|kill)( the)? hand ?(mode|control|cursor|tracking)$|^hand ?(mode|control|cursor|tracking) off$",
                _ => { handMode(false); return "Hand mode off."; });
        }

        // "summon a panel" / "clear panels" — summon-only glass panels in the hand-mode overlay.
        if (summonPanel is not null)
            Add(@"^(summon|show|bring up|pull up|open|new|add|give me)( me)?( a| the| my)? (panel|glass panel|card|note panel)$",
                _ => { summonPanel(); return "Summoning a panel — grab it with a fist to move it."; });
        if (clearPanels is not null)
            Add(@"^(clear|dismiss|close|hide|remove|get rid of)( the| all)? (panels|glass panels|cards)$",
                _ => { clearPanels(); return "Cleared the panels."; });

        // Point + voice (hand mode): act on the window the ring is over.
        if (windowAction is not null)
        {
            Add(@"^close (this|it|that)( window| app)?$", _ => { windowAction("close"); return "Closing it."; });
            Add(@"^(maximize|max|fullscreen|full screen) (this|it|that)( window)?$", _ => { windowAction("max"); return "Maximized."; });
            Add(@"^(minimize|min) (this|it|that)( window)?$", _ => { windowAction("min"); return "Minimized."; });
        }

        // Airglass — a floating 3D hologram over the desktop.
        if (showHologram is not null)
            Add(@"^(show|summon|bring up|pull up|start|launch)( me)?( a| the)? (hologram|holo|3 ?d model|three ?d model|airglass)( on (the )?(wall|projector))?$",
                m => { var wall = m.Value.Contains("wall") || m.Value.Contains("projector"); showHologram(wall);
                       return wall ? "Hologram up on the wall — say \"dismiss hologram\" to close it."
                                   : "Hologram up — say \"dismiss hologram\" to close it."; });
        if (clearHologram is not null)
            Add(@"^(clear|dismiss|close|hide|remove|kill|turn off|take down|put away|get rid of)( the| that| this)? (hologram|holo|3 ?d model|three ?d model|airglass)s?$",
                _ => { clearHologram(); return "Hologram dismissed."; });

        // Save the free Poly Pizza API key (for 3D model holograms) into the encrypted secret store.
        Add(@"^set (my )?poly ?pizza( api)? key( to)?[:\s]+(?<k>\S+)$", m =>
        {
            Aegis.Core.Secrets.SecretStore.Set(Aegis.Core.Tools.HologramTool.KeyName, m.Groups["k"].Value.Trim());
            return "Saved your Poly Pizza key — try \"show me a hologram of a dinosaur\".";
        });

        // Quick content panels — instant, no brain round-trip.
        if (contentPanel is not null)
            Add(@"^(show|put|summon|bring up|pull up|give me)( me)?( my| the)? (day|today|briefing|rundown|schedule|agenda)( on)?( a)? panel$",
                _ => { contentPanel("day"); return "Putting your day on a panel."; });

        // "open / show me my grocery list" — deterministic, zero-token: read it AND pop the KNOWS tab (lists
        // live IN the app, not as files). Handled here because the local model tends to RECITE a list it
        // already knows from context instead of actually calling manage_list to open it.
        if (showKnowledge is not null && memory is not null)
        {
            Add(@"^(show|open|pull up|bring up|see|view|check)( me)?( my| the)? (?<name>[\w '-]+?) list$", m =>
            {
                showKnowledge();
                // Strip a leading article so "open A grocery list" reads the "grocery" list, not one named "a grocery".
                var name = System.Text.RegularExpressions.Regex.Replace(
                    m.Groups["name"].Value.Trim(), @"^(a|an|the|my)\s+", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                var items = memory.GetList(name);
                return items.Count == 0
                    ? $"Your {name} list is empty — opened it on screen."
                    : $"Your {name} list: {string.Join(", ", items)}. Opened it on screen.";
            });
            Add(@"^(show|open|pull up|bring up|see|view)( me)?( my| the)? lists$", _ =>
            {
                showKnowledge();
                var names = memory.GetListNames();
                return names.Count == 0
                    ? "You don't have any lists yet."
                    : $"Your lists: {string.Join(", ", names)}. Opened them on screen.";
            });
            // "pull up the docs you made me" → pop the KNOWS tab (DOCUMENTS I MADE) where each is click-to-open.
            // Only the plural / "…you made" forms, so a specific "open document <name>" still falls through to the brain.
            Add(@"^(show|open|pull up|bring up|see|view|check)( me)?( my| the)?( recent)? (documents|docs)( (that )?(i|you)( ?'?ve)?( made| created| wrote| written))?$", _ =>
            {
                showKnowledge();
                var docs = memory.RecentDocuments(10);
                return docs.Count == 0
                    ? "You haven't had me write any documents yet — opened the panel so you can see."
                    : $"Documents I've made for you: {string.Join(", ", docs.Select(d => d.Title))}. Opened them on screen — click one to open the file.";
            });
        }

        // Zero-token status glance for background jobs: "what are you working on / any updates". The brain has
        // check_tasks for the fuller "what did that research find" — this is just the quick spoken status.
        if (memory is not null)
        {
            Add(@"^(what are you working on|what('?s| is) running|any (updates|progress)|background (tasks?|jobs?))\??$",
                _ => JobsSummary(memory));
        }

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

            // "what's on the schedule for this weekend" / "what do I have this weekend" → Sat + Sun only
            Add(@"^(what('s| is)|whats|what do i have|what have i got)( on| going on| happening| planned)?( for)?( my| the)?( schedule| agenda| calendar)?( for| on)?( this| the)? weekend$",
                _ => ScheduleHelper.AnswerWeekend(memory));

            // "when is Jay's performance" / "when's my dentist" / "what day is band practice" → find it by name.
            // No match → null → falls through to the brain (clock, "when is the Super Bowl" = web).
            Add(@"^(when('s|’s| is| are| does| do)|what (time|day) (is|does|do))( my| the)? (?<what>.+?)( start| starts| begin| happen)?$",
                m => m.Groups["what"].Value is "it" or "today" or "tomorrow" ? null
                    : ScheduleHelper.AnswerWhen(memory, m.Groups["what"].Value));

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

        // Wall mode on/off — DETERMINISTIC (the local model fabricated "Wall mode is on" without calling the tool,
        // and the projector stayed blank). The callback returns the ACTUAL resulting state, so the ack can't lie:
        // "on" only if a wall window really came up.
        if (setWall is not null)
        {
            Add(@"^(turn on|enable|start|open|show|bring up|put up|activate)( the)? wall( mode)?$|^wall( mode)? on$|^(put|bring)( the)? wall( mode)? up$|^(turn on|enable|start)( the)? projector( wall| mode)?$", _ =>
                setWall(true) ? Ack("Wall mode on.", "Wall's up on the projector.")
                              : "I turned wall mode on but no projector screen came up — check the projector's on and connected.");
            Add(@"^(turn off|disable|stop|close|hide|dismiss|take down|kill)( the)? wall( mode)?$|^wall( mode)? off$|^(turn off|disable|stop)( the)? projector( wall| mode)?$", _ =>
                { setWall(false); return Ack("Wall mode off.", "Projector wall's down."); });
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
            var app = m.Groups["app"].Value.Trim();

            // "open Netflix on the bedroom TV" is a TV command and "start a grocery list" is a LIST command —
            // neither is a website or an app to launch. Hand both to the brain (control_tv / manage_list).
            // Without this, "…tv" collapsed into a fake domain + opened a browser, and "…list" tried to launch
            // an app ("did you mean Marvin, Access…").
            if (System.Text.RegularExpressions.Regex.IsMatch(app, @"\b(tv|list)$", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
                return null;

            // TASK-37: a taught web alias or a bare domain opens locally, zero tokens. Check this FIRST,
            // and normalize spoken domains — speech-to-text turns "console.anthropic.com" into
            // "console anthropic com" (or "console dot anthropic dot com"), which otherwise falls through
            // to app matching and dumps a "did you mean…" list. (Windows paths with '\' or a drive ':'
            // are excluded by IsWebTarget.)
            var aliased = memory?.ResolveAlias(app) ?? app;
            var domain = NormalizeSpokenDomain(aliased);
            if (openUrl is not null && IsWebTarget(domain))
            {
                openUrl.Open(domain);
                memory?.LogAction("open_url", domain, true);
                return Ack($"Opening {app}.", $"{app}, coming up.", $"Pulling up {app}.");
            }

            // Multi-intent ("open X and ...") or long phrases go to the brain.
            if (app.Contains(" and ") || app.Split(' ').Length > 4) return null;

            // "launch/open/go to <X> mode" is a CONTEXT MODE, not an app — never try to launch an
            // app called "game mode". Hand it to the brain (game mode is an interactive procedure;
            // work/school enter via manage_modes). Plain "work mode"/"school mode" still fire as
            // routines above; this only catches the launch-verb phrasings.
            if (app.EndsWith("mode", StringComparison.OrdinalIgnoreCase)) return null;

            var target = aliased;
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

        if (_wall?.Invoke(normalized, utterance) is { } wallReply)
        {
            response = wallReply;
            return true;
        }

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

    // Quick spoken status of background jobs (zero-token). Running first, then a couple of recent outcomes.
    private static string JobsSummary(Memory.MemoryStore memory)
    {
        var running = memory.RunningJobs();
        var recent = memory.RecentJobs(5).Where(j => j.Status != "running").Take(3).ToList();
        if (running.Count == 0 && recent.Count == 0)
            return "I'm not working on anything in the background right now.";
        var parts = new List<string>();
        if (running.Count > 0)
            parts.Add($"Working on {Plural(running.Count, "job")}: {string.Join("; ", running.Select(j => Clip(j.Goal)))}.");
        if (recent.Count > 0)
            parts.Add($"Recently finished: {string.Join("; ", recent.Select(j => $"{Clip(j.Goal)} ({j.Status})"))}.");
        return string.Join(" ", parts);
    }

    private static string Plural(int n, string noun) => n == 1 ? $"1 {noun}" : $"{n} {noun}s";
    private static string Clip(string s) => s.Length <= 60 ? s : s[..60] + "…";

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

    // TLDs common enough that a phrase ending in one is almost certainly a spoken domain, not an app.
    private static readonly HashSet<string> KnownTlds = new(StringComparer.OrdinalIgnoreCase)
        // NOTE: deliberately excludes "tv" and "app" — they're everyday command words ("bedroom tv",
        // "notes app") that were turning phrases into fake domains and opening a browser.
        { "com", "net", "org", "io", "dev", "ai", "edu", "gov", "co", "me", "us", "uk", "ca", "gg" };

    /// <summary>
    /// Turn a spoken domain back into a real one. Speech-to-text drops the dots: "console.anthropic.com"
    /// comes through as "console anthropic com" or "console dot anthropic dot com". We only collapse to a
    /// domain when the phrase ends in a known TLD, so ordinary app names ("clean aim tracker") are left alone.
    /// </summary>
    internal static string NormalizeSpokenDomain(string s)
    {
        var t = s.Trim();
        if (t.Length == 0 || t.StartsWith("http", StringComparison.OrdinalIgnoreCase)) return t;

        // "x dot y dot z" -> "x.y.z" (spoken "dot")
        t = System.Text.RegularExpressions.Regex.Replace(t, @"\s+dot\s+", ".", RegexOptions.IgnoreCase);
        if (!t.Contains(' ')) return t;

        // Spaced words ("console anthropic com") — join with dots only if the last piece is a TLD.
        var parts = t.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var last = parts[^1];
        var lastTld = last.Contains('.') ? last[(last.LastIndexOf('.') + 1)..] : last;
        return parts.Length >= 2 && KnownTlds.Contains(lastTld) ? string.Join(".", parts) : s;
    }
}
