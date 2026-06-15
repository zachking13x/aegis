using System.Text;

namespace Aegis.Core.Voice;

/// <summary>
/// TASK-28: accumulates stream deltas, emits complete sentences the moment a
/// terminator (. ? !) is followed by whitespace. "3.14" never splits because the
/// terminator must be followed by whitespace, and a trailing terminator waits for
/// the next delta or Flush().
/// </summary>
public sealed class SentenceChunker
{
    private readonly StringBuilder _buffer = new();

    public IReadOnlyList<string> Push(string delta)
    {
        _buffer.Append(delta);
        var text = _buffer.ToString();
        var output = new List<string>();
        var start = 0;

        for (var i = 0; i < text.Length - 1; i++)
        {
            if (text[i] is '.' or '!' or '?' && char.IsWhiteSpace(text[i + 1]))
            {
                var sentence = text[start..(i + 1)].Trim();
                if (sentence.Length > 0) output.Add(sentence);
                start = i + 1;
            }
        }

        _buffer.Clear();
        _buffer.Append(text[start..]);
        return output;
    }

    public IReadOnlyList<string> Flush()
    {
        var rest = _buffer.ToString().Trim();
        _buffer.Clear();
        return rest.Length > 0 ? [rest] : [];
    }
}
