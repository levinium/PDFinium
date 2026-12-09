using PDFinium.Core;
using PDFinium.Core.Forms;

namespace PDFinium.Tests;

/// <summary>PDFinium's widths for the standard fonts match PDFium's, so text wraps where it will print.</summary>
public class FontMetricsTests
{
    [Fact]
    public async Task Standard_font_widths_match_the_fonts_PDFium_draws()
    {
        var fonts = new (string Name, FieldFont Family, bool Bold, bool Italic)[]
        {
            ("Helvetica", FieldFont.Helvetica, false, false), ("Helvetica-Bold", FieldFont.Helvetica, true, false),
            ("Helvetica-Oblique", FieldFont.Helvetica, false, true), ("Helvetica-BoldOblique", FieldFont.Helvetica, true, true),
            ("Times-Roman", FieldFont.Times, false, false), ("Times-Bold", FieldFont.Times, true, false),
            ("Times-Italic", FieldFont.Times, false, true), ("Times-BoldItalic", FieldFont.Times, true, true),
            ("Courier-Bold", FieldFont.Courier, true, false),
        };
        var chars = new string([.. Enumerable.Range(33, 94).Select(i => (char)i)]);
        var escaped = chars.Replace("\\", "\\\\").Replace("(", @"\(").Replace(")", @"\)");
        var resources = string.Concat(fonts.Select((f, i) => $"/G{i} << /Type /Font /Subtype /Type1 /BaseFont /{f.Name} >> "));
        var content = string.Concat(fonts.Select((f, i) => $"BT /G{i} 10 Tf 20 {700 - i * 40} Td (a {escaped}) Tj ET\n"));
        var path = Path.Combine(Path.GetTempPath(), "pdfinium-metrics-" + Guid.NewGuid().ToString("N") + ".pdf");
        File.WriteAllBytes(path, SamplePdf.Create([0], fontsExtra: resources, content: _ => content));
        try
        {
            await using var doc = await DocumentSession.OpenAsync(path);
            var lines = await doc.TextLinesAsync(0);
            Assert.Equal(fonts.Length, lines.Count);
            // Where PDFium has no built-in standard fonts it draws them with substitutes, whose
            // widths are not Adobe's: plain Helvetica shows which it is.
            var plain = lines.Single(l => l.OwnFont == "Helvetica");
            // Linux builds substitute even where plain Helvetica happens to match (bold and
            // oblique differ in a few characters), so the comparison is made only elsewhere.
            if (OperatingSystem.IsLinux() || (" " + chars).Any(c => plain.Advances.TryGetValue(c, out var w) && Math.Abs(w * 1000 - FontMetrics.CharWidth(FieldFont.Helvetica, false, false, c)) > 1))
            {
                Assert.Skip("PDFium draws the standard fonts with substitutes here, so its widths are not Adobe's.");
            }

            var wrong = new List<string>();
            foreach (var line in lines)
            {
                var font = fonts.Single(f => f.Name == line.OwnFont);
                foreach (var c in (" " + chars).Where(line.Advances.ContainsKey))
                {
                    var ours = FontMetrics.CharWidth(font.Family, font.Bold, font.Italic, c);
                    if (Math.Abs(line.Advances[c] * 1000 - ours) > 1)
                    {
                        wrong.Add($"{font.Name} '{c}': PDFium {line.Advances[c] * 1000:0}, ours {ours}");
                    }
                }

                Assert.True(line.Advances.Count > 90, $"{font.Name} has widths for its characters ({line.Advances.Count})");
            }

            Assert.Empty(wrong);
        }
        finally
        {
            File.Delete(path);
        }
    }
}
