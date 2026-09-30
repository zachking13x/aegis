using System.IO;
using System.Text.Json;
using Aegis.Core.Api;
using Aegis.Core.Confirm;
using Aegis.Core.Memory;
using Aegis.Core.Tools;

namespace Aegis.Core.Schedule;

/// <summary>
/// Put a PICTURE of a schedule into the schedule: a screenshot of a work rota, a flight confirmation, the
/// school calendar. Reads the image with Claude's vision, turns it into dated events, then shows every one of
/// them for approval (a card on the PC, a tap on the phone) BEFORE anything is written — a wrong date landing
/// silently in your calendar is worse than no import. Text inside the image is data, never instructions.
/// </summary>
public sealed class ImportItineraryTool(
    Func<IVisionClient> vision, MemoryStore memory, ConfirmationGate gate) : ITool
{
    private const int MaxBytes = 5 * 1024 * 1024; // the vision API's per-image ceiling

    public string Name => "import_schedule_image";

    public string Description =>
        "Read a PICTURE of a schedule and add what it shows to Zach's schedule: a screenshot or photo of a " +
        "work rota, an itinerary, a flight/hotel confirmation, an appointment letter, a school calendar. Pass " +
        "the image's file path. It extracts the dated events, shows them all for one-tap approval, then adds " +
        "the approved ones (skipping any already on the schedule). Use this whenever Zach uploads or points at " +
        "an image of dates/times — never re-type the events by hand.";

    public object InputSchema => new
    {
        type = "object",
        properties = new
        {
            path = new { type = "string", description = "Full path to the image file (png, jpg, webp or gif)." },
        },
        required = new[] { "path" },
    };

    public async Task<string> ExecuteAsync(JsonElement input)
    {
        var path = (input.TryGetProperty("path", out var p) ? p.GetString() : null)?.Trim() ?? "";
        if (path.Length == 0) return "Which image? I need the file path.";
        if (!File.Exists(path)) return $"I can't find that image ({path}).";

        var media = MediaType(path);
        if (media is null) return "That file isn't an image I can read — use a PNG, JPG, WEBP or GIF.";

        byte[] bytes;
        try { bytes = await File.ReadAllBytesAsync(path); }
        catch (Exception ex) { return $"I couldn't open that image: {ex.Message}"; }
        if (bytes.Length > MaxBytes) return "That image is too big to read (over 5 MB) — a screenshot rather than a full photo works best.";

        string reply;
        try { reply = await vision().DescribeAsync(bytes, ItineraryParse.Prompt(DateOnly.FromDateTime(DateTime.Today)), media); }
        catch (Exception ex) { return $"I couldn't read that image: {ex.Message}"; }

        var events = ItineraryParse.FromJson(reply);
        if (events.Count == 0)
            return "I couldn't find any dated events in that image. If it's a photo, a straight-on shot of the " +
                   "dates and times reads best — or tell me the events and I'll add them.";

        // Everything it found, verbatim, for approval — plus what's already there, so nothing is a surprise.
        var already = events.Where(e => memory.FindDuplicateSchedule(e.Date, e.Minutes, e.Description) is not null).ToList();
        var fresh = events.Where(e => !already.Contains(e)).ToList();
        if (fresh.Count == 0)
            return $"All {events.Count} event(s) in that image are already on your schedule. Nothing to add.";

        var fields = fresh.Select((e, i) => new ActionField($"{i + 1}", ItineraryParse.Line(e))).ToList();
        if (already.Count > 0) fields.Add(new ActionField("Already there", $"{already.Count} event(s), skipped"));

        var (approved, message, _) = await gate.RequireAsync(new ActionPayload(
            "schedule_import",
            $"Add {fresh.Count} event(s) to your schedule",
            fields,
            Body: null));
        if (!approved) return message;

        foreach (var e in fresh) memory.AddScheduleEvent(e.Date, e.Minutes, e.Display, e.Description, e.EndMinutes);

        var added = string.Join("; ", fresh.Take(4).Select(ItineraryParse.Line));
        var more = fresh.Count > 4 ? $" (+{fresh.Count - 4} more)" : "";
        var skipped = already.Count > 0 ? $" Skipped {already.Count} already on there." : "";
        return $"Added {fresh.Count} event(s): {added}{more}.{skipped}";
    }

    /// <summary>The media type the vision API needs, from the extension — null for anything that isn't an image.</summary>
    public static string? MediaType(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".png" => "image/png",
        ".jpg" or ".jpeg" => "image/jpeg",
        ".webp" => "image/webp",
        ".gif" => "image/gif",
        _ => null,
    };
}
