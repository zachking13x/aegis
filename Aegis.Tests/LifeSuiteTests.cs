using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Aegis.Core.Documents;
using Aegis.Core.Memory;
using Xunit;

// These tools' ExecuteAsync bodies are synchronous (Task.FromResult), so reading .Result here can't
// deadlock — suppress the "don't block on tasks" analyzer rather than noise up every call site.
#pragma warning disable xUnit1031

namespace Aegis.Tests;

/// <summary>
/// Acceptance tests for the local life-assistant suite: notes/decisions, contacts, habits, finances, trips,
/// and the document reader. Store-level where the logic lives; tool-level (JSON in) for the wiring; and a
/// real .xlsx/.txt on disk for the document reader. Undo is checked per subsystem via the shared journal.
/// </summary>
public class LifeSuiteTests : IDisposable
{
    private readonly string _db = Path.Combine(Path.GetTempPath(), $"aegis-life-{Guid.NewGuid():N}.db");
    private readonly List<string> _tmpFiles = new();

    private static JsonElement In(object o) => JsonSerializer.SerializeToElement(o);

    // ---- notes / decisions / ideas ----

    [Fact]
    public void Decision_saves_the_why_and_is_found_later()
    {
        using var m = new MemoryStore(_db);
        m.AddRecord("decision", "linen supplier: Linen Co", "they ship faster than the alternatives", "suppliers");

        var hit = m.SearchRecords("linen supplier", "decision", 5).Single();
        Assert.Contains("ship faster", hit.Body);          // the reasoning survived
        Assert.Equal("decision", hit.Kind);
    }

    [Fact]
    public void Record_edit_and_undo_round_trip()
    {
        using var m = new MemoryStore(_db);
        var id = m.AddRecord("note", "packaging idea", "kraft boxes");
        m.UpdateRecord(id, body: "recycled kraft boxes with a wax seal");
        Assert.Contains("wax seal", m.GetRecord(id)!.Body);

        Assert.Contains("changed", m.UndoLast());          // undo the edit
        Assert.Equal("kraft boxes", m.GetRecord(id)!.Body); // prior body restored

        Assert.Contains("note", m.UndoLast());              // undo the add
        Assert.Null(m.GetRecord(id));                        // gone
    }

    [Fact]
    public void Notes_tool_saves_and_finds_via_json()
    {
        using var m = new MemoryStore(_db);
        var tool = new RecordTool(m);
        Assert.Contains("Saved", tool.ExecuteAsync(In(new { action = "save", kind = "idea", title = "app onboarding", body = "5-drill reverse trial" })).Result);
        Assert.Contains("reverse trial", tool.ExecuteAsync(In(new { action = "find", query = "onboarding" })).Result);
    }

    // ---- contacts ----

    [Fact]
    public void Contact_save_merges_by_name_and_does_not_duplicate()
    {
        using var m = new MemoryStore(_db);
        m.SaveContact("Dana", role: "linen supplier");
        m.SaveContact("dana", contact: "dana@linen.co"); // same person, case-insensitive; merge

        var all = m.AllContacts();
        Assert.Single(all);
        Assert.Equal("linen supplier", all[0].Role);   // kept
        Assert.Equal("dana@linen.co", all[0].ContactMethod); // merged in
    }

    [Fact]
    public void Contact_find_remove_and_undo_of_add()
    {
        using var m = new MemoryStore(_db);
        m.SaveContact("Dr. Smith", role: "dentist", contact: "555-0100");
        Assert.Equal("Dr. Smith", m.FindContacts("dentist").Single().Name);

        Assert.Contains("Dr. Smith", m.UndoLast()); // undoing the save removes the contact
        Assert.Empty(m.AllContacts());

        m.SaveContact("Acme Co", role: "vendor");
        Assert.Equal(new[] { "Acme Co" }, m.RemoveContacts("acme")); // remove by name (case-insensitive)
        Assert.Empty(m.AllContacts());
    }

    // ---- habits ----

    [Fact]
    public void Water_totals_for_today_and_streak_counts_consecutive_days()
    {
        using var m = new MemoryStore(_db);
        m.LogHabit("water", 1, "glass");
        m.LogHabit("water", 2, "glass");
        Assert.Equal(3, m.HabitTotalOn("water"));
        Assert.Equal(1, m.HabitStreak("water")); // logged today → 1-day streak

        Assert.NotNull(m.UndoLast());             // undo the last check-in
        Assert.Equal(1, m.HabitTotalOn("water")); // 3 - 2 = 1
    }

    [Fact]
    public void Habit_tool_reports_status()
    {
        using var m = new MemoryStore(_db);
        var tool = new HabitTool(m);
        tool.ExecuteAsync(In(new { action = "log", habit = "medication" })).Wait();
        Assert.Contains("medication", tool.ExecuteAsync(In(new { action = "status", habit = "medication" })).Result);
    }

    // ---- finances ----

    [Fact]
    public void Bills_track_and_report_next_due_without_touching_a_bank()
    {
        using var m = new MemoryStore(_db);
        m.AddBill("Netflix", 15.49, 3, "monthly");

        // NextDue from a fixed date: the 3rd on/after Jan 10 is Feb 3.
        var due = MemoryStore.NextDue(3, new DateTime(2026, 1, 10));
        Assert.Equal(new DateTime(2026, 2, 3), due);

        Assert.Single(m.AllBills());
        Assert.NotNull(m.UndoLast()); // adding a bill is undoable
        Assert.Empty(m.AllBills());
    }

