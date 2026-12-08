using System.IO.Compression;
using UglyToad.PdfPig.Tokens;

namespace PDFinium.Core.Pdf;

public static class PdfStreams
{
    /// <summary>
    /// The stream's bytes with a single FlateDecode filter removed; other filters (rare for the
    /// small streams PDFinium reads, such as scripts) come back as stored.
    /// </summary>
    public static byte[] Decode(StreamToken stream)
    {
        var data = stream.Data.ToArray();
        var filter = stream.StreamDictionary.Data.GetValueOrDefault("Filter");
        var flate = filter is NameToken { Data: "FlateDecode" }
            || filter is ArrayToken { Data: [NameToken { Data: "FlateDecode" }] };
        if (!flate)
        {
            return data;
        }

        using var input = new ZLibStream(new MemoryStream(data), CompressionMode.Decompress);
        using var output = new MemoryStream();
        input.CopyTo(output);
        return output.ToArray();
    }

    public static byte[] Compress(byte[] data)
    {
        using var output = new MemoryStream();
        using (var z = new ZLibStream(output, CompressionLevel.Optimal, leaveOpen: true))
        {
            z.Write(data);
        }

        return output.ToArray();
    }
}
