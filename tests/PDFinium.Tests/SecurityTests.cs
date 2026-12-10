using System.Text;
using PDFinium.Core;
using PDFinium.Core.Pdf;
using PDFinium.Pdfium;

namespace PDFinium.Tests;

/// <summary>Password protection: new AES-256, and files protected the older ways kept as they were.</summary>
public class SecurityTests
{
    private const string Secret = "Quarterly figures";

    private static string Plain()
    {
        var path = Path.Combine(Path.GetTempPath(), "pdfinium-sec-" + Guid.NewGuid().ToString("N") + ".pdf");
        File.WriteAllBytes(path, SamplePdf.Create([0], content: _ => $"BT /F1 18 Tf 72 700 Td ({Secret}) Tj ET"));
        return path;
    }

    private static async Task<string> Words(DocumentSession doc) =>
        string.Join(" ", (await doc.TextLinesAsync(0)).Select(l => l.Text.Trim()));

    [Fact]
    public async Task New_protection_needs_its_passwords_and_keeps_its_limits()
    {
        var path = Plain();
        try
        {
            await using (var doc = await DocumentSession.OpenAsync(path))
            {
                doc.SetProtection(new Protection("open me", "owner pass", PdfPermissions.Print | PdfPermissions.FillForms));
                Assert.True(doc.Protection.Pending);
                await doc.SaveAsync();
                Assert.False(doc.Protection.Limited); // Whoever set the passwords keeps every right.
            }

            Assert.DoesNotContain(Secret, Encoding.Latin1.GetString(File.ReadAllBytes(path)));
            var refused = await Assert.ThrowsAsync<PdfiumException>(() => DocumentSession.OpenAsync(path));
            Assert.Equal(PdfiumError.Password, refused.Error);

            await using (var doc = await DocumentSession.OpenAsync(path, "open me"))
            {
                Assert.Contains(Secret, await Words(doc));
                Assert.Equal(new ProtectionStatus(true, true, PdfPermissions.Print | PdfPermissions.FillForms, "AES-256", false, true, false), doc.Protection);

                // Limits: a change to the document isn't saved until the permissions password is given.
                doc.SetInfo(doc.Info with { Title = "Changed" });
                await Assert.ThrowsAsync<InvalidOperationException>(() => doc.SaveAsync());
                Assert.False(doc.UnlockPermissions("wrong"));
                Assert.True(doc.UnlockPermissions("owner pass"));
                await doc.SaveAsync();
            }

            await using (var doc = await DocumentSession.OpenAsync(path, "owner pass"))
            {
                Assert.Equal("Changed", doc.Info.Title);
                Assert.True(doc.Protection is { IsProtected: true, HasOpenPassword: true, Limited: false, CanChange: true });
                doc.SetProtection(null);
                await doc.SaveAsync();
            }

            await using (var doc = await DocumentSession.OpenAsync(path))
            {
                Assert.False(doc.Protection.IsProtected);
                Assert.Contains(Secret, await Words(doc));
            }
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task Limits_without_an_open_password_open_freely()
    {
        var path = Plain();
        try
        {
            await using (var doc = await DocumentSession.OpenAsync(path))
            {
                doc.SetProtection(new Protection("", "owner pass", PdfPermissions.Print));
                await doc.SaveAsync();
            }

            await using (var doc = await DocumentSession.OpenAsync(path))
            {
                Assert.True(doc.Protection is { IsProtected: true, HasOpenPassword: false, Limited: true, Allowed: PdfPermissions.Print });
                Assert.True(doc.IsChangeLimited);
            }
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Older_protection_is_read_and_kept(bool aes)
    {
        var path = Plain();
        try
        {
            using (var source = PdfSource.Open(File.ReadAllBytes(path)))
            {
                var security = StandardSecurity.CreateLegacy("user", "owner", PdfPermissions.All, Guid.NewGuid().ToByteArray(), aes);
                File.WriteAllBytes(path, PdfRewriter.Write(source, new Dictionary<long, PdfValue>(), security));
            }

            await using (var doc = await DocumentSession.OpenAsync(path, "user"))
            {
                Assert.Contains(Secret, await Words(doc)); // PDFium reads what was written.
                Assert.True(doc.CanSave);
                Assert.Equal(aes ? "AES-128" : "RC4 128-bit", doc.Protection.Method);
                doc.SetInfo(doc.Info with { Author = "Kept" });
                await doc.SaveAsync();
            }

            await Assert.ThrowsAsync<PdfiumException>(() => DocumentSession.OpenAsync(path));
            await using (var doc = await DocumentSession.OpenAsync(path, "owner"))
            {
                Assert.Equal("Kept", doc.Info.Author);
                Assert.Contains(Secret, await Words(doc));
                Assert.Equal(aes ? "AES-128" : "RC4 128-bit", doc.Protection.Method);
            }
        }
        finally
        {
            File.Delete(path);
        }
    }
}
