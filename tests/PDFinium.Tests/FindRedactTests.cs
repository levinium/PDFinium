using PDFinium.Core;

namespace PDFinium.Tests;

/// <summary>Find and Mark: patterns and phrases found on the page and marked for redaction.</summary>
public class FindRedactTests
{
    private static readonly string[] Lines =
    [
        "SSN 123-45-6789 on file",
        "Mail ada.lovelace@example.org today",
        "Call (212) 555-0100 after noon",
        "Card 4111 1111 1111 1111 expires",
        "Not a card 4111 1111 1111 1112 here",
        "Order 1234567890123 shipped",
        "Name Ada Lovelace",
    ];

    [Fact]
    public async Task Patterns_and_phrases_are_marked_and_redacted()
    {
        var path = Path.Combine(Path.GetTempPath(), "pdfinium-findredact-" + Guid.NewGuid().ToString("N") + ".pdf");
        File.WriteAllBytes(path, SamplePdf.Create(
            [0],
            content: _ => string.Concat(Lines.Select((l, i) => $"BT /F1 12 Tf 72 {700 - i * 30} Td ({l}) Tj ET\n"))));
        try
        {
            Assert.True(DocumentSession.PassesLuhn("4111 1111 1111 1111"));
            Assert.False(DocumentSession.PassesLuhn("4111 1111 1111 1112"));

            await using var doc = await DocumentSession.OpenAsync(path);
            var marks = await doc.FindToRedactAsync(Enum.GetValues<RedactionPattern>(), ["lovelace"], cancel: TestContext.Current.CancellationToken);

            // One mark on each line that holds something private, none on the others; the email
            // line has two (the address, and "lovelace" inside it).
            var lineOf = marks.Select(m => (int)Math.Round((700 - m.Area.Bottom) / 30)).ToList();
            Assert.Equal([0, 1, 1, 2, 3, 6], lineOf.Order());
            Assert.All(marks, m => Assert.Equal(0, m.PageIndex));

            // Nothing is marked until asked; then applying takes the words out.
            Assert.Empty(doc.RedactionMarks);
            doc.SetRedactionMarks(marks, "Find and mark");
            Assert.Empty(await doc.FindToRedactAsync([RedactionPattern.SocialSecurity], [], cancel: TestContext.Current.CancellationToken)); // Already marked.
            await doc.ApplyRedactionsAsync();
            var text = string.Join("\n", (await doc.TextLinesAsync(0)).Select(l => l.Text));
            foreach (var gone in (string[])["123-45-6789", "example.org", "555-0100", "4111 1111 1111 1111 ", "Lovelace"])
            {
                Assert.DoesNotContain(gone, text, StringComparison.Ordinal);
            }

            Assert.Contains("1112", text, StringComparison.Ordinal);
            Assert.Contains("1234567890123", text, StringComparison.Ordinal);
            Assert.Contains("SSN", text, StringComparison.Ordinal);
        }
        finally
        {
            File.Delete(path);
        }
    }
}
