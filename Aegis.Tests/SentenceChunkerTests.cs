using Aegis.Core.Voice;

namespace Aegis.Tests;

public class SentenceChunkerTests
{
    [Fact]
    public void Emits_sentence_when_terminator_followed_by_space()
    {
        var chunker = new SentenceChunker();
        var output = chunker.Push("First sentence. Second still going");
        Assert.Equal(["First sentence."], output);
        Assert.Equal(["Second still going"], chunker.Flush());
    }

    [Fact]
    public void Decimal_numbers_do_not_split()
    {
        var chunker = new SentenceChunker();
        var output = chunker.Push("Pi is 3.14 give or take. More");
        Assert.Equal(["Pi is 3.14 give or take."], output);
    }

    [Fact]
    public void Sentences_assemble_across_deltas()
    {
        var chunker = new SentenceChunker();
        Assert.Empty(chunker.Push("Streaming arr"));
        Assert.Empty(chunker.Push("ives in pieces"));
        var output = chunker.Push(". And continues");
        Assert.Equal(["Streaming arrives in pieces."], output);
    }

    [Fact]
    public void Trailing_terminator_waits_for_flush()
    {
        var chunker = new SentenceChunker();
        Assert.Empty(chunker.Push("Done."));
        Assert.Equal(["Done."], chunker.Flush());
    }

    [Fact]
    public void Flush_on_empty_buffer_yields_nothing()
    {
        var chunker = new SentenceChunker();
        Assert.Empty(chunker.Flush());
    }
}
