using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using UglyToad.PdfPig.Tokens;

namespace PDFinium.Core.Pdf;

/// <summary>
/// Appends an incremental update to a PDF: changed and new objects, then a cross-reference
/// section of the same kind as the file's own (table or stream) chained to it with /Prev. The
/// original bytes are never touched, so anything PDFinium doesn't understand survives as it was.
/// </summary>
public sealed class IncrementalWriter
{
    private readonly PdfSource _source;
    private readonly SortedDictionary<long, (int Generation, PdfValue Value)> _objects = [];
    private long _next;

    public IncrementalWriter(PdfSource source)
    {
        if (source.IsEncrypted)
        {
            throw new InvalidOperationException("Saving password-protected PDFs isn't supported yet. Save a copy without a password first.");
        }

        if (!source.HasSoundXref())
        {
            throw new InvalidOperationException("This PDF's internal index is damaged, so changes can't be added to it safely.");
        }

        _source = source;
        _next = Math.Max(source.Trailer.Size, 1);
    }

    /// <summary>Reserves a new object number; give it a value later with <see cref="Set"/>.</summary>
    public PdfRef Allocate() => new(_next++);

    /// <summary>A new /Info dictionary for the trailer, when the file had none to rewrite in place.</summary>
    public PdfRef? Info { get; set; }

    public PdfRef Add(PdfValue value)
    {
        var r = Allocate();
        Set(r, value);
        return r;
    }

    /// <summary>Writes (or replaces) an object, new or existing.</summary>
    public void Set(PdfRef reference, PdfValue value)
    {
        _objects[reference.Number] = (reference.Generation, value);
        _next = Math.Max(_next, reference.Number + 1);
    }

    public byte[] Write()
    {
        var original = _source.Bytes;
        using var output = new MemoryStream(original.Length + 64 * 1024);
        output.Write(original);
        if (original.Length > 0 && original[^1] is not ((byte)'\n' or (byte)'\r'))
        {
            Ascii(output, "\n");
        }

        var offsets = new SortedDictionary<long, (long Offset, int Generation)>();
        foreach (var (number, (generation, value)) in _objects)
        {
            offsets[number] = (output.Position, generation);
            Ascii(output, string.Create(CultureInfo.InvariantCulture, $"{number} {generation} obj\n"));
            value.WriteTo(output);
            Ascii(output, "\nendobj\n");
        }

        var trailer = new PdfDict();
        trailer["Root"] = new PdfRef(_source.RootReference.ObjectNumber, _source.RootReference.Generation);
        if (Info != null)
        {
            trailer["Info"] = Info;
        }
        else if (_source.Trailer.Info is IndirectReferenceToken info)
        {
            trailer["Info"] = new PdfRef(info.Data.ObjectNumber, info.Data.Generation);
        }

        trailer["ID"] = Identifier();
        trailer["Prev"] = PdfNumber.Int(_source.XrefOffset);

        if (_source.XrefIsTable)
        {
            trailer["Size"] = PdfNumber.Int(_next);
            var xref = output.Position;
            Ascii(output, "xref\n");
            foreach (var run in Runs(offsets.Keys))
            {
                Ascii(output, string.Create(CultureInfo.InvariantCulture, $"{run.First} {run.Count}\n"));
                for (var n = run.First; n < run.First + run.Count; n++)
                {
                    var (offset, generation) = offsets[n];
                    Ascii(output, string.Create(CultureInfo.InvariantCulture, $"{offset:D10} {generation:D5} n\r\n"));
                }
            }

            Ascii(output, "trailer\n");
            trailer.WriteTo(output);
            Ascii(output, string.Create(CultureInfo.InvariantCulture, $"\nstartxref\n{xref}\n%%EOF\n"));
        }
        else
        {
            // The cross-reference stream lists itself, so it takes the next number.
            var self = _next++;
            var xref = output.Position;
            offsets[self] = (xref, 0);
            trailer["Size"] = PdfNumber.Int(_next);
            trailer["Type"] = new PdfName("XRef");
            trailer["W"] = PdfArray.Of(PdfNumber.Int(1), PdfNumber.Int(4), PdfNumber.Int(2));
            var index = new PdfArray();
            var rows = new MemoryStream();
            foreach (var run in Runs(offsets.Keys))
            {
                index.Items.Add(PdfNumber.Int(run.First));
                index.Items.Add(PdfNumber.Int(run.Count));
                for (var n = run.First; n < run.First + run.Count; n++)
                {
                    var (offset, generation) = offsets[n];
                    rows.WriteByte(1);
                    rows.Write([(byte)(offset >> 24), (byte)(offset >> 16), (byte)(offset >> 8), (byte)offset]);
                    rows.Write([(byte)(generation >> 8), (byte)generation]);
                }
            }

            trailer["Index"] = index;
            Ascii(output, string.Create(CultureInfo.InvariantCulture, $"{self} 0 obj\n"));
            new PdfStream(trailer, rows.ToArray()).WriteTo(output);
            Ascii(output, string.Create(CultureInfo.InvariantCulture, $"\nendobj\nstartxref\n{xref}\n%%EOF\n"));
        }

        return output.ToArray();
    }

    /// <summary>The file's first ID kept (it names the document); the second is new for this version.</summary>
    private PdfArray Identifier()
    {
        var fresh = new PdfHexString(RandomNumberGenerator.GetBytes(16));
        var ids = _source.Trailer.Identifier;
        if (ids is { Count: > 0 } && PdfValue.From(ids[0]) is PdfRawString first)
        {
            return PdfArray.Of(new PdfHexString(first.Bytes), fresh);
        }

        return PdfArray.Of(fresh, fresh);
    }

    private static IEnumerable<(long First, long Count)> Runs(IEnumerable<long> numbers)
    {
        long first = -1, count = 0;
        foreach (var n in numbers)
        {
            if (count > 0 && n == first + count)
            {
                count++;
                continue;
            }

            if (count > 0)
            {
                yield return (first, count);
            }

            first = n;
            count = 1;
        }

        if (count > 0)
        {
            yield return (first, count);
        }
    }

    private static void Ascii(Stream output, string text) => output.Write(Encoding.ASCII.GetBytes(text));
}
