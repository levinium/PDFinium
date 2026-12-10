using System.Security.Cryptography;
using System.Text;
using UglyToad.PdfPig.Tokens;

namespace PDFinium.Core.Pdf;

/// <summary>What people opening a protected PDF may do without its permissions password.</summary>
[Flags]
public enum PdfPermissions
{
    None = 0,
    Print = 1,
    Copy = 2,
    FillForms = 4,
    Comment = 8,
    Change = 16,
    All = Print | Copy | FillForms | Comment | Change,
}

/// <summary>
/// The PDF standard security handler: the passwords' check values, the file key they unlock, and
/// encryption of strings and streams with it. Reads revisions 2 to 6 (RC4, AES-128, AES-256);
/// new protection is always AES-256 (revision 6).
/// </summary>
public sealed class StandardSecurity
{
    private static readonly byte[] Padding =
    [
        0x28, 0xBF, 0x4E, 0x5E, 0x4E, 0x75, 0x8A, 0x41, 0x64, 0x00, 0x4E, 0x56, 0xFF, 0xFA, 0x01, 0x08,
        0x2E, 0x2E, 0x00, 0xB6, 0xD0, 0x68, 0x3E, 0x80, 0x2F, 0x0C, 0xA9, 0xFE, 0x64, 0x53, 0x69, 0x7A,
    ];

    private enum Method
    {
        Identity,
        Rc4,
        AesV2,
        AesV3,
    }

    private readonly byte[] _key;
    private readonly Method _strings;
    private readonly Method _streams;

    private StandardSecurity(PdfDict dict, byte[] key, int revision, int p, bool encryptMetadata, Method strings, Method streams, byte[] id, bool isOwner)
    {
        Dict = dict;
        _key = key;
        Revision = revision;
        P = p;
        EncryptMetadata = encryptMetadata;
        _strings = strings;
        _streams = streams;
        FileId = id;
        IsOwner = isOwner;
    }

    /// <summary>The /Encrypt dictionary to write.</summary>
    public PdfDict Dict { get; }

    public int Revision { get; }

    /// <summary>The permission bits as the file stores them.</summary>
    public int P { get; }

    public bool EncryptMetadata { get; }

    /// <summary>The file's first identifier, which the key depends on (revisions 2 to 4).</summary>
    public byte[] FileId { get; }

    /// <summary>Whether the password given was the permissions (owner) password.</summary>
    public bool IsOwner { get; }

    /// <summary>Whether a password is needed to open the file (the empty one doesn't unlock it).</summary>
    public bool HasOpenPassword { get; private init; }

    public PdfPermissions Allowed => FromBits(P);

    /// <summary>The kind of encryption, in words.</summary>
    public string Description => Revision >= 5 ? "AES-256" : _streams == Method.AesV2 ? "AES-128" : $"RC4 {(Revision == 2 ? 40 : _key.Length * 8)}-bit";

    public static PdfPermissions FromBits(int p)
    {
        var allowed = PdfPermissions.None;
        if ((p & 4) != 0)
        {
            allowed |= PdfPermissions.Print;
        }

        if ((p & 16) != 0)
        {
            allowed |= PdfPermissions.Copy;
        }

        if ((p & (256 | 32)) != 0)
        {
            allowed |= PdfPermissions.FillForms;
        }

        if ((p & 32) != 0)
        {
            allowed |= PdfPermissions.Comment;
        }

        if ((p & 8) != 0)
        {
            allowed |= PdfPermissions.Change;
        }

        return allowed;
    }

    public static int ToBits(PdfPermissions allowed)
    {
        var p = unchecked((int)0xFFFFF0C0) | 512; // Reserved bits set; reading aloud always allowed.
        if (allowed.HasFlag(PdfPermissions.Print))
        {
            p |= 4 | 2048;
        }

        if (allowed.HasFlag(PdfPermissions.Copy))
        {
            p |= 16;
        }

        if (allowed.HasFlag(PdfPermissions.FillForms))
        {
            p |= 256;
        }

        if (allowed.HasFlag(PdfPermissions.Comment))
        {
            p |= 32;
        }

        if (allowed.HasFlag(PdfPermissions.Change))
        {
            p |= 8 | 1024;
        }

        return p;
    }

