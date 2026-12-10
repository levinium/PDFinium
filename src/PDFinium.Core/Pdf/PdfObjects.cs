using System.Globalization;
using System.Text;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Tokens;

namespace PDFinium.Core.Pdf;

/// <summary>
/// The small PDF object model PDFinium writes with. Objects read from a file (PdfPig tokens) are
/// converted into it with <see cref="PdfValue.From"/>; new objects are built directly.
/// </summary>
public abstract record PdfValue
{
    public abstract void WriteTo(Stream output);

    public static PdfValue From(IToken token) => token switch
    {
        NameToken n => new PdfName(n.Data),
        // GetBytes keeps the string exactly as it was in the file (encoding included).
        StringToken s => new PdfRawString(s.GetBytes()),
        HexToken h => new PdfRawString(h.Bytes.ToArray()),
        NumericToken n => new PdfNumber(n.Data, n.HasDecimalPlaces),
        BooleanToken b => new PdfBool(b.Data),
        NullToken => PdfNull.Instance,
        IndirectReferenceToken r => new PdfRef(r.Data.ObjectNumber, r.Data.Generation),
        ArrayToken a => new PdfArray([.. a.Data.Select(From)]),
        StreamToken st => new PdfStream(PdfDict.FromToken(st.StreamDictionary), st.Data.ToArray()),
        DictionaryToken d => PdfDict.FromToken(d),
        _ => PdfNull.Instance,
    };

    protected static void Ascii(Stream output, string text) => output.Write(Encoding.ASCII.GetBytes(text));
}

public sealed record PdfName(string Value) : PdfValue
{
    public override void WriteTo(Stream output)
    {
        output.WriteByte((byte)'/');
        foreach (var b in Encoding.UTF8.GetBytes(Value))
        {
            // Regular characters as-is; delimiters, whitespace, '#' and non-ASCII as #xx.
            if (b is > 32 and < 127 && "()<>[]{}/%#".IndexOf((char)b) < 0)
            {
                output.WriteByte(b);
            }
            else
            {
                Ascii(output, "#" + b.ToString("X2", CultureInfo.InvariantCulture));
            }
        }
    }
}

/// <summary>A string written as text: PDFDocEncoding for plain ASCII, else UTF-16BE with a BOM.</summary>
public sealed record PdfTextString(string Value) : PdfValue
{
    /// <summary>The string's bytes: PDFDocEncoding for plain ASCII, else UTF-16BE with a BOM.</summary>
    public byte[] Encoded() => Value.All(c => c is >= ' ' and <= '~')
        ? Encoding.ASCII.GetBytes(Value)
        : [0xFE, 0xFF, .. Encoding.BigEndianUnicode.GetBytes(Value)];

    public override void WriteTo(Stream output)
    {
        if (Value.All(c => c is >= ' ' and <= '~'))
        {
            PdfRawString.WriteLiteral(output, Encoding.ASCII.GetBytes(Value));
            return;
        }

        var bytes = new List<byte> { 0xFE, 0xFF };
        bytes.AddRange(Encoding.BigEndianUnicode.GetBytes(Value));
        Ascii(output, "<" + Convert.ToHexString([.. bytes]) + ">");
    }
}

/// <summary>A string whose bytes are written exactly as given.</summary>
public sealed record PdfRawString(byte[] Bytes) : PdfValue
{
    public override void WriteTo(Stream output) => WriteLiteral(output, Bytes);

    public static void WriteLiteral(Stream output, byte[] bytes)
    {
        output.WriteByte((byte)'(');
        foreach (var b in bytes)
        {
            switch (b)
            {
                case (byte)'(' or (byte)')' or (byte)'\\':
                    output.WriteByte((byte)'\\');
                    output.WriteByte(b);
                    break;
                case (byte)'\r':
                    Ascii(output, "\\r");
                    break;
                case (byte)'\n':
                    Ascii(output, "\\n");
                    break;
                default:
                    output.WriteByte(b);
                    break;
            }
        }

        output.WriteByte((byte)')');
    }
}

