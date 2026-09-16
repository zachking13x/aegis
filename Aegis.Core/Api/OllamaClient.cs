using System.Text;
using System.Text.Json;

namespace Aegis.Core.Api;

/// <summary>
/// Local, free brain via Ollama (http://localhost:11434). The Brain speaks Anthropic's request shape; this
/// client TRANSLATES that to Ollama's /api/chat format (OpenAI-style messages + function tools) and translates
/// the reply back into an <see cref="ApiResponse"/> with the same content blocks (text + tool_use), so the
/// Brain's tool loop works unchanged. Anthropic-only bits are dropped: the web_search SERVER tool has no local
/// equivalent, and "thinking" blocks don't exist here. Tool-call ids are synthesized (Ollama matches by order).
/// </summary>
public sealed class OllamaClient : IModelClient
{
    private readonly HttpClient _http;
    private readonly string _model;
    private readonly Uri _endpoint;

    public OllamaClient(string model, string baseUrl = "http://localhost:11434")
    {
        _model = model;
        _endpoint = new Uri(new Uri(baseUrl), "/api/chat");
        _http = new HttpClient { Timeout = TimeSpan.FromSeconds(300) }; // local generation can be slow on first load
    }

    public string Label => "Ollama (" + _model + ")";
    public bool IsLocal => true;

    public async Task<ApiResponse> SendAsync(object requestBody, CancellationToken ct = default)
    {
        var ollamaReq = ToOllamaRequest(requestBody, _model, stream: false);
        using var content = new StringContent(ollamaReq, Encoding.UTF8, "application/json");
        HttpResponseMessage resp;
        try { resp = await _http.PostAsync(_endpoint, content, ct); }
        catch (HttpRequestException ex)
        {
            throw new AnthropicApiException(0, $"Ollama isn't reachable at {_endpoint.Host}:{_endpoint.Port} — is it running? ({ex.Message})");
        }

        var body = await resp.Content.ReadAsStringAsync(ct);
        if (!resp.IsSuccessStatusCode)
            throw new AnthropicApiException((int)resp.StatusCode, ExtractError(body, _model));
        return FromOllamaResponse(body);
    }

    // Ollama supports streaming, but tool_calls only arrive complete at the end, and our text is short-form —
    // so we do one non-streaming call and hand the whole reply back as a single delta. The sentence chunker
    // still splits it for TTS, so voice output is unaffected (just not incremental).
    public async Task<ApiResponse> SendStreamingAsync(object requestBody, Func<string, Task> onTextDelta, CancellationToken ct = default)
    {
        var result = await SendAsync(requestBody, ct);
        var text = string.Concat(result.Content
            .Where(b => b.TryGetProperty("type", out var t) && t.GetString() == "text")
            .Select(b => b.TryGetProperty("text", out var tx) ? tx.GetString() ?? "" : ""));
        if (text.Length > 0) await onTextDelta(text);
        return result;
    }

    // ---- translation: Anthropic request shape -> Ollama /api/chat ----

    internal static string ToOllamaRequest(object anthropicRequest, string model, bool stream)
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

        if (root.TryGetProperty("messages", out var msgs))
            foreach (var m in msgs.EnumerateArray())
                TranslateMessage(m, messages);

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

        var req = new Dictionary<string, object>
        {
            ["model"] = model,
            ["messages"] = messages,
            ["stream"] = stream,
        };
        if (tools.Count > 0) req["tools"] = tools;
        if (root.TryGetProperty("max_tokens", out var mt) && mt.TryGetInt32(out var maxTok))
            req["options"] = new { num_predict = maxTok };

