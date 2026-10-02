using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using Aegis.Core.Confirm;
using Aegis.Core.Tools;

namespace Aegis.Core.Documents;

/// <summary>
/// Write a real DELIVERABLE document of any kind — a Word paper/letter, an Excel spreadsheet, notes, a list,
/// a text file, or an email draft — from content Marvin composed. Picks the right file format from the kind of
/// document (or an explicit format), writes it to the user's Documents folder by default, and (for email)
/// opens a ready-to-send compose window. GATED like every disk write (one-tap approve). Fully local; the only
/// thing it can't do is actually SEND an email (no inbox connected) — it drafts + opens the compose window.
/// </summary>
public sealed class WriteDocumentTool(ConfirmationGate gate, Aegis.Core.Memory.MemoryStore? memory = null) : ITool
{
    public string Name => "write_document";

    public string Description =>
        "Create a real document from content you composed — ANY kind: a Word paper/letter/report/essay, an " +
        "Excel spreadsheet/table, notes, a list/checklist, a plain text file, or an EMAIL draft. Compose the " +
        "full content yourself, then call this with a title, the content, and the 'type' (paper, letter, " +
        "report, essay, notes, list, spreadsheet, table, email, or text). It saves the right file format to " +
        "the Documents folder and tells you where. For an email, also pass 'to' and 'subject' — it drafts the " +
        "email and opens a compose window ready to send (it cannot send email itself). Use this for 'write me " +
        "a paper/letter/essay on X', 'make me a spreadsheet of X', 'write up notes on X', 'draft an email to X'.";

    public object InputSchema => new
    {
        type = "object",
        properties = new
        {
            title = new { type = "string", description = "Short title — becomes the file name and the heading." },
            content = new { type = "string", description = "The FULL composed content. Markdown is fine (# headings, - bullets). For a spreadsheet/table, use CSV or a markdown table (rows of cells)." },
            type = new { type = "string", description = "Kind of document: paper, letter, report, essay, notes, list, spreadsheet, table, email, or text." },
            format = new { type = "string", description = "Optional explicit file format: docx, xlsx, md, or txt (overrides the default for the type)." },
            to = new { type = "string", description = "Email recipient (email type only)." },
            subject = new { type = "string", description = "Email subject (email type only)." },
            folder = new { type = "string", description = "Optional target folder (absolute). Defaults to the Documents folder." },
        },
        required = new[] { "title", "content" },
    };

    public async Task<string> ExecuteAsync(JsonElement input)
    {
        string S(string k) => input.TryGetProperty(k, out var v) ? v.GetString()?.Trim() ?? "" : "";

        var title = S("title");
        var content = S("content");
        var kind = S("type").ToLowerInvariant();
        var fmt = S("format").ToLowerInvariant();
        var to = S("to");
        var subject = S("subject");
        var folder = S("folder");

        if (content.Length == 0) return "There's no content to write — give me the text and I'll save it.";
        if (title.Length == 0) title = subject.Length > 0 ? subject : "Document";

        var format = ResolveFormat(kind, fmt);
        var isEmail = kind is "email" or "draft";

        // Email drafts read best with a header; assemble the on-disk text.
        var fileText = content;
        if (isEmail)
        {
            var sb = new StringBuilder();
            if (to.Length > 0) sb.AppendLine($"To: {to}");
            sb.AppendLine($"Subject: {(subject.Length > 0 ? subject : title)}");
            sb.AppendLine();
            sb.Append(content);
            fileText = sb.ToString();
        }

        var dir = folder.Length > 0 ? folder : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        var ext = "." + format;
        var name = Sanitize(isEmail && subject.Length > 0 ? subject : title);
        var path = Path.Combine(dir, name + ext);

        if (!PathGuard.CanWrite(path, out var why)) return why;

        // Build the bytes/text up front so the confirmation can show the real size.
        byte[]? bytes = null;
        var sizeNote = $"{content.Length} chars";
        if (format == "docx") { bytes = OfficeWriter.Docx(TitledMarkdown(title, content, isEmail)); sizeNote = $"{bytes.Length / 1024 + 1} KB Word doc"; }
        else if (format == "xlsx") { bytes = OfficeWriter.Xlsx(ParseRows(content)); sizeNote = $"{bytes.Length / 1024 + 1} KB spreadsheet"; }

        var fields = new List<ActionField>
        {
            new("Path", path),
            new("Type", isEmail ? "email draft" : (kind.Length > 0 ? kind : "document") + $" ({format})"),
            new(File.Exists(path) ? "Overwrites" : "New file", File.Exists(path) ? "yes — replaces existing" : "yes"),
            new("Size", sizeNote),
        };
        if (isEmail && to.Length > 0) fields.Insert(0, new ActionField("To", to));

        var (approved, message, token) = await gate.RequireAsync(new ActionPayload(
            Kind: "write_document",
            Title: isEmail ? $"Draft email: {(subject.Length > 0 ? subject : title)}" : $"Write {name}{ext}",
            Fields: fields,
            Body: Preview(isEmail ? fileText : content)));
        if (!approved) return message;

        try
        {
            if (bytes is not null) FileActions.WriteBytes(token!, path, bytes);
            else FileActions.Write(token!, path, format == "md" ? TitledMarkdown(title, content, isEmail) : fileText);
        }
        catch (Exception ex) { return $"Couldn't write it: {ex.Message}"; }

        // Remember what we made so Zach can pull it up later (KNOWS tab → "Documents I made").
        memory?.RecordDocument(path, title, isEmail ? "email" : (kind.Length > 0 ? kind : format));

        // Email: also open a ready-to-send compose window (never sends). Best-effort — a saved draft is the
        // guarantee; the compose window is the convenience.
        if (isEmail && to.Length > 0 && content.Length <= 1800)
        {
            var composed = TryOpenCompose(to, subject.Length > 0 ? subject : title, content);
            return composed
                ? $"Drafted the email to {to} and opened a compose window — review and send it yourself (I can't send email). A copy's saved at {path}."
                : $"Saved the email draft at {path}. I can't send email, but it's ready for you to copy or send.";
        }
        if (isEmail)
            return $"Saved the email draft at {path}. It's long, so I didn't open a compose window — copy it in when you're ready. (I can't send email myself.)";

        // Open the document so Zach can SEE it right away — "make me a X" should hand him something to read,
        // not just a path. Best-effort; the file is saved regardless of whether it opens.
        return TryOpen(path) ? $"Wrote it to {path} and opened it." : $"Wrote it to {path}.";
    }

