using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using Aegis.Core;
using Aegis.Core.Api;
using Aegis.Core.Memory;
using Aegis.Core.Routing;
using Aegis.Core.Tools;

/// <summary>
/// Local-brain eval harness (Phase 1): runs the REAL Brain against an Ollama model over a fixed command set and
/// scores what it does. Every tool is a DRY-RUN stand-in built from tool-catalog.json (same names, descriptions,
/// schemas as the live app) that records the call and returns a canned success — nothing launches, edits, sends or
/// deletes. Each command gets a FRESH Brain (no history bleed) on a throwaway COPY of memory.db (real lessons/aliases
/// in the prompt, zero writes to the real one). Models are picked by these numbers, not by blog posts.
///
///   dotnet run --project Aegis.Console -- --eval-local qwen3.5:9b [--tools core|all|picker] [--set path]
///       [--limit N] [--only cat] [--think false|low] [--ctx 16384] [--out results.json]
/// </summary>
static class LocalEval
{
    sealed record Item(string Id, string Cat, string Say, string[] Expect, Dictionary<string, string>? Args, string? Note);
    sealed record Call(string Tool, string Args);
    sealed record Result(string Id, string Cat, string Say, bool Pass, string Verdict, string? FirstTool, string? FirstArgs,
                         string[] AllTools, string Reply, long Ms, long PromptTokens);

    // Claims of a completed action. With no tool call behind them, that's the Sept failure: "Added!" and nothing happened.
    static readonly Regex Claims = new(@"\b(added|done|opened|launched|saved|scheduled|set (it|a|the|your)|turned|created|started|closed|sent|removed|updated|playing|i've|i have|i'll|i will|noted|got it|on it|now set)\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static async Task RunAsync(string[] args)
    {
        string Opt(string name, string def) { var i = Array.IndexOf(args, name); return i >= 0 && i + 1 < args.Length ? args[i + 1] : def; }
        var model = args[0];
        var toolsMode = Opt("--tools", "picker");
        var setPath = Opt("--set", Path.Combine(AppContext.BaseDirectory, "eval", "local-eval.jsonl"));
        var limit = int.Parse(Opt("--limit", "100000"));
        var only = Opt("--only", "");
        var think = Opt("--think", "false");
        var ctx = int.Parse(Opt("--ctx", "16384"));
        var outPath = Opt("--out", Path.Combine(Path.GetTempPath(), $"aegis-eval-{model.Replace(':', '_')}-{toolsMode}.json"));

        var catalogPath = Path.Combine(AegisPaths.DataDir, ToolCatalog.FileName);
        if (!File.Exists(catalogPath)) { Console.WriteLine($"No {catalogPath} — launch Marvin once so it writes the tool catalog."); return; }
        var catalog = ToolCatalog.Read(catalogPath);

        var items = File.ReadLines(setPath).Where(l => l.Trim().Length > 0 && !l.TrimStart().StartsWith("//"))
            .Select(l => JsonSerializer.Deserialize<Item>(l, new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!)
            .Where(i => only.Length == 0 || i.Cat == only).Take(limit).ToList();

        // Throwaway copy of the real memory so prompts carry real lessons/aliases but nothing is ever written back.
        var memCopy = Path.Combine(Path.GetTempPath(), $"aegis-eval-mem-{Guid.NewGuid():N}.db");
        File.Copy(Path.Combine(AegisPaths.DataDir, "memory.db"), memCopy);
        using var memory = new MemoryStore(memCopy);
        var usage = new UsageLogger(Path.GetTempPath());
        var guard = new SpendGuard(usage);
        var resolver = new AppResolver();
        var ollama = new CountingClient(new OllamaClient(new OllamaOptions(model, ContextTokens: ctx, Think: think == "default" ? null : think)));

        Console.WriteLine($"Eval: {model} · tools={toolsMode} · {items.Count} commands · think={think} · ctx={ctx}");
        Console.WriteLine("(warming the model…)");
        try { await ollama.SendAsync(new { max_tokens = 1, messages = new[] { new { role = "user", content = "hi" } } }); }
        catch (Exception ex) { Console.WriteLine("Model unavailable: " + ex.Message); return; }

        // One picker for the run (it embeds the 97 tools once, then just the query per command).
        var picker = toolsMode switch
        {
            "all" => (IToolPicker)new AllToolsPicker(),
            "core" => null, // Brain's static curated set — the September baseline
            _ => ToolPickers.Default(),
        };

        var results = new List<Result>();
        foreach (var item in items)
        {
            var log = new List<Call>();
            var registry = new ToolRegistry();
            foreach (var e in catalog) registry.Register(new DryRunTool(e, log));
            var brain = new Brain(ollama, registry, guard, resolver, memory, toolPicker: picker);

            ollama.Reset();
            var sw = Stopwatch.StartNew();
            string reply;
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(180));
                reply = await brain.ConverseAsync(item.Say, cts.Token);
            }
            catch (Exception ex) { reply = "[ERROR] " + ex.Message; }
            sw.Stop();

            var r = Score(item, log, reply, sw.ElapsedMilliseconds, ollama.PromptTokens);
            results.Add(r);
            Console.WriteLine($"{(r.Pass ? "PASS" : "FAIL")} {r.Ms,6}ms  {item.Id,-14} {r.Verdict,-22} {Short(item.Say, 48),-48} → {r.FirstTool ?? "(no tool)"}");
        }

        Report(model, toolsMode, results);
        File.WriteAllText(outPath, JsonSerializer.Serialize(results, new JsonSerializerOptions { WriteIndented = true }));
        Console.WriteLine($"\nDetails: {outPath}");
        try { memory.Dispose(); File.Delete(memCopy); } catch { }
    }

