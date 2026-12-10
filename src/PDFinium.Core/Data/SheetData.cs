using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Xml.Linq;

namespace PDFinium.Core.Data;

/// <summary>A table read from a CSV file or an Excel workbook's first sheet: headings, then rows of text.</summary>
public sealed record SheetData(IReadOnlyList<string> Columns, IReadOnlyList<IReadOnlyList<string>> Rows)
{
    /// <summary>Reads a .csv (or .txt/.tsv) file, or an .xlsx workbook's first sheet.</summary>
    /// <exception cref="InvalidDataException">The file can't be read as a table, or has no headings.</exception>
    public static SheetData Read(string path)
    {
        var rows = System.IO.Path.GetExtension(path).Equals(".xlsx", StringComparison.OrdinalIgnoreCase)
            ? Workbook(path)
            : Csv(File.ReadAllText(path));
        return FromRows(rows);
    }

    /// <summary>
    /// The first non-empty row is the headings. Empty rows at the end are left out; those in the
    /// middle stay, so rows keep their numbers.
    /// </summary>
    internal static SheetData FromRows(List<List<string>> rows)
    {
        static bool Empty(List<string> r) => r.All(c => c.Trim().Length == 0);
        rows = [.. rows.SkipWhile(Empty)];
        while (rows.Count > 0 && Empty(rows[^1]))
        {
            rows.RemoveAt(rows.Count - 1);
        }

        if (rows.Count == 0)
        {
            throw new InvalidDataException("The file has no rows.");
        }

        var columns = rows[0].Select(c => c.Trim()).ToList();
        while (columns.Count > 0 && columns[^1].Length == 0)
        {
            columns.RemoveAt(columns.Count - 1);
        }

        if (columns.Count == 0)
        {
            throw new InvalidDataException("The first row has no headings.");
        }

        var data = rows.Skip(1).Select(r => (IReadOnlyList<string>)[.. Enumerable.Range(0, columns.Count).Select(i => i < r.Count ? r[i].Trim() : "")]).ToList();
        return new SheetData(columns, data);
    }

    /// <summary>
    /// CSV as spreadsheets write it: quoted values may hold the separator, line breaks and doubled
    /// quotes. The separator (comma, semicolon or tab) is the one the heading line uses most.
    /// </summary>
    internal static List<List<string>> Csv(string text)
    {
        text = text.TrimStart('﻿');
        var firstLine = text.Split('\n', 2)[0];
        var separator = new[] { ',', ';', '\t' }.MaxBy(c => firstLine.Count(x => x == c));
        var rows = new List<List<string>>();
        var row = new List<string>();
        var cell = new StringBuilder();
        var quoted = false;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (quoted)
            {
                if (c == '"' && i + 1 < text.Length && text[i + 1] == '"')
                {
                    cell.Append('"');
                    i++;
                }
                else if (c == '"')
                {
                    quoted = false;
                }
                else
                {
                    cell.Append(c);
                }
            }
            else if (c == '"' && cell.Length == 0)
            {
                quoted = true;
            }
            else if (c == separator)
            {
                row.Add(cell.ToString());
                cell.Clear();
            }
            else if (c is '\n' or '\r')
            {
                if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n')
                {
                    i++;
                }

                row.Add(cell.ToString());
                cell.Clear();
                rows.Add(row);
                row = [];
            }
            else
            {
                cell.Append(c);
            }
        }

        if (cell.Length > 0 || row.Count > 0)
        {
            row.Add(cell.ToString());
            rows.Add(row);
        }

