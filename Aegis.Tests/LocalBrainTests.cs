using System.Text.Json;
using Aegis.Core;
using Aegis.Core.Api;
using Aegis.Core.Memory;
using Aegis.Core.Routing;
using Aegis.Core.Tools;

#pragma warning disable xUnit1031 // .Result in a test is fine

namespace Aegis.Tests;

/// <summary>
/// The local brain's code-side safety net — each test is a September 2026 failure (or an eval finding) that must not
/// come back: fake "done" with no tool, made-up actions, the whole 27k-char prompt, a 40-message tail, and the right
/// tool missing from the picked set. Claude's path must stay untouched.
/// </summary>
public class LocalBrainTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("aegis-localbrain").FullName;
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    private static JsonElement El(object o) => JsonSerializer.SerializeToElement(o);
    private static ApiResponse Text(string t) => new() { StopReason = "end_turn", Content = { El(new { type = "text", text = t }) } };
    private static ApiResponse Call(string name, object input) =>
        new() { StopReason = "tool_use", Content = { El(new { type = "tool_use", id = "t" + Guid.NewGuid().ToString("N")[..6], name, input }) } };

    private sealed class Scripted(bool local, params ApiResponse[] replies) : IModelClient
    {
        private readonly Queue<ApiResponse> _q = new(replies);
        public List<string> SystemPrompts { get; } = [];
        public List<int> MessageCounts { get; } = [];
        public string Label => "fake";
        public bool IsLocal => local;
        public Task<ApiResponse> SendAsync(object req, CancellationToken ct = default)
        {
            var root = El(req);
            SystemPrompts.Add(string.Concat(root.GetProperty("system").EnumerateArray().Select(b => b.GetProperty("text").GetString())));
            MessageCounts.Add(root.GetProperty("messages").GetArrayLength());
            return Task.FromResult(_q.Count > 0 ? _q.Dequeue() : Text("ok"));
        }
        public Task<ApiResponse> SendStreamingAsync(object req, Func<string, Task> d, CancellationToken ct = default) => SendAsync(req, ct);
    }

    private sealed class ListTool : ITool
    {
        public int Runs;
        public string Name => "manage_list";
        public string Description => "lists";
        public object InputSchema => new
        {
            type = "object",
            properties = new { action = new { type = "string", @enum = new[] { "add", "read" } }, item = new { type = "string" } },
            required = new[] { "action" },
        };
        public Task<string> ExecuteAsync(JsonElement input) { Runs++; return Task.FromResult("Added."); }
    }

    private sealed class Picks(params string[] names) : IToolPicker
    {
        public Task<IReadOnlySet<string>> PickAsync(string u, IReadOnlyList<ITool> all, CancellationToken ct) =>
            Task.FromResult<IReadOnlySet<string>>(names.ToHashSet());
    }

    private (Brain Brain, ListTool Tool, MemoryStore Mem) Make(IModelClient client)
    {
        var mem = new MemoryStore(Path.Combine(_dir, $"m{Guid.NewGuid():N}.db"));
        var tools = new ToolRegistry(mem);
        var list = new ListTool();
        tools.Register(list);
        var guard = new SpendGuard(new UsageLogger(_dir));
        return (new Brain(client, tools, guard, memory: mem, toolPicker: new Picks("manage_list")), list, mem);
    }

    [Fact]
    public void A_fake_done_with_no_tool_is_pushed_into_actually_calling_the_tool()
    {
        var client = new Scripted(true, Text("Got it, added eggs."), Call("manage_list", new { action = "add", item = "eggs" }), Text("Added eggs."));
        var (brain, tool, mem) = Make(client);
        using var _ = mem;
        var reply = brain.ConverseAsync("add eggs to my grocery list").Result;
        Assert.Equal(1, tool.Runs);
        Assert.Equal("Added eggs.", reply);
    }

    [Fact]
    public void A_live_data_question_answered_from_history_is_pushed_to_call_the_tool()
    {
        // Live 2026-10-26: "what's on my screen" recited the previous description from history and never looked.
        // Same shape here with the list: no claim words, just a stale answer → must still get the tool called.
        var client = new Scripted(true, Text("Eggs, milk and bread."), Call("manage_list", new { action = "read" }), Text("Eggs and paprika."));
        var (brain, tool, mem) = Make(client);
        using var _ = mem;
        Assert.Equal("Eggs and paprika.", brain.ConverseAsync("what's on my grocery list").Result);
        Assert.Equal(1, tool.Runs);
    }

    [Fact]
    public void Chit_chat_is_never_mistaken_for_a_fake_completion()
    {
        var client = new Scripted(true, Text("Got it."));
        var (brain, tool, mem) = Make(client);
        using var _ = mem;
        Assert.Equal("Got it.", brain.ConverseAsync("thanks marvin").Result);
        Assert.Equal(0, tool.Runs);
        Assert.Single(client.SystemPrompts); // no nudge round-trip
    }

    [Fact]
    public void A_made_up_action_is_bounced_before_running_and_the_retry_runs()
    {
        var client = new Scripted(true, Call("manage_list", new { action = "update", item = "eggs" }),
            Call("manage_list", new { action = "add", item = "eggs" }), Text("Added eggs."));
        var (brain, tool, mem) = Make(client);
        using var _ = mem;
        Assert.Equal("Added eggs.", brain.ConverseAsync("add eggs to my list").Result);
        Assert.Equal(1, tool.Runs); // the bad call never executed
    }

    [Fact]
    public void Local_turns_get_the_slim_prompt_with_only_the_picked_tools_cards_and_claude_keeps_the_full_one()
    {
        var local = new Scripted(true, Text("ok"));
        var (lb, _, m1) = Make(local);
        using var d1 = m1;
        lb.ConverseAsync("hi").Wait();
        Assert.Contains("LISTS (manage_list)", local.SystemPrompts[0]);
        Assert.DoesNotContain("SCHEDULE (manage_schedule)", local.SystemPrompts[0]);
        Assert.True(local.SystemPrompts[0].Length < Personality.SystemPrompt.Length / 4);

        var claude = new Scripted(false, Text("ok"));
        var (cb, _, m2) = Make(claude);
        using var d2 = m2;
        cb.ConverseAsync("hi").Wait();
        Assert.StartsWith(Personality.SystemPrompt[..60], claude.SystemPrompts[0]);
    }

    [Fact]
    public void Local_history_is_a_short_window_cut_at_a_user_turn()
    {
        // u a u a … with a tool pair in the middle — the window must start on plain user text.
        var msgs = new List<(string Role, bool User)>();
        for (var i = 0; i < 12; i++) { msgs.Add(("user", true)); msgs.Add(("assistant", false)); }
        msgs.Insert(15, ("user-toolresult", false));
        var window = Brain.LocalWindowOf(msgs, m => m.User, max: 10);
        Assert.True(window.Count <= 10);
        Assert.True(window[0].User);
    }

    [Theory]
    [InlineData("I'll note that you work Fridays 9-5.", true)]
    [InlineData("Done. Your dentist appointment is now set for 2:30.", true)]
    [InlineData("Got it.", true)]
    [InlineData("Wall mode is on.", true)]            // live 2026-10-28: model fabricated this with no tool call
    [InlineData("Do not disturb is now off.", true)]
    [InlineData("It's 72 and sunny.", false)]
    [InlineData("Which day did you mean?", false)]
    public void Claims_of_action_are_recognised(string text, bool claims) => Assert.Equal(claims, LocalGuard.ClaimsAction(text));

    [Theory]
    [InlineData("turn on wall mode", true)]
    [InlineData("wall mode on", true)]
    [InlineData("turn off the wall", false)]
    [InlineData("wall mode off", false)]
    [InlineData("put the wall up", true)]
    public void Wall_mode_toggle_is_a_deterministic_router_route_that_cannot_fabricate(string say, bool wantOn)
    {
        // The callback reports the REAL resulting state; the ack must reflect it, never claim success blindly.
        bool? gotArg = null;
        var router = new LocalIntentRouter(
            new AppResolver(), new SetVolumeTool(), new MediaControlTool(), new SystemStatsTool(new HardwareMonitor()),
            setWall: on => { gotArg = on; return on; }); // pretend the wall really came up / went down
        Assert.True(router.TryMatch(say, out var reply));
        Assert.Equal(wantOn, gotArg);
        Assert.Contains("Wall", reply, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("turn on hand mode", true)]
    [InlineData("hand mode on", true)]
    [InlineData("hand mode off", false)]   // live 2026-10-30: reached the model, which claimed "off" with no tool call
    [InlineData("turn off hand mode", false)]
    public void Hand_mode_toggle_is_deterministic_and_on_is_just_an_ack(string say, bool wantOn)
    {
        bool? gotArg = null;
        var router = new LocalIntentRouter(
            new AppResolver(), new SetVolumeTool(), new MediaControlTool(), new SystemStatsTool(new HardwareMonitor()),
            handMode: on => gotArg = on);
        Assert.True(router.TryMatch(say, out var reply));
        Assert.Equal(wantOn, gotArg);
        Assert.Equal(wantOn ? "Hand mode on." : "Hand mode off.", reply); // no gesture tutorial (Zach, 2026-10-30)
    }

    [Fact]
    public void Wall_on_that_doesnt_actually_come_up_says_so_instead_of_claiming_success()
    {
        var router = new LocalIntentRouter(
            new AppResolver(), new SetVolumeTool(), new MediaControlTool(), new SystemStatsTool(new HardwareMonitor()),
            setWall: _ => false); // projector didn't come up
        Assert.True(router.TryMatch("turn on wall mode", out var reply));
        Assert.Contains("no projector screen", reply);
    }

    private sealed class SearchTool : ITool
    {
        public int Runs;
        public string Name => "web_search";
        public string Description => "search";
        public object InputSchema => new { type = "object", properties = new { query = new { type = "string" } }, required = new[] { "query" } };
        public Task<string> ExecuteAsync(JsonElement input) { Runs++; return Task.FromResult("1. Trick or treat 6-8pm — city.gov"); }
    }

    [Fact]
    public void I_dont_have_that_information_is_pushed_into_a_web_search()
    {
        // Live 2026-10-30: "do you know what time trick or treating starts in Winchester" → "I don't have that
        // information", twice, with no search. The shrug must become a search + a real answer.
        var client = new Scripted(true, Text("I don't have that information."),
            Call("web_search", new { query = "Winchester KY trick or treat hours" }), Text("6 to 8pm, per city.gov."));
        var mem = new MemoryStore(Path.Combine(_dir, $"m{Guid.NewGuid():N}.db"));
        using var _ = mem;
        var tools = new ToolRegistry(mem);
        var search = new SearchTool();
        tools.Register(search);
        var brain = new Brain(client, tools, new SpendGuard(new UsageLogger(_dir)), memory: mem, toolPicker: new Picks("web_search"));
        Assert.Equal("6 to 8pm, per city.gov.", brain.ConverseAsync("do you know what time trick or treating starts in Winchester Kentucky").Result);
        Assert.Equal(1, search.Runs);
    }

    [Theory]
    [InlineData("when does trick or treating start", "I don't have that information.", true)]
    [InlineData("who won the game last night", "I'm not sure.", true)]
    [InlineData("what's my dog's name", "I don't know — you haven't told me.", false)] // about him → memory, not the web
    [InlineData("when does the parade start", "It starts at 6pm.", false)]
    [InlineData("when is the super bowl", "The Super Bowl is not on your calendar.", true)]  // live 2026-10-30
    [InlineData("when is my dentist", "Your dentist is not on your calendar.", false)]
    public void A_shrug_is_only_a_missed_search_for_outside_world_questions(string say, string reply, bool expect) =>
        Assert.Equal(expect, LocalGuard.ShouldHaveSearched(say, reply));

    [Theory]
    [InlineData("can you search the web for that information")]
    [InlineData("look up when trick or treating starts")]
    [InlineData("do you know what time trick or treating starts in winchester")]
    [InlineData("can you find the information on when trick or treating starts")]
    [InlineData("when is the super bowl")]
    public void Search_phrasings_reach_web_search(string say) => Assert.Contains("web_search", ToolTriggers.Hits(say).Keys);

    [Theory]
    [InlineData("what time is it")]
    [InlineData("when is my dentist appointment")]
    public void Clock_and_schedule_questions_dont_trigger_a_search(string say) =>
        Assert.DoesNotContain("web_search", ToolTriggers.Hits(say).Keys);

    [Fact]
    public void Validator_names_the_exact_fix()
    {
        var tool = new ListTool();
        Assert.Null(LocalGuard.Validate(tool, El(new { action = "add", item = "x" })));
        Assert.Contains("must be one of: add, read", LocalGuard.Validate(tool, El(new { action = "update" })));
        Assert.Contains("missing required 'action'", LocalGuard.Validate(tool, El(new { item = "x" })));
    }

    [Theory]
    [InlineData("add dentist appointment tuesday at 3pm", "manage_schedule")]
    [InlineData("change the dentist to 2:30", "manage_schedule")]
    [InlineData("I work friday from 9 to 5", "manage_schedule")]
    [InlineData("add eggs to my grocery list", "manage_list")]
    [InlineData("remind me to call the vet at 3pm", "set_reminder")]
    [InlineData("is it going to rain tomorrow", "get_weather")]
    [InlineData("open netflix on the tv", "control_tv")]
    [InlineData("let's stream", "enter_stream_mode")]
    [InlineData("what's on my screen", "look_at_screen")]
    [InlineData("open the trick or treat times page for winchester", "open_url")]
    [InlineData("open the trick or treat times page for winchester", "web_search")]
    public void Trigger_phrases_guarantee_the_obvious_tool(string say, string tool) =>
        Assert.Contains(tool, ToolTriggers.Hits(say).Keys);
}

/// <summary>"localhost" → IPv6 first on Windows → +2s per new Ollama connection and 1s health polls that always
/// failed (a reboot looked like Ollama took minutes to start). Every Ollama URL must end up on 127.0.0.1.</summary>
public class OllamaUrlTests
{
    [Theory]
    [InlineData("http://localhost:11434", "http://127.0.0.1:11434")]
    [InlineData("http://LOCALHOST:11434/", "http://127.0.0.1:11434")]
    [InlineData("http://127.0.0.1:11434", "http://127.0.0.1:11434")]
    [InlineData("http://192.168.1.20:11434", "http://192.168.1.20:11434")]
    [InlineData(null, "http://127.0.0.1:11434")]
    [InlineData("not a url", "http://127.0.0.1:11434")]
    public void Normalizes_to_ipv4(string? input, string expected) =>
        Assert.Equal(expected, Aegis.Core.Api.OllamaUrl.Normalize(input));

    [Fact]
    public void The_default_is_never_localhost() =>
        Assert.DoesNotContain("localhost", Aegis.Core.Api.OllamaUrl.Default);
}
