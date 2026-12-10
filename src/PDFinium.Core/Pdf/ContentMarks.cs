using System.Text;
using System.Text.RegularExpressions;
using UglyToad.PdfPig.Tokens;

namespace PDFinium.Core.Pdf;

/// <summary>
/// The /Artifact marked-content blocks of a page's content, in order, with their /Type and
/// /Subtype. PDFium tells which objects are inside such a block but reads only string values,
/// and other editors write these as names, so they are read here from the content itself.
/// </summary>
internal static partial class ContentMarks
{
    public static List<(string? Type, string? Subtype)> Artifacts(PdfSource source, SourcePage page)
    {
        var found = new List<(string?, string?)>();
        var content = Content(source, page.Dict);
        if (content.Length == 0)
        {
            return found;
        }

        var properties = source.Get<DictionaryToken>(page.Dict, "Resources") is { } resources ? source.Get<DictionaryToken>(resources, "Properties") : null;
        foreach (var (word, operands) in Operations(content))
        {
            if (word == "BDC" && operands.Count >= 2 && operands[^2] == "/Artifact")
            {
                var props = operands[^1];
                if (props.StartsWith('/') && properties != null && source.Get<DictionaryToken>(properties, props[1..]) is { } named)
                {
                    found.Add((NameOf(named, "Type"), NameOf(named, "Subtype")));
                }
                else
                {
                    found.Add((Value(props, "Type"), Value(props, "Subtype")));
                }
            }
            else if (word == "BMC" && operands.Count >= 1 && operands[^1] == "/Artifact")
            {
                found.Add((null, null));
            }
        }

        return found;
    }

    /// <summary>
    /// A content stream's operators in order, each with its operands as written (names with their
    /// slash, dictionaries whole; strings, arrays' brackets and numbers' meaning are not kept).
    /// </summary>
    public static IEnumerable<(string Operator, List<string> Operands)> Operations(byte[] content)
    {
        var operands = new List<string>();
        var text = Encoding.Latin1.GetString(content);
        var i = 0;
        while (i < text.Length)
        {
            var c = text[i];
            if (char.IsWhiteSpace(c) || c == '\0')
            {
                i++;
            }
            else if (c == '%')
            {
                while (i < text.Length && text[i] is not ('\r' or '\n'))
                {
                    i++;
                }
            }
            else if (c == '(')
            {
                i = SkipString(text, i);
                operands.Add("()");
            }
            else if (c == '<' && i + 1 < text.Length && text[i + 1] == '<')
            {
                var end = SkipDict(text, i);
                operands.Add(text[i..end]);
                i = end;
            }
            else if (c == '<')
            {
                var end = text.IndexOf('>', i);
                i = end < 0 ? text.Length : end + 1;
                operands.Add("<>");
            }
            else if (c is '[' or ']' or '{' or '}' or '>' or ')')
            {
                i++;
            }
            else if (c == '/')
            {
                var start = i++;
                while (i < text.Length && IsRegular(text[i]))
                {
                    i++;
                }

                operands.Add(text[start..i]);
            }
            else
            {
                var start = i;
                while (i < text.Length && IsRegular(text[i]))
                {
                    i++;
                }

                var word = text[start..i];
                if (word.Length == 0)
                {
                    i++;
                    continue;
                }

                if (char.IsDigit(word[0]) || word[0] is '+' or '-' or '.')
                {
                    operands.Add(word);
                    continue;
                }

                if (word == "BI")
                {
                    i = SkipInlineImage(text, i);
                }

                yield return (word, operands);
                operands = [];
            }
        }
    }

    /// <summary>The names a content stream draws with Do (pictures and form objects), without their slash.</summary>
    public static HashSet<string> DrawnObjects(byte[] content) =>
        [.. Operations(content).Where(o => o.Operator == "Do" && o.Operands.Count > 0 && o.Operands[^1].StartsWith('/')).Select(o => o.Operands[^1][1..])];

    private static string? NameOf(DictionaryToken dict, string key) =>
        dict.Data.GetValueOrDefault(key) switch { NameToken n => n.Data, StringToken s => s.Data, _ => null };

    private static string? Value(string dict, string key)
    {
        var m = Regex.Match(dict, @"/" + key + @"\s*(?:/([^\s/<>\[\]()]+)|\(([^)]*)\))");
        return m.Success ? (m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value) : null;
    }

    public static byte[] Content(PdfSource source, DictionaryToken page)
    {
        var parts = source.Resolve(page.Data.GetValueOrDefault("Contents")) switch
        {
            StreamToken s => [s],
            ArrayToken a => a.Data.Select(source.Resolve).OfType<StreamToken>().ToList(),
            _ => new List<StreamToken>(),
        };
        var all = new MemoryStream();
        foreach (var part in parts)
        {
            try
            {
                all.Write(PdfStreams.Decode(part));
                all.WriteByte((byte)'\n');
            }
            catch (InvalidDataException)
            {
                return [];
            }
        }

        return all.ToArray();
    }

    private static bool IsRegular(char c) => !char.IsWhiteSpace(c) && c is not ('\0' or '(' or ')' or '<' or '>' or '[' or ']' or '{' or '}' or '/' or '%');

    private static int SkipString(string text, int i)
    {
        var depth = 0;
        for (; i < text.Length; i++)
        {
            switch (text[i])
            {
                case '\\':
                    i++;
                    break;
                case '(':
                    depth++;
                    break;
                case ')' when --depth == 0:
                    return i + 1;
            }
        }

        return i;
    }

    private static int SkipDict(string text, int i)
    {
        var depth = 0;
        while (i < text.Length)
        {
            if (text[i] == '(')
            {
                i = SkipString(text, i);
            }
            else if (text[i] == '<' && i + 1 < text.Length && text[i + 1] == '<')
            {
                depth++;
                i += 2;
            }
            else if (text[i] == '>' && i + 1 < text.Length && text[i + 1] == '>')
            {
                i += 2;
                if (--depth == 0)
                {
                    return i;
                }
            }
            else
            {
                i++;
            }
        }

        return i;
    }

    /// <summary>Past an inline image's data: from ID to the EI that ends it.</summary>
    private static int SkipInlineImage(string text, int i)
    {
        var id = text.IndexOf("ID", i, StringComparison.Ordinal);
        if (id < 0)
        {
            return text.Length;
        }

        var m = InlineEnd().Match(text, id + 3);
        return m.Success ? m.Index + m.Length : text.Length;
    }

    [GeneratedRegex(@"\sEI(?=[\s]|$)")]
    private static partial Regex InlineEnd();
}
