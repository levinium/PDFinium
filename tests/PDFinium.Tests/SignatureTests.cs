using PDFinium.Core.Annotations;
using PDFinium.Core.Signatures;
using SkiaSharp;

namespace PDFinium.Tests;

/// <summary>Signature pictures: typed, drawn, from a photo, and kept between runs.</summary>
public class SignatureTests
{
    private static int Inked(ImageData image) => Enumerable.Range(0, image.Width * image.Height).Count(i => image.Rgba![i * 4 + 3] > 128);

    [Fact]
    public void A_typed_name_is_ink_on_nothing_trimmed_to_fit()
    {
        var fonts = SignatureArt.Fonts();
        Assert.Equal(SignatureArt.Fallback, fonts[^1]);
        foreach (var font in fonts)
        {
            var image = SignatureArt.Typed("Ada Lovelace", font, SignatureArt.Blue);
            Assert.NotNull(image);
            Assert.True(image.Width > image.Height * 2, $"{font}: {image.Width}x{image.Height}");
            Assert.True(image.HasAlpha);
            Assert.True(Inked(image) > 500, font);
            Assert.True(image.Rgba![3] == 0, "the corner is see-through");
        }

        Assert.Null(SignatureArt.Typed("   ", fonts[0], SignatureArt.Black));
    }

    [Fact]
    public void Drawn_strokes_become_a_trimmed_picture()
    {
        IReadOnlyList<IReadOnlyList<InkPoint>> strokes =
        [
            [new(20, 50), new(40, 20), new(60, 50), new(80, 20)],
            [new(100, 40)],
        ];
        var image = SignatureArt.Drawn(strokes, SignatureArt.Black);
        Assert.NotNull(image);

        // 80 units wide by 30 tall at 3 times, plus the pen and a margin.
        Assert.InRange(image.Width, 240, 290);
        Assert.InRange(image.Height, 90, 130);
        Assert.True(Inked(image) > 300);
        Assert.Null(SignatureArt.Drawn([], SignatureArt.Black));
    }

    [Fact]
    public void A_photo_loses_its_paper_and_keeps_its_ink()
    {
        var info = new SKImageInfo(400, 200);
        using var surface = SKSurface.Create(info);
        surface.Canvas.Clear(new SKColor(235, 232, 225)); // Off-white paper.
        using (var ink = new SKPaint { Color = new SKColor(30, 30, 60), StrokeWidth = 8, IsAntialias = true })
        {
            surface.Canvas.DrawLine(100, 100, 300, 120, ink);
        }

        using var snapshot = surface.Snapshot();
        using var png = snapshot.Encode(SKEncodedImageFormat.Png, 100);
        var image = SignatureArt.FromPicture(png.ToArray(), clearPaper: true);

        // Trimmed to the line: about 200 by 20 plus the margin.
        Assert.InRange(image.Width, 200, 220);
        Assert.InRange(image.Height, 18, 40);
        Assert.Equal(0, image.Rgba![3]);
        Assert.True(Inked(image) > 1000);

        var kept = SignatureArt.FromPicture(png.ToArray(), clearPaper: false);
        Assert.Equal((400, 200), (kept.Width, kept.Height));
    }

    [Fact]
    public void Signatures_are_kept_newest_first_and_can_be_deleted()
    {
        var folder = Path.Combine(Path.GetTempPath(), "pdfinium-signatures-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new SignatureStore(folder);
            Assert.Empty(store.List());
            var first = SignatureArt.Typed("First", SignatureArt.Fallback, SignatureArt.Black)!;
            var second = SignatureArt.Typed("Second one", SignatureArt.Fallback, SignatureArt.Blue)!;
            store.Save(first);
            Thread.Sleep(5);
            store.Save(second);

            var list = store.List();
            Assert.Equal(2, list.Count);
            Assert.Equal((second.Width, second.Height), (list[0].Image.Width, list[0].Image.Height));
            Assert.Equal(second.Rgba, list[0].Image.Rgba); // PNG keeps the pixels exactly.

            store.Delete(list[0]);
            Assert.Equal(first.Width, Assert.Single(store.List()).Image.Width);

            // There is no limit: nothing is dropped to make room.
            for (var i = 0; i < 12; i++)
            {
                store.Save(first);
                Thread.Sleep(2);
            }

            Assert.Equal(13, store.List().Count);
        }
        finally
        {
            if (Directory.Exists(folder))
            {
                Directory.Delete(folder, true);
            }
        }
    }
}
