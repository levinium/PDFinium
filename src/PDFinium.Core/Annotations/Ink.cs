using PDFinium.Pdfium;

namespace PDFinium.Core.Annotations;

/// <summary>
/// Freehand strokes, as a pen draws them: the points a pointer passed through, thinned out and
/// joined with smooth curves. Shared by ink comments, ink drawn into the page, and the screen.
/// </summary>
public static class Ink
{
    /// <summary>One stroke's smooth path: where it starts, then a curve (two control points and an end) per step.</summary>
    public sealed record SmoothPath((double X, double Y) Start, IReadOnlyList<((double X, double Y) C1, (double X, double Y) C2, (double X, double Y) End)> Curves);

    /// <summary>
    /// The points of a stroke without those closer than <paramref name="spacing"/> to the last one kept
    /// (the stroke's last point is always kept, so it ends where the pen lifted).
    /// </summary>
    public static List<(double X, double Y)> Thin(IReadOnlyList<(double X, double Y)> points, double spacing)
    {
        var kept = new List<(double X, double Y)>();
        foreach (var p in points)
        {
            if (kept.Count == 0 || Distance(kept[^1], p) >= spacing)
            {
                kept.Add(p);
            }
        }

        if (points.Count > 1 && kept.Count > 0 && kept[^1] != points[^1])
        {
            kept.Add(points[^1]);
        }

        return kept;
    }

    /// <summary>
    /// A stroke as curves through every point (Catmull-Rom, written as Bezier curves), so a few
    /// points make a smooth line rather than a jagged one. A single point is a dot: a curve back to itself.
    /// </summary>
    public static SmoothPath Smooth(IReadOnlyList<(double X, double Y)> points)
    {
        if (points.Count == 0)
        {
            return new SmoothPath((0, 0), []);
        }

        if (points.Count == 1)
        {
            var p = points[0];
            return new SmoothPath(p, [(p, p, p)]);
        }

        var curves = new List<((double X, double Y), (double X, double Y), (double X, double Y))>();
        for (var i = 0; i < points.Count - 1; i++)
        {
            var p0 = points[Math.Max(0, i - 1)];
            var p1 = points[i];
            var p2 = points[i + 1];
            var p3 = points[Math.Min(points.Count - 1, i + 2)];
            var c1 = (p1.X + (p2.X - p0.X) / 6, p1.Y + (p2.Y - p0.Y) / 6);
            var c2 = (p2.X - (p3.X - p1.X) / 6, p2.Y - (p3.Y - p1.Y) / 6);
            curves.Add((c1, c2, p2));
        }

        return new SmoothPath(points[0], curves);
    }

    /// <summary>The box around strokes, wide enough for a line <paramref name="width"/> thick.</summary>
    public static PdfRect Bounds(IReadOnlyList<IReadOnlyList<(double X, double Y)>> strokes, double width)
    {
        var all = strokes.SelectMany(s => s).ToList();
        if (all.Count == 0)
        {
            return default;
        }

        var pad = width / 2 + 1;
        return new PdfRect(all.Min(p => p.X) - pad, all.Min(p => p.Y) - pad, all.Max(p => p.X) + pad, all.Max(p => p.Y) + pad);
    }

    /// <summary>Strokes drawn in <paramref name="from"/>, stretched to fit <paramref name="to"/> (after a move or resize).</summary>
    public static IReadOnlyList<IReadOnlyList<(double X, double Y)>> Map(IReadOnlyList<IReadOnlyList<(double X, double Y)>> strokes, PdfRect from, PdfRect to)
    {
        if (from == to || from.Width <= 0 || from.Height <= 0)
        {
            return strokes;
        }

        var (sx, sy) = (to.Width / from.Width, to.Height / from.Height);
        return [.. strokes.Select(s => (IReadOnlyList<(double X, double Y)>)[.. s.Select(p => (to.Left + (p.X - from.Left) * sx, to.Bottom + (p.Y - from.Bottom) * sy))])];
    }

    private static double Distance((double X, double Y) a, (double X, double Y) b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));
}
