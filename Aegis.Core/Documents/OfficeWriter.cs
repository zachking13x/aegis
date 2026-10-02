using System.IO;
using System.IO.Compression;
using System.Text;

namespace Aegis.Core.Documents;

/// <summary>
/// Generates REAL Office files (.docx / .xlsx) with ZERO external dependencies — an OOXML file is just a zip
/// of XML parts, the mirror image of how <see cref="DocumentTool"/> READS them (System.IO.Compression + XML).
/// So Marvin writes a proper Word document or Excel workbook fully locally: no NuGet, no cloud. Kept minimal
/// but valid — Word/Excel open the output, and DocumentTool round-trips it back to text.
/// </summary>
public static class OfficeWriter
{
    // ---- Word (.docx): light markdown → paragraphs (# headings, - / * bullets, blank lines). ----
    public static byte[] Docx(string markdownish)
    {
        var body = new StringBuilder();
        foreach (var raw in SplitLines(markdownish))
        {
            var line = raw.TrimEnd();
            if (line.Length == 0) { body.Append("<w:p/>"); continue; }

            var h = 0;
            while (h < line.Length && line[h] == '#') h++;
            if (h is > 0 and <= 3 && h < line.Length && line[h] == ' ')
            {
                var text = line[(h + 1)..].Trim();
                var sz = h == 1 ? 36 : h == 2 ? 30 : 26; // half-points → 18/15/13pt
                body.Append($"<w:p><w:r><w:rPr><w:b/><w:sz w:val=\"{sz}\"/></w:rPr><w:t xml:space=\"preserve\">{Xml(text)}</w:t></w:r></w:p>");
                continue;
            }
            if (line.StartsWith("- ") || line.StartsWith("* "))
            {
                body.Append($"<w:p><w:r><w:t xml:space=\"preserve\">•  {Xml(line[2..].Trim())}</w:t></w:r></w:p>");
                continue;
            }
            body.Append($"<w:p><w:r><w:t xml:space=\"preserve\">{Xml(line)}</w:t></w:r></w:p>");
        }

        var document =
            "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
            "<w:document xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\"><w:body>" +
            body + "<w:sectPr/></w:body></w:document>";

        return Zip(new Dictionary<string, string>
        {
            ["[Content_Types].xml"] =
                "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
                "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\">" +
                "<Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/>" +
                "<Default Extension=\"xml\" ContentType=\"application/xml\"/>" +
                "<Override PartName=\"/word/document.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml\"/>" +
                "</Types>",
            ["_rels/.rels"] =
                "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
                "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">" +
                "<Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument\" Target=\"word/document.xml\"/>" +
                "</Relationships>",
            ["word/document.xml"] = document,
        });
    }

    // ---- Excel (.xlsx): rows of inline-string cells (no shared-string table needed). ----
    public static byte[] Xlsx(IReadOnlyList<IReadOnlyList<string>> rows)
    {
        var sheet = new StringBuilder("<sheetData>");
        for (var r = 0; r < rows.Count; r++)
        {
            sheet.Append($"<row r=\"{r + 1}\">");
            var cols = rows[r];
            for (var c = 0; c < cols.Count; c++)
                sheet.Append($"<c r=\"{Col(c)}{r + 1}\" t=\"inlineStr\"><is><t xml:space=\"preserve\">{Xml(cols[c])}</t></is></c>");
            sheet.Append("</row>");
        }
        sheet.Append("</sheetData>");

        var worksheet =
            "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
            "<worksheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\">" + sheet + "</worksheet>";

        return Zip(new Dictionary<string, string>
        {
            ["[Content_Types].xml"] =
                "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
                "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\">" +
                "<Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/>" +
                "<Default Extension=\"xml\" ContentType=\"application/xml\"/>" +
                "<Override PartName=\"/xl/workbook.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml\"/>" +
                "<Override PartName=\"/xl/worksheets/sheet1.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml\"/>" +
                "</Types>",
            ["_rels/.rels"] =
                "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
                "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">" +
                "<Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument\" Target=\"xl/workbook.xml\"/>" +
                "</Relationships>",
            ["xl/workbook.xml"] =
                "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
                "<workbook xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\">" +
                "<sheets><sheet name=\"Sheet1\" sheetId=\"1\" r:id=\"rId1\"/></sheets></workbook>",
            ["xl/_rels/workbook.xml.rels"] =
                "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
                "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">" +
                "<Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet\" Target=\"worksheets/sheet1.xml\"/>" +
                "</Relationships>",
            ["xl/worksheets/sheet1.xml"] = worksheet,
        });
    }

    private static byte[] Zip(Dictionary<string, string> parts)
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, xml) in parts)
            {
                var entry = zip.CreateEntry(name, CompressionLevel.Optimal);
                using var w = new StreamWriter(entry.Open(), new UTF8Encoding(false));
                w.Write(xml);
            }
        }
        return ms.ToArray();
    }

    private static IEnumerable<string> SplitLines(string s) =>
        (s ?? "").Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');

    // 0 → A, 25 → Z, 26 → AA … (Excel column letters).
    private static string Col(int index)
    {
        var sb = new StringBuilder();
        index++;
        while (index > 0) { index--; sb.Insert(0, (char)('A' + index % 26)); index /= 26; }
        return sb.ToString();
    }

    private static string Xml(string s) => System.Security.SecurityElement.Escape(s) ?? "";
}
