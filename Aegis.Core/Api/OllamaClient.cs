using System.Text;
using System.Text.Json;

namespace Aegis.Core.Api;

/// <summary>
/// Local, free brain via Ollama (127.0.0.1:11434). The Brain speaks Anthropic's request shape; this client
/// TRANSLATES it to Ollama's /api/chat (OpenAI-style messages + function tools) and the reply back into an
/// <see cref="ApiResponse"/> with the same content blocks (text + tool_use), so the Brain's tool loop is unchanged.
/// Anthropic-only bits are dropped (the web_search SERVER tool, thinking). Restored from the Sept 2026 version
/// (git cf15505^) with the fixes that version lacked: REAL streaming (voice used to wait for the whole reply),
/// tool results labelled with their tool name, think off by default (latency), explicit context + keep-alive.
/// </summary>
public sealed class OllamaClient : IModelClient
{
    private readonly HttpClient _http;
    private readonly Uri _endpoint;
    private readonly OllamaOptions _opt;

    public OllamaClient(OllamaOptions options) : this(options, new HttpClientHandler()) { }

    // Tests pass a fake handler to drive streaming without a real Ollama.
    internal OllamaClient(OllamaOptions options, HttpMessageHandler handler)
    {
        _opt = options;
        _endpoint = new Uri(new Uri(OllamaUrl.Normalize(options.BaseUrl)), "/api/chat");
        _http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(300) }; // first load of a model can be slow
    }

    public OllamaClient(string model, string baseUrl = OllamaUrl.Default) : this(new OllamaOptions(model, baseUrl)) { }

    public string Model => _opt.Model;
    public string Label => "Ollama (" + _opt.Model + ")";
    public bool IsLocal => true;

    public async Task<ApiResponse> SendAsync(object requestBody, CancellationToken ct = default)
    {
        using var resp = await PostAsync(requestBody, stream: false, HttpCompletionOption.ResponseContentRead, ct);
        return FromOllamaResponse(await resp.Content.ReadAsStringAsync(ct));
    }

    /// <summary>Streams text as it's generated (so TTS starts speaking at once) and assembles tool calls, which
    /// Ollama delivers complete in a chunk. Text that LOOKS like a JSON tool call is held back, not spoken — some
    /// models print the call as content, and it must become a tool_use, never a sentence read aloud.</summary>
    public async Task<ApiResponse> SendStreamingAsync(object requestBody, Func<string, Task> onTextDelta, CancellationToken ct = default)
    {
        using var resp = await PostAsync(requestBody, stream: true, HttpCompletionOption.ResponseHeadersRead, ct);
        await using var stream = await resp.Content.ReadAsStreamAsync(ct);
        using var reader = new StreamReader(stream);

        var text = new StringBuilder();
        var calls = new List<JsonElement>();
        var held = false;      // decided on the first non-space character: '{' or '`' → maybe a text tool call
        var decided = false;
        JsonElement last = default;

        while (await reader.ReadLineAsync(ct) is { } line)
        {
            if (line.Length == 0) continue;
            using var doc = JsonDocument.Parse(line);
            var root = doc.RootElement;
            if (root.TryGetProperty("error", out var err))
                throw new AnthropicApiException(500, "Ollama: " + err.GetString());
            last = root.Clone();
            if (!root.TryGetProperty("message", out var msg)) continue;

            if (msg.TryGetProperty("tool_calls", out var tc) && tc.ValueKind == JsonValueKind.Array)
                foreach (var c in tc.EnumerateArray()) calls.Add(c.Clone());

            var delta = msg.TryGetProperty("content", out var cEl) ? cEl.GetString() ?? "" : "";
            if (delta.Length == 0) continue;
            text.Append(delta);
            if (!decided)
            {
                var trimmed = text.ToString().TrimStart();
                if (trimmed.Length == 0) continue;
                decided = true;
                held = trimmed[0] is '{' or '`';
                if (!held) await onTextDelta(text.ToString());
                continue;
            }
            if (!held) await onTextDelta(delta);
        }

        var result = Assemble(text.ToString(), calls, last);
        // Held text that turned out NOT to be a tool call is real prose — speak it now.
        if (held && result.StopReason != "tool_use" && text.Length > 0) await onTextDelta(text.ToString());
        return result;
    }

    private async Task<HttpResponseMessage> PostAsync(object requestBody, bool stream, HttpCompletionOption completion, CancellationToken ct)
    {
        var json = ToOllamaRequest(requestBody, _opt, stream);
        using var request = new HttpRequestMessage(HttpMethod.Post, _endpoint)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        };
        HttpResponseMessage resp;
        try { resp = await _http.SendAsync(request, completion, ct); }
        catch (HttpRequestException ex)
        {
            throw new AnthropicApiException(0, $"Ollama isn't reachable at {_endpoint.Host}:{_endpoint.Port} — is it running? ({ex.Message})");
        }
        if (resp.IsSuccessStatusCode) return resp;
        var body = await resp.Content.ReadAsStringAsync(ct);
        var status = (int)resp.StatusCode;
        resp.Dispose();
        throw new AnthropicApiException(status, ExtractError(body, _opt.Model));
    }

    // ---- translation: Anthropic request shape -> Ollama /api/chat ----

    internal static string ToOllamaRequest(object anthropicRequest, string model, bool stream) =>
        ToOllamaRequest(anthropicRequest, new OllamaOptions(model), stream);

    internal static string ToOllamaRequest(object anthropicRequest, OllamaOptions opt, bool stream)
    {
        using var doc = JsonDocument.Parse(JsonSerializer.Serialize(anthropicRequest));
        var root = doc.RootElement;

        var messages = new List<object>();

        // Anthropic "system" is an array of text blocks (or a string) -> one system message.
        if (root.TryGetProperty("system", out var system))
        {
            var sysText = system.ValueKind == JsonValueKind.String
                ? system.GetString() ?? ""
                : string.Concat(system.EnumerateArray()
                    .Where(b => b.TryGetProperty("text", out _))
                    .Select(b => b.GetProperty("text").GetString() + "\n"));
            if (sysText.Length > 0) messages.Add(new { role = "system", content = sysText });
        }

        // tool_use id → tool name, so each tool result can say which tool it answers (small models lose track
        // of WHICH result is which when several come back unlabelled).
        var toolNames = new Dictionary<string, string>(StringComparer.Ordinal);
        if (root.TryGetProperty("messages", out var msgs))
            foreach (var m in msgs.EnumerateArray())
                TranslateMessage(m, messages, toolNames);

        var tools = new List<object>();
        if (root.TryGetProperty("tools", out var toolsEl) && toolsEl.ValueKind == JsonValueKind.Array)
            foreach (var t in toolsEl.EnumerateArray())
            {
                // Only real client tools have an input_schema. Skip Anthropic SERVER tools (web_search etc.).
                if (!t.TryGetProperty("input_schema", out var schema)) continue;
                tools.Add(new
                {
                    type = "function",
                    function = new
                    {
                        name = t.GetProperty("name").GetString(),
                        description = t.TryGetProperty("description", out var d) ? d.GetString() ?? "" : "",
                        parameters = JsonSerializer.Deserialize<JsonElement>(schema.GetRawText()),
                    },
                });
            }

        var options = new Dictionary<string, object> { ["num_ctx"] = opt.ContextTokens, ["temperature"] = opt.Temperature };
        if (root.TryGetProperty("max_tokens", out var mt) && mt.TryGetInt32(out var maxTok)) options["num_predict"] = maxTok;

        var req = new Dictionary<string, object>
        {
            ["model"] = opt.Model,
            ["messages"] = messages,
            ["stream"] = stream,
            ["options"] = options,
            ["keep_alive"] = opt.KeepAlive,
        };
        if (tools.Count > 0) req["tools"] = tools;
        // "false"/"true" → bool; "low|medium|high" (gpt-oss) → string; null → model default.
        if (opt.Think is { } think)
            req["think"] = bool.TryParse(think, out var b) ? b : think;

        return JsonSerializer.Serialize(req);
    }

    private static void TranslateMessage(JsonElement m, List<object> outMessages, Dictionary<string, string> toolNames)
    {
        var role = m.GetProperty("role").GetString() ?? "user";
        var content = m.GetProperty("content");

        if (content.ValueKind == JsonValueKind.String)
        {
            outMessages.Add(new { role, content = content.GetString() ?? "" });
            return;
        }

        var text = new StringBuilder();
        var toolCalls = new List<object>();
        var toolResults = new List<(string Content, string Name)>();

        foreach (var block in content.EnumerateArray())
        {
            var type = block.TryGetProperty("type", out var t) ? t.GetString() : null;
            switch (type)
            {
                case "text":
                    text.Append(block.GetProperty("text").GetString());
                    break;
                case "tool_use":
                {
                    var name = block.GetProperty("name").GetString() ?? "";
                    if (block.TryGetProperty("id", out var id) && id.GetString() is { } idStr) toolNames[idStr] = name;
                    toolCalls.Add(new
                    {
                        function = new
                        {
                            name,
                            arguments = block.TryGetProperty("input", out var input)
                                ? JsonSerializer.Deserialize<JsonElement>(input.GetRawText())
                                : JsonSerializer.Deserialize<JsonElement>("{}"),
                        },
                    });
                    break;
                }
                case "tool_result":
                {
                    var rc = block.TryGetProperty("content", out var c)
                        ? (c.ValueKind == JsonValueKind.String ? c.GetString() ?? "" : c.GetRawText())
                        : "";
                    var forId = block.TryGetProperty("tool_use_id", out var tid) ? tid.GetString() ?? "" : "";
                    toolResults.Add((rc, toolNames.TryGetValue(forId, out var n) ? n : ""));
                    break;
                }
            }
        }

        if (role == "assistant")
        {
            if (toolCalls.Count > 0)
                outMessages.Add(new { role = "assistant", content = text.ToString(), tool_calls = toolCalls });
            else
                outMessages.Add(new { role = "assistant", content = text.ToString() });
        }
        else if (toolResults.Count > 0)
            foreach (var (rc, name) in toolResults)
                outMessages.Add(name.Length > 0 ? new { role = "tool", content = rc, tool_name = name } : (object)new { role = "tool", content = rc });
        else if (text.Length > 0)
            outMessages.Add(new { role = "user", content = text.ToString() });
    }

    // ---- translation: Ollama response -> ApiResponse (Anthropic content blocks) ----

    internal static ApiResponse FromOllamaResponse(string body)
    {
        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;
        var message = root.GetProperty("message");
        var text = message.TryGetProperty("content", out var c) ? c.GetString() ?? "" : "";
        var calls = message.TryGetProperty("tool_calls", out var tc) && tc.ValueKind == JsonValueKind.Array
            ? tc.EnumerateArray().Select(x => x.Clone()).ToList()
            : [];
        return Assemble(text, calls, root);
    }

    private static ApiResponse Assemble(string text, List<JsonElement> calls, JsonElement final)
    {
        var blocks = new List<JsonElement>();
        if (!string.IsNullOrWhiteSpace(text)) blocks.Add(Block(new { type = "text", text }));

        var hasTools = false;
        var i = 0;
        foreach (var call in calls)
        {
            if (!call.TryGetProperty("function", out var fn)) continue;
            var name = fn.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
            blocks.Add(Block(new { type = "tool_use", id = $"ollama_{i++}", name, input = Args(fn) }));
            hasTools = true;
        }

        // Some models (esp. coder/small ones) emit the tool call as TEXT instead of a structured tool_calls
        // entry. If the content IS a JSON {name, arguments} object, honor it so the tool still runs.
        if (!hasTools && TryParseTextToolCall(text) is { } textCall)
        {
            blocks.Clear(); // the content WAS the call, not prose
            blocks.Add(Block(new { type = "tool_use", id = "ollama_0", name = textCall.Name, input = textCall.Args }));
            hasTools = true;
        }

        // An assistant turn must carry content; if Ollama returned nothing usable, add an empty text block.
        if (blocks.Count == 0) blocks.Add(Block(new { type = "text", text = "" }));

        var usage = new ApiUsage();
        if (final.ValueKind == JsonValueKind.Object)
        {
            if (final.TryGetProperty("prompt_eval_count", out var pe) && pe.TryGetInt64(out var pin)) usage.InputTokens = pin;
            if (final.TryGetProperty("eval_count", out var ec) && ec.TryGetInt64(out var eout)) usage.OutputTokens = eout;
        }

        return new ApiResponse
        {
            Content = blocks,
            StopReason = hasTools ? "tool_use" : "end_turn",
            Model = final.ValueKind == JsonValueKind.Object && final.TryGetProperty("model", out var md) ? md.GetString() ?? "" : "",
            Usage = usage,
        };
    }

    // Arguments normally arrive as an object; a few models send a JSON STRING of the object — accept both.
    private static JsonElement Args(JsonElement fn)
    {
        if (!fn.TryGetProperty("arguments", out var a)) return JsonSerializer.Deserialize<JsonElement>("{}");
        if (a.ValueKind == JsonValueKind.String)
        {
            try { return JsonSerializer.Deserialize<JsonElement>(a.GetString() ?? "{}"); }
            catch (JsonException) { return JsonSerializer.Deserialize<JsonElement>("{}"); }
        }
        return a.Clone();
    }

    private static JsonElement Block(object o) => JsonSerializer.SerializeToElement(o);

    // A tool call emitted as text: a bare JSON object {"name": "...", "arguments": {...}} (or "parameters"),
    // optionally wrapped in a ```json fence. Null if the text isn't exactly that.
    internal static (string Name, JsonElement Args)? TryParseTextToolCall(string text)
    {
        var t = (text ?? "").Trim();
        if (t.StartsWith("```"))
        {
            var nl = t.IndexOf('\n');
            if (nl > 0) t = t[(nl + 1)..];
            if (t.EndsWith("```")) t = t[..^3];
            t = t.Trim();
        }
        if (t.Length < 2 || t[0] != '{' || t[^1] != '}') return null;
        try
        {
            using var doc = JsonDocument.Parse(t);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;
            if (!root.TryGetProperty("name", out var n) || n.ValueKind != JsonValueKind.String) return null;
            var name = n.GetString()!;
            JsonElement args;
            if (root.TryGetProperty("arguments", out var a) && a.ValueKind == JsonValueKind.Object) args = a.Clone();
            else if (root.TryGetProperty("parameters", out var p) && p.ValueKind == JsonValueKind.Object) args = p.Clone();
            else args = JsonSerializer.Deserialize<JsonElement>("{}");
            return (name, args);
        }
        catch (JsonException) { return null; }
    }

    private static string ExtractError(string body, string model)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("error", out var e))
            {
                var msg = e.GetString() ?? body;
                if (msg.Contains("not found", StringComparison.OrdinalIgnoreCase))
                    return $"Ollama model '{model}' isn't pulled yet — run: ollama pull {model}";
                return "Ollama: " + msg;
            }
        }
        catch (JsonException) { }
        return "Ollama error: " + body;
    }
}

/// <summary>Per-model knobs. Context is explicit (Ollama's default is small, and an unbounded one eats VRAM);
/// low temperature because tool calling wants determinism; think off = no hidden reasoning pass (latency);
/// keep_alive keeps the model resident between voice turns.</summary>
public sealed record OllamaOptions(
    string Model,
    string BaseUrl = OllamaUrl.Default,
    int ContextTokens = 16384,
    double Temperature = 0.2,
    string? Think = "false",
    string KeepAlive = "30m");
