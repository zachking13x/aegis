using System.Text.Json;
using Aegis.Core.Tools;

namespace Aegis.Core.Memory;

/// <summary>
/// The correction loop. When Zach corrects a mistake Marvin just made ("no, I meant the list", "that's the
/// wrong app", "don't do X"), the model calls this with the LESSON — a short, general rule for next time.
/// Lessons are saved and then injected into EVERY future turn's context, so the same mistake isn't repeated.
/// This is how Marvin actually learns from being corrected instead of just apologizing and forgetting.
/// </summary>
public sealed class RecordCorrectionTool(MemoryStore memory) : ITool
{
    public string Name => "record_correction";
    public string Description =>
        "Record a LESSON when Zach corrects a mistake you just made, so you never repeat it. Call this the " +
        "moment he corrects you ('no, I meant…', 'that's wrong', 'not X', 'don't do that'). 'lesson' is a " +
        "short GENERAL rule for the future — what to do or avoid, and when — NOT an apology. E.g. \"When Zach " +
        "says 'my list' he means the grocery list — use manage_list, not manage_notes.\" These are shown to " +
        "you on every turn. Don't record trivia or one-off facts (those are preferences/notes).";
    public object InputSchema => new
    {
        type = "object",
        properties = new
        {
            lesson = new { type = "string", description = "The general rule to remember, phrased for next time." },
        },
        required = new[] { "lesson" },
    };

    public Task<string> ExecuteAsync(JsonElement input)
    {
        var lesson = (input.TryGetProperty("lesson", out var l) ? l.GetString() : null)?.Trim() ?? "";
        if (lesson.Length == 0) return Task.FromResult("What's the lesson? Tell me the rule to remember.");
        memory.AddCorrection(lesson);
        return Task.FromResult("Got it — I won't make that mistake again.");
    }
}