    /// <summary>The file's protection unlocked with <paramref name="password"/>; null when it isn't the standard handler or the password is wrong.</summary>
    /// <exception cref="NotSupportedException">The file uses protection PDFinium can't write back.</exception>
    public static StandardSecurity? Read(PdfSource source, string password)
    {
        if (source.Resolve(source.Trailer.EncryptionToken) is not DictionaryToken encrypt)
        {
            return null;
        }

        if (source.Get<NameToken>(encrypt, "Filter")?.Data != "Standard")
        {
            throw new NotSupportedException("This PDF is protected with certificates, which PDFinium can't save.");
        }

        int Int(string key, int fallback) => source.Resolve(encrypt.Data.GetValueOrDefault(key)) is NumericToken n ? n.Int : fallback;
        byte[] Bytes(string key) => source.Resolve(encrypt.Data.GetValueOrDefault(key)) switch
        {
            StringToken s => s.GetBytes(),
            HexToken h => [.. h.Bytes],
            _ => [],
        };

        var v = Int("V", 0);
        var r = Int("R", 2);
        var p = Int("P", -1);
        var o = Bytes("O");
        var u = Bytes("U");
        var encryptMetadata = source.Resolve(encrypt.Data.GetValueOrDefault("EncryptMetadata")) is not BooleanToken { Data: false };
        var id = source.Trailer.Identifier is { Count: > 0 } ids ? source.Resolve(ids[0]) switch
        {
            StringToken s => s.GetBytes(),
            HexToken h => [.. h.Bytes],
            _ => [],
        } : [];

        Method Filter(string which)
        {
            if (v < 4)
            {
                return Method.Rc4;
            }

            var name = source.Get<NameToken>(encrypt, which)?.Data ?? "Identity";
            if (name == "Identity")
            {
                return Method.Identity;
            }

            var cf = source.Get<DictionaryToken>(encrypt, "CF");
            var filter = cf == null ? null : source.Get<DictionaryToken>(cf, name);
            return (filter == null ? null : source.Get<NameToken>(filter, "CFM")?.Data) switch
            {
                "V2" => Method.Rc4,
                "AESV2" => Method.AesV2,
                "AESV3" => Method.AesV3,
                "None" or null => Method.Identity,
                var other => throw new NotSupportedException($"This PDF uses {other} encryption, which PDFinium can't save."),
            };
        }

        var strings = Filter("StrF");
        var streams = Filter("StmF");
        var dict = PdfDict.FromToken(encrypt);
        if (r >= 5)
        {
            if (o.Length < 48 || u.Length < 48)
            {
                return null;
            }

            var pwd = Utf8Password(password);
            var owner = Hash(r, pwd, o.AsSpan(32, 8), u.AsSpan(0, 48)).AsSpan().SequenceEqual(o.AsSpan(0, 32));
            byte[] key;
            if (owner)
            {
                key = AesNoIv(Hash(r, pwd, o.AsSpan(40, 8), u.AsSpan(0, 48)), Bytes("OE"), encrypt: false);
            }
            else if (Hash(r, pwd, u.AsSpan(32, 8), []).AsSpan().SequenceEqual(u.AsSpan(0, 32)))
            {
                key = AesNoIv(Hash(r, pwd, u.AsSpan(40, 8), []), Bytes("UE"), encrypt: false);
            }
            else
            {
                return null;
            }

            var openFree = Hash(r, [], u.AsSpan(32, 8), []).AsSpan().SequenceEqual(u.AsSpan(0, 32));
            return new StandardSecurity(dict, key, r, p, encryptMetadata, strings, streams, id, owner) { HasOpenPassword = !openFree };
        }

        var length = r == 2 ? 5 : Math.Clamp(Int("Length", 40) / 8, 5, 16);
        var latin = Latin1(password);

        // The owner password unlocks the user password stored in /O.
        var ownerKey = OwnerKey(latin, r, length);
        var stored = o.Length >= 32 ? o[..32] : o;
        if (r == 2)
        {
            stored = Rc4(ownerKey, stored);
        }
        else
        {
            for (var i = 19; i >= 0; i--)
            {
                stored = Rc4([.. ownerKey.Select(b => (byte)(b ^ i))], stored);
            }
        }

        var asOwner = UserKey(stored, o, p, id, r, length, encryptMetadata);
        if (UserMatches(asOwner, u, id, r))
        {
            var openFree = UserMatches(UserKey(Latin1(""), o, p, id, r, length, encryptMetadata), u, id, r);
            return new StandardSecurity(dict, asOwner, r, p, encryptMetadata, strings, streams, id, isOwner: true) { HasOpenPassword = !openFree };
        }

        var asUser = UserKey(latin, o, p, id, r, length, encryptMetadata);
        if (UserMatches(asUser, u, id, r))
        {
            var openFree = UserMatches(UserKey(Latin1(""), o, p, id, r, length, encryptMetadata), u, id, r);
            return new StandardSecurity(dict, asUser, r, p, encryptMetadata, strings, streams, id, isOwner: false) { HasOpenPassword = !openFree };
        }

        return null;
    }

