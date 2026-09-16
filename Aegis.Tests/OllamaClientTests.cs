using System.Text.Json;
using Aegis.Core.Api;
using Xunit;

namespace Aegis.Tests;

/// <summary>
/// The Ollama backend works by translating the Brain's Anthropic-shaped request to Ollama's /api/chat format
/// and the reply back into ApiResponse content blocks — so the Brain's tool loop is unchanged. These lock the
/// translation both ways: system/messages/tools out, and text/tool_use back in.
/// </summary>
public class OllamaClientTests
{
    private static JsonElement Parse(string s) => JsonDocument.Parse(s).RootElement;

    [Fact]
    public void Request_translates_system_user_and_tools()
    {
        var anthropicReq = new
        {
            model = "claude-sonnet-5",
            max_tokens = 1024,
            system = new object[] { new { type = "text", text = "You are AEGIS." } },
            tools = new object[]
            {
                new { name = "manage_list", description = "lists", input_schema = new { type = "object" } },
                new { type = "web_search_20250305", name = "web_search", max_uses = 3 }, // server tool — must be dropped
            },
            messages = new object[] { new { role = "user", content = "add eggs" } },
        };

        var outJson = OllamaClient.ToOllamaRequest(anthropicReq, "qwen2.5:14b", stream: false);
        var root = Parse(outJson);

        Assert.Equal("qwen2.5:14b", root.GetProperty("model").GetString());
        var msgs = root.GetProperty("messages");
        Assert.Equal("system", msgs[0].GetProperty("role").GetString());
        Assert.Contains("AEGIS", msgs[0].GetProperty("content").GetString());
        Assert.Equal("user", msgs[1].GetProperty("role").GetString());

        var tools = root.GetProperty("tools");
        Assert.Equal(1, tools.GetArrayLength());                    // web_search dropped, manage_list kept
        Assert.Equal("manage_list", tools[0].GetProperty("function").GetProperty("name").GetString());
        Assert.Equal(1024, root.GetProperty("options").GetProperty("num_predict").GetInt32());
    }

    [Fact]
    public void Request_translates_assistant_tool_use_and_tool_result()
    {
        var anthropicReq = new
        {
            messages = new object[]
            {
                new { role = "user", content = "add eggs" },
                new { role = "assistant", content = new object[]
                {
                    new { type = "text", text = "" },
                    new { type = "tool_use", id = "t1", name = "manage_list", input = new { item = "eggs" } },
                } },
                new { role = "user", content = new object[]
                {
                    new { type = "tool_result", tool_use_id = "t1", content = "Added eggs." },
                } },
            },
        };

        var root = Parse(OllamaClient.ToOllamaRequest(anthropicReq, "m", false));
        var msgs = root.GetProperty("messages");
        // user, assistant(tool_calls), tool
        var assistant = msgs[1];
        Assert.Equal("assistant", assistant.GetProperty("role").GetString());
        Assert.Equal("manage_list", assistant.GetProperty("tool_calls")[0].GetProperty("function").GetProperty("name").GetString());
        var toolMsg = msgs[2];
        Assert.Equal("tool", toolMsg.GetProperty("role").GetString());
        Assert.Contains("Added eggs", toolMsg.GetProperty("content").GetString());
    }

    [Fact]
    public void Response_with_text_becomes_a_text_block()
    {
        var body = """{ "message": { "role":"assistant", "content":"4." }, "done":true, "prompt_eval_count":10, "eval_count":2 }""";
        var resp = OllamaClient.FromOllamaResponse(body);
        Assert.Equal("end_turn", resp.StopReason);
        Assert.Single(resp.Content);
        Assert.Equal("text", resp.Content[0].GetProperty("type").GetString());
        Assert.Equal("4.", resp.Content[0].GetProperty("text").GetString());
        Assert.Equal(10, resp.Usage.InputTokens);
        Assert.Equal(2, resp.Usage.OutputTokens);
    }

    [Fact]
    public void Response_with_tool_calls_becomes_tool_use_blocks()
    {
        var body = """
        { "message": { "role":"assistant", "content":"",
          "tool_calls":[ { "function": { "name":"manage_list", "arguments": { "item":"milk" } } } ] },
          "done":true }
        """;
        var resp = OllamaClient.FromOllamaResponse(body);
        Assert.Equal("tool_use", resp.StopReason);
        var tool = resp.Content.Single(b => b.GetProperty("type").GetString() == "tool_use");
        Assert.Equal("manage_list", tool.GetProperty("name").GetString());
        Assert.Equal("milk", tool.GetProperty("input").GetProperty("item").GetString());
        Assert.False(string.IsNullOrEmpty(tool.GetProperty("id").GetString())); // synthetic id present
    }

    [Fact]
    public void Empty_response_never_yields_empty_content()
    {
        var resp = OllamaClient.FromOllamaResponse("""{ "message": { "role":"assistant", "content":"" }, "done":true }""");
        Assert.NotEmpty(resp.Content);   // an assistant turn must carry content
    }

    [Fact]
    public void A_tool_call_emitted_as_TEXT_is_recovered_as_a_tool_use()
    {
        // Coder/small models sometimes print the call as content instead of using tool_calls.
        var body = """{ "message": { "role":"assistant", "content":"{\"name\": \"code\", \"arguments\": {\"action\": \"overview\", \"project\": \"aegis\"}}" }, "done":true }""";
        var resp = OllamaClient.FromOllamaResponse(body);
        Assert.Equal("tool_use", resp.StopReason);
        var tool = resp.Content.Single(b => b.GetProperty("type").GetString() == "tool_use");
        Assert.Equal("code", tool.GetProperty("name").GetString());
        Assert.Equal("overview", tool.GetProperty("input").GetProperty("action").GetString());
    }

    [Theory]
    [InlineData("just a normal sentence")]
    [InlineData("{ \"not\": \"a tool call\" }")]
    public void Plain_text_is_not_mistaken_for_a_tool_call(string content)
    {
        Assert.Null(OllamaClient.TryParseTextToolCall(content));
    }
}
