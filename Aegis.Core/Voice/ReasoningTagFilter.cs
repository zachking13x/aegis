using System.Text;

namespace Aegis.Core.Voice;

/// <summary>
/// Strips a model's visible chain-of-thought — anything inside &lt;thinking&gt;…&lt;/thinking&gt;
/// (or &lt;think&gt;…&lt;/think&gt;) — out of a STREAMED reply, before it ever reaches the chat UI
/// or the TTS engine. Some models leak their reasoning as literal tags in the response text; left
/// unfiltered, Marvin both prints and SPEAKS that internal monologue. This runs on the delta stream,
/// so it must tolerate a tag that arrives split across deltas (e.g. "&lt;thin" then "king&gt;"): when
/// the tail of the current buffer could still be the start of a tag, it's held back as
/// <see cref="_carry"/> and re-examined once the next delta arrives.
/// </summary>
public sealed class ReasoningTagFilter
{
    private static readonly string[] OpenTags = { "<thinking>", "<think>" };
    private static readonly string[] CloseTags = { "</thinking>", "</think>" };

    private bool _inside;     // currently between an open and close tag → drop everything
    private string _carry = ""; // a suffix that might be a partial tag, awaiting more text

    /// <summary>Feed one stream delta; returns only the text that should be shown/spoken.</summary>
    public string Push(string delta)
    {
        var s = _carry + delta;
        _carry = "";
        var sb = new StringBuilder();

        var i = 0;
        while (i < s.Length)
        {
            var tags = _inside ? CloseTags : OpenTags;
            var (full, len, partial) = MatchAt(s, i, tags);
            if (full)
            {
                _inside = !_inside; // crossed a boundary
                i += len;
            }
            else if (partial)
            {
                // The remaining text is a strict prefix of a tag — it may complete next delta.
                // Hold it back rather than emit a "<" that turns out to be a tag.
                _carry = s[i..];
                break;
            }
            else
            {
                if (!_inside) sb.Append(s[i]); // outside thinking → keep; inside → drop
                i++;
            }
        }

        return sb.ToString();
    }

    /// <summary>End of stream: emit any held-back text that was never a tag; drop an unterminated block.</summary>
    public string Flush()
    {
        var rest = _carry;
        _carry = "";
        // Inside an unterminated <thinking> with no close → the model never finished; drop it.
        // Otherwise the carry was an innocent "<" (or partial that never completed) → it's real text.
        return _inside ? "" : rest;
    }

    // At position i: a full tag match (returns its length), or — only when the buffer ends before a
    // tag could complete — whether s[i..] is a strict prefix of some tag (partial, hold and retry).
    private static (bool full, int len, bool partial) MatchAt(string s, int i, string[] tags)
    {
        var partial = false;
        foreach (var tag in tags)
        {
            var avail = s.Length - i;
            if (avail >= tag.Length)
            {
                if (string.Compare(s, i, tag, 0, tag.Length, StringComparison.OrdinalIgnoreCase) == 0)
                    return (true, tag.Length, false);
            }
            else if (string.Compare(s, i, tag, 0, avail, StringComparison.OrdinalIgnoreCase) == 0)
            {
                partial = true; // matches as far as the buffer goes, but could still complete
            }
        }
        return (false, 0, partial);
    }
}
