using System.Text;
using PDFinium.Core.Forms;
using PDFinium.Core.Pdf;
using PDFinium.Pdfium;
using Xunit;

namespace PDFinium.Tests;

public class FormRoundTripTests
{
    private static List<FormField> AllKinds(int page = 0) =>
    [
        new() { Name = "name", Kind = FieldKind.Text, PageIndex = page, Rect = new(72, 600, 300, 620), Value = "Ada Lovelace", Tooltip = "Your full name", Required = true },
        new() { Name = "address.street", Kind = FieldKind.Text, PageIndex = page, Rect = new(72, 560, 300, 580), Value = "12 Café Row", MaxLength = 40 },
        new() { Name = "notes", Kind = FieldKind.Text, PageIndex = page, Rect = new(72, 400, 300, 540), Multiline = true, Value = "Line one\nLine two", FontSize = 10, Font = FieldFont.Times, Align = TextAlign.Center },
        new() { Name = "agree", Kind = FieldKind.CheckBox, PageIndex = page, Rect = new(72, 360, 86, 374), Value = "Yes" },
        new() { Name = "color", Kind = FieldKind.Radio, PageIndex = page, Rect = new(72, 320, 86, 334), ExportValue = "Red" },
        new() { Name = "color", Kind = FieldKind.Radio, PageIndex = page, Rect = new(100, 320, 114, 334), ExportValue = "Blue", Value = "Blue" },
        new() { Name = "size", Kind = FieldKind.Dropdown, PageIndex = page, Rect = new(72, 280, 200, 300), Options = ["Small", "Medium", "Large"], Value = "Medium" },
        new() { Name = "pick", Kind = FieldKind.ListBox, PageIndex = page, Rect = new(72, 200, 200, 270), Options = ["One", "Two"], Value = "Two" },
        new() { Name = "when", Kind = FieldKind.Date, PageIndex = page, Rect = new(72, 160, 200, 180), DateFormat = "dd/mm/yyyy", Value = "08/12/2026" },
        new() { Name = "sign", Kind = FieldKind.Signature, PageIndex = page, Rect = new(72, 100, 300, 140) },
    ];

    private static (FormReadResult Read, PdfSource Source) Reopen(byte[] bytes)
    {
        var source = PdfSource.Open(bytes);
        return (FormReader.Read(source), source);
    }

