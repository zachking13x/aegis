using System.Text.Json;
using Aegis.Core;
using Xunit;

namespace Aegis.Tests;

/// <summary>
/// Regression: Sonnet emits "thinking" content blocks; the streaming path doesn't reassemble their text, so
/// an empty thinking block was landing in history and every later turn 400'd ("each thinking block must
/// contain thinking"), wedging the assistant into listening→thinking→idle. StripThinking removes thinking/
/// redacted_thinking blocks from what we echo back, keeping text and tool_use.
/// </summary>
public class ThinkingBlockTests
{
    private static JsonElement Block(string json) => JsonDocument.Parse(json).RootElement;

    private static string TypeOf(object o) =>
        ((JsonElement)o).GetProperty("type").GetString()!;

    [Fact]
    public void Empty_thinking_block_is_stripped_text_and_tool_use_kept()
    {
        var content = new[]
        {
            Block("""{ "type":"thinking", "thinking":"", "signature":"abc" }"""),
            Block("""{ "type":"text", "text":"Opening it." }"""),
            Block("""{ "type":"tool_use", "id":"t1", "name":"open_url", "input":{} }"""),
        };

        var kept = Brain.StripThinking(content);

        Assert.DoesNotContain(kept, b => TypeOf(b) == "thinking");
        Assert.Contains(kept, b => TypeOf(b) == "text");
        Assert.Contains(kept, b => TypeOf(b) == "tool_use");
        Assert.Equal(2, kept.Count);
    }

    [Fact]
    public void Redacted_thinking_is_also_stripped()
    {
        var content = new[] { Block("""{ "type":"redacted_thinking", "data":"xyz" }"""), Block("""{ "type":"text", "text":"hi" }""") };
        var kept = Brain.StripThinking(content);
        Assert.Single(kept);
        Assert.Equal("text", TypeOf(kept[0]));
    }

    [Fact]
    public void A_thinking_only_turn_never_becomes_empty_content()
    {
        // An assistant message must always carry content; a (pathological) thinking-only turn gets a stub.
        var content = new[] { Block("""{ "type":"thinking", "thinking":"", "signature":"s" }""") };
        var kept = Brain.StripThinking(content);
        Assert.Single(kept);
        Assert.Equal("text", TypeOf(kept[0]));
    }

    [Fact]
    public void Ordinary_content_passes_through_unchanged()
    {
        var content = new[] { Block("""{ "type":"text", "text":"just text" }""") };
        var kept = Brain.StripThinking(content);
        Assert.Single(kept);
        Assert.Equal("text", TypeOf(kept[0]));
    }
}