        return JsonSerializer.Serialize(req);
    }

    private static void TranslateMessage(JsonElement m, List<object> outMessages)
    {
        var role = m.GetProperty("role").GetString() ?? "user";
        var content = m.GetProperty("content");

        // Plain string content -> a plain message.
        if (content.ValueKind == JsonValueKind.String)
        {
            outMessages.Add(new { role, content = content.GetString() ?? "" });
            return;
        }

        // Array of blocks: assistant text+tool_use, or user tool_result(s).
        var text = new StringBuilder();
        var toolCalls = new List<object>();
        var toolResults = new List<(string content, string name)>();

        foreach (var block in content.EnumerateArray())
        {
            var type = block.TryGetProperty("type", out var t) ? t.GetString() : null;
            switch (type)
            {
                case "text":
                    text.Append(block.GetProperty("text").GetString());
                    break;
                case "tool_use":
                    toolCalls.Add(new
                    {
                        function = new
                        {
                            name = block.GetProperty("name").GetString(),
                            arguments = block.TryGetProperty("input", out var input)
                                ? JsonSerializer.Deserialize<JsonElement>(input.GetRawText())
                                : JsonSerializer.Deserialize<JsonElement>("{}"),
                        },
                    });
                    break;
                case "tool_result":
                    var rc = block.TryGetProperty("content", out var c)
                        ? (c.ValueKind == JsonValueKind.String ? c.GetString() ?? "" : c.GetRawText())
                        : "";
                    toolResults.Add((rc, ""));
                    break;
            }
        }

        if (role == "assistant")
        {
            if (toolCalls.Count > 0)
                outMessages.Add(new { role = "assistant", content = text.ToString(), tool_calls = toolCalls });
            else
                outMessages.Add(new { role = "assistant", content = text.ToString() });
        }
        else // user turn: either plain text or tool results
        {
            if (toolResults.Count > 0)
                foreach (var (rc, _) in toolResults)
                    outMessages.Add(new { role = "tool", content = rc });
            else if (text.Length > 0)
                outMessages.Add(new { role = "user", content = text.ToString() });
        }
    }

    // ---- translation: Ollama response -> ApiResponse (Anthropic content blocks) ----

    internal static ApiResponse FromOllamaResponse(string body)
    {
        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;
        var message = root.GetProperty("message");

        var blocks = new List<JsonElement>();
        var text = message.TryGetProperty("content", out var c) ? c.GetString() ?? "" : "";
        if (!string.IsNullOrWhiteSpace(text))
            blocks.Add(Block(new { type = "text", text }));

        var hasTools = false;
        if (message.TryGetProperty("tool_calls", out var calls) && calls.ValueKind == JsonValueKind.Array)
        {
            var i = 0;
            foreach (var call in calls.EnumerateArray())
            {
                if (!call.TryGetProperty("function", out var fn)) continue;
                var name = fn.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
                var args = fn.TryGetProperty("arguments", out var a)
                    ? JsonSerializer.Deserialize<JsonElement>(a.GetRawText())
                    : JsonSerializer.Deserialize<JsonElement>("{}");
                blocks.Add(Block(new { type = "tool_use", id = $"ollama_{i++}", name, input = args }));
                hasTools = true;
            }
        }

        // Fallback: some local models (especially coder models) emit a tool call as TEXT content instead of a
        // structured tool_calls entry. If there were no structured calls but the content IS a JSON {name,
        // arguments} object, honor it so the tool still runs.
        if (!hasTools && TryParseTextToolCall(text) is { } textCall)
        {
            blocks.Clear(); // the content WAS the call, not prose
            blocks.Add(Block(new { type = "tool_use", id = "ollama_0", name = textCall.Name, input = textCall.Args }));
            hasTools = true;
        }

        // An assistant turn must carry content; if Ollama returned nothing usable, add an empty text block.
        if (blocks.Count == 0) blocks.Add(Block(new { type = "text", text = "" }));

        var usage = new ApiUsage();
        if (root.TryGetProperty("prompt_eval_count", out var pe) && pe.TryGetInt64(out var pin)) usage.InputTokens = pin;
        if (root.TryGetProperty("eval_count", out var ec) && ec.TryGetInt64(out var eout)) usage.OutputTokens = eout;

        return new ApiResponse
        {
            Content = blocks,
            StopReason = hasTools ? "tool_use" : "end_turn",
            Model = root.TryGetProperty("model", out var md) ? md.GetString() ?? "" : "",
            Usage = usage,
        };
    }

    private static JsonElement Block(object o) => JsonSerializer.SerializeToElement(o);

    // Recognize a tool call emitted as text: a bare JSON object {"name": "...", "arguments": {...}} (or
    // "parameters"), optionally wrapped in a ```json fence. Returns null if the text isn't exactly that.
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
        catch { return null; }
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
        catch { }
        return "Ollama error: " + body;
    }
}
