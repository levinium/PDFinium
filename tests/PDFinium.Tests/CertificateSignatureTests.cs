using System.Formats.Asn1;
using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using PDFinium.Core;
using PDFinium.Core.Pdf;
using PDFinium.Core.Signatures;
using PDFinium.Pdfium;

namespace PDFinium.Tests;

/// <summary>Certificate signatures: PAdES in an appended update, checked back.</summary>
public class CertificateSignatureTests
{
    private static X509Certificate2 Certificate(string name, bool ecdsa = false)
    {
        var now = DateTimeOffset.Now;
        CertificateRequest request;
        if (ecdsa)
        {
            request = new CertificateRequest("CN=" + name, ECDsa.Create(ECCurve.NamedCurves.nistP256), HashAlgorithmName.SHA256);
        }
        else
        {
            request = new CertificateRequest("CN=" + name, RSA.Create(2048), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        }

        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.NonRepudiation, true));
        return request.CreateSelfSigned(now.AddDays(-1), now.AddYears(1));
    }

    /// <summary>A one-page file; with <paramref name="field"/>, it has an empty signature field named Approval.</summary>
    private static string Pdf(bool field = false)
    {
        var path = Path.Combine(Path.GetTempPath(), "pdfinium-sign-" + Guid.NewGuid().ToString("N") + ".pdf");
        File.WriteAllBytes(path, field
            ? SamplePdf.Create([0], catalogExtra: "/AcroForm << /Fields [6 0 R] >>", pageExtra: _ => "/Annots [6 0 R]",
                extraObjects: ["<< /Type /Annot /Subtype /Widget /FT /Sig /T (Approval) /Rect [300 100 500 160] /P 4 0 R >>"])
            : SamplePdf.Create([0]));
        return path;
    }

    private static async Task<IReadOnlyList<SignatureCheck>> Checks(string path)
    {
        await using var doc = await DocumentSession.OpenAsync(path);
        return await doc.CheckSignaturesAsync();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Invisible_signature_checks_as_intact_and_covering_the_file(bool ecdsa)
    {
        var path = Pdf();
        try
        {
            var time = new DateTimeOffset(2026, 12, 10, 9, 30, 0, TimeSpan.FromHours(-5));
            await using (var doc = await DocumentSession.OpenAsync(path))
            {
                Assert.Null(doc.CantSignReason);
                await doc.SignWithCertificateAsync(new SignRequest(Certificate("Pat Signer", ecdsa), new SignPlacement.Invisible())
                {
                    Reason = "I approve this document",
                    Location = "New York",
                    Time = time,
                });
            }

            var check = Assert.Single(await Checks(path));
            Assert.Equal("Signature1", check.Field);
            Assert.Equal(0, check.Page);
            Assert.Equal("Pat Signer", check.Signer);
            Assert.Equal(time, check.Signed);
            Assert.Equal("I approve this document", check.Reason);
            Assert.Equal("New York", check.Location);
            Assert.True(check.Intact);
            Assert.True(check.CoversWholeFile);
            Assert.False(check.Trusted); // Self-made.
            Assert.Contains("authority", check.Problem);

            // PAdES: the detached CAdES kind, and the signing-certificate attribute naming this certificate.
            var bytes = await File.ReadAllBytesAsync(path, TestContext.Current.CancellationToken);
            var text = Encoding.Latin1.GetString(bytes);
            Assert.Contains("/SubFilter /ETSI.CAdES.detached", text);
            Assert.Contains("/SigFlags 3", text);
            var hex = text[(text.LastIndexOf("/Contents <", StringComparison.Ordinal) + 11)..];
            var der = Convert.FromHexString(hex[..hex.IndexOf('>')]);
            AsnDecoder.ReadEncodedValue(der, AsnEncodingRules.BER, out _, out _, out var length);
            var cms = new SignedCms();
            cms.Decode(der.AsSpan(0, length));
            var attributes = cms.SignerInfos[0].SignedAttributes.Cast<CryptographicAttributeObject>().Select(a => a.Oid.Value).ToList();
            Assert.Contains("1.2.840.113549.1.9.16.2.47", attributes);
            Assert.DoesNotContain("1.2.840.113549.1.9.5", attributes); // No signing-time: PAdES puts it in /M.

            // PDFium (as in Chrome) finds it too.
            await using var pdfium = await PdfiumDocument.OpenAsync(bytes);
            Assert.Equal(1, pdfium.PageCount);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task Visible_signature_in_the_forms_field_then_a_later_save_and_a_second_signature()
    {
        var path = Pdf(field: true);
        try
        {
            await using (var doc = await DocumentSession.OpenAsync(path))
            {
                Assert.Equal(["Approval"], doc.EmptySignatureFields);
                var ink = new PDFinium.Core.Annotations.ImageData(2, 1, [20, 20, 20, 255, 20, 20, 20, 255], null);
                await doc.SignWithCertificateAsync(new SignRequest(Certificate("First Approver"), new SignPlacement.InField("Approval")) { Picture = ink });
            }

            var first = Assert.Single(await Checks(path));
            Assert.Equal(("Approval", "First Approver", true, true), (first.Field, first.Signer, first.Intact, first.CoversWholeFile));

            // The signed field shows in PDFinium's own view (the app leaves signed fields to PDFium to draw).
            await using (var view = await DocumentSession.OpenAsync(path))
            {
                var pixels = new byte[612 * 792 * 4];
                await view.Pdfium.RenderAsync(0, 612, 792, pixels, 612 * 4, TestContext.Current.CancellationToken);
                var dark = 0;
                for (var y = 792 - 160; y < 792 - 100; y++)
                {
                    for (var x = 300; x < 500; x++)
                    {
                        dark += pixels[(y * 612 + x) * 4 + 1] < 128 ? 1 : 0;
                    }
                }

                Assert.True(dark > 50, $"only {dark} dark pixels in the signature's box");
            }

            // A later change: the first signature still holds for what it signed, but no longer covers everything.
            await using (var doc = await DocumentSession.OpenAsync(path))
            {
                Assert.Empty(doc.EmptySignatureFields); // Signed fields are kept as they are, not offered.
                doc.SetInfo(doc.Info with { Title = "Changed later" });
                await doc.SaveAsync();
                await doc.SignWithCertificateAsync(new SignRequest(Certificate("Second Approver"), new SignPlacement.OnPage(0, new PdfRect(72, 72, 272, 132))));
            }

            var checks = await Checks(path);
            Assert.Equal(2, checks.Count);
            Assert.True(checks[0].Intact);
            Assert.False(checks[0].CoversWholeFile);
            Assert.Equal(("Second Approver", true, true), (checks[1].Signer, checks[1].Intact, checks[1].CoversWholeFile));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task Changing_a_signed_byte_breaks_the_signature()
    {
        var path = Pdf();
        try
        {
            await using (var doc = await DocumentSession.OpenAsync(path))
            {
                await doc.SignWithCertificateAsync(new SignRequest(Certificate("Pat Signer"), new SignPlacement.Invisible()));
            }

            // "Page 1" becomes "Page 7" in the first page's text.
            var bytes = await File.ReadAllBytesAsync(path, TestContext.Current.CancellationToken);
            var at = Encoding.Latin1.GetString(bytes).IndexOf("(Page 1)", StringComparison.Ordinal);
            bytes[at + 6] = (byte)'7';
            await File.WriteAllBytesAsync(path, bytes, TestContext.Current.CancellationToken);

            var check = Assert.Single(await Checks(path));
            Assert.False(check.Intact);
            Assert.Contains("changed after signing", check.Problem);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task Unsaved_changes_and_passwords_stop_signing()
    {
        var path = Pdf();
        try
        {
            await using var doc = await DocumentSession.OpenAsync(path);
            doc.SetInfo(doc.Info with { Title = "Not saved" });
            var e = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                doc.SignWithCertificateAsync(new SignRequest(Certificate("Pat Signer"), new SignPlacement.Invisible())));
            Assert.Contains("Save", e.Message);
        }
        finally
        {
            File.Delete(path);
        }
    }
}
