using System.Formats.Asn1;
using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;
using System.Security.Cryptography.X509Certificates;
using PDFinium.Core.Annotations;
using PDFinium.Core.Pdf;
using UglyToad.PdfPig.Tokens;

namespace PDFinium.Core.Signatures;

/// <summary>What a signature in the file says, and whether it holds.</summary>
public sealed record SignatureCheck(string Field, int? Page, string Signer)
{
    /// <summary>When it was signed, as the signature says.</summary>
    public DateTimeOffset? Signed { get; init; }

    public string Reason { get; init; } = "";

    public string Location { get; init; } = "";

    /// <summary>The signed bytes are exactly as they were signed.</summary>
    public bool Intact { get; init; }

    /// <summary>Nothing was added to the file after this signature.</summary>
    public bool CoversWholeFile { get; init; }

    /// <summary>The certificate leads to an authority this computer trusts.</summary>
    public bool Trusted { get; init; }

    /// <summary>Why it isn't intact or trusted, in words; empty when it is both.</summary>
    public string Problem { get; init; } = "";
}

/// <summary>Reads and checks the certificate signatures in a file.</summary>
public static class SignatureChecker
{
    /// <summary>Every signed signature field, in the form's order.</summary>
    public static IReadOnlyList<SignatureCheck> Check(PdfSource source)
    {
        var pages = new Dictionary<long, int>();
        foreach (var page in source.Pages)
        {
            foreach (var annot in source.Get<ArrayToken>(page.Dict, "Annots")?.Data ?? [])
            {
                if (annot is IndirectReferenceToken r)
                {
                    pages.TryAdd(r.Data.ObjectNumber, page.Index);
                }
            }
        }

        var found = new List<SignatureCheck>();
        if (source.Get<DictionaryToken>(source.Catalog, "AcroForm") is { } acro && source.Get<ArrayToken>(acro, "Fields") is { } fields)
        {
            foreach (var field in fields.Data)
            {
                Walk(source, field, "", null, pages, found, 0);
            }
        }

        return found;
    }

    private static void Walk(PdfSource source, IToken token, string parentName, string? inheritedType, Dictionary<long, int> pages, List<SignatureCheck> found, int depth)
    {
        if (depth > 32 || source.Resolve(token) is not DictionaryToken dict)
        {
            return;
        }

        var partial = (source.Get<StringToken>(dict, "T")?.Data) ?? (source.Get<HexToken>(dict, "T")?.Data) ?? "";
        var name = parentName.Length == 0 ? partial : partial.Length == 0 ? parentName : parentName + "." + partial;
        var type = source.Get<NameToken>(dict, "FT")?.Data ?? inheritedType;
        var kids = source.Get<ArrayToken>(dict, "Kids")?.Data.Where(k => source.Resolve(k) is DictionaryToken d && d.Data.ContainsKey("T")).ToList() ?? [];
        if (kids.Count > 0)
        {
            foreach (var kid in kids)
            {
                Walk(source, kid, name, type, pages, found, depth + 1);
            }

            return;
        }

        if (type != "Sig" || source.Get<DictionaryToken>(dict, "V") is not { } signature)
        {
            return;
        }

        // The page: the field's own widget, or its first kid widget.
        int? page = token is IndirectReferenceToken self && pages.TryGetValue(self.Data.ObjectNumber, out var p) ? p : null;
        foreach (var widget in source.Get<ArrayToken>(dict, "Kids")?.Data ?? [])
        {
            if (page == null && widget is IndirectReferenceToken w && pages.TryGetValue(w.Data.ObjectNumber, out var q))
            {
                page = q;
            }
        }

        found.Add(Verify(source, signature, name, page));
    }

    private static SignatureCheck Verify(PdfSource source, DictionaryToken signature, string field, int? page)
    {
        var listed = Text(source, signature, "Name");
        var check = new SignatureCheck(field, page, listed.Length > 0 ? listed : "Unknown signer")
        {
            Signed = CommentReader.ParseDate(Text(source, signature, "M")),
            Reason = Text(source, signature, "Reason"),
            Location = Text(source, signature, "Location"),
        };

        var file = source.Bytes;
        var ranges = source.Get<ArrayToken>(signature, "ByteRange")?.Data.Select(t => source.Resolve(t) is NumericToken n ? n.Long : -1).ToList();
        var contents = source.Get<HexToken>(signature, "Contents")?.Bytes.ToArray() ?? source.Get<StringToken>(signature, "Contents")?.GetBytes();
        if (ranges is not { Count: 4 } || contents == null || ranges.Any(r => r < 0) || ranges[0] != 0
            || ranges[1] > ranges[2] || ranges[2] + ranges[3] > file.Length)
        {
            return check with { Problem = "The signature is damaged: PDFinium can't tell which part of the file it covers." };
        }

        var signed = new byte[ranges[1] + ranges[3]];
        Array.Copy(file, 0, signed, 0, ranges[1]);
        Array.Copy(file, ranges[2], signed, ranges[1], ranges[3]);
        check = check with { CoversWholeFile = ranges[2] + ranges[3] >= LastEof(file) };

        SignedCms cms;
        try
        {
            // The signature is followed by the zeros of its unused room.
            AsnDecoder.ReadEncodedValue(contents, AsnEncodingRules.BER, out _, out _, out var length);
            var subFilter = source.Get<NameToken>(signature, "SubFilter")?.Data;
            cms = subFilter == "adbe.pkcs7.sha1"
                ? new SignedCms()
                : new SignedCms(new ContentInfo(signed), detached: true);
            cms.Decode(contents.AsSpan(0, length));
        }
        catch (Exception e) when (e is CryptographicException or AsnContentException)
        {
            return check with { Problem = "The signature is damaged and can't be read." };
        }

        var certificate = cms.SignerInfos.Count > 0 ? cms.SignerInfos[0].Certificate : null;
        if (certificate != null)
        {
            check = check with { Signer = CertificateSigner.Owner(certificate) };
        }

        try
        {
            cms.CheckSignature(verifySignatureOnly: true);
            if (cms.Detached is false && !SHA1.HashData(signed).AsSpan().SequenceEqual(cms.ContentInfo.Content))
            {
                throw new CryptographicException();
            }

            check = check with { Intact = true };
        }
        catch (CryptographicException)
        {
            return check with { Problem = "The signed part of the file was changed after signing, or the signature doesn't match it." };
        }

        if (certificate == null)
        {
            return check with { Problem = "The signature doesn't include the signer's certificate, so who signed can't be confirmed." };
        }

        using var chain = new X509Chain();
        chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
        chain.ChainPolicy.ExtraStore.AddRange(cms.Certificates);
        if (check.Signed is { } when)
        {
            chain.ChainPolicy.VerificationTime = when.LocalDateTime;
        }

        var trusted = chain.Build(certificate);
        return check with
        {
            Trusted = trusted,
            Problem = trusted ? "" : "The certificate isn't from an authority this computer trusts (it may be self-made), so the signer's name can't be confirmed.",
        };
    }

    /// <summary>Where the file ends, ignoring line ends and spaces after the last %%EOF.</summary>
    private static long LastEof(byte[] file)
    {
        var end = file.Length;
        while (end > 0 && file[end - 1] is (byte)'\n' or (byte)'\r' or (byte)' ' or 0)
        {
            end--;
        }

        return end;
    }

    private static string Text(PdfSource source, DictionaryToken dict, string key) =>
        source.Resolve(dict.Data.GetValueOrDefault(key)) switch
        {
            StringToken s => s.Data,
            HexToken h => h.Data,
            _ => "",
        };
}
