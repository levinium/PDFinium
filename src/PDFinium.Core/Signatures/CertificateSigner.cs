using System.Formats.Asn1;
using System.Globalization;
using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using PDFinium.Core.Annotations;
using PDFinium.Core.Forms;
using PDFinium.Core.Pdf;
using PDFinium.Pdfium;
using UglyToad.PdfPig.Tokens;

namespace PDFinium.Core.Signatures;

/// <summary>Where a certificate signature goes.</summary>
public abstract record SignPlacement
{
    /// <summary>Not drawn: only listed in the reader's signatures panel.</summary>
    public sealed record Invisible : SignPlacement;

    /// <summary>Into a signature field the form already has, unsigned.</summary>
    public sealed record InField(string Name) : SignPlacement;

    /// <summary>A new box, in the page's own space (points, y up).</summary>
    public sealed record OnPage(int Page, PdfRect Rect) : SignPlacement;
}

/// <summary>What to sign with and what to say: the reason and place shown with the signature.</summary>
public sealed record SignRequest(X509Certificate2 Certificate, SignPlacement Placement)
{
    public string Reason { get; init; } = "";

    public string Location { get; init; } = "";

    /// <summary>A picture of a handwritten signature, drawn beside the details in a visible box.</summary>
    public ImageData? Picture { get; init; }

    /// <summary>Other certificates of the signer's chain, sent with the signature (from a .pfx file).</summary>
    public X509Certificate2Collection Chain { get; init; } = [];

    /// <summary>The time written with it; now when null.</summary>
    public DateTimeOffset? Time { get; init; }
}

/// <summary>
/// Signs a PDF with a certificate, as PAdES (a CAdES detached CMS signature with ETSI's
/// signing-certificate attribute, the time in /M), in an incremental update so earlier
/// signatures stay valid.
/// </summary>
public static class CertificateSigner
{
    private const string Sha256 = "2.16.840.1.101.3.4.2.1";
    private const string SigningCertificateV2 = "1.2.840.113549.1.9.16.2.47";
    private const string ByteRangeGap = "[0 0000000000 0000000000 0000000000]";

    /// <summary>The certificates on this computer that can sign: with their private key, in date, for signing.</summary>
    public static IReadOnlyList<X509Certificate2> FromThisComputer()
    {
        try
        {
            using var store = new X509Store(StoreName.My, StoreLocation.CurrentUser);
            store.Open(OpenFlags.ReadOnly | OpenFlags.OpenExistingOnly);
            var now = DateTime.Now;
            return [.. store.Certificates.Where(c => c.HasPrivateKey && c.NotBefore <= now && c.NotAfter >= now && CanSign(c))
                .OrderBy(c => c.GetNameInfo(X509NameType.SimpleName, false), StringComparer.CurrentCultureIgnoreCase)];
        }
        catch (CryptographicException)
        {
            return [];
        }
    }

    /// <summary>A certificate with its private key from a .pfx or .p12 file, and the rest of its chain.</summary>
    /// <exception cref="InvalidOperationException">The password is wrong, or the file holds no key that can sign.</exception>
    public static (X509Certificate2 Certificate, X509Certificate2Collection Chain) FromFile(string path, string password)
    {
        X509Certificate2Collection all;
        try
        {
            // macOS has no keys held only in memory; there they go in a temporary keychain.
            var flags = OperatingSystem.IsMacOS() ? X509KeyStorageFlags.DefaultKeySet : X509KeyStorageFlags.EphemeralKeySet;
            all = X509CertificateLoader.LoadPkcs12CollectionFromFile(path, password, flags);
        }
        catch (CryptographicException e)
        {
            throw new InvalidOperationException("PDFinium couldn't open this file: the password may be wrong. (" + e.Message + ")", e);
        }

        var signer = all.FirstOrDefault(c => c.HasPrivateKey && CanSign(c))
            ?? throw new InvalidOperationException("This file has no certificate with a private key for signing.");
        var chain = new X509Certificate2Collection();
        chain.AddRange(all.Where(c => !ReferenceEquals(c, signer)).ToArray());
        return (signer, chain);
    }

    /// <summary>The name a certificate is shown by: its owner, issuer and end date.</summary>
    public static string Describe(X509Certificate2 certificate) =>
        $"{certificate.GetNameInfo(X509NameType.SimpleName, false)} (from {certificate.GetNameInfo(X509NameType.SimpleName, true)}, until {certificate.NotAfter.ToString("d", CultureInfo.CurrentCulture)})";

