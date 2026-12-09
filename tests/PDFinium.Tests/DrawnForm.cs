using System.Globalization;
using System.Text;

namespace PDFinium.Tests;

/// <summary>
/// The content stream of a one-page application form drawn the ways real forms are drawn:
/// underscores, lines, boxes, circles and a table. Shared with the UI check.
/// </summary>
public static class DrawnForm
{
    public static string Content()
    {
        var c = new StringBuilder();
        void Text(double x, double y, string s, double size = 12) => c.Append(Inv($"BT /F1 {size} Tf {x} {y} Td ({s}) Tj ET\n"));
        void Line(double x1, double y1, double x2, double y2) => c.Append(Inv($"{x1} {y1} m {x2} {y2} l S\n"));
        void Box(double x, double y, double w, double h) => c.Append(Inv($"{x} {y} {w} {h} re S\n"));
        void Circle(double cx, double cy, double r)
        {
            var k = 0.5523 * r;
            c.Append(Inv($"{cx + r} {cy} m {cx + r} {cy + k} {cx + k} {cy + r} {cx} {cy + r} c {cx - k} {cy + r} {cx - r} {cy + k} {cx - r} {cy} c "));
            c.Append(Inv($"{cx - r} {cy - k} {cx - k} {cy - r} {cx} {cy - r} c {cx + k} {cy - r} {cx + r} {cy - k} {cx + r} {cy} c S\n"));
        }

        c.Append("0.8 w\n");
        Text(72, 750, "Membership application", 20);
        Line(60, 740, 552, 740); // a separator rule, not a field

        Text(72, 700, "Name:");
        Text(110, 700, "______________________________");
        Text(72, 670, "Email");
        Line(120, 668, 400, 668);
        Text(72, 640, "Date of birth:");
        Line(160, 638, 300, 638);

        Box(72, 605, 10, 10);
        Text(88, 606, "I agree to the terms");

        Text(72, 576, "Member before?");
        Box(180, 575, 10, 10);
        Text(194, 576, "Yes");
        Box(230, 575, 10, 10);
        Text(244, 576, "No");

        Text(72, 546, "Plan:");
        Circle(125, 550, 5);
        Text(134, 546, "Basic");
        Circle(205, 550, 5);
        Text(214, 546, "Family");

        // Children: a heading row and two empty rows.
        double[] xs = [72, 252, 342, 540];
        double[] ys = [490, 465, 440, 415];
        foreach (var y in ys)
        {
            Line(xs[0], y, xs[^1], y);
        }

        foreach (var x in xs)
        {
            Line(x, ys[0], x, ys[^1]);
        }

        Text(78, 473, "Child name");
        Text(258, 473, "Age");
        Text(348, 473, "School");

        Box(72, 300, 468, 80);
        Text(76, 370, "Comments", 9);

        Line(72, 220, 300, 220);
        Text(72, 208, "Signature", 9);
        Line(340, 220, 500, 220);
        Text(340, 208, "Date", 9);
        return c.ToString();
    }

    private static string Inv(FormattableString s) => s.ToString(CultureInfo.InvariantCulture);
}