/// <summary>A string written in hex form, as file identifiers conventionally are.</summary>
public sealed record PdfHexString(byte[] Bytes) : PdfValue
{
    public override void WriteTo(Stream output) => Ascii(output, "<" + Convert.ToHexString(Bytes) + ">");
}

public sealed record PdfNumber(double Value, bool IsReal = true) : PdfValue
{
    public override void WriteTo(Stream output) =>
        Ascii(output, IsReal ? Forms.AppearanceBuilder.N(Value) : ((long)Value).ToString(CultureInfo.InvariantCulture));

    public static PdfNumber Int(long value) => new(value, false);
}

public sealed record PdfBool(bool Value) : PdfValue
{
    public override void WriteTo(Stream output) => Ascii(output, Value ? "true" : "false");
}

/// <summary>Written exactly as given: for gaps of a fixed width filled in after writing (a signature's /ByteRange and /Contents).</summary>
public sealed record PdfRaw(string Text) : PdfValue
{
    public override void WriteTo(Stream output) => output.Write(System.Text.Encoding.ASCII.GetBytes(Text));
}

public sealed record PdfNull : PdfValue
{
    public static readonly PdfNull Instance = new();

    public override void WriteTo(Stream output) => Ascii(output, "null");
}

public sealed record PdfRef(long Number, int Generation = 0) : PdfValue
{
    public override void WriteTo(Stream output) =>
        Ascii(output, string.Create(CultureInfo.InvariantCulture, $"{Number} {Generation} R"));

    public IndirectReference ToIndirect() => new(Number, Generation);
}

public sealed record PdfArray(List<PdfValue> Items) : PdfValue
{
    public PdfArray() : this(new List<PdfValue>())
    {
    }

    public static PdfArray Of(params PdfValue[] items) => new([.. items]);

    public static PdfArray Numbers(params double[] values) => new([.. values.Select(v => (PdfValue)new PdfNumber(v))]);

    public override void WriteTo(Stream output)
    {
        output.WriteByte((byte)'[');
        for (var i = 0; i < Items.Count; i++)
        {
            if (i > 0)
            {
                output.WriteByte((byte)' ');
            }

            Items[i].WriteTo(output);
        }

        output.WriteByte((byte)']');
    }
}

/// <summary>A dictionary; keys are names without the slash. Insertion order is kept.</summary>
public record PdfDict : PdfValue
{
    private readonly List<KeyValuePair<string, PdfValue>> _entries = [];

    public PdfValue? this[string key]
    {
        get => _entries.FirstOrDefault(e => e.Key == key).Value;
        set
        {
            var i = _entries.FindIndex(e => e.Key == key);
            if (value == null)
            {
                if (i >= 0)
                {
                    _entries.RemoveAt(i);
                }
            }
            else if (i >= 0)
            {
                _entries[i] = new(key, value);
            }
            else
            {
                _entries.Add(new(key, value));
            }
        }
    }

    public IEnumerable<KeyValuePair<string, PdfValue>> Entries => _entries;

    public PdfDict Set(string key, PdfValue? value)
    {
        this[key] = value;
        return this;
    }

    public PdfDict Name(string key, string name) => Set(key, new PdfName(name));

    public static PdfDict FromToken(DictionaryToken token)
    {
        var dict = new PdfDict();
        foreach (var (key, value) in token.Data)
        {
            dict[key] = From(value);
        }

        return dict;
    }

    public override void WriteTo(Stream output)
    {
        Ascii(output, "<<");
        foreach (var (key, value) in _entries)
        {
            new PdfName(key).WriteTo(output);
            output.WriteByte((byte)' ');
            value.WriteTo(output);
        }

        Ascii(output, ">>");
    }
}

/// <summary>A stream: its dictionary plus bytes, written with /Length set to match.</summary>
public sealed record PdfStream(PdfDict Dict, byte[] Data) : PdfValue
{
    public override void WriteTo(Stream output)
    {
        Dict["Length"] = PdfNumber.Int(Data.Length);
        Dict.WriteTo(output);
        Ascii(output, "\nstream\n");
        output.Write(Data);
        Ascii(output, "\nendstream");
    }
}
