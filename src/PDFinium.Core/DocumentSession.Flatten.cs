using PDFinium.Core.Annotations;
using PDFinium.Core.Forms;
using PDFinium.Core.Pdf;

namespace PDFinium.Core;

/// <summary>Flattening: fields and comments drawn into the pages for good (undoable until saved).</summary>
public sealed partial class DocumentSession
{
    /// <summary>Draws every form field (<paramref name="forms"/>) and comment (<paramref name="comments"/>) into its page, as one undo step.</summary>
    public async Task<FlattenResult> FlattenAsync(bool forms, bool comments)
    {
        var before = Capture();
        FlattenResult result;
        PdfSource source;
        try
        {
            var bytes = await Task.Run(Build);
            using (var built = PdfSource.Open(bytes))
            {
                result = await Task.Run(() => Flattener.Flatten(built, forms, comments));
            }

            if (result.Fields + result.Comments == 0)
            {
                return result;
            }

            source = await Task.Run(() => PdfSource.Open(result.Bytes));
        }
        catch
        {
            await RestoreAsync(before);
            throw;
        }

        var read = await Task.Run(() => FormReader.Read(source));
        var read2 = await Task.Run(() => CommentReader.Read(source));
        var after = Fresh(source, read, read2);
        _retired.AddRange(new[] { before.Source, source }.Except(_retired));
        await RestoreAsync(after);
        _pagesChanged = true;
        Undo.Push(new UndoStep("Flatten", () => _ = RestoreAsync(before), () => _ = RestoreAsync(after)));
        return result;
    }
}
