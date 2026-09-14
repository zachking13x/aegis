using Microsoft.Data.Sqlite;

namespace Aegis.Core.Memory;

/// <summary>
/// Trips and errands — a named trip (destination + dates + notes) plus a packing list per trip (stored in
/// the existing `lists` table under a "packing: &lt;trip&gt;" key, so all the list machinery works). Local;
/// trip adds are undoable.
/// </summary>
public sealed partial class MemoryStore
{
    public sealed record Trip(long Id, string Name, string Destination, string Start, string End, string Notes, DateTime Ts);

    /// <summary>The `lists` key that holds a trip's packing list.</summary>
    public static string PackingList(string trip) => $"packing: {trip.Trim().ToLowerInvariant()}";

    private static Trip MapTrip(SqliteDataReader r) => new(
        r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4), r.GetString(5),
        DateTime.Parse(r.GetString(6), null, System.Globalization.DateTimeStyles.RoundtripKind));

    /// <summary>Add a trip. start/end are yyyy-MM-dd (or empty). Undoable.</summary>
    public long AddTrip(string name, string destination, string start, string end, string notes = "")
    {
        Execute("INSERT INTO trips(name, destination, start, end, notes, ts) VALUES($1, $2, $3, $4, $5, $6)",
            name.Trim(), destination.Trim(), start.Trim(), end.Trim(), notes.Trim(), DateTime.UtcNow.ToString("o"));
        var id = Query("SELECT last_insert_rowid()", r => r.GetInt64(0))[0];
        PushUndo($"added the trip \"{name.Trim()}\"", new { op = "row.delete", table = "trips", id });
        Bump();
        return id;
    }

    public IReadOnlyList<Trip> AllTrips() =>
        Query("SELECT rowid, name, destination, start, end, notes, ts FROM trips ORDER BY start", MapTrip);

    /// <summary>Trips that haven't ended yet (end >= today, or no end and start >= today), soonest first.</summary>
    public IReadOnlyList<Trip> UpcomingTrips()
    {
        var today = DateTime.Today.ToString("yyyy-MM-dd");
        return AllTrips()
            .Where(t => (t.End.Length > 0 ? t.End : t.Start).CompareTo(today) >= 0 || t.Start.Length == 0)
            .OrderBy(t => t.Start.Length == 0 ? "9999" : t.Start)
            .ToList();
    }

    public IReadOnlyList<Trip> FindTrips(string needle)
    {
        var n = needle.Trim();
        if (n.Length == 0) return [];
        return Query("SELECT rowid, name, destination, start, end, notes, ts FROM trips WHERE name LIKE $1 OR destination LIKE $1 COLLATE NOCASE ORDER BY start",
            MapTrip, $"%{n}%");
    }

    public IReadOnlyList<string> RemoveTrips(string nameNeedle)
    {
        var n = nameNeedle.Trim();
        if (n.Length == 0) return [];
        var matches = Query("SELECT rowid, name FROM trips WHERE name LIKE $1 COLLATE NOCASE",
            r => (r.GetInt64(0), r.GetString(1)), $"%{n}%");
        foreach (var (rowid, _) in matches) ExecuteCount("DELETE FROM trips WHERE rowid = $1", rowid);
        if (matches.Count > 0) Bump();
        return matches.Select(m => m.Item2).ToList();
    }

    public int TripCount() => Query("SELECT COUNT(*) FROM trips", r => r.GetInt32(0))[0];
}