    /// <summary>New AES-256 protection. An empty <paramref name="openPassword"/> opens without asking.</summary>
    public static StandardSecurity Create(string openPassword, string ownerPassword, PdfPermissions allowed, byte[] fileId)
    {
        var key = RandomNumberGenerator.GetBytes(32);
        var user = Utf8Password(openPassword);
        var owner = Utf8Password(ownerPassword);

        var userSalts = RandomNumberGenerator.GetBytes(16);
        var u = new byte[48];
        Hash(6, user, userSalts.AsSpan(0, 8), []).CopyTo(u, 0);
        userSalts.CopyTo(u, 32);
        var ue = AesNoIv(Hash(6, user, userSalts.AsSpan(8, 8), []), key, encrypt: true);

        var ownerSalts = RandomNumberGenerator.GetBytes(16);
        var o = new byte[48];
        Hash(6, owner, ownerSalts.AsSpan(0, 8), u).CopyTo(o, 0);
        ownerSalts.CopyTo(o, 32);
        var oe = AesNoIv(Hash(6, owner, ownerSalts.AsSpan(8, 8), u), key, encrypt: true);

        var p = ToBits(allowed);
        var perms = new byte[16];
        BitConverter.TryWriteBytes(perms.AsSpan(0, 4), p);
        perms[4] = perms[5] = perms[6] = perms[7] = 0xFF;
        perms[8] = (byte)'T';
        perms[9] = (byte)'a';
        perms[10] = (byte)'d';
        perms[11] = (byte)'b';
        RandomNumberGenerator.Fill(perms.AsSpan(12));
        using (var aes = Aes.Create())
        {
            aes.Key = key;
            perms = aes.EncryptEcb(perms, PaddingMode.None);
        }

        var dict = new PdfDict()
            .Name("Filter", "Standard")
            .Set("V", PdfNumber.Int(5))
            .Set("R", PdfNumber.Int(6))
            .Set("Length", PdfNumber.Int(256))
            .Set("CF", new PdfDict().Set("StdCF", new PdfDict().Name("AuthEvent", "DocOpen").Name("CFM", "AESV3").Set("Length", PdfNumber.Int(32))))
            .Name("StmF", "StdCF")
            .Name("StrF", "StdCF")
            .Set("O", new PdfHexString(o))
            .Set("U", new PdfHexString(u))
            .Set("OE", new PdfHexString(oe))
            .Set("UE", new PdfHexString(ue))
            .Set("Perms", new PdfHexString(perms))
            .Set("P", PdfNumber.Int(p))
            .Set("EncryptMetadata", new PdfBool(true));
        return new StandardSecurity(dict, key, 6, p, true, Method.AesV3, Method.AesV3, fileId, isOwner: true) { HasOpenPassword = openPassword.Length > 0 };
    }

    public byte[] EncryptString(long number, int generation, byte[] data) => Encrypt(_strings, number, generation, data);

    public byte[] EncryptStream(long number, int generation, byte[] data) => Encrypt(_streams, number, generation, data);