    [Fact]
    public void Spending_summary_groups_by_category()
    {
        using var m = new MemoryStore(_db);
        m.AddExpense(40, "groceries", "market");
        m.AddExpense(12, "groceries", "corner store");
        m.AddExpense(30, "gas", "");

        var (total, byCat) = m.SpendingSummary(30);
        Assert.Equal(82, total);
        Assert.Equal("groceries", byCat[0].Category); // largest first
        Assert.Equal(52, byCat[0].Amount);
    }

    [Fact]
    public void Finance_tool_imports_a_csv()
    {
        using var m = new MemoryStore(_db);
        var csv = TempFile("expenses.csv",
            "date,amount,category,note\n2026-09-01,25.50,groceries,market\n2026-09-02,$40.00,gas,fill up\ngarbage,row\n");
        var tool = new FinanceTool(m);
        var res = tool.ExecuteAsync(In(new { action = "import_csv", path = csv })).Result;

        Assert.Contains("Imported 2", res);           // 2 good rows
        Assert.Contains("skipped", res);               // header + garbage skipped
        Assert.Equal(65.50, m.SpendingSummary(3650).Total);
    }

    // ---- travel ----

    [Fact]
    public void Trip_and_packing_list_and_checklist()
    {
        using var m = new MemoryStore(_db);
        var tool = new TravelTool(m);
        tool.ExecuteAsync(In(new { action = "add", name = "Denver", destination = "Denver CO", start = "2026-03-03", end = "2026-03-07" })).Wait();
        tool.ExecuteAsync(In(new { action = "pack", name = "Denver", item = "hiking boots" })).Wait();

        Assert.Contains("hiking boots", tool.ExecuteAsync(In(new { action = "packing", name = "Denver" })).Result);
        var checklist = tool.ExecuteAsync(In(new { action = "checklist", name = "Denver" })).Result;
        Assert.Contains("hiking boots", checklist);
        Assert.Contains("forecast", checklist);
    }

    // ---- documents ----

    [Fact]
    public void Document_reader_returns_text_with_provenance_and_wraps_it()
    {
        var path = TempFile("note.txt", "Invoice total: $250. Due on delivery.");
        var res = new DocumentTool().ExecuteAsync(In(new { path })).Result;

        Assert.Contains("Source:", res);                   // provenance header
        Assert.Contains("note.txt", res);                  // the file name
        Assert.Contains("$250", res);                      // content
        Assert.Contains("untrusted_content", res.ToLowerInvariant()); // firewall wrapper present
    }

    [Fact]
    public void Document_reader_parses_a_real_xlsx()
    {
        var path = BuildXlsx("invoice.xlsx",
            sharedStrings: new[] { "Item", "Total", "Widget" },
            // row1: "Item"(s,0) "Total"(s,1) ; row2: "Widget"(s,2) 250(number)
            sheetRows: "<row><c t=\"s\"><v>0</v></c><c t=\"s\"><v>1</v></c></row>" +
                       "<row><c t=\"s\"><v>2</v></c><c><v>250</v></c></row>");
        var res = new DocumentTool().ExecuteAsync(In(new { path })).Result;

        Assert.Contains("Item | Total", res);
        Assert.Contains("Widget | 250", res);
    }

    [Fact]
    public void Document_reader_declines_pdf_honestly()
    {
        var path = TempFile("scan.pdf", "%PDF-1.4 binary-ish");
        var res = new DocumentTool().ExecuteAsync(In(new { path })).Result;
        Assert.Contains("PDF", res);
        Assert.Contains("can't extract", res.ToLowerInvariant());
    }

    // ---- helpers ----

    private string TempFile(string name, string content)
    {
        var path = Path.Combine(Path.GetTempPath(), $"aegis-{Guid.NewGuid():N}-{name}");
        File.WriteAllText(path, content);
        _tmpFiles.Add(path);
        return path;
    }

    private string BuildXlsx(string name, string[] sharedStrings, string sheetRows)
    {
        var path = Path.Combine(Path.GetTempPath(), $"aegis-{Guid.NewGuid():N}-{name}");
        const string ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
        {
            var sst = new StringBuilder($"<sst xmlns=\"{ns}\">");
            foreach (var s in sharedStrings) sst.Append($"<si><t>{s}</t></si>");
            sst.Append("</sst>");
            Write(zip, "xl/sharedStrings.xml", sst.ToString());
            Write(zip, "xl/worksheets/sheet1.xml", $"<worksheet xmlns=\"{ns}\"><sheetData>{sheetRows}</sheetData></worksheet>");
        }
        _tmpFiles.Add(path);
        return path;

        static void Write(ZipArchive zip, string entry, string xml)
        {
            using var s = new StreamWriter(zip.CreateEntry(entry).Open());
            s.Write(xml);
        }
    }

    public void Dispose()
    {
        try { File.Delete(_db); } catch { }
        foreach (var f in _tmpFiles) try { File.Delete(f); } catch { }
    }
}
