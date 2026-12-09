using System.Globalization;
using System.Text;
using PDFinium.Core;
using PDFinium.Core.Forms;
using PDFinium.Pdfium;
using Xunit;

namespace PDFinium.Tests;

public class FieldDetectorTests
{

    internal static async Task<DetectionResult> DetectAsync(byte[] pdf)
    {
        await using var doc = await DocumentSession.OpenAsync(pdf, path: null);
        var content = await doc.Pdfium.ReadPageContentAsync(0);
        return FieldDetector.Detect(content, doc.Pages[0].Geometry);
    }

    [Fact]
    public async Task Finds_the_blanks_of_a_drawn_form()
    {
        var result = await DetectAsync(SamplePdf.Create(content: _ => DrawnForm.Content()));
        var found = result.Fields.Select(f => $"{f.Kind}:{f.Group ?? f.Label}{(f.Multiline ? "+" : "")}").ToList();
        var expected = new[]
        {
            "Text:Name", "Text:Email", "Date:Date of birth", "CheckBox:I agree to the terms",
            "Radio:Member before?", "Radio:Member before?", "Radio:Plan", "Radio:Plan",
            "Text:Child name", "Text:Age", "Text:School", "Text:Child name", "Text:Age", "Text:School",
            "Text:Comments+", "Signature:Signature", "Date:Date",
        };
        Assert.Equal(expected, found);
        Assert.False(result.LooksScanned);

        var radios = result.Fields.Where(f => f.Kind == FieldKind.Radio).Select(f => f.Export).ToList();
        Assert.Equal(["Yes", "No", "Basic", "Family"], radios);

        // The name field sits on the underscores, from their left end.
        var name = result.Fields[0];
        Assert.InRange(name.Rect.X, 108, 112);
        Assert.InRange(name.Rect.Height, 9, 22.5);
    }

    [Fact]
    public async Task Word_style_tables_with_filled_hairline_borders_and_row_headings()
    {
        // Word draws table borders as thin filled rectangles; headings sit in the left column.
        const string content =
            "72 399.75 468 0.5 re f 72 375.75 468 0.5 re f 72 351.75 468 0.5 re f " +
            "71.75 352 0.5 48 re f 251.75 352 0.5 48 re f 539.75 352 0.5 48 re f " +
            "BT /F1 11 Tf 78 384 Td (Emergency contact) Tj ET BT /F1 11 Tf 78 360 Td (Phone) Tj ET";
        var result = await DetectAsync(SamplePdf.Create(content: _ => content));
        Assert.Equal(["Emergency contact", "Phone"], result.Fields.Select(f => f.Label));
        Assert.All(result.Fields, f => Assert.InRange(f.Rect.X, 252, 256));
    }

    [Fact]
    public async Task A_separate_box_takes_the_heading_above_it_not_the_table_above_that()
    {
        // A two-row table, then a "Comments" heading line, then a one-cell box: the box is not
        // part of the table, so its label is the heading, not the table's last row.
        const string content =
            "72 499.75 468 0.5 re f 72 475.75 468 0.5 re f 72 451.75 468 0.5 re f " +
            "71.75 452 0.5 48 re f 251.75 452 0.5 48 re f 539.75 452 0.5 48 re f " +
            "BT /F1 11 Tf 78 484 Td (Relationship) Tj ET BT /F1 11 Tf 78 460 Td (Phone) Tj ET " +
            "BT /F1 11 Tf 72 428 Td (Comments) Tj ET " +
            "72 419.75 468 0.5 re f 72 339.75 468 0.5 re f 71.75 340 0.5 80 re f 539.75 340 0.5 80 re f";
        var result = await DetectAsync(SamplePdf.Create(content: _ => content));
        Assert.Equal(["Relationship", "Phone", "Comments"], result.Fields.Select(f => f.Label));
        Assert.True(result.Fields[2].Multiline);
    }

    [Fact]
    public async Task Rotated_pages_still_find_the_fields_upright()
    {
        // A landscape media box shown turned 90 degrees, its content drawn turned the other
        // way so the page reads upright: how scanners and some exporters write portrait pages.
        var upright = await DetectAsync(SamplePdf.Create(content: _ => DrawnForm.Content()));
        var rotated = await DetectAsync(SamplePdf.Create([90], pageExtra: _ => "/MediaBox [0 0 792 612]", content: _ => "q 0 1 -1 0 792 0 cm " + DrawnForm.Content() + " Q"));
        Assert.Equal(upright.Fields.Select(f => (f.Kind, f.Label)), rotated.Fields.Select(f => (f.Kind, f.Label)));
        for (var i = 0; i < upright.Fields.Count; i++)
        {
            Assert.InRange(rotated.Fields[i].Rect.X - upright.Fields[i].Rect.X, -1, 1);
            Assert.InRange(rotated.Fields[i].Rect.Y - upright.Fields[i].Rect.Y, -1, 1);
        }
    }

    [Fact]
    public async Task A_page_with_only_text_has_no_fields_and_is_not_a_scan()
    {
        var result = await DetectAsync(SamplePdf.Create());
        Assert.Empty(result.Fields);
        Assert.False(result.LooksScanned);
    }

    [Fact]
    public void Existing_fields_are_left_alone()
    {
        var geometry = new PageGeometry(new PdfRect(0, 0, 612, 792), 0);
        var line = new PagePath(new PdfRect(120, 668, 400, 668), Stroke: true, Fill: false, HasCurves: false, [new PageLine(120, 668, 400, 668)]);
        var content = new PageContent([], [line], []);
        Assert.Single(FieldDetector.Detect(content, geometry).Fields);
        Assert.Empty(FieldDetector.Detect(content, geometry, [new ViewRect(120, 106, 280, 18)]).Fields);
    }

    [Fact]
    public void A_page_that_is_one_big_image_reads_as_a_scan()
    {
        var geometry = new PageGeometry(new PdfRect(0, 0, 612, 792), 0);
        var result = FieldDetector.Detect(new PageContent([], [], [new PdfRect(0, 0, 612, 792)]), geometry);
        Assert.True(result.LooksScanned);
    }
}
