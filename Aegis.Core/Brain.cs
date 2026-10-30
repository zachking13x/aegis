using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Threading.Channels;
using Aegis.Core.Api;
using Aegis.Core.Memory;
using Aegis.Core.Tools;

namespace Aegis.Core;

/// <summary>
/// TASK-02 conversation loop: send -> execute tool calls -> send results -> repeat
/// until the model stops asking for tools. History is a hard sliding window (R1).
/// </summary>
public sealed class Brain(
    IModelClient client, ToolRegistry tools, SpendGuard guard,
    AppResolver? appResolver = null, MemoryStore? memory = null,
    LiveContext? liveContext = null, UsageLogger? usage = null,
    ConversationStore? conversation = null, Screen.ScreenSession? screenSession = null,
    IModelClient? fallback = null, Routing.IToolPicker? toolPicker = null)
{
    private HashSet<string>? _turnLocalTools; // this turn's local tool set (null → static curated set)
    private HashSet<string> _lastTurnTools = new(StringComparer.Ordinal); // carried into the next turn for follow-ups

    // ---- self-fixing loop (last-resort Claude rescue that TEACHES the local model) ----
    // The client used for the CURRENT send: normally `client`, but temporarily the Claude `fallback` for the
    // duration of a rescue so BuildTools offers the full toolset. BuildTools/rescue read Send, not `client`.
    private IModelClient? _sendOverride;
    private IModelClient Send => _sendOverride ?? client;
    private int _turnStartCount;          // _messages count right after the user turn — the rescue rollback point
    private int _turnToolOk, _turnToolErr; // this turn's tool outcomes → failure detection
    private int _turnToolBounced;          // local calls the guard rejected before running (still a struggle signal)
    private readonly List<string> _turnToolNames = new(); // tools the current loop invoked (for learning the path)

    /// <summary>Fires after every tool call (name, input, isError) — the chat turns the ones that changed
    /// something into receipts. Raised synchronously: the input element is only valid during the call.</summary>
    public event Action<string, System.Text.Json.JsonElement, bool>? ToolExecuted;
    private const string SpiralMessage =
        "That spiraled into too many tool calls, so I stopped before it got expensive. Try rephrasing.";
    private const int MaxHistory = 40;   // R1: enforce in code, not hope (raised for more working memory)
    private const int SeedCount = 20;    // prior-conversation turns reloaded from disk at startup (≤ MaxHistory)
    private const int MaxToolHops = 8;   // runaway tool-loop backstop
    // An autonomous screen task needs many more hops (each step is a look + an act). The ScreenSession's own
    // step budget + expiry are the real limiter; this just lets the loop run long enough to finish the task.
    private const int MaxScreenTaskHops = 50;

    private int HopBudget() => screenSession?.IsActive == true ? MaxScreenTaskHops : MaxToolHops;

    // 26c: computed once per session so the system prompt stays byte-identical
    // across requests (prompt caching is a prefix match).
    private string? _appIndexBlock;

    // TASK-17: aliases+prefs rendered into a cached block; rebuilt (cache-busted)
    // ONLY when memory actually changes, so the prefix stays stable otherwise.
    private string? _memoryBlock;
    private int _memoryBlockVersion = -1;

    private sealed record Msg(string Role, object Content, bool IsPlainUserText);

    // Seed history from the persisted transcript so Marvin remembers the last conversation across restarts.
    // Only clean text turns are restored (no tool_use/tool_result internals), starting from a user turn so
    // the message sequence stays valid.
    private readonly List<Msg> _messages = SeedFrom(conversation);

    private static List<Msg> SeedFrom(ConversationStore? conversation)
    {
        var seeded = new List<Msg>();
        if (conversation is null) return seeded;
        foreach (var e in conversation.LoadRecent(SeedCount))
        {
            if (seeded.Count == 0 && e.Role != "user") continue; // must open on a user turn
            seeded.Add(new Msg(e.Role, e.Text, e.Role == "user"));
        }
        return seeded;
    }

    public string? LastCommand { get; set; }

    private string BuildUserTurn(string utterance)
    {
        // TASK-18: live context goes in the USER turn, never the cached system prefix.
        var context = liveContext is not null
            ? liveContext.Build(LastCommand, guard.IsOverDailyBudget)
            : Personality.BuildContextBlock(LastCommand, guard.IsOverDailyBudget);
        if (usage is not null) usage.LastContextChars = context.Length;
        return context + "\n\n" + utterance;
    }

    public async Task<string> ConverseAsync(string utterance, CancellationToken ct = default)
    {
        TrimHistory();
        _messages.Add(new Msg("user", BuildUserTurn(utterance), IsPlainUserText: true));
        BeginTurn();
        await SelectLocalToolsAsync(utterance, ct);

        string? finalText = null;
        var nudged = false;
        for (var hop = 0; hop < HopBudget(); hop++)
        {
            var resp = await client.SendAsync(BuildRequest(stream: false), ct);
            if (await AdvanceLoopAsync(resp)) continue;
            finalText = ExtractText(resp);
            // Local guard, once per turn: "Got it, added!" with no tool behind it, or a live-data question answered
            // from stale history → push the model to actually call the tool.
            if (!nudged && LocalNudge(utterance, finalText) is { } nudge)
            {
                nudged = true;
                _messages.Add(new Msg("user", nudge, false));
                finalText = null;
                continue;
            }
            break;
        }
        var spiraled = finalText is null;

        // Self-fixing loop: if a LOCAL turn genuinely struggled, retry once on Claude as a last resort and
        // learn the working path so it needs Claude less next time.
        if (TurnStruggled(spiraled))
        {
            var rescued = await TryRescueOnClaudeAsync(utterance, spiraled, ct);
            if (rescued is not null) return rescued;
        }
        return finalText ?? SpiralMessage;
    }

    /// <summary>
    /// TASK-28 streaming variant: yields text deltas as they arrive, including across
    /// tool hops — text streams while tools execute, never held until the loop ends.
    /// </summary>
    public async IAsyncEnumerable<string> ConverseStreamAsync(
        string utterance, [EnumeratorCancellation] CancellationToken ct = default)
    {
        // Local brain: run the GUARDED loop (validator + fake-completion nudge + Claude rescue) and hand back the
        // final reply. Streaming would speak "Done!" before we could check a tool actually ran; replies are 1–2
        // sentences, so the wait is ~a second, and the sentence chunker still splits it for TTS.
        if (client.IsLocal)
        {
            yield return await ConverseAsync(utterance, ct);
            yield break;
        }

        TrimHistory();
        _messages.Add(new Msg("user", BuildUserTurn(utterance), IsPlainUserText: true));
        BeginTurn();
        await SelectLocalToolsAsync(utterance, ct);

        for (var hop = 0; hop < HopBudget(); hop++)
        {
            // SendStreamingAsync pushes deltas into a channel; we yield from it. An
            // iterator can't yield inside the callback, hence the channel handoff.
            var deltas = Channel.CreateUnbounded<string>();
            var sendTask = Task.Run(async () =>
            {
                try
                {
                    return await client.SendStreamingAsync(
                        BuildRequest(stream: true),
                        t => deltas.Writer.WriteAsync(t, ct).AsTask(),
                        ct);
                }
                finally
                {
                    deltas.Writer.TryComplete();
                }
            }, ct);

            await foreach (var delta in deltas.Reader.ReadAllAsync(ct))
                yield return delta;

            var resp = await sendTask;
            if (await AdvanceLoopAsync(resp)) continue;

            // Completed with a plain answer. Its text already streamed, so we can't cleanly rescue here — but
            // if a LOCAL turn's tool calls all failed, log the issue so the loop still learns from it.
            if (client.IsLocal && TurnStruggled(spiraled: false))
                memory?.RecordIssue(utterance, "local model's tool calls all failed (desktop turn)", "ollama", resolved: false);
            // Spoken text gets a breath between hops' sentences via the chunker; nothing to add.
            yield break;
        }

        // Local spiralled with no answer. Last resort: retry on Claude (non-streaming) and yield the good
        // answer — nothing streamed yet on a spiral (the hops were tool calls), so there's no double text.
        var rescuedText = await TryRescueOnClaudeAsync(utterance, spiraled: true, ct);
        yield return rescuedText is not null ? rescuedText : " " + SpiralMessage;
    }

    /// <summary>Appends the assistant turn; returns true when the loop must continue (tools/pause).</summary>
    private async Task<bool> AdvanceLoopAsync(ApiResponse resp)
    {
        _messages.Add(new Msg("assistant", StripThinking(resp.Content), false));

        if (resp.StopReason == "pause_turn")
            return true; // server-side tool (web_search) paused; re-send to resume

        // Answer EVERY tool_use block present — keyed on the blocks, NOT on stop_reason. A turn truncated
        // at max_tokens can still carry tool_use blocks (stop_reason "max_tokens"); leaving them unanswered
        // strands the assistant message and every later request 400s ("tool_use ids without tool_result").
        // A block cut off mid-generation still gets a matched (error) result so the pairing always holds.
        var results = new List<object>();
        foreach (var block in resp.Content)
        {
            if (!block.TryGetProperty("type", out var tp) || tp.GetString() != "tool_use") continue;
            if (!block.TryGetProperty("id", out var idEl) || idEl.GetString() is not { } id) continue;

            string result;
            bool isError;
            string? toolName = null;
            if (block.TryGetProperty("name", out var nameEl) && block.TryGetProperty("input", out var inputEl))
            {
                toolName = nameEl.GetString();
                // Local guard: a malformed call (missing input, made-up action, unknown tool) goes back to the
                // model with the exact fix and does NOT run. Not counted as a tool error — it never executed.
                if (Send.IsLocal && LocalCallProblem(toolName!, inputEl) is { } problem)
                {
                    results.Add(new { type = "tool_result", tool_use_id = id, content = problem, is_error = true });
                    _turnToolBounced++;
                    continue;
                }
                (result, isError) = await tools.ExecuteAsync(toolName!, inputEl);
                ToolExecuted?.Invoke(toolName!, inputEl, isError);
            }
            else
                (result, isError) = ("That tool call was cut off by the length limit — try again.", true);

            // Track this turn's tool outcomes (failure detection) + the path taken (rescue learning).
            if (isError) _turnToolErr++; else _turnToolOk++;
            if (toolName is not null) _turnToolNames.Add(toolName);

            results.Add(new { type = "tool_result", tool_use_id = id, content = result, is_error = isError });
        }

        if (results.Count == 0)
            return false; // a plain text answer (possibly truncated) — no tools to answer, we're done

        _messages.Add(new Msg("user", results, false));
        return true;
    }

    // Reset per-turn state used by the self-fixing loop. Called after the user turn is appended.
    private void BeginTurn()
    {
        _lastTurnTools = new HashSet<string>(_turnToolNames, StringComparer.Ordinal); // before the per-turn reset
        _sendOverride = null;
        _turnStartCount = _messages.Count;
        _turnToolOk = 0;
        _turnToolErr = 0;
        _turnToolBounced = 0;
        _turnToolNames.Clear();
    }

    // A turn "struggled" (worth a rescue / issue log) when it spiralled OR it tried tools and EVERY one
    // errored with nothing succeeding. A normal clarifying question (no tools) is NOT a failure — so a
    // rescue never fires on a legitimate "which one did you mean?".
    private bool TurnStruggled(bool spiraled) => spiraled || (_turnToolErr + _turnToolBounced > 0 && _turnToolOk == 0);

    // Last-resort Claude rescue. Only when a LOCAL brain failed, a Claude fallback exists, and we're not over
    // budget. Rolls the failed local attempt out of history, re-runs the SAME request on Claude, and — on
    // success — records a lesson so the local model takes the working path next time (less Claude over time).
    private async Task<string?> TryRescueOnClaudeAsync(string utterance, bool spiraled, CancellationToken ct)
    {
        if (fallback is null || !client.IsLocal) return null;
        var failure = spiraled ? "local model spiralled (too many tool calls)"
                               : "local model's tool calls all failed";
        // NEVER rescue mid screen-task: the local attempt already performed real clicks/keystrokes, so rolling
        // history back and replaying the turn on Claude would repeat those actions. Log it and stop.
        if (screenSession?.IsActive == true)
        {
            memory?.RecordIssue(utterance, failure + " — during a screen task, not safe to auto-retry", "ollama", resolved: false);
            return null;
        }
        if (guard.IsOverDailyBudget)
        {
            memory?.RecordIssue(utterance, failure + " — over daily budget, no Claude fallback", "ollama", resolved: false);
            return null;
        }

        // Roll the failed local attempt out of history; keep the user turn so Claude answers the SAME request.
        if (_messages.Count > _turnStartCount)
            _messages.RemoveRange(_turnStartCount, _messages.Count - _turnStartCount);

        _sendOverride = fallback;  // Claude for the rescue → BuildTools now offers the full toolset
        _turnLocalTools = null;
        _turnToolNames.Clear();    // collect the path CLAUDE takes, for the lesson
        try
        {
            for (var hop = 0; hop < MaxToolHops; hop++)
            {
                var resp = await fallback.SendAsync(BuildRequest(stream: false), ct);
                if (await AdvanceLoopAsync(resp)) continue;
                LearnFromRescue(utterance, failure);
                return ExtractText(resp);
            }
            memory?.RecordIssue(utterance, failure + "; Claude also spiralled", "ollama→claude", resolved: false);
            return null;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            memory?.RecordIssue(utterance, failure + $"; Claude fallback errored: {ex.Message}", "ollama→claude", resolved: false);
            return null;
        }
        finally { _sendOverride = null; }
    }

    private void LearnFromRescue(string utterance, string failure)
    {
        memory?.RecordIssue(utterance, failure, "ollama→claude", resolved: true);
        // Teach the local model the working path. Only a CLEAN, short tool path is a reusable lesson — a big
        // messy set isn't. De-dupes on exact text, so repeated identical rescues don't stack.
        var path = _turnToolNames.Distinct().ToList();
        if (path.Count is > 0 and <= 3)
            memory?.AddCorrection(
                $"For a request like \"{ShortenText(utterance)}\", use {string.Join(" then ", path)} — do it, don't stall.");
    }

    private static string ShortenText(string s) { s = s.Trim(); return s.Length <= 80 ? s : s[..80] + "…"; }

    private object BuildRequest(bool stream) => new
    {
        model = AnthropicClient.Model,
        max_tokens = guard.MaxTokens,
        stream,
        system = Send.IsLocal ? BuildLocalSystemBlocks() : BuildSystemBlocks(),
        tools = BuildTools(),
        messages = (Send.IsLocal ? LocalWindow(_messages) : _messages)
            .Select(m => new { role = m.Role, content = m.Content }).ToArray(),
    };

    // ---- local brain (layers 2–3): slim prompt, short memory, guarded calls ----

    // A local model gets the last few exchanges, not 40 messages: every extra token is latency, and a long tail is
    // what made it "fixate" on an old task in Sept. Cut only at a plain user turn so tool_use/tool_result pairs stay
    // intact (an orphaned tool_result is rejected).
    private const int LocalHistory = 10;
    internal static IReadOnlyList<T> LocalWindowOf<T>(IReadOnlyList<T> all, Func<T, bool> isUserText, int max = LocalHistory)
    {
        if (all.Count <= max) return all;
        var start = all.Count - max;
        while (start < all.Count && !isUserText(all[start])) start++;
        if (start >= all.Count) // the whole window is one tool-heavy turn — keep from its user message
        {
            start = all.Count - 1;
            while (start > 0 && !isUserText(all[start])) start--;
        }
        return all.Skip(start).ToList();
    }
    private static IReadOnlyList<Msg> LocalWindow(List<Msg> all) => LocalWindowOf(all, m => m.IsPlainUserText);

    private object[] BuildLocalSystemBlocks()
    {
        var offered = OfferedLocalTools();
        var text = new System.Text.StringBuilder(LocalPrompt.Build(offered));
        // The installed-app list is long; only a launch/close turn needs it.
        if (appResolver is not null && offered.Overlaps(["launch_app", "close_app", "restart_app"]))
            text.Append("\nINSTALLED APPS (launch_app's 'app' must be one of these): ").Append(string.Join(", ", appResolver.AppNames)).Append('\n');
        if (MemoryBlock() is { } mem) text.Append('\n').Append(mem);
        return [new Dictionary<string, object?> { ["type"] = "text", ["text"] = text.ToString() }];
    }

    private HashSet<string> OfferedLocalTools() =>
        tools.All.Select(t => t.Name).Where((_turnLocalTools ?? LocalTools).Contains).ToHashSet(StringComparer.Ordinal);

    private string? LocalCallProblem(string name, JsonElement input)
    {
        var tool = tools.All.FirstOrDefault(t => t.Name == name);
        if (tool is null)
            return $"There's no tool called '{name}'. Your tools this turn: {string.Join(", ", OfferedLocalTools())}. Use one of those, or tell Zach you can't do it yet.";
        return Routing.LocalGuard.Validate(tool, input);
    }

    // Only a LOCAL turn that ran NO tool and was an actionable request (trigger phrases hit) can be nudged — so
    // "thanks" → "anytime" is never mistaken for a dodge. Live-data first (its message names the exact tool), then
    // a claimed completion.
    private string? LocalNudge(string utterance, string reply)
    {
        if (!Send.IsLocal || _turnToolOk + _turnToolErr + _turnToolBounced != 0 || _turnLocalTools is not { Count: > 0 })
            return null;
        // A shrug at an outside-world question when it could have searched — checked even without a trigger hit,
        // since "do you know X" phrasings are endless.
        if (_turnLocalTools.Contains("web_search") && Routing.LocalGuard.ShouldHaveSearched(utterance, reply))
            return Routing.LocalGuard.SearchNudge;
        var hits = Routing.ToolTriggers.Hits(utterance);
        if (hits.Count == 0) return null;
        var live = hits.Where(h => Routing.LocalGuard.LiveDataTools.Contains(h.Key) && _turnLocalTools.Contains(h.Key))
            .OrderByDescending(h => h.Value).Select(h => h.Key).FirstOrDefault();
        if (live is not null) return Routing.LocalGuard.StaleAnswerNudge(live);
        return Routing.LocalGuard.ClaimsAction(reply) ? Routing.LocalGuard.FakeCompletionNudge : null;
    }

    private object[] BuildSystemBlocks()
    {
        // 26c: the installed-app index lets the model map casual speech ("that epic
        // app") to a name guaranteed to resolve, instead of guessing from training data.
        if (_appIndexBlock is null && appResolver is not null)
            _appIndexBlock = "INSTALLED APPS — launch_app's 'app' argument must be one of these names "
                           + "(pick the closest; never invent a name):\n"
                           + string.Join(", ", appResolver.AppNames);

        var blocks = new List<object> { new Dictionary<string, object?>
        {
            ["type"] = "text",
            ["text"] = Personality.SystemPrompt,
        }};
        if (_appIndexBlock is not null)
            blocks.Add(new Dictionary<string, object?> { ["type"] = "text", ["text"] = _appIndexBlock });

        var memoryBlock = MemoryBlock();
        if (memoryBlock is not null)
            blocks.Add(new Dictionary<string, object?> { ["type"] = "text", ["text"] = memoryBlock });

        // Breakpoint on the LAST system block caches tools + system (incl. the app
        // index + memory) together. Memory changes only on explicit "remember", so
        // the cached prefix is stable between those events.
        ((Dictionary<string, object?>)blocks[^1])["cache_control"] = new { type = "ephemeral" };
        return [.. blocks];
    }

    private const int MaxMemoryBlockChars = 2000; // overflow goes through recall, not a bigger block

    private string? MemoryBlock()
    {
        if (memory is null) return null;
        if (memory.Version == _memoryBlockVersion) return _memoryBlock; // unchanged -> stable prefix

        _memoryBlockVersion = memory.Version;
        var aliases = memory.GetAliases();
        var prefs = memory.GetPreferences();
        var routines = memory.ListRoutines();
        var corrections = memory.GetCorrections(12); // recent lessons front-and-center every turn
        if (aliases.Count == 0 && prefs.Count == 0 && routines.Count == 0 && corrections.Count == 0)
            return _memoryBlock = null;

        var sb = new System.Text.StringBuilder("WHAT YOU KNOW ABOUT ZACH (remembered explicitly):\n");
        // Corrections FIRST — these are lessons from past mistakes; honor them so you never repeat them.
        if (corrections.Count > 0)
            sb.AppendLine("LESSONS from past corrections (DO NOT repeat these mistakes):\n  "
                + string.Join("\n  ", corrections.Select(c => "• " + c.Lesson)));
        if (aliases.Count > 0)
            sb.AppendLine("Aliases — when he uses the term, he means the meaning:\n  "
                + string.Join("\n  ", aliases.Select(a => $"\"{a.Term}\" = {a.Meaning}")));
        if (prefs.Count > 0)
            sb.AppendLine("Preferences:\n  " + string.Join("\n  ", prefs.Select(p => $"{p.Key}: {p.Value}")));
        if (routines.Count > 0)
            sb.AppendLine("Routines he can trigger by name (handled locally — don't re-run their steps yourself): "
                + string.Join(", ", routines));
        sb.Append("If he references something not here, use the recall tool before guessing.");

        var block = sb.ToString();
        if (block.Length > MaxMemoryBlockChars)
            block = block[..MaxMemoryBlockChars] + "\n…(truncated — use recall for the rest)";
        return _memoryBlock = block;
    }

    // A local model handles a FOCUSED tool set accurately but drowns in all ~100 (proven: it misfires and
    // hallucinates completions with the full set, but calls the right tool cleanly with a curated one). So on
    // a local backend the Brain sends only these — the everyday, unambiguous ones. The heavy/rare tools
    // (coding, screen-acting, installs, power, file editing, …) stay Claude-only, where reliability holds.
    // On a local model, each tool gets a SHORT, distinct one-liner instead of Marvin's long Claude-tuned
    // description. Verbose, overlapping descriptions are what make a 14B mis-pick; crisp ones let it juggle
    // more tools accurately. Only the local set needs these (the key is that similar tools read as DIFFERENT).
    private static readonly Dictionary<string, string> LocalDescriptions = new(StringComparer.Ordinal)
    {
        ["launch_app"] = "Open/launch an installed app or program by name.",
        ["open_url"] = "Open a website or URL in the browser.",
        ["web_search"] = "Search the web and READ the results, to ANSWER a question you don't know for sure (times, hours, news, local events, facts). open=true also opens the best page on screen.",
        ["close_app"] = "Close a running app by name.",
        ["set_volume"] = "Set the system volume level (0-100) or mute.",
        ["media_control"] = "Play, pause, or skip media playback on the PC.",
        ["control_tv"] = "Control the Roku TV: turn on/off, volume, navigate, play/pause, launch a channel. Use for 'turn on the TV', 'open Netflix on the TV', 'turn the TV up'.",
        ["get_system_stats"] = "Report CPU, GPU, RAM load/temps and disk % free. NOT a breakdown of what's using disk.",
        ["disk_usage"] = "Break down WHAT is using disk space: largest folders. Use for 'what's eating my disk', 'why is my drive full'.",
        ["get_weather"] = "Current weather + forecast for the user's location. Use for ANY weather question (temperature, rain, this weekend).",
        ["get_location"] = "Get Zach's CURRENT location (city/region) on your own — pinned town or IP. Use for 'where am I', or whenever you need his location. Never ask him.",
        ["manage_schedule"] = "Add, read, CHANGE, move, or remove calendar/schedule events. Use for 'what's on my schedule', 'add X', 'my schedule is wrong', 'change/move X'.",
        ["daily_briefing"] = "The FULL morning rundown (weather + schedule + reminders together). ONLY for 'brief me' / 'how's my day' — NOT a single weather or schedule question.",
        ["set_reminder"] = "Set a time-based reminder that fires later (e.g. 'remind me at 5pm').",
        ["list_reminders"] = "Show the user's reminders. Use for 'what reminders do I have', 'what am I supposed to remember'.",
        ["set_timer"] = "Start a countdown timer or alarm.",
        ["manage_list"] = "Add/remove/read/SHOW items on a NAMED LIST (grocery, to-do, custom). Use for 'add X to my list', 'what's on my grocery list', and 'open/show/pull up my grocery list' (action 'show' — the lists live in the app, NOT files).",
        ["manage_notes"] = "Save or search freeform NOTES, ideas, and decisions (not lists).",
        ["manage_contacts"] = "Save or look up people and businesses (phone, email, role).",
        ["find_file"] = "Find and open a file or folder by fuzzy name.",
        ["notify_phone"] = "Send a push notification to the user's phone.",
        ["announce"] = "Say a message OUT LOUD on the house PC speakers (intercom). Use for 'announce…', 'tell the house…', 'let everyone know…'.",
        ["remember_preference"] = "Save a durable FACT or PREFERENCE about the user (e.g. 'I prefer tea').",
        ["recall"] = "Look up a saved fact, preference, alias, or routine.",
        ["remember_skill"] = "Save HOW to do a multi-step procedure, to reuse next time.",
        ["recall_skill"] = "Check for a SAVED how-to procedure. ALWAYS call this FIRST for any 'how do I…' question before answering from general knowledge.",
        ["recall_conversation"] = "Search PAST CONVERSATIONS for something discussed earlier.",
        ["record_correction"] = "When Zach corrects a mistake you made, save the LESSON so you never repeat it. Use for 'no', 'that's wrong', 'I meant…', 'not that'.",
        // screen vs history — kept sharply distinct so "can you see my screen" never routes to the log
        ["look_at_screen"] = "SEE and describe what is on the screen RIGHT NOW. Use for 'what's on my screen', 'can you see my screen', 'read this error'.",
        ["query_history"] = "Answer about PAST activity from the log (what you did earlier, when). NOT for seeing the screen now.",
        ["recent_actions"] = "List the last few actions Marvin took. NOT for seeing the screen now.",
        // long-tail (surfaced by the RAG router when relevant) — crisp one-liners so they read distinctly
        ["track_habit"] = "Log or check a HEALTH HABIT: water, meds, exercise, sleep. Use for 'I drank water', 'took my meds', 'water streak'.",
        ["track_finances"] = "Track BILLS and SPENDING. Use for 'what bills are due', 'what did I spend on X', 'log $40 groceries'.",
        ["plan_trip"] = "Plan a TRIP and its packing list. Use for 'plan a trip to X', 'what do I need before I leave'.",
        ["install_app"] = "Install a NEW app by name.",
        ["uninstall_app"] = "Uninstall / remove an installed app by name.",
        ["set_volume"] = "Set the system volume (0-100) or mute.",
        ["get_system_stats"] = "Report CPU, memory, disk, and GPU usage.",
        ["cancel_reminder"] = "Cancel a pending reminder.",
        ["timer_status"] = "Check running timers and alarms.",
        ["cancel_timer"] = "Cancel a timer or alarm.",
        ["snap_window"] = "Snap the current window left/right or maximize.",
        ["move_window"] = "Move a window to another monitor.",
        ["read_document"] = "Read a LOCAL document (Word/Excel/txt/csv) and answer about its contents.",
        ["manage_modes"] = "Enter or edit a context mode (work/school).",
        ["remember_alias"] = "Save a shortcut phrase: 'when I say X I mean Y'.",
        ["forget"] = "Forget a saved fact or preference.",
        ["undo_last"] = "Undo the last saved change.",
        ["capture_clipboard"] = "Save what's on the clipboard right now.",
        ["list_captures"] = "Show recent clipboard captures.",
        // coding (retrieving any of these routes the turn to the local CODE model)
        ["code"] = "Understand, search, build, or test CODE in a known repo. Use for 'build/test/look at the code'.",
        ["dev_command"] = "Run git status / build / test on a known repo.",
        ["edit_file"] = "Make a surgical edit to a file: replace exact text with new text.",
        ["write_file"] = "Create or overwrite a RAW text/code file with exact content at a path (for code/config, not composed documents).",
        ["write_document"] = "WRITE a composed deliverable: a Word paper/letter/report/essay, an Excel spreadsheet/table, notes, a list, or an EMAIL draft. Use for 'write me a paper/letter/notes/list on X', 'make a spreadsheet of X', 'draft an email to X'. You compose the content, it saves the right file type.",
        ["read_file"] = "Read a text or code file's contents by path.",
        ["locate_file"] = "Find a file's absolute path by name (to then read/edit it).",
        ["list_directory"] = "List the files and folders in a directory.",
    };

    // Static fallback allowlist for local, used ONLY when the RAG retriever is unavailable (embed model down).
    // The reliable everyday core (~18) — the retriever normally supplies this turn's set from ALL tools instead.
    private static readonly HashSet<string> LocalTools = new(StringComparer.Ordinal)
    {
        "launch_app", "open_url", "web_search", "close_app", "media_control", "get_weather", "manage_schedule",
        "set_reminder", "list_reminders", "set_timer", "manage_list", "manage_notes", "manage_contacts",
        "find_file", "remember_preference", "recall", "remember_skill", "recall_skill", "recall_conversation",
    };

    private object[] BuildTools()
    {
        var local = Send.IsLocal; // reflects the CURRENT send client — a Claude rescue gets the full set
        // Local: the RAG-retrieved top tools for this turn if we have them, else the static curated set.
        var allow = local ? (_turnLocalTools ?? LocalTools) : null;
        var list = new List<object>();
        foreach (var tool in tools.All)
        {
            if (local && !allow!.Contains(tool.Name)) continue; // keep a local model focused
            if (!local && tool.Name == "web_search") continue;  // Claude gets the server tool below (same name)
            var description = local ? ShortDesc(tool) : tool.Description; // crisp for local, full for Claude
            list.Add(new { name = tool.Name, description, input_schema = tool.InputSchema });
        }
        // web_search is an Anthropic SERVER tool — a local model can't use it, so only offer it on Claude.
        if (!local)
            list.Add(new { type = "web_search_20250305", name = "web_search", max_uses = 3 });
        return [.. list];
    }

    // Local brain, layer 1: the picker chooses this turn's tools. The previous turn's tools ride along so a
    // follow-up ("move it to 5", "yes, do it") can still reach the tool the conversation is about. No picker (or
    // a picker failure) → the static curated set in BuildTools. Claude (IsLocal == false) always gets every tool.
    private async Task SelectLocalToolsAsync(string utterance, CancellationToken ct)
    {
        _turnLocalTools = null;
        if (!client.IsLocal || toolPicker is null) return;
        try
        {
            var picked = await toolPicker.PickAsync(utterance, tools.All, ct);
            _turnLocalTools = new HashSet<string>(picked, StringComparer.Ordinal);
            _turnLocalTools.UnionWith(_lastTurnTools);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception) { _turnLocalTools = null; } // degrade to the curated set — never fail the turn over picking
    }

    // A crisp description for a local model: the hand-tuned one-liner if we have it, else the tool's first
    // sentence (its long Claude-tuned text is what makes a 14B mis-pick).
    private static string ShortDesc(ITool tool) =>
        LocalDescriptions.TryGetValue(tool.Name, out var s) ? s : FirstSentence(tool.Description);

    private static string FirstSentence(string d)
    {
        d = (d ?? "").Trim();
        var end = d.IndexOf(". ", StringComparison.Ordinal);
        var s = end > 0 ? d[..(end + 1)] : d;
        return s.Length > 160 ? s[..160].TrimEnd() + "…" : s;
    }

    private void TrimHistory()
    {
        // Trim to a plain user-text boundary so a tool_result is never stranded
        // from its tool_use (the API rejects that).
        while (_messages.Count > MaxHistory)
        {
            _messages.RemoveAt(0);
            while (_messages.Count > 0 && !_messages[0].IsPlainUserText)
                _messages.RemoveAt(0);
        }
    }

    // Never keep thinking/redacted_thinking blocks in the history we echo back. Sonnet emits them, but we
    // don't reassemble their streamed text — an empty thinking block re-sent 400s EVERY later turn ("each
    // thinking block must contain thinking"), which silently wedges the assistant. We don't need thinking in
    // history, so drop it. (Belt-and-suspenders with the streaming assembler, which also drops them.)
    internal static List<object> StripThinking(IReadOnlyList<JsonElement> content)
    {
        var kept = new List<object>();
        foreach (var block in content)
        {
            var type = block.TryGetProperty("type", out var t) ? t.GetString() : null;
            if (type is "thinking" or "redacted_thinking") continue;
            kept.Add(block);
        }
        // An assistant turn must never be empty; if it somehow held only thinking, leave a minimal text block.
        if (kept.Count == 0) kept.Add(JsonSerializer.SerializeToElement(new { type = "text", text = "" }));
        return kept;
    }

    private static string ExtractText(ApiResponse resp)
    {
        var parts = resp.Content
            .Where(b => b.GetProperty("type").GetString() == "text")
            .Select(b => b.GetProperty("text").GetString())
            .Where(t => !string.IsNullOrWhiteSpace(t));
        var text = string.Join("\n", parts).Trim();
        // The model sometimes runs a tool and returns NO prose (e.g. it silently saved a fact). Give a
        // natural acknowledgment instead of a blank/placeholder reply.
        return text.Length > 0 ? text : "Got it.";
    }
}
