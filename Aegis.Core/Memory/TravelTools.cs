using System.Text.Json;
using Aegis.Core.Tools;

namespace Aegis.Core.Memory;

/// <summary>
/// Trips and errands — "planning a trip to Denver March 3–7", "add hiking boots to my packing list",
/// "what's on my Denver packing list?", "what do I need before I leave?". A trip carries dates + notes; its
/// packing list rides the normal list machinery. Local only; trip adds are undoable.
/// </summary>
public sealed class TravelTool(MemoryStore memory) : ITool
{
    public string Name => "plan_trip";
    public string Description =>
        "Plan trips + packing (local). action: 'add' (name + destination + optional start/end dates yyyy-MM-dd " +
        "+ notes); 'list' (upcoming trips); 'remove' (by name); 'pack' (trip + item → adds to that trip's " +
        "packing list); 'unpack' (trip + item); 'packing' (show a trip's list); 'checklist' (trip → 'what do I " +
        "need before I leave?': dates, packing list, and a reminder to check the forecast). Dates should be " +
        "resolved to yyyy-MM-dd before calling.";
    public object InputSchema => new
    {
        type = "object",
        properties = new
        {
            action = new { type = "string", @enum = new[] { "add", "list", "remove", "pack", "unpack", "packing", "checklist" } },
            name = new { type = "string", description = "Trip name (e.g. 'Denver')." },
            destination = new { type = "string", description = "Where to (for add)." },
            start = new { type = "string", description = "Start date yyyy-MM-dd (for add)." },
            end = new { type = "string", description = "End date yyyy-MM-dd (for add)." },
            notes = new { type = "string", description = "Trip notes (for add)." },
            item = new { type = "string", description = "Packing item (pack/unpack)." },
        },
        required = new[] { "action" },
    };

    public Task<string> ExecuteAsync(JsonElement input)
    {
        string Get(string p) => (input.TryGetProperty(p, out var v) ? v.GetString() : null)?.Trim() ?? "";
        var action = Get("action").ToLowerInvariant();
        var name = Get("name");

        switch (action)
        {
            case "add":
            {
                if (name.Length == 0) return Task.FromResult("What should I call the trip?");
                memory.AddTrip(name, Get("destination"), Get("start"), Get("end"), Get("notes"));
                var dest = Get("destination");
                var dates = Dates(Get("start"), Get("end"));
                return Task.FromResult($"Trip saved: {name}{(dest.Length > 0 ? $" to {dest}" : "")}{dates}. Tell me what to pack.");
            }

            case "list":
            {
                var trips = memory.UpcomingTrips();
                if (trips.Count == 0) return Task.FromResult("No upcoming trips planned.");
                return Task.FromResult("Upcoming trips:\n" + string.Join("\n", trips.Select(t =>
                    $"• {t.Name}{(t.Destination.Length > 0 ? $" → {t.Destination}" : "")}{Dates(t.Start, t.End)}")));
            }

            case "remove":
            {
                if (name.Length == 0) return Task.FromResult("Which trip?");
                var removed = memory.RemoveTrips(name);
                return Task.FromResult(removed.Count == 0 ? $"No trip matching \"{name}\"." : $"Removed trip: {string.Join(", ", removed)}.");
            }

            case "pack":
            {
                if (name.Length == 0 || Get("item").Length == 0) return Task.FromResult("Which trip, and what item?");
                var added = memory.AddListItem(MemoryStore.PackingList(name), Get("item"));
                return Task.FromResult(added ? $"Added {Get("item")} to the {name} packing list." : $"{Get("item")} is already on the {name} list.");
            }

            case "unpack":
            {
                if (name.Length == 0 || Get("item").Length == 0) return Task.FromResult("Which trip, and what item?");
                var removed = memory.RemoveListItem(MemoryStore.PackingList(name), Get("item"));
                return Task.FromResult(removed.Count == 0 ? $"\"{Get("item")}\" isn't on the {name} list." : $"Removed {string.Join(", ", removed)} from the {name} list.");
            }

            case "packing":
            {
                if (name.Length == 0) return Task.FromResult("Which trip's packing list?");
                var items = memory.GetList(MemoryStore.PackingList(name));
                return Task.FromResult(items.Count == 0 ? $"The {name} packing list is empty." : $"{name} packing list: {string.Join(", ", items)}.");
            }

            case "checklist":
            {
                if (name.Length == 0) return Task.FromResult("Which trip?");
                var trip = memory.FindTrips(name).FirstOrDefault();
                if (trip is null) return Task.FromResult($"I don't have a trip called \"{name}\".");
                var items = memory.GetList(MemoryStore.PackingList(name));
                var parts = new List<string> { $"Before you leave for {trip.Name}{Dates(trip.Start, trip.End)}:" };
                parts.Add(items.Count == 0 ? "• Packing list is empty — tell me what to add." : $"• Pack: {string.Join(", ", items)}.");
                if (trip.Notes.Length > 0) parts.Add($"• Notes: {trip.Notes}.");
                parts.Add("• Check the forecast for your dates and pack for it.");
                return Task.FromResult(string.Join("\n", parts));
            }

            default:
                return Task.FromResult("I can add trips, manage packing lists, and give a pre-departure checklist.");
        }
    }

    private static string Dates(string start, string end)
    {
        if (start.Length == 0 && end.Length == 0) return "";
        string F(string d) => DateTime.TryParse(d, out var dt) ? dt.ToString("MMM d") : d;
        if (start.Length > 0 && end.Length > 0) return $" ({F(start)}–{F(end)})";
        return $" ({F(start.Length > 0 ? start : end)})";
    }
}