    private byte[] Encrypt(Method method, long number, int generation, byte[] data)
    {
        switch (method)
        {
            case Method.Identity:
                return data;
            case Method.AesV3:
                return AesCbc(_key, data);
        }

        var salt = new byte[_key.Length + 5 + (method == Method.AesV2 ? 4 : 0)];
        _key.CopyTo(salt, 0);
        salt[_key.Length] = (byte)number;
        salt[_key.Length + 1] = (byte)(number >> 8);
        salt[_key.Length + 2] = (byte)(number >> 16);
        salt[_key.Length + 3] = (byte)generation;
        salt[_key.Length + 4] = (byte)(generation >> 8);
        if (method == Method.AesV2)
        {
            "sAlT"u8.CopyTo(salt.AsSpan(_key.Length + 5));
        }

        var objectKey = MD5.HashData(salt)[..Math.Min(_key.Length + 5, 16)];
        return method == Method.Rc4 ? Rc4(objectKey, data) : AesCbc(objectKey, data);
    }

    private static byte[] AesCbc(byte[] key, byte[] data)
    {
        using var aes = Aes.Create();
        aes.Key = key;
        var iv = RandomNumberGenerator.GetBytes(16);
        return [.. iv, .. aes.EncryptCbc(data, iv, PaddingMode.PKCS7)];
    }

    private static byte[] AesNoIv(byte[] key, byte[] data, bool encrypt)
    {
        using var aes = Aes.Create();
        aes.Key = key;
        var iv = new byte[16];
        return encrypt ? aes.EncryptCbc(data, iv, PaddingMode.None) : aes.DecryptCbc(data.Length >= 32 ? data[..32] : data, iv, PaddingMode.None);
    }

    /// <summary>The revision 5 and 6 password hash (ISO 32000-2, algorithm 2.B for revision 6).</summary>
    private static byte[] Hash(int revision, byte[] password, ReadOnlySpan<byte> salt, ReadOnlySpan<byte> userKey)
    {
        var k = SHA256.HashData([.. password, .. salt, .. userKey]);
        if (revision == 5)
        {
            return k;
        }

        using var aes = Aes.Create();
        for (var round = 0; ; round++)
        {
            var one = new byte[password.Length + k.Length + userKey.Length];
            password.CopyTo(one, 0);
            k.CopyTo(one, password.Length);
            userKey.CopyTo(one.AsSpan(password.Length + k.Length));
            var k1 = new byte[one.Length * 64];
            for (var i = 0; i < 64; i++)
            {
                one.CopyTo(k1, i * one.Length);
            }

            aes.Key = k[..16];
            var e = aes.EncryptCbc(k1, k.AsSpan(16, 16), PaddingMode.None);
            var sum = 0;
            for (var i = 0; i < 16; i++)
            {
                sum += e[i];
            }

            k = (sum % 3) switch
            {
                0 => SHA256.HashData(e),
                1 => SHA384.HashData(e),
                _ => SHA512.HashData(e),
            };
            // At least 64 rounds, then until E's last byte is at most the rounds done less 32.
            if (round >= 63 && e[^1] <= round + 1 - 32)
            {
                return k[..32];
            }
        }
    }

    private static byte[] Utf8Password(string password)
    {
        var bytes = Encoding.UTF8.GetBytes(password.Normalize(NormalizationForm.FormKC));
        return bytes.Length > 127 ? bytes[..127] : bytes;
    }

    private static byte[] Latin1(string password)
    {
        var bytes = Encoding.Latin1.GetBytes(password);
        return bytes.Length > 32 ? bytes[..32] : bytes;
    }

    private static byte[] Padded(byte[] password) => [.. password.Take(32), .. Padding.Take(32 - Math.Min(32, password.Length))];

    private static byte[] OwnerKey(byte[] ownerPassword, int revision, int length)
    {
        var hash = MD5.HashData(Padded(ownerPassword));
        if (revision >= 3)
        {
            for (var i = 0; i < 50; i++)
            {
                hash = MD5.HashData(hash);
            }
        }

        return hash[..(revision == 2 ? 5 : length)];
    }