        return rows;
    }

    private static readonly XNamespace Main = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private static readonly XNamespace Relations = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private static readonly XNamespace PackageRelations = "http://schemas.openxmlformats.org/package/2006/relationships";

    /// <summary>The first sheet of an .xlsx workbook, cell values as Excel shows them where it can.</summary>
    private static List<List<string>> Workbook(string path)
    {
        try
        {
            using var zip = ZipFile.OpenRead(path);
            XDocument Part(string name) =>
                zip.GetEntry(name) is { } entry ? XDocument.Load(entry.Open()) : throw new InvalidDataException($"The workbook has no {name}.");

            var workbook = Part("xl/workbook.xml");
            var firstSheet = workbook.Descendants(Main + "sheet").FirstOrDefault() ?? throw new InvalidDataException("The workbook has no sheets.");
            var id = (string?)firstSheet.Attribute(Relations + "id");
            var target = Part("xl/_rels/workbook.xml.rels").Descendants(PackageRelations + "Relationship")
                .FirstOrDefault(r => (string?)r.Attribute("Id") == id)?.Attribute("Target")?.Value ?? "worksheets/sheet1.xml";
            var sheetPath = target.StartsWith('/') ? target[1..] : "xl/" + target;

            var shared = zip.GetEntry("xl/sharedStrings.xml") is { } s
                ? XDocument.Load(s.Open()).Root!.Elements(Main + "si").Select(si => string.Concat(si.Descendants(Main + "t").Select(t => t.Value))).ToList()
                : [];
            var dateStyles = DateStyles(zip.GetEntry("xl/styles.xml") is { } st ? XDocument.Load(st.Open()) : null);

            var rows = new List<List<string>>();
            foreach (var r in Part(sheetPath).Descendants(Main + "row"))
            {
                var row = new List<string>();
                foreach (var c in r.Elements(Main + "c"))
                {
                    var column = ColumnIndex((string?)c.Attribute("r"), row.Count);
                    while (row.Count < column)
                    {
                        row.Add("");
                    }

                    var value = (string?)c.Element(Main + "v") ?? "";
                    var style = int.TryParse((string?)c.Attribute("s"), out var si) ? si : -1;
                    row.Add((string?)c.Attribute("t") switch
                    {
                        "s" => int.TryParse(value, out var n) && n >= 0 && n < shared.Count ? shared[n] : "",
                        "inlineStr" => string.Concat(c.Descendants(Main + "t").Select(t => t.Value)),
                        "b" => value == "1" ? "TRUE" : "FALSE",
                        null or "n" when dateStyles.Contains(style) && double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var serial)
                            => DateTime.FromOADate(serial).ToString(serial % 1 == 0 ? "d" : "g", CultureInfo.CurrentCulture),
                        _ => value,
                    });
                }

                rows.Add(row);
            }

            return rows;
        }
        catch (Exception e) when (e is InvalidDataException or System.Xml.XmlException or IOException)
        {
            throw new InvalidDataException("PDFinium couldn't read this workbook: " + e.Message, e);
        }
    }

    /// <summary>The cell styles that show a date: built-in date formats, and custom ones made of d, m, y.</summary>
    private static HashSet<int> DateStyles(XDocument? styles)
    {
        var result = new HashSet<int>();
        if (styles?.Root is not { } root)
        {
            return result;
        }

        var custom = root.Descendants(Main + "numFmt")
            .Where(f => ((string?)f.Attribute("formatCode") ?? "") is var code && code.Any(ch => ch is 'd' or 'y') && !code.Contains('"'))
            .Select(f => (int?)f.Attribute("numFmtId") ?? -1).ToHashSet();
        var index = 0;
        foreach (var xf in root.Element(Main + "cellXfs")?.Elements(Main + "xf") ?? [])
        {
            var format = (int?)xf.Attribute("numFmtId") ?? 0;
            if (format is >= 14 and <= 22 or >= 45 and <= 47 || custom.Contains(format))
            {
                result.Add(index);
            }

            index++;
        }

        return result;
    }

    /// <summary>A cell reference's column from 0 ("C7" is 2); <paramref name="next"/> when there is none.</summary>
    private static int ColumnIndex(string? reference, int next)
    {
        if (string.IsNullOrEmpty(reference) || !char.IsAsciiLetter(reference[0]))
        {
            return next;
        }

        var column = 0;
        foreach (var ch in reference.TakeWhile(char.IsAsciiLetter))
        {
            column = column * 26 + (char.ToUpperInvariant(ch) - 'A' + 1);
        }

        return column - 1;
    }
}
