using Aegis.Core.Voice;
using Xunit;

namespace Aegis.Tests;

public class ReasoningTagFilterTests
{
    // Run the whole reply through the filter as a single delta.
    private static string Whole(string s)
    {
        var f = new ReasoningTagFilter();
        return f.Push(s) + f.Flush();
    }

    // Feed the reply one character at a time — proves tags split across deltas are still caught.
    private static string CharByChar(string s)
    {
        var f = new ReasoningTagFilter();
        var outp = "";
        foreach (var c in s) outp += f.Push(c.ToString());
        return outp + f.Flush();
    }

    [Fact]
    public void Strips_thinking_block_keeps_reply()
    {
        const string input = "<thinking>The user wants X. I should answer briefly.</thinking>Sure, here you go.";
        Assert.Equal("Sure, here you go.", Whole(input));
    }

    [Fact]
    public void Strips_even_when_split_across_deltas()
    {
        const string input = "<thinking>internal</thinking>Visible answer.";
        Assert.Equal("Visible answer.", CharByChar(input));
    }

    [Fact]
    public void Keeps_text_with_innocent_angle_brackets()
    {
        const string input = "Use a < b and c > d in your loop.";
        Assert.Equal(input, Whole(input));
        Assert.Equal(input, CharByChar(input));
    }

    [Fact]
    public void Drops_unterminated_thinking()
    {
        // A model that opens a block and never closes it should produce no spoken/shown text, not leak it.
        const string input = "<thinking>still reasoning and the stream ended";
        Assert.Equal("", Whole(input));
    }

    [Fact]
    public void Handles_no_tags_unchanged()
    {
        const string input = "Just a normal reply with no tags at all.";
        Assert.Equal(input, Whole(input));
    }

    [Fact]
    public void Strips_short_think_tag_too()
    {
        Assert.Equal("Answer.", Whole("<think>hmm</think>Answer."));
    }
}