    private static byte[] UserKey(byte[] userPassword, byte[] o, int p, byte[] id, int revision, int length, bool encryptMetadata)
    {
        var input = new List<byte>(Padded(userPassword));
        input.AddRange(o.Take(32));
        input.AddRange(BitConverter.GetBytes(p));
        input.AddRange(id);
        if (revision >= 4 && !encryptMetadata)
        {
            input.AddRange([0xFF, 0xFF, 0xFF, 0xFF]);
        }

        var hash = MD5.HashData([.. input]);
        if (revision >= 3)
        {
            for (var i = 0; i < 50; i++)
            {
                hash = MD5.HashData(hash.AsSpan(0, length));
            }
        }

        return hash[..length];
    }

    private static bool UserMatches(byte[] key, byte[] u, byte[] id, int revision)
    {
        if (revision == 2)
        {
            return u.Length >= 32 && Rc4(key, Padding).AsSpan().SequenceEqual(u.AsSpan(0, 32));
        }

        var x = Rc4(key, MD5.HashData([.. Padding, .. id]));
        for (var i = 1; i <= 19; i++)
        {
            x = Rc4([.. key.Select(b => (byte)(b ^ i))], x);
        }

        return u.Length >= 16 && x.AsSpan().SequenceEqual(u.AsSpan(0, 16));
    }

    internal static byte[] Rc4(byte[] key, byte[] data)
    {
        var s = new byte[256];
        for (var i = 0; i < 256; i++)
        {
            s[i] = (byte)i;
        }

        for (int i = 0, j = 0; i < 256; i++)
        {
            j = (j + s[i] + key[i % key.Length]) & 255;
            (s[i], s[j]) = (s[j], s[i]);
        }

        var result = new byte[data.Length];
        for (int n = 0, i = 0, j = 0; n < data.Length; n++)
        {
            i = (i + 1) & 255;
            j = (j + s[i]) & 255;
            (s[i], s[j]) = (s[j], s[i]);
            result[n] = (byte)(data[n] ^ s[(s[i] + s[j]) & 255]);
        }

        return result;
    }

    /// <summary>
    /// Test support: RC4 (revision 3) or AES-128 (revision 4) protection made the old way, so
    /// reading it back can be checked against PDFium.
    /// </summary>
    internal static StandardSecurity CreateLegacy(string openPassword, string ownerPassword, PdfPermissions allowed, byte[] fileId, bool aes)
    {
        const int length = 16;
        var revision = aes ? 4 : 3;
        var p = ToBits(allowed);
        var ownerKey = OwnerKey(Latin1(ownerPassword), revision, length);
        var o = Rc4(ownerKey, Padded(Latin1(openPassword)));
        for (var i = 1; i <= 19; i++)
        {
            o = Rc4([.. ownerKey.Select(b => (byte)(b ^ i))], o);
        }

        var key = UserKey(Latin1(openPassword), o, p, fileId, revision, length, true);
        var x = Rc4(key, MD5.HashData([.. Padding, .. fileId]));
        for (var i = 1; i <= 19; i++)
        {
            x = Rc4([.. key.Select(b => (byte)(b ^ i))], x);
        }

        var u = new byte[32];
        x.CopyTo(u, 0);
        var method = aes ? Method.AesV2 : Method.Rc4;
        var dict = new PdfDict()
            .Name("Filter", "Standard")
            .Set("V", PdfNumber.Int(4))
            .Set("R", PdfNumber.Int(revision))
            .Set("Length", PdfNumber.Int(128))
            .Set("CF", new PdfDict().Set("StdCF", new PdfDict().Name("AuthEvent", "DocOpen").Name("CFM", aes ? "AESV2" : "V2").Set("Length", PdfNumber.Int(16))))
            .Name("StmF", "StdCF")
            .Name("StrF", "StdCF")
            .Set("O", new PdfHexString(o))
            .Set("U", new PdfHexString(u))
            .Set("P", PdfNumber.Int(p));
        return new StandardSecurity(dict, key, revision, p, true, method, method, fileId, isOwner: true) { HasOpenPassword = openPassword.Length > 0 };
    }
}