    private static byte[] SaveNew(byte[] pdf, IReadOnlyList<FormField> fields)
    {
        using var source = PdfSource.Open(pdf);
        return FormWriter.Save(source, FormReader.Read(source), fields);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Every_field_kind_survives_a_save(bool xrefStream)
    {
        var pdf = SamplePdf.Create(xrefStream: xrefStream);
        var saved = SaveNew(pdf, AllKinds());

        Assert.Equal(pdf, saved[..pdf.Length]); // Incremental: the original bytes are untouched.
        var (read, source) = Reopen(saved);
        using (source)
        {
            Assert.Equal(source.XrefIsTable, !xrefStream);
            var byName = read.Fields.GroupBy(f => f.Name).ToDictionary(g => g.Key, g => g.ToList());
            Assert.Equal(["address.street", "agree", "color", "name", "notes", "pick", "sign", "size", "when"], byName.Keys.Order());

            var name = byName["name"][0];
            Assert.Equal(FieldKind.Text, name.Kind);
            Assert.Equal("Ada Lovelace", name.Value);
            Assert.Equal("Your full name", name.Tooltip);
            Assert.True(name.Required);
            Assert.Equal(new PdfRect(72, 600, 300, 620), name.Rect);

            Assert.Equal("12 Café Row", byName["address.street"][0].Value);
            Assert.Equal(40, byName["address.street"][0].MaxLength);

            var notes = byName["notes"][0];
            Assert.True(notes.Multiline);
            Assert.Equal("Line one\nLine two", notes.Value);
            Assert.Equal(FieldFont.Times, notes.Font);
            Assert.Equal(10, notes.FontSize);
            Assert.Equal(TextAlign.Center, notes.Align);

            Assert.True(byName["agree"][0].IsOn);
            var radios = byName["color"];
            Assert.Equal(["Red", "Blue"], radios.Select(r => r.ExportValue));
            Assert.Equal([false, true], radios.Select(r => r.IsOn));

            Assert.Equal(FieldKind.Dropdown, byName["size"][0].Kind);
            Assert.Equal(["Small", "Medium", "Large"], byName["size"][0].Options);
            Assert.Equal("Medium", byName["size"][0].Value);
            Assert.Equal(FieldKind.ListBox, byName["pick"][0].Kind);
            Assert.Equal("Two", byName["pick"][0].Value);

            Assert.Equal(FieldKind.Date, byName["when"][0].Kind);
            Assert.Equal("dd/mm/yyyy", byName["when"][0].DateFormat);
            Assert.Equal(FieldKind.Signature, byName["sign"][0].Kind);

            // Tab order is the model's order.
            Assert.Equal(AllKinds().Select(f => f.Name).Distinct(), read.Fields.Select(f => f.Name).Distinct());
        }
    }

    [Fact]
    public void Saving_twice_replaces_fields_and_chains_the_update()
    {
        var first = SaveNew(SamplePdf.Create(), AllKinds());
        var (read, source) = Reopen(first);
        byte[] second;
        using (source)
        {
            var fields = read.Fields;
            fields.RemoveAll(f => f.Name == "notes");
            fields.Single(f => f.Name == "name").Value = "Grace Hopper";
            fields.Single(f => f.Name == "name").Rect = new PdfRect(80, 610, 310, 630);
            second = FormWriter.Save(source, read, fields);
        }

        var (again, source2) = Reopen(second);
        using (source2)
        {
            Assert.DoesNotContain(again.Fields, f => f.Name == "notes");
            var name = again.Fields.Single(f => f.Name == "name");
            Assert.Equal("Grace Hopper", name.Value);
            Assert.Equal(new PdfRect(80, 610, 310, 630), name.Rect);

            // The page lists exactly one widget per remaining box (old widgets were dropped).
            Assert.Equal(again.Fields.Count, AnnotCount(source2, 0));
        }
    }

    [Fact]
    public void A_radio_groups_box_is_kept()
    {
        PdfRect box = new(60, 300, 200, 350);
        var saved = SaveNew(SamplePdf.Create(),
        [
            new FormField { Name = "size", Kind = FieldKind.Radio, Rect = new(72, 320, 86, 334), ExportValue = "S", GroupBox = box },
            new FormField { Name = "size", Kind = FieldKind.Radio, Rect = new(100, 320, 114, 334), ExportValue = "L", GroupBox = box },
            new FormField { Name = "plain", Kind = FieldKind.Radio, Rect = new(72, 200, 86, 214), ExportValue = "Yes" },
        ]);
        var (read, source) = Reopen(saved);
        using (source)
        {
            Assert.All(read.Fields.Where(f => f.Name == "size"), f => Assert.Equal(box, f.GroupBox));
            Assert.Null(read.Fields.Single(f => f.Name == "plain").GroupBox);
        }
    }

    [Fact]
    public void A_signed_signature_fields_signature_is_kept_in_the_field()
    {
        var rgba = new byte[4 * 2 * 4];
        for (var i = 0; i < rgba.Length; i += 4)
        {
            rgba[i + 3] = (byte)(i % 8 == 0 ? 255 : 0); // Ink and gaps, so it has a mask.
        }

        var saved = SaveNew(SamplePdf.Create(),
        [
            new FormField { Name = "signed", Kind = FieldKind.Signature, Rect = new(100, 100, 280, 140), SignatureImage = new PDFinium.Core.Annotations.ImageData(4, 2, rgba, null) },
            new FormField { Name = "blank", Kind = FieldKind.Signature, Rect = new(100, 200, 280, 240) },
        ]);
        Assert.Contains("/PDFiniumSigned true", Encoding.Latin1.GetString(saved), StringComparison.Ordinal);
        var (read, source) = Reopen(saved);
        using (source)
        {
            var signed = read.Fields.Single(f => f.Name == "signed").SignatureImage;
            Assert.NotNull(signed);
            Assert.Equal((4, 2), (signed.Width, signed.Height));
            Assert.Equal(rgba, signed.Rgba);
            Assert.Null(read.Fields.Single(f => f.Name == "blank").SignatureImage);
        }
    }

    [Theory]
    [InlineData(90)]
    [InlineData(180)]
    [InlineData(270)]
    public void Rotated_pages_get_rotated_appearances(int rotate)
    {
        var saved = SaveNew(SamplePdf.Create([rotate]), [new FormField { Name = "t", Kind = FieldKind.Text, Rect = new(100, 100, 130, 300), Value = "Hi" }]);
        var text = Encoding.Latin1.GetString(saved);
        Assert.Matches($"/MK <<[^>]*/R {rotate}", text);
        Assert.Contains("/Matrix [", text, StringComparison.Ordinal);
        var (read, source) = Reopen(saved);
        using (source)
        {
            Assert.Equal(new PdfRect(100, 100, 130, 300), read.Fields.Single().Rect);
        }
    }

    [Fact]
    public void Kept_fields_and_other_annotations_stay()
    {
        // A push button (kept as is), a text field (replaced by the model) and a link annotation.
        var pdf = SamplePdf.Create(
            catalogExtra: "/AcroForm << /Fields [6 0 R 7 0 R] /NeedAppearances true >>",
            pageExtra: _ => "/Annots [6 0 R 7 0 R 8 0 R]",
            extraObjects:
            [
                "<< /FT /Btn /Ff 65536 /T (go) /Type /Annot /Subtype /Widget /Rect [10 10 50 30] /P 4 0 R >>",
                "<< /FT /Tx /T (old) /V (before) /Type /Annot /Subtype /Widget /Rect [60 10 200 30] /P 4 0 R >>",
                "<< /Type /Annot /Subtype /Link /Rect [300 10 400 30] /A << /S /URI /URI (https://example.com) >> >>",
            ]);

        var (read, source) = Reopen(pdf);
        byte[] saved;
        using (source)
        {
            Assert.Equal(1, read.KeptFieldCount);
            Assert.Equal("before", read.Fields.Single().Value);
            read.Fields.Single().Value = "after";
            saved = FormWriter.Save(source, read, read.Fields);
        }

        var (again, source2) = Reopen(saved);
        using (source2)
        {
            Assert.Equal(1, again.KeptFieldCount);
            Assert.Equal("after", again.Fields.Single().Value);
            Assert.Equal(3, AnnotCount(source2, 0));
            var acro = source2.Get<UglyToad.PdfPig.Tokens.DictionaryToken>(source2.Catalog, "AcroForm")!;
            Assert.False(acro.Data.ContainsKey("NeedAppearances"));
        }
    }

    [Fact]
    public void Scripts_PDFinium_does_not_run_are_counted_and_its_own_date_scripts_are_not()
    {
        // A total that calculates, a number format, a date (understood), a check inherited from a
        // parent field, and a plain field.
        var pdf = SamplePdf.Create(
            catalogExtra: "/AcroForm << /Fields [6 0 R 7 0 R 8 0 R 9 0 R 11 0 R] >>",
            pageExtra: _ => "/Annots [6 0 R 7 0 R 8 0 R 10 0 R 11 0 R]",
            extraObjects:
            [
                "<< /FT /Tx /T (total) /AA << /C << /S /JavaScript /JS (AFSimple_Calculate\\(\"SUM\", new Array \\(\"a\", \"b\"\\)\\);) >> >> /Type /Annot /Subtype /Widget /Rect [10 10 90 30] /P 4 0 R >>",
                "<< /FT /Tx /T (amount) /AA << /F << /S /JavaScript /JS (AFNumber_Format\\(2, 0, 0, 0, \"$\", true\\);) >> >> /Type /Annot /Subtype /Widget /Rect [100 10 190 30] /P 4 0 R >>",
                "<< /FT /Tx /T (when) /AA << /F << /S /JavaScript /JS (AFDate_FormatEx\\(\"mm/dd/yyyy\"\\);) >> /K << /S /JavaScript /JS (AFDate_KeystrokeEx\\(\"mm/dd/yyyy\"\\);) >> >> /Type /Annot /Subtype /Widget /Rect [200 10 290 30] /P 4 0 R >>",
                "<< /FT /Tx /T (age) /AA << /V << /S /JavaScript /JS (if \\(event.value > 120\\) event.rc = false;) >> >> /Kids [10 0 R] >>",
                "<< /T (years) /Parent 9 0 R /Type /Annot /Subtype /Widget /Rect [300 10 390 30] /P 4 0 R >>",
                "<< /FT /Tx /T (plain) /Type /Annot /Subtype /Widget /Rect [400 10 490 30] /P 4 0 R >>",
            ]);

        var (read, source) = Reopen(pdf);
        using (source)
        {
            Assert.Equal(5, read.Fields.Count);
            Assert.Equal(FieldKind.Date, read.Fields.Single(f => f.Name == "when").Kind);
            Assert.Equal(3, read.ScriptedFieldCount);
        }

        // A form PDFinium made, with its date scripts, has none it doesn't run.
        var made = SaveNew(SamplePdf.Create(), AllKinds());
        var (madeRead, madeSource) = Reopen(made);
        using (madeSource)
        {
            Assert.Contains(madeRead.Fields, f => f.Kind == FieldKind.Date);
            Assert.Equal(0, madeRead.ScriptedFieldCount);
        }
    }

    [Fact]
    public void Validation_catches_clashing_names()
    {
        Assert.NotEmpty(FormWriter.Validate([new() { Name = "a", Kind = FieldKind.Text }, new() { Name = "a.b", Kind = FieldKind.Text }]));
        Assert.NotEmpty(FormWriter.Validate([new() { Name = "a", Kind = FieldKind.Text }, new() { Name = "a", Kind = FieldKind.CheckBox }]));
        Assert.NotEmpty(FormWriter.Validate([new() { Name = "a..b", Kind = FieldKind.Text }]));
        Assert.Empty(FormWriter.Validate(AllKinds()));
    }

    [Fact]
    public async Task Pdfium_opens_and_renders_the_saved_file()
    {
        var saved = SaveNew(SamplePdf.Create([0, 90]), [.. AllKinds(0), .. AllKinds(1)]);
        await using var doc = await PdfiumDocument.OpenAsync(saved);
        var sizes = await doc.GetPageSizesAsync();
        Assert.Equal(2, sizes.Length);
        var buffer = new byte[200 * 260 * 4];
        await doc.RenderAsync(1, 200, 260, buffer, 200 * 4, CancellationToken.None);
        Assert.Contains(buffer, b => b != 0xFF); // Something drew.
    }

    [Fact]
    public async Task A_signed_fields_signature_prints()
    {
        var ink = new byte[4 * 2 * 4];
        for (var i = 3; i < ink.Length; i += 4)
        {
            ink[i] = 255; // Black, opaque.
        }

        var saved = SaveNew(SamplePdf.Create(),
            [new FormField { Name = "signed", Kind = FieldKind.Signature, Rect = new(100, 100, 280, 140), SignatureImage = new PDFinium.Core.Annotations.ImageData(4, 2, ink, null) },]);

        // As printing and exporting do: the fields drawn into the page, then the page rendered.
        using var built = PdfSource.Open(saved);
        await using var doc = await PdfiumDocument.OpenAsync(Flattener.Flatten(built, forms: true, comments: false).Bytes);
        var buffer = new byte[612 * 792 * 4];
        await doc.RenderOutputAsync(0, 612, 792, buffer, 612 * 4, printing: false, TestContext.Current.CancellationToken);
        byte At(int x, double userY) => buffer[((792 - (int)userY) * 612 + x) * 4];
        Assert.True(At(190, 120) < 80, $"the signature's middle is dark ({At(190, 120)})");
        Assert.True(At(190, 300) > 200, "the page away from it is not");
    }

    [Fact]
    public async Task Pdfium_form_engine_reads_the_same_fields()
    {
        var saved = SaveNew(SamplePdf.Create([0, 90]), [.. AllKinds(0), .. AllKinds(1).Select(f => { f.Name = "p2." + f.Name; return f; })]);
        await using var doc = await PdfiumDocument.OpenAsync(saved);
        var fields = await doc.ReadFormFieldsAsync();
        Assert.Equal(20, fields.Count);

        PdfiumField One(string name) => fields.Single(f => f.Name == name);
        Assert.Equal(PdfiumFieldType.TextField, One("name").Type);
        Assert.Equal("Ada Lovelace", One("name").Value);
        Assert.Equal("12 Café Row", One("address.street").Value);
        Assert.Equal("Line one\nLine two", One("notes").Value);
        Assert.Equal(PdfiumFieldType.CheckBox, One("agree").Type);
        Assert.True(One("agree").Checked);
        var radios = fields.Where(f => f.Name == "color").ToList();
        Assert.Equal([false, true], radios.Select(r => r.Checked));
        Assert.All(radios, r => Assert.Equal(PdfiumFieldType.RadioButton, r.Type));
        Assert.Equal(PdfiumFieldType.ComboBox, One("size").Type);
        Assert.Equal("Medium", One("size").Value);
        Assert.Equal(PdfiumFieldType.ListBox, One("pick").Type);
        Assert.Equal(PdfiumFieldType.Signature, One("sign").Type);
        Assert.Equal(1, One("p2.name").Page);
        Assert.Equal(2, One("name").Flags & 2); // Required.
    }

    private static int AnnotCount(PdfSource source, int page) =>
        source.Get<UglyToad.PdfPig.Tokens.ArrayToken>(source.Pages[page].Dict, "Annots")?.Data.Count ?? 0;
}
