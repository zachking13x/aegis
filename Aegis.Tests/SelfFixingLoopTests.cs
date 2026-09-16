using System.Text.Json;
using Aegis.Core;
using Aegis.Core.Api;
using Aegis.Core.Memory;
using Aegis.Core.Tools;
using Xunit;

#pragma warning disable xUnit1031 // .Result in a test is fine

namespace Aegis.Tests;

/// <summary>
/// The self-fixing loop (Brain): when a LOCAL turn genuinely fails (spirals, or all its tool calls error),
/// AEGIS retries the SAME request once on Claude as a last resort, logs the issue, and — on success — saves a
/// lesson with the working tool path so the local model needs Claude less next time. It must NOT fire when
/// Claude is the active brain, nor on a normal clarifying question.
/// </summary>
public class SelfFixingLoopTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"aegis-selffix-{Guid.NewGuid():N}");
    private readonly string _db;

    public SelfFixingLoopTests()
    {
        Directory.CreateDirectory(_dir);
        _db = Path.Combine(_dir, "memory.db");
    }

    // ---- fakes ----

    private static JsonElement El(object o) => JsonSerializer.SerializeToElement(o);
    private static ApiResponse Text(string t) =>
        new() { StopReason = "end_turn", Content = { El(new { type = "text", text = t }) } };
    private static ApiResponse ToolUse(string name, object input) =>
        new() { StopReason = "tool_use", Content = { El(new { type = "tool_use", id = "t" + Guid.NewGuid().ToString("N")[..6], name, input }) } };

    private sealed class FakeClient(bool isLocal, ApiResponse fallbackResponse, IEnumerable<ApiResponse>? scripted = null) : IModelClient
    {
        private readonly Queue<ApiResponse> _q = new(scripted ?? []);
        public string Label => isLocal ? "local" : "claude";
        public bool IsLocal => isLocal;
        public int Calls { get; private set; }
        public Task<ApiResponse> SendAsync(object req, CancellationToken ct = default)
        {
            Calls++;
            return Task.FromResult(_q.Count > 0 ? _q.Dequeue() : fallbackResponse);
        }
        public Task<ApiResponse> SendStreamingAsync(object req, Func<string, Task> onDelta, CancellationToken ct = default)
            => SendAsync(req, ct);
    }

    private sealed class NoopTool : ITool
    {
        public string Name => "noop";
        public string Description => "does nothing, succeeds";
        public object InputSchema => new { type = "object", properties = new { } };
        public Task<string> ExecuteAsync(JsonElement input) => Task.FromResult("ok");
    }

    private Brain Build(IModelClient local, IModelClient claude, MemoryStore mem)
    {
        var usage = new UsageLogger(_dir);
        var guard = new SpendGuard(usage);
        var tools = new ToolRegistry(mem);
        tools.Register(new NoopTool());
        return new Brain(local, tools, guard, appResolver: null, memory: mem,
            liveContext: null, usage: usage, conversation: null, screenSession: null,
            retriever: null, fallback: claude);
    }

    // ---- tests ----

    [Fact]
    public void Local_spiral_is_rescued_on_Claude_and_a_lesson_is_learned()
    {
        using var mem = new MemoryStore(_db);
        // Local always asks for a tool that doesn't exist → every hop errors → spiral.
        var local = new FakeClient(isLocal: true, fallbackResponse: ToolUse("ghost_tool", new { }));
        // Claude calls a real tool once, then answers → clean 1-tool path → a lesson.
        var claude = new FakeClient(isLocal: false, fallbackResponse: Text("done"),
            scripted: new[] { ToolUse("noop", new { }), Text("Handled it via Claude.") });

        var reply = Build(local, claude, mem).ConverseAsync("open my dashboard").Result;

        Assert.Equal("Handled it via Claude.", reply);
        Assert.True(claude.Calls >= 2, "Claude rescue should have run");
        var issues = mem.GetIssues();
        Assert.Single(issues);
        Assert.True(issues[0].Resolved);
        Assert.Contains(mem.GetCorrections(), c => c.Lesson.Contains("noop"));
    }

    [Fact]
    public void All_tools_erroring_also_triggers_a_rescue()
    {
        using var mem = new MemoryStore(_db);
        // Local: one erroring tool call, then it gives up with prose (not a spiral, but it struggled).
        var local = new FakeClient(isLocal: true, fallbackResponse: Text("I couldn't do that."),
            scripted: new[] { ToolUse("ghost_tool", new { }), Text("I couldn't do that.") });
        var claude = new FakeClient(isLocal: false, fallbackResponse: Text("Claude got it."));

        var reply = Build(local, claude, mem).ConverseAsync("change my schedule").Result;

        Assert.Equal("Claude got it.", reply);
        Assert.True(claude.Calls >= 1);
        Assert.True(mem.GetIssues()[0].Resolved);
    }

    [Fact]
    public void No_rescue_when_Claude_is_the_active_brain()
    {
        using var mem = new MemoryStore(_db);
        // Active brain is Claude (not local); it spirals. There is no better fallback, so no retry.
        var spiralingClaude = new FakeClient(isLocal: false, fallbackResponse: ToolUse("ghost_tool", new { }));
        var fallback = new FakeClient(isLocal: false, fallbackResponse: Text("should not be called"));

        var reply = Build(spiralingClaude, fallback, mem).ConverseAsync("do a thing").Result;

        Assert.Contains("spiraled", reply);          // the honest spiral message
        Assert.Equal(0, fallback.Calls);             // fallback never invoked when active brain isn't local
    }

    [Fact]
    public void A_normal_clarifying_question_is_not_treated_as_a_failure()
    {
        using var mem = new MemoryStore(_db);
        // Local answers with a plain question, no tools — a legitimate turn, not a struggle.
        var local = new FakeClient(isLocal: true, fallbackResponse: Text("Which list did you mean?"));
        var claude = new FakeClient(isLocal: false, fallbackResponse: Text("should not be called"));

        var reply = Build(local, claude, mem).ConverseAsync("add it to the list").Result;

        Assert.Equal("Which list did you mean?", reply);
        Assert.Equal(0, claude.Calls);               // no rescue
        Assert.Equal(0, mem.IssueCount());           // nothing logged
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }
}
