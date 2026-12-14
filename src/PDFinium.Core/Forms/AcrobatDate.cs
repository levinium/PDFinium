using System.Globalization;
using System.Text;

namespace PDFinium.Core.Forms;

/// <summary>
/// Dates in a date field's Acrobat-style format (mm/dd/yyyy, mmm d, yyyy and so on): written from
/// a picked date and read back from what was typed, in English month names as Acrobat uses.
/// </summary>
public static class AcrobatDate
{
    /// <summary>The date written in the field's format.</summary>
    public static string Format(DateTime date, string format) => date.ToString(ToNet(format), CultureInfo.InvariantCulture);

    /// <summary>The date in <paramref name="text"/>: in the field's format, else any common way of writing one.</summary>
    public static DateTime? Parse(string text, string format)
    {
        text = text.Trim();
        if (text.Length == 0)
        {
            return null;
        }

        if (DateTime.TryParseExact(text, ToNet(format), CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out var exact))
        {
            return exact.Date;
        }

        return DateTime.TryParse(text, CultureInfo.CurrentCulture, DateTimeStyles.AllowWhiteSpaces, out var loose) ? loose.Date : null;
    }

    /// <summary>
    /// The .NET format string for an Acrobat one. Acrobat writes months in lower case (m, mm,
    /// mmm, mmmm), so they become M; d, y and the separators carry over, other letters are kept
    /// as literal text.
    /// </summary>
    public static string ToNet(string format)
    {
        var s = new StringBuilder();
        for (var i = 0; i < format.Length;)
        {
            var c = format[i];
            var run = 1;
            while (i + run < format.Length && format[i + run] == c)
            {
                run++;
            }

            switch (c)
            {
                case 'm':
                    s.Append('M', Math.Min(run, 4));
                    break;
                case 'd':
                    s.Append('d', Math.Min(run, 4));
                    break;
                case 'y':
                    s.Append('y', run >= 3 ? 4 : 2);
                    break;
                case '/':
                    s.Append("'/'");
                    break;
                default:
                    if (char.IsLetter(c) || c is '\'' or '"' or '\\' or '%' or ':')
                    {
                        s.Append('\\').Append(c, 1);
                        for (var k = 1; k < run; k++)
                        {
                            s.Append('\\').Append(c);
                        }
                    }
                    else
                    {
                        s.Append(c, run);
                    }

                    break;
            }

            i += run;
        }

        return s.ToString();
    }
}