    /// <summary>The certificate's own name for its owner.</summary>
    public static string Owner(X509Certificate2 certificate) => certificate.GetNameInfo(X509NameType.SimpleName, false);

    private static bool CanSign(X509Certificate2 certificate) =>
        certificate.Extensions.OfType<X509KeyUsageExtension>().FirstOrDefault() is not { } usage
        || (usage.KeyUsages & (X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.NonRepudiation)) != 0;

    /// <summary>The signed file: <paramref name="source"/> with the signature added after it.</summary>
    /// <exception cref="InvalidOperationException">The file can't be signed as asked (the message says why).</exception>
    public static byte[] Sign(PdfSource source, FormReadResult read, SignRequest request)
    {
        // Room for the signature; a long chain needs more, which shows only after signing once.
        var room = 16384;
        while (true)
        {
            var (file, contentsAt) = Prepare(source, read, request, room);
            var ranges = Patch(file, contentsAt, room);
            var signed = new byte[ranges[1] + ranges[3]];
            Array.Copy(file, 0, signed, 0, ranges[1]);
            Array.Copy(file, ranges[2], signed, ranges[1], ranges[3]);
            var cms = Cms(signed, request);
            if (cms.Length > room)
            {
                room = cms.Length + 4096;
                continue;
            }

            var hex = Encoding.ASCII.GetBytes(Convert.ToHexString(cms));
            Array.Copy(hex, 0, file, contentsAt + 1, hex.Length);
            return file;
        }
    }

    /// <summary>The file with the signature's objects, its /ByteRange and /Contents still gaps; where /Contents' '&lt;' is.</summary>
    private static (byte[] File, int ContentsAt) Prepare(PdfSource source, FormReadResult read, SignRequest request, int room)
    {
        var writer = new IncrementalWriter(source);
        var time = request.Time ?? DateTimeOffset.Now;
        var name = Owner(request.Certificate);
        var signature = new PdfDict()
            .Name("Type", "Sig")
            .Name("Filter", "Adobe.PPKLite")
            .Name("SubFilter", "ETSI.CAdES.detached")
            .Set("ByteRange", new PdfRaw(ByteRangeGap))
            .Set("Contents", new PdfRaw("<" + new string('0', room * 2) + ">"))
            .Set("M", new PdfTextString(CommentReader.FormatDate(time)))
            .Set("Name", new PdfTextString(name))
            .Set("Reason", request.Reason.Trim().Length > 0 ? new PdfTextString(request.Reason.Trim()) : null)
            .Set("Location", request.Location.Trim().Length > 0 ? new PdfTextString(request.Location.Trim()) : null);
        var sigRef = writer.Add(signature);

        var acroToken = source.Get<DictionaryToken>(source.Catalog, "AcroForm");
        var acro = acroToken == null ? new PdfDict() : PdfDict.FromToken(acroToken);
        var fields = acroToken != null && source.Get<ArrayToken>(acroToken, "Fields") is { } existing
            ? new PdfArray([.. existing.Data.Select(PdfValue.From)])
            : new PdfArray();

        switch (request.Placement)
        {
            case SignPlacement.InField field:
            {
                var node = Terminals(read.Roots).FirstOrDefault(n => n.FullName == field.Name)
                    ?? throw new InvalidOperationException($"There is no signature field named \"{field.Name}\".");
                if (source.Resolve(node.Dict.Data.GetValueOrDefault("V")) is DictionaryToken)
                {
                    throw new InvalidOperationException($"\"{field.Name}\" is signed already.");
                }

                var fieldDict = PdfDict.FromToken(node.Dict);
                fieldDict["V"] = sigRef;
                writer.Set(Ref(node.Reference), fieldDict);
                foreach (var widgetRef in node.Widgets)
                {
                    var widget = widgetRef.Equals(node.Reference) ? fieldDict : PdfDict.FromToken((DictionaryToken)source.GetObject(widgetRef));
                    if (source.Rect(source.Get<ArrayToken>((DictionaryToken)source.GetObject(widgetRef), "Rect")) is { } box && box.Width > 1 && box.Height > 1)
                    {
                        widget["AP"] = new PdfDict().Set("N", writer.Add(Appearance(writer, box.Width, box.Height, name, time, request)));
                    }

                    widget["F"] = PdfNumber.Int(4);
                    writer.Set(Ref(widgetRef), widget);
                }

                break;
            }

            case var placement:
            {
                var (page, box) = placement is SignPlacement.OnPage on ? (on.Page, on.Rect) : (0, new PdfRect(0, 0, 0, 0));
                if (page < 0 || page >= source.Pages.Count)
                {
                    throw new InvalidOperationException("There is no such page to sign on.");
                }

                var target = source.Pages[page];
                var taken = new HashSet<string>(Terminals(read.Roots).Select(n => n.FullName), StringComparer.Ordinal);
                var title = Enumerable.Range(1, 999).Select(i => "Signature" + i).First(t => !taken.Contains(t));
                var widget = new PdfDict()
                    .Name("Type", "Annot")
                    .Name("Subtype", "Widget")
                    .Name("FT", "Sig")
                    .Set("T", new PdfTextString(title))
                    .Set("V", sigRef)
                    .Set("Rect", PdfArray.Numbers(box.Left, box.Bottom, box.Right, box.Top))
                    .Set("F", PdfNumber.Int(placement is SignPlacement.OnPage ? 4 : 4 | 2))
                    .Set("P", Ref(target.Reference));
                if (placement is SignPlacement.OnPage)
                {
                    widget["AP"] = new PdfDict().Set("N", writer.Add(Appearance(writer, box.Width, box.Height, name, time, request)));
                }

                var widgetRef = writer.Add(widget);
                fields.Items.Add(widgetRef);
                var pageDict = PdfDict.FromToken(target.Dict);
                var annots = source.Get<ArrayToken>(target.Dict, "Annots")?.Data ?? [];
                pageDict["Annots"] = new PdfArray([.. annots.Select(PdfValue.From), widgetRef]);
                writer.Set(Ref(target.Reference), pageDict);
                break;
            }
        }

        // The form says it holds signatures and changes go in as appended updates.
        acro["Fields"] = fields;
        acro["SigFlags"] = PdfNumber.Int(3);
        acro["NeedAppearances"] = null;
        if (source.Catalog.Data.GetValueOrDefault("AcroForm") is IndirectReferenceToken acroRef)
        {
            writer.Set(Ref(acroRef.Data), acro);
        }
        else
        {
            var catalog = PdfDict.FromToken(source.Catalog);
            catalog["AcroForm"] = writer.Add(acro);
            writer.Set(Ref(source.RootReference), catalog);
        }

        var file = writer.Write();
        var gap = Encoding.ASCII.GetBytes("<" + new string('0', room * 2) + ">");
        var at = file.AsSpan().LastIndexOf(gap);
        if (at < 0)
        {
            throw new InvalidOperationException("PDFinium couldn't place the signature in the file.");
        }

        return (file, at);
    }

