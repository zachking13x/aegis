using Aegis.Core.Memory;
using Xunit;

namespace Aegis.Tests;

/// <summary>
/// The "documents I made" log: write_document records each file so Zach can pull it up from the KNOWS tab.
/// Reads back newest first, de-dupes on path (re-writing a file bumps it, doesn't duplicate), stays bounded,
/// and is wiped by ClearAll.
/// </summary>
public class DocumentLogTests : IDisposable
{
    private readonly string _db = Path.Combine(Path.GetTempPath(), $"aegis-doc-{Guid.NewGuid():N}.db");

    [Fact]
    public void Recorded_document_reads_back_newest_first()
    {
        using var m = new MemoryStore(_db);
        m.RecordDocument(@"C:\Users\Zachk\Documents\Paper.docx", "History Paper", "paper");
        m.RecordDocument(@"C:\Users\Zachk\Documents\Budget.xlsx", "Q4 Budget", "spreadsheet");

        var all = m.RecentDocuments();
        Assert.Equal(2, all.Count);
        Assert.Equal("Q4 Budget", all[0].Title);   // newest first
        Assert.Equal("spreadsheet", all[0].Kind);
    }

    [Fact]
    public void Rewriting_same_path_bumps_not_duplicates()
    {
        using var m = new MemoryStore(_db);
        m.RecordDocument(@"C:\Users\Zachk\Documents\Notes.md", "Notes", "notes");
        m.RecordDocument(@"C:\Users\Zachk\Documents\Other.md", "Other", "notes");
        // Same path again (case-insensitive) with a fresh title — should update in place and move to the top.
        m.RecordDocument(@"c:\users\zachk\documents\notes.md", "Notes v2", "notes");

        var all = m.RecentDocuments();
        Assert.Equal(2, all.Count);                 // still two rows, not three
        Assert.Equal("Notes v2", all[0].Title);     // bumped to newest with the new title
    }

    [Fact]
    public void Log_is_bounded()
    {
        using var m = new MemoryStore(_db);
        for (var i = 0; i < 80; i++) m.RecordDocument($@"C:\Users\Zachk\Documents\doc{i}.txt", $"Doc {i}", "text");
        Assert.True(m.DocumentCount() <= 60);
    }

    [Fact]
    public void ClearAll_wipes_documents()
    {
        using var m = new MemoryStore(_db);
        m.RecordDocument(@"C:\Users\Zachk\Documents\x.txt", "X", "text");
        m.ClearAll();
        Assert.Equal(0, m.DocumentCount());
    }

    public void Dispose()
    {
        try { if (File.Exists(_db)) File.Delete(_db); } catch { }
    }
}
