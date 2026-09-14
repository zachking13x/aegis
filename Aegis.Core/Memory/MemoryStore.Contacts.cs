using Microsoft.Data.Sqlite;

namespace Aegis.Core.Memory;

/// <summary>
/// People and businesses Zach wants remembered — name, role, how to reach them, important dates, and free
/// notes. Local only; no address-book or email sync (that's the deferred account work). Saving the same
/// name again MERGES in the new fields rather than duplicating. Adds/edits are undoable.
/// </summary>
public sealed partial class MemoryStore
{
    public sealed record Contact(long Id, string Name, string Role, string ContactMethod, string Dates, string Notes, DateTime Ts);

    private const string ContactCols = "rowid, name, role, contact, dates, notes, ts";
    private static Contact MapContact(SqliteDataReader r) => new(
        r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4), r.GetString(5),
        DateTime.Parse(r.GetString(6), null, System.Globalization.DateTimeStyles.RoundtripKind));

    /// <summary>Add or MERGE a contact by name (case-insensitive). New non-empty fields overwrite; blanks
    /// leave the existing value. Returns the contact id.</summary>
    public long SaveContact(string name, string role = "", string contact = "", string dates = "", string notes = "")
    {
        var n = name.Trim();
        var existing = FindContacts(n).FirstOrDefault(c => string.Equals(c.Name, n, StringComparison.OrdinalIgnoreCase));
        if (existing is not null)
        {
            UpdateContact(existing.Id,
                role.Trim().Length > 0 ? role : null,
                contact.Trim().Length > 0 ? contact : null,
                dates.Trim().Length > 0 ? dates : null,
                notes.Trim().Length > 0 ? notes : null);
            return existing.Id;
        }
        Execute("INSERT INTO contacts(name, role, contact, dates, notes, ts) VALUES($1, $2, $3, $4, $5, $6)",
            n, role.Trim(), contact.Trim(), dates.Trim(), notes.Trim(), DateTime.UtcNow.ToString("o"));
        var id = Query("SELECT last_insert_rowid()", r => r.GetInt64(0))[0];
        PushUndo($"saved the contact \"{n}\"", new { op = "row.delete", table = "contacts", id });
        Bump();
        return id;
    }

    /// <summary>Update the non-null fields of a contact by id. Undoable. False if the id is gone.</summary>
    public bool UpdateContact(long id, string? role = null, string? contact = null, string? dates = null, string? notes = null)
    {
        var e = GetContact(id);
        if (e is null) return false;
        PushUndo($"changed the contact \"{e.Name}\"",
            new { op = "row.restore", table = "contacts", id, cols = new { role = e.Role, contact = e.ContactMethod, dates = e.Dates, notes = e.Notes } });
        Execute("UPDATE contacts SET role = $2, contact = $3, dates = $4, notes = $5 WHERE rowid = $1",
            id, (role ?? e.Role).Trim(), (contact ?? e.ContactMethod).Trim(), (dates ?? e.Dates).Trim(), (notes ?? e.Notes).Trim());
        Bump();
        return true;
    }

    public Contact? GetContact(long id) =>
        Query($"SELECT {ContactCols} FROM contacts WHERE rowid = $1", MapContact, id).FirstOrDefault();

    public IReadOnlyList<Contact> AllContacts() =>
        Query($"SELECT {ContactCols} FROM contacts ORDER BY name COLLATE NOCASE", MapContact);

    /// <summary>Contacts whose name/role/notes contain the needle (case-insensitive).</summary>
    public IReadOnlyList<Contact> FindContacts(string needle)
    {
        var n = needle.Trim();
        if (n.Length == 0) return [];
        return Query($"SELECT {ContactCols} FROM contacts WHERE name LIKE $1 OR role LIKE $1 OR notes LIKE $1 COLLATE NOCASE ORDER BY name",
            MapContact, $"%{n}%");
    }

    /// <summary>Delete contacts whose NAME matches (case-insensitive substring). Returns the names removed.</summary>
    public IReadOnlyList<string> RemoveContacts(string nameNeedle)
    {
        var n = nameNeedle.Trim();
        if (n.Length == 0) return [];
        var matches = Query("SELECT rowid, name FROM contacts WHERE name LIKE $1 COLLATE NOCASE",
            r => (r.GetInt64(0), r.GetString(1)), $"%{n}%");
        foreach (var (rowid, _) in matches) ExecuteCount("DELETE FROM contacts WHERE rowid = $1", rowid);
        if (matches.Count > 0) Bump();
        return matches.Select(m => m.Item2).ToList();
    }

    public int ContactCount() => Query("SELECT COUNT(*) FROM contacts", r => r.GetInt32(0))[0];
}