    /// <summary>Fills in /ByteRange: everything but the /Contents gap. Returns the four numbers.</summary>
    private static int[] Patch(byte[] file, int contentsAt, int room)
    {
        var after = contentsAt + room * 2 + 2;
        int[] ranges = [0, contentsAt, after, file.Length - after];
        var gap = Encoding.ASCII.GetBytes(ByteRangeGap);
        var at = file.AsSpan(0, contentsAt).LastIndexOf(gap);
        if (at < 0)
        {
            throw new InvalidOperationException("PDFinium couldn't place the signature in the file.");
        }

        var text = string.Create(CultureInfo.InvariantCulture, $"[{ranges[0]} {ranges[1]} {ranges[2]} {ranges[3]}");
        Encoding.ASCII.GetBytes(text.PadRight(ByteRangeGap.Length - 1) + "]").CopyTo(file, at);
        return ranges;
    }

    /// <summary>The CMS signature of <paramref name="signed"/>: SHA-256, the signer's chain without its root, PAdES's certificate attribute.</summary>
    private static byte[] Cms(byte[] signed, SignRequest request)
    {
        var cms = new SignedCms(new ContentInfo(signed), detached: true);
        var signer = new CmsSigner(SubjectIdentifierType.IssuerAndSerialNumber, request.Certificate)
        {
            DigestAlgorithm = new Oid(Sha256),
            IncludeOption = X509IncludeOption.ExcludeRoot,
        };
        signer.Certificates.AddRange(request.Chain);
        signer.SignedAttributes.Add(new AsnEncodedData(SigningCertificateV2, EssCertificate(request.Certificate)));
        try
        {
            cms.ComputeSignature(signer, silent: false);
        }
        catch (CryptographicException e)
        {
            throw new InvalidOperationException("The certificate couldn't sign: " + e.Message, e);
        }

        return cms.Encode();
    }