    // Never fling real apps onto the desktop from the TEST SUITE — the WriteDocument tests used to actually open
    // Excel (.xlsx) and Notepad (.md/.txt) on Zach's screen every build. True when the xUnit host is loaded (i.e.
    // `dotnet test`) or an explicit env override is set; false in the real app, so documents still open normally.
    private static readonly bool SuppressOpen =
        AppDomain.CurrentDomain.GetAssemblies().Any(a => a.GetName().Name?.StartsWith("xunit", StringComparison.OrdinalIgnoreCase) == true)
        || Environment.GetEnvironmentVariable("AEGIS_NO_AUTO_OPEN") == "1";

    private static bool TryOpen(string path)
    {
        if (SuppressOpen) return false;
        try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); return true; }
        catch { return false; }
    }

    // paper/letter/etc → docx; spreadsheet/table → xlsx; notes/list → md; email/text → txt; else md.
    private static string ResolveFormat(string kind, string explicitFormat)
    {
        if (explicitFormat is "docx" or "xlsx" or "md" or "txt") return explicitFormat;
        return kind switch
        {
            "paper" or "letter" or "essay" or "report" or "document" or "cover letter" or "resume" or "memo" => "docx",
            "spreadsheet" or "table" or "budget" or "csv" or "sheet" => "xlsx",
            "notes" or "note" or "markdown" => "md",
            "list" or "checklist" or "todo" => "md",
            "email" or "draft" or "text" or "txt" => "txt",
            _ => "md",
        };
    }

    // For docx/md, put the title at the top as a heading if the content doesn't already open with one.
    private static string TitledMarkdown(string title, string content, bool isEmail)
    {
        if (isEmail) return content;
        var trimmed = content.TrimStart();
        return trimmed.StartsWith('#') || trimmed.StartsWith(title, StringComparison.OrdinalIgnoreCase)
            ? content
            : $"# {title}\n\n{content}";
    }

    // Parse content into spreadsheet rows: markdown table (| a | b |) or CSV (a,b). Skips a markdown
    // separator row (---). Falls back to one cell per line.
    private static IReadOnlyList<IReadOnlyList<string>> ParseRows(string content)
    {
        var rows = new List<IReadOnlyList<string>>();
        foreach (var raw in content.Replace("\r\n", "\n").Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0) continue;
            if (line.Contains('|'))
            {
                var cells = line.Trim('|').Split('|').Select(c => c.Trim()).ToList();
                if (cells.All(c => c.Length == 0 || c.All(ch => ch is '-' or ':'))) continue; // separator row
                rows.Add(cells);
            }
            else
            {
                rows.Add(line.Split(',').Select(c => c.Trim()).ToList());
            }
        }
        return rows.Count > 0 ? rows : new List<IReadOnlyList<string>> { new List<string> { content.Trim() } };
    }

    private static bool TryOpenCompose(string to, string subject, string body)
    {
        if (SuppressOpen) return false; // don't pop a mail-compose window during tests
        try
        {
            var uri = $"mailto:{Uri.EscapeDataString(to)}?subject={Uri.EscapeDataString(subject)}&body={Uri.EscapeDataString(body)}";
            Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true });
            return true;
        }
        catch { return false; }
    }

    private static string Preview(string s)
    {
        s = s.Trim();
        return s.Length <= 600 ? s : s[..600] + "…";
    }

    private static string Sanitize(string name)
    {
        var cleaned = new string(name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? ' ' : c).ToArray()).Trim();
        if (cleaned.Length > 80) cleaned = cleaned[..80].Trim();
        return cleaned.Length > 0 ? cleaned : "Document";
    }
}
