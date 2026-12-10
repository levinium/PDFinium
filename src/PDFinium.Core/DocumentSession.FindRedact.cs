using System.Text.RegularExpressions;
using PDFinium.Pdfium;

namespace PDFinium.Core;

/// <summary>Kinds of private detail Find and Mark looks for.</summary>
public enum RedactionPattern
{
    /// <summary>US Social Security numbers written with dashes or spaces: 123-45-6789.</summary>
    SocialSecurity,

    /// <summary>Email addresses.</summary>
    Email,

    /// <summary>Phone numbers: (212) 555-0100, 212.555.0100, +1 212 555 0100.</summary>
    Phone,

    /// <summary>Card numbers: 13 to 19 digits, spaced or not, that pass the card check digit.</summary>
    CardNumber,
}

/// <summary>Find and Mark: every place a pattern or phrase appears, marked for redaction.</summary>
public sealed partial class DocumentSession
{
    private static readonly Dictionary<RedactionPattern, (Regex Pattern, Func<string, bool>? Accept)> Patterns = new()
    {
        [RedactionPattern.SocialSecurity] = (SocialSecurityRegex(), null),
        [RedactionPattern.Email] = (EmailRegex(), null),
        [RedactionPattern.Phone] = (PhoneRegex(), null),
        [RedactionPattern.CardNumber] = (CardRegex(), PassesLuhn),
    };

    /// <summary>
    /// Every place on every page where a chosen pattern or phrase (any case) appears, as marks not
    /// yet made; nothing is marked here. <paramref name="progress"/> gets each page as it finishes.
    /// </summary>
    public async Task<IReadOnlyList<RedactionMark>> FindToRedactAsync(IReadOnlyCollection<RedactionPattern> patterns, IReadOnlyList<string> phrases, IProgress<int>? progress = null, CancellationToken cancel = default)
    {
        var pages = (await Pdfium.GetPageSizesAsync()).Length;
        var found = new List<RedactionMark>();
        var seen = new HashSet<RedactionMark>(RedactionMarks);
        void Add(int page, IReadOnlyList<IReadOnlyList<PdfRect>> hits)
        {
            foreach (var rect in hits.SelectMany(h => h))
            {
                var mark = new RedactionMark(page, Padded(rect));
                if (seen.Add(mark))
                {
                    found.Add(mark);
                }
            }
        }

        for (var page = 0; page < pages; page++)
        {
            foreach (var kind in patterns)
            {
                var (pattern, accept) = Patterns[kind];
                Add(page, await Pdfium.FindPatternAsync(page, pattern, accept, cancel));
            }

            foreach (var phrase in phrases.Select(p => p.Trim()).Where(p => p.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                Add(page, await Pdfium.FindAsync(page, phrase, matchCase: false, cancel));
            }

            progress?.Report(page + 1);
        }

        return found;
    }

    /// <summary>A found word's box, a little larger so the letters' edges are covered too.</summary>
    private static PdfRect Padded(PdfRect r) =>
        new(Math.Min(r.Left, r.Right) - 1, Math.Min(r.Bottom, r.Top) - 1, Math.Max(r.Left, r.Right) + 1, Math.Max(r.Bottom, r.Top) + 1);

    /// <summary>The card check digit (Luhn): every second digit from the right doubled, the sum a multiple of 10.</summary>
    internal static bool PassesLuhn(string number)
    {
        var digits = number.Where(char.IsAsciiDigit).Select(c => c - '0').ToList();
        var sum = 0;
        for (var i = 0; i < digits.Count; i++)
        {
            var d = digits[digits.Count - 1 - i];
            sum += i % 2 == 1 ? (d * 2 > 9 ? d * 2 - 9 : d * 2) : d;
        }

        return digits.Count is >= 13 and <= 19 && sum % 10 == 0;
    }

    [GeneratedRegex(@"(?<!\d)\d{3}[- ]\d{2}[- ]\d{4}(?!\d)")]
    private static partial Regex SocialSecurityRegex();

    [GeneratedRegex(@"[\w.+'-]+@[\w-]+(\.[\w-]+)+")]
    private static partial Regex EmailRegex();

    [GeneratedRegex(@"(?<![\w+])(\+\d{1,3}[ .-]?)?(\(\d{3}\)[ .-]?|\d{3}[ .-])\d{3}[ .-]\d{4}(?!\d)")]
    private static partial Regex PhoneRegex();

    [GeneratedRegex(@"(?<!\d)\d(?:[ -]?\d){12,18}(?!\d)")]
    private static partial Regex CardRegex();
}