    /// <summary>
    /// SigningCertificateV2 (RFC 5035): the SHA-256 hash of the signer's certificate, and its issuer
    /// and serial number, so the signature can't be passed off as made with another certificate.
    /// </summary>
    private static byte[] EssCertificate(X509Certificate2 certificate)
    {
        var writer = new AsnWriter(AsnEncodingRules.DER);
        using (writer.PushSequence())
        {
            using (writer.PushSequence())
            {
                using (writer.PushSequence())
                {
                    writer.WriteOctetString(SHA256.HashData(certificate.RawData));
                    using (writer.PushSequence())
                    {
                        using (writer.PushSequence())
                        {
                            var directoryName = new Asn1Tag(TagClass.ContextSpecific, 4, isConstructed: true);
                            using (writer.PushSequence(directoryName))
                            {
                                writer.WriteEncodedValue(certificate.IssuerName.RawData);
                            }
                        }

                        writer.WriteInteger(certificate.SerialNumberBytes.Span);
                    }
                }
            }
        }

        return writer.Encode();
    }

    /// <summary>
    /// What a visible signature shows: the handwritten picture on the left when there is one, and
    /// who signed, when, why and where, sized to fit the box.
    /// </summary>
    private static PdfStream Appearance(IncrementalWriter writer, double width, double height, string name, DateTimeOffset time, SignRequest request)
    {
        var lines = new List<string> { "Digitally signed by " + name, "Date: " + time.ToString("yyyy-MM-dd HH:mm zzz", CultureInfo.InvariantCulture) };
        if (request.Reason.Trim().Length > 0)
        {
            lines.Add("Reason: " + request.Reason.Trim());
        }

        if (request.Location.Trim().Length > 0)
        {
            lines.Add("Location: " + request.Location.Trim());
        }

        var resources = new PdfDict().Set("Font", new PdfDict().Set("Helv", writer.Add(new PdfDict()
            .Name("Type", "Font").Name("Subtype", "Type1").Name("BaseFont", "Helvetica").Name("Encoding", "WinAnsiEncoding"))));
        var content = new StringBuilder();
        var pad = Math.Min(4, Math.Min(width, height) / 10);
        var textLeft = pad;
        if (request.Picture is { } picture && picture.Width > 0 && picture.Height > 0)
        {
            var (pixels, mask) = picture.ToPdf();
            if (mask != null)
            {
                pixels.Dict.Set("SMask", writer.Add(mask));
            }

            resources["XObject"] = new PdfDict().Set("Im0", writer.Add(pixels));
            var room = width * 0.45 - pad * 2;
            var scale = Math.Min(room / picture.Width, (height - pad * 2) / picture.Height);
            var (w, h) = (picture.Width * scale, picture.Height * scale);
            content.Append(CultureInfo.InvariantCulture, $"q {w:0.###} 0 0 {h:0.###} {pad + (room - w) / 2:0.###} {(height - h) / 2:0.###} cm /Im0 Do Q\n");
            textLeft = width * 0.45;
        }

        // The largest size, up to 10 points, at which every line fits across and all fit down.
        var across = width - textLeft - pad;
        var widest = lines.Max(l => FontMetrics.Measure(FieldFont.Helvetica, false, false, l, 1));
        var size = Math.Max(2, Math.Min(10, Math.Min(across / Math.Max(widest, 0.01), (height - pad * 2) / (lines.Count * 1.2))));
        var top = (height + lines.Count * size * 1.2) / 2 - size;
        content.Append(CultureInfo.InvariantCulture, $"BT /Helv {size:0.##} Tf 0 g {textLeft:0.###} {top:0.###} Td {size * 1.2:0.##} TL\n");
        foreach (var line in lines)
        {
            content.Append('(').Append(Literal(line)).Append(") Tj T*\n");
        }

        content.Append("ET\n");
        return new PdfStream(
            new PdfDict().Name("Type", "XObject").Name("Subtype", "Form").Set("BBox", PdfArray.Numbers(0, 0, width, height)).Set("Resources", resources),
            Encoding.Latin1.GetBytes(content.ToString()));
    }

    /// <summary>Text for a WinAnsi string: brackets and backslashes escaped, letters outside it as '?'.</summary>
    private static string Literal(string text)
    {
        var sb = new StringBuilder();
        foreach (var c in text)
        {
            sb.Append(c switch
            {
                '(' or ')' or '\\' => "\\" + c,
                < ' ' => " ",
                > 'ÿ' => "?",
                _ => c.ToString(),
            });
        }

        return sb.ToString();
    }

    private static IEnumerable<SourceFieldNode> Terminals(IEnumerable<SourceFieldNode> nodes) =>
        nodes.SelectMany(n => n.IsTerminal ? [n] : Terminals(n.Children));

    private static PdfRef Ref(UglyToad.PdfPig.Core.IndirectReference reference) => new(reference.ObjectNumber, reference.Generation);
}
