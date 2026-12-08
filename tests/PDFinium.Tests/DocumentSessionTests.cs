using PDFinium.Core;
using PDFinium.Core.Forms;
using PDFinium.Pdfium;
using Xunit;

namespace PDFinium.Tests;

public class DocumentSessionTests
{
    private static string TempPdf()
    {
        var path = Path.Combine(Path.GetTempPath(), "pdfinium-test-" + Guid.NewGuid().ToString("N") + ".pdf");
        File.WriteAllBytes(path, SamplePdf.Create([0, 0]));
        return path;
    }

    [Fact]
    public async Task Add_edit_undo_redo_and_dirty_state()
    {
        var path = TempPdf();
        try
        {
            await using var doc = await DocumentSession.OpenAsync(path);
            Assert.False(doc.Undo.IsDirty);

            var field = new FormField { Name = "first", Kind = FieldKind.Text, Rect = new PdfRect(10, 10, 100, 30) };
            doc.Fields.Add(field);
            field.Name = "f";
            field.Name = "fi";
            field.Name = "first_name"; // Typing merges into one step.
            Assert.True(doc.Undo.IsDirty);

            doc.Undo.Undo();
            Assert.Equal("first", field.Name);
            doc.Undo.Undo();
            Assert.Empty(doc.Fields);
            Assert.False(doc.Undo.IsDirty);

            doc.Undo.Redo();
            doc.Undo.Redo();
            Assert.Equal("first_name", Assert.Single(doc.Fields).Name);

            using (doc.Undo.Group("Move field"))
            {
                field.Rect = new PdfRect(20, 20, 110, 40);
                field.Rect = new PdfRect(30, 30, 120, 50);
            }

            doc.Undo.Undo();
            Assert.Equal(new PdfRect(10, 10, 100, 30), field.Rect);
            doc.Undo.Redo();

            await doc.SaveAsync();
            Assert.False(doc.Undo.IsDirty);
            doc.Undo.Undo();
            Assert.True(doc.Undo.IsDirty); // Undoing past a save is a change too.
            doc.Undo.Redo();
            Assert.False(doc.Undo.IsDirty);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task Renamed_fields_save_and_reopen()
    {
        var path = TempPdf();
        try
        {
            await using (var doc = await DocumentSession.OpenAsync(path))
            {
                doc.Fields.Add(new FormField { Name = "a", Kind = FieldKind.Text, Rect = new PdfRect(10, 10, 100, 30), Value = "one" });
                doc.Fields.Add(new FormField { Name = "b", Kind = FieldKind.CheckBox, PageIndex = 1, Rect = new PdfRect(10, 10, 24, 24) });
                await doc.SaveAsync();

                doc.Fields[0].Name = "renamed";
                doc.Fields[1].Value = "Yes";
                await doc.SaveAsync();
            }

            await using var again = await DocumentSession.OpenAsync(path);
            Assert.Equal(["renamed", "b"], again.Fields.Select(f => f.Name));
            Assert.Equal("one", again.Fields[0].Value);
            Assert.True(again.Fields[1].IsOn);
            Assert.Equal(1, again.Fields[1].PageIndex);
            Assert.False(File.Exists(path + ".pdfinium-saving"));
        }
        finally
        {
            File.Delete(path);
        }
    }
}
