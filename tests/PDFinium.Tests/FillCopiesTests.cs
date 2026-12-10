using System.Globalization;
using System.IO.Compression;
using System.Text;
using PDFinium.Core;
using PDFinium.Core.Data;
using PDFinium.Core.Forms;

namespace PDFinium.Tests;

/// <summary>Fill Copies: a filled copy of a form for each row of a CSV file or workbook.</summary>
public class FillCopiesTests
{
    private const string Csv =
        "Name,Agree,Color,Size,Notes\r\n"
        + "\"Hopper, Grace\",yes,blue,Large,\"Two\nlines\"\r\n"
        + "Ada Lovelace,no,Red,Small,\r\n"
        + ",,,,\r\n"
        + "\"O'Brien / \"\"Pat\"\"\",x,Green,Medium,\r\n";

    private static async Task<string> Form(string folder)
    {
        var path = Path.Combine(folder, "form.pdf");
        File.WriteAllBytes(path, SamplePdf.Create([0]));
        await using var doc = await DocumentSession.OpenAsync(path);
        List<FormField> fields =
        [
            new() { Name = "applicant.name", Kind = FieldKind.Text, Rect = new(72, 600, 300, 620) },
            new() { Name = "agree", Kind = FieldKind.CheckBox, Rect = new(72, 560, 86, 574), ExportValue = "Yes" },
            new() { Name = "color", Kind = FieldKind.Radio, Rect = new(72, 520, 86, 534), ExportValue = "Red" },
            new() { Name = "color", Kind = FieldKind.Radio, Rect = new(100, 520, 114, 534), ExportValue = "Blue" },
            new() { Name = "size", Kind = FieldKind.Dropdown, Rect = new(72, 480, 200, 500), Options = ["Small", "Medium", "Large"] },
            new() { Name = "notes", Kind = FieldKind.Text, Multiline = true, Rect = new(72, 380, 300, 460) },
            new() { Name = "sign", Kind = FieldKind.Signature, Rect = new(72, 300, 300, 340) },
        ];
        fields.ForEach(doc.Fields.Add);
        await doc.SaveAsync();
        return path;
    }

    [Fact]
    public async Task Each_row_becomes_a_filled_copy_named_after_it()
    {
        var folder = Directory.CreateTempSubdirectory("pdfinium-fill-").FullName;
        try
        {
            var form = await Form(folder);
            var csv = Path.Combine(folder, "people.csv");
            File.WriteAllText(csv, Csv, new UTF8Encoding(true));
            var data = SheetData.Read(csv);
            Assert.Equal(["Name", "Agree", "Color", "Size", "Notes"], data.Columns);
            Assert.Equal("Two\nlines", data.Rows[0][4]);

            var output = Directory.CreateDirectory(Path.Combine(folder, "out")).FullName;
            File.WriteAllText(Path.Combine(output, "Ada Lovelace.pdf"), "already here"); // Not overwritten.
            await using var doc = await DocumentSession.OpenAsync(form);
            Assert.Null(doc.CantFillCopiesReason);
            var matched = doc.MatchColumns(data.Columns);
            Assert.Equal(["agree", "applicant.name", "color", "notes", "size"], matched.Keys.Order(StringComparer.Ordinal));

            var result = await doc.FillCopiesAsync(data, output, nameColumn: 0, flatten: false, cancel: TestContext.Current.CancellationToken);
            Assert.Equal(1, result.EmptyRows);
            Assert.Equal(["Hopper, Grace.pdf", "Ada Lovelace (2).pdf", "O'Brien _ _Pat_.pdf"], result.Files.Select(Path.GetFileName));
            Assert.Equal("already here", File.ReadAllText(Path.Combine(output, "Ada Lovelace.pdf")));
            Assert.False(doc.Undo.IsDirty);

            async Task<Dictionary<string, string>> Values(string file)
            {
                await using var copy = await DocumentSession.OpenAsync(file);
                return copy.Fields.Where(f => f.Kind != FieldKind.Radio || f.IsOn).GroupBy(f => f.Name).ToDictionary(g => g.Key, g => g.First().Value);
            }

            var grace = await Values(result.Files[0]);
            Assert.Equal(("Hopper, Grace", "Yes", "Blue", "Large", "Two\nlines"), (grace["applicant.name"], grace["agree"], grace["color"], grace["size"], grace["notes"]));
            var ada = await Values(result.Files[1]);
            Assert.Equal(("Ada Lovelace", "", "Red", "Small"), (ada["applicant.name"], ada["agree"], ada["color"], ada["size"]));
            var pat = await Values(result.Files[2]);
            Assert.Equal(("Yes", false), (pat["agree"], pat.ContainsKey("color"))); // No "Green" button: none picked.

            // Flattened copies: no fields left, the values are page text.
            var flatFolder = Directory.CreateDirectory(Path.Combine(folder, "flat")).FullName;
            var flat = await doc.FillCopiesAsync(data, flatFolder, nameColumn: null, flatten: true, cancel: TestContext.Current.CancellationToken);
            Assert.Equal("form - row 2.pdf", Path.GetFileName(flat.Files[0]));
            await using var flattened = await DocumentSession.OpenAsync(flat.Files[0]);
            Assert.Empty(flattened.Fields);
            Assert.Contains("Hopper, Grace", string.Join(" ", (await flattened.TextLinesAsync(0)).Select(l => l.Text)), StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    [Fact]
    public void A_workbook_first_sheet_is_read_with_its_dates()
    {
        var path = Path.Combine(Path.GetTempPath(), "pdfinium-sheet-" + Guid.NewGuid().ToString("N") + ".xlsx");
        try
        {
            using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
            {
                void Part(string name, string xml)
                {
                    using var writer = new StreamWriter(zip.CreateEntry(name).Open());
                    writer.Write(xml);
                }

                const string ns = "xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\"";
                Part("xl/workbook.xml", $"<workbook {ns} xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\"><sheets><sheet name=\"People\" sheetId=\"1\" r:id=\"rId1\"/></sheets></workbook>");
                Part("xl/_rels/workbook.xml.rels", "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"rId1\" Target=\"worksheets/people.xml\"/></Relationships>");
                Part("xl/sharedStrings.xml", $"<sst {ns}><si><t>Name</t></si><si><t>Joined</t></si><si><r><t>Grace </t></r><r><t>Hopper</t></r></si></sst>");
                Part("xl/styles.xml", $"<styleSheet {ns}><cellXfs><xf numFmtId=\"0\"/><xf numFmtId=\"14\"/></cellXfs></styleSheet>");
                Part("xl/worksheets/people.xml", $"<worksheet {ns}><sheetData>"
                    + "<row r=\"1\"><c r=\"A1\" t=\"s\"><v>0</v></c><c r=\"C1\" t=\"s\"><v>1</v></c></row>"
                    + "<row r=\"2\"><c r=\"A2\" t=\"s\"><v>2</v></c><c r=\"B2\"><v>12.5</v></c><c r=\"C2\" s=\"1\"><v>46000</v></c></row>"
                    + "</sheetData></worksheet>");
            }

            var data = SheetData.Read(path);
            Assert.Equal(["Name", "", "Joined"], data.Columns);
            Assert.Equal(["Grace Hopper", "12.5", DateTime.FromOADate(46000).ToString("d", CultureInfo.CurrentCulture)], data.Rows[0]);
        }
        finally
        {
            File.Delete(path);
        }
    }
}
