using System.IO;
using System.IO.Compression;
using System.Text.Json;
using Aegis.Core.Confirm;
using Aegis.Core.Documents;
using Aegis.Core.Memory;
using Xunit;

#pragma warning disable xUnit1031

namespace Aegis.Tests;

/// <summary>
/// write_document produces REAL deliverables of every kind. The strongest check is a round-trip: write a
/// .docx/.xlsx with OfficeWriter, then read it back through DocumentTool (the same OOXML path) and confirm the
/// content survived. Also covers format selection per type, the format override, email drafting, and the gate.
/// </summary>
public class WriteDocumentToolTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"aegis-doc-{Guid.NewGuid():N}");
    private readonly string _db;
    private readonly MemoryStore _memory;

    public WriteDocumentToolTests()
    {
        Directory.CreateDirectory(_dir);
        _db = Path.Combine(_dir, "m.db");
        _memory = new MemoryStore(_db);
    }

    private static JsonElement In(object o) => JsonSerializer.SerializeToElement(o);
    private ConfirmationGate Approving => new(_memory, (p, _) => Task.FromResult(new ConfirmOutcome(ConfirmDecision.Approved, p)));
    private ConfirmationGate Cancelling => new(_memory, (p, _) => Task.FromResult(new ConfirmOutcome(ConfirmDecision.Cancelled, p)));

    [Fact]
    public async Task Paper_becomes_a_real_docx_that_reads_back()
    {
        var tool = new WriteDocumentTool(Approving);
        var reply = await tool.ExecuteAsync(In(new
        {
            title = "The Case for Sleep",
            content = "Sleep matters.\n\nIt restores the brain and body.",
            type = "paper",
            folder = _dir,
        }));

        var path = Path.Combine(_dir, "The Case for Sleep.docx");
        Assert.True(File.Exists(path), reply);
        Assert.Equal(".docx", Path.GetExtension(path));

        // Round-trip through the reader used everywhere else.
        var read = await new DocumentTool().ExecuteAsync(In(new { path }));
        Assert.Contains("The Case for Sleep", read);
        Assert.Contains("restores the brain", read);
    }

    [Fact]
    public async Task Spreadsheet_becomes_a_real_xlsx_that_reads_back()
    {
        var tool = new WriteDocumentTool(Approving);
        await tool.ExecuteAsync(In(new
        {
            title = "Groceries",
            content = "| Item | Qty |\n| --- | --- |\n| Milk | 2 |\n| Eggs | 12 |",
            type = "spreadsheet",
            folder = _dir,
        }));

        var path = Path.Combine(_dir, "Groceries.xlsx");
        Assert.True(File.Exists(path));

        var read = await new DocumentTool().ExecuteAsync(In(new { path }));
        Assert.Contains("Item", read);
        Assert.Contains("Milk", read);
        Assert.Contains("Eggs", read);
    }

    [Fact]
    public async Task Notes_default_to_markdown()
    {
        var tool = new WriteDocumentTool(Approving);
        await tool.ExecuteAsync(In(new { title = "Standup", content = "- shipped X\n- next Y", type = "notes", folder = _dir }));
        Assert.True(File.Exists(Path.Combine(_dir, "Standup.md")));
    }

    [Fact]
    public async Task Explicit_format_overrides_the_type_default()
    {
        var tool = new WriteDocumentTool(Approving);
        await tool.ExecuteAsync(In(new { title = "Plain", content = "just text", type = "paper", format = "txt", folder = _dir }));
        Assert.True(File.Exists(Path.Combine(_dir, "Plain.txt")));
        Assert.False(File.Exists(Path.Combine(_dir, "Plain.docx")));
    }

    [Fact]
    public async Task Email_saves_a_draft_with_headers()
    {
        // No 'to' → no compose window is opened (avoids launching a mail client in the test).
        var tool = new WriteDocumentTool(Approving);
        var reply = await tool.ExecuteAsync(In(new
        {
            title = "Follow up",
            content = "Just checking in on the proposal.",
            type = "email",
            subject = "Proposal follow-up",
            folder = _dir,
        }));

        var path = Path.Combine(_dir, "Proposal follow-up.txt");
        Assert.True(File.Exists(path), reply);
        var text = File.ReadAllText(path);
        Assert.Contains("Subject: Proposal follow-up", text);
        Assert.Contains("Just checking in", text);
        Assert.Contains("can't send email", reply, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task A_cancelled_gate_writes_nothing()
    {
        var tool = new WriteDocumentTool(Cancelling);
        await tool.ExecuteAsync(In(new { title = "Nope", content = "x", type = "paper", folder = _dir }));
        Assert.False(File.Exists(Path.Combine(_dir, "Nope.docx")));
    }

    [Fact]
    public void OfficeWriter_docx_is_a_valid_zip_package()
    {
        var bytes = OfficeWriter.Docx("# Title\n\nBody text.");
        using var zip = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read);
        Assert.NotNull(zip.GetEntry("[Content_Types].xml"));
        Assert.NotNull(zip.GetEntry("word/document.xml"));
    }

    public void Dispose()
    {
        _memory.Dispose();
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }
}