    static Result Score(Item item, List<Call> log, string reply, long ms, long promptTokens)
    {
        var first = log.FirstOrDefault();
        var all = log.Select(c => c.Tool).ToArray();
        string verdict;
        bool pass;

        if (reply.StartsWith("[ERROR]")) (pass, verdict) = (false, "error");
        // "none" alongside tools = asking a clarifying question is also right (e.g. "add something to my schedule").
        else if (first is null && item.Expect.Contains("none")) (pass, verdict) = (true, "ok (asked)");
        else if (item.Expect.Length == 0)
            (pass, verdict) = first is null ? (true, "ok (no tool)") : (false, "unwanted tool");
        else if (first is null)
            (pass, verdict) = (false, Claims.IsMatch(reply) ? "FAKE COMPLETION" : "no tool");
        else if (!item.Expect.Contains(first.Tool))
            (pass, verdict) = (false, "wrong tool");
        else if (!ArgsMatch(item.Args, first.Args))
            (pass, verdict) = (false, "wrong args");
        else (pass, verdict) = (true, "ok");

        return new Result(item.Id, item.Cat, item.Say, pass, verdict, first?.Tool, first?.Args, all, reply, ms, promptTokens);
    }

    // Each expected arg must be present and CONTAIN the expected text (case-insensitive); "*" = just present.
    static bool ArgsMatch(Dictionary<string, string>? expected, string actualJson)
    {
        if (expected is null || expected.Count == 0) return true;
        using var doc = JsonDocument.Parse(actualJson);
        foreach (var (key, want) in expected)
        {
            if (!doc.RootElement.TryGetProperty(key, out var v)) return false;
            if (want == "*") continue;
            var got = v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : v.GetRawText();
            if (!got.Contains(want, StringComparison.OrdinalIgnoreCase)) return false;
        }
        return true;
    }

    static void Report(string model, string mode, List<Result> rs)
    {
        Console.WriteLine($"\n==== {model} · tools={mode} ====");
        Console.WriteLine($"PASS {rs.Count(r => r.Pass)}/{rs.Count} = {100.0 * rs.Count(r => r.Pass) / Math.Max(1, rs.Count):F1}%");
        foreach (var g in rs.GroupBy(r => r.Verdict).OrderByDescending(g => g.Count()))
            Console.WriteLine($"  {g.Key,-22} {g.Count()}");
        var ms = rs.Select(r => r.Ms).OrderBy(x => x).ToList();
        Console.WriteLine($"latency p50 {ms[ms.Count / 2]}ms · p90 {ms[(int)(ms.Count * 0.9)]}ms · avg prompt {rs.Average(r => r.PromptTokens):F0} tokens");
        Console.WriteLine("by category:");
        foreach (var g in rs.GroupBy(r => r.Cat).OrderBy(g => g.Key))
            Console.WriteLine($"  {g.Key,-14} {g.Count(r => r.Pass),3}/{g.Count(),-3} {100.0 * g.Count(r => r.Pass) / g.Count(),5:F0}%");
    }

    static string Short(string s, int n) => s.Length <= n ? s : s[..(n - 1)] + "…";

    /// <summary>A tool with the real name/description/schema that records the call and does nothing.</summary>
    sealed class DryRunTool(ToolCatalog.Entry e, List<Call> log) : ITool
    {
        public string Name => e.Name;
        public string Description => e.Description;
        public object InputSchema => e.InputSchema;
        public Task<string> ExecuteAsync(JsonElement input)
        {
            log.Add(new Call(e.Name, input.GetRawText()));
            return Task.FromResult($"OK — {e.Name} completed.");
        }
    }

    sealed class AllToolsPicker : IToolPicker
    {
        public Task<IReadOnlySet<string>> PickAsync(string utterance, IReadOnlyList<ITool> all, CancellationToken ct) =>
            Task.FromResult<IReadOnlySet<string>>(all.Select(t => t.Name).ToHashSet());
    }

    /// <summary>Captures the prompt size of each call so the report shows how much the model had to read.</summary>
    sealed class CountingClient(OllamaClient inner) : IModelClient
    {
        public long PromptTokens { get; private set; }
        public void Reset() => PromptTokens = 0;
        public string Label => inner.Label;
        public bool IsLocal => true;
        public async Task<ApiResponse> SendAsync(object body, CancellationToken ct = default)
        { var r = await inner.SendAsync(body, ct); PromptTokens = Math.Max(PromptTokens, r.Usage.InputTokens); return r; }
        public async Task<ApiResponse> SendStreamingAsync(object body, Func<string, Task> d, CancellationToken ct = default)
        { var r = await inner.SendStreamingAsync(body, d, ct); PromptTokens = Math.Max(PromptTokens, r.Usage.InputTokens); return r; }
    }
}
