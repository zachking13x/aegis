using System.Text.Json;
using Aegis.Core.Memory;

namespace Aegis.Core.Tools;

/// <summary>TASK-CLIP1: "remember this" → snapshot the clipboard into the timestamped capture store.
/// Reading the clipboard requires the STA UI thread, so the App injects the reader delegate.</summary>
public sealed class CaptureClipboardTool : ITool
{
    private readonly MemoryStore _memory;
    private readonly Func<string?> _readClipboard;

    public CaptureClipboardTool(MemoryStore memory, Func<string?> readClipboard)
    {
        _memory = memory;
        _readClipboard = readClipboard;
    }

    public string Name => "capture_clipboard";
    public string Description =>
        "Save whatever text is currently on the clipboard into the timestamped capture store. Use for " +
        "'remember this', 'save what I copied', 'capture this'.";
    public object InputSchema => new { type = "object", properties = new { } };

    public Task<string> ExecuteAsync(JsonElement input)
    {
        var text = _readClipboard();
        if (string.IsNullOrWhiteSpace(text))
            return Task.FromResult("Nothing text-like is on the clipboard — copy something first, then say remember this.");
        _memory.SaveCapture(text);
        var preview = text.Trim().ReplaceLineEndings(" ");
        if (preview.Length > 80) preview = preview[..80] + "…";
        return Task.FromResult($"Saved it: \"{preview}\"");
    }
}

/// <summary>TASK-CLIP1: "what did I copy earlier?" → recent captures, newest first.</summary>
public sealed class ListCapturesTool : ITool
{
    private readonly MemoryStore _memory;
    public ListCapturesTool(MemoryStore memory) => _memory = memory;

    public string Name => "list_captures";
    public string Description =>
        "List recently captured clipboard snippets, newest first. Use for 'what did I copy earlier?', " +
        "'show my captures', 'what did I save?'.";
    public object InputSchema => new
    {
        type = "object",
        properties = new { count = new { type = "integer", description = "How many to show (default 5)" } },
    };

    public Task<string> ExecuteAsync(JsonElement input)
    {
        var count = input.TryGetProperty("count", out var c) && c.TryGetInt32(out var n) ? Math.Clamp(n, 1, 20) : 5;
        var items = _memory.RecentCaptures(count);
        if (items.Count == 0) return Task.FromResult("You haven't captured anything yet — say \"remember this\" after copying something.");
        var lines = items.Select(i =>
        {
            var t = i.Content.Trim().ReplaceLineEndings(" ");
            if (t.Length > 120) t = t[..120] + "…";
            return $"• {Ago(i.Ts)}: {t}";
        });
        return Task.FromResult(string.Join("\n", lines));
    }

    private static string Ago(DateTime utc)
    {
        var d = DateTime.UtcNow - utc;
        if (d.TotalMinutes < 1) return "just now";
        if (d.TotalMinutes < 60) return $"{(int)d.TotalMinutes}m ago";
        if (d.TotalHours < 24) return $"{(int)d.TotalHours}h ago";
        return $"{(int)d.TotalDays}d ago";
    }
}
