using PDFinium.Core.Data;
using PDFinium.Core.Forms;

namespace PDFinium.Core;

/// <summary>What Fill Copies wrote: the files, and the rows left out because they were empty.</summary>
public sealed record FillCopiesResult(IReadOnlyList<string> Files, int EmptyRows);

/// <summary>Fill Copies: one filled copy of this form for each row of a table.</summary>
public sealed partial class DocumentSession
{
    /// <summary>Why copies can't be filled from this document, or null when they can.</summary>
    public string? CantFillCopiesReason =>
        _securityProblem ?? (Fields.All(f => f.Kind == FieldKind.Signature) ? "This document has no form fields to fill."
            : Protection.IsProtected ? "This document is password protected. Fill copies from an unprotected copy, then protect the copies if they need it."
            : null);

    /// <summary>
    /// Which column fills each field (by name), for the fields a column matches: headings and
    /// names compared without case, spaces or punctuation, and a heading may match the last part
    /// of a field name ("Name" fills "applicant.name").
    /// </summary>
    public IReadOnlyDictionary<string, int> MatchColumns(IReadOnlyList<string> columns)
    {
        static string Key(string s) => new([.. s.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant)]);
        var keys = columns.Select(Key).ToList();
        var result = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var name in Fields.Where(f => f.Kind != FieldKind.Signature).Select(f => f.Name).Distinct(StringComparer.Ordinal))
        {
            var at = keys.IndexOf(Key(name));
            if (at < 0)
            {
                at = keys.IndexOf(Key(name.Split('.')[^1]));
            }

            if (at >= 0 && keys[at].Length > 0)
            {
                result[name] = at;
            }
        }

        return result;
    }

    /// <summary>
    /// Writes one copy of the document as it is now for each non-empty row of
    /// <paramref name="data"/>, into <paramref name="folder"/>, with the matched fields filled
    /// (and drawn into the pages when <paramref name="flatten"/>). Each copy is named from
    /// <paramref name="nameColumn"/>, or numbered by row when that is null or empty; names already
    /// taken get " (2)", " (3)" and so on. This document doesn't change.
    /// </summary>
    public async Task<FillCopiesResult> FillCopiesAsync(SheetData data, string folder, int? nameColumn, bool flatten, IProgress<int>? progress = null, CancellationToken cancel = default)
    {
        if (CantFillCopiesReason is { } reason)
        {
            throw new InvalidOperationException(reason);
        }

        var matches = MatchColumns(data.Columns);
        var template = await Task.Run(Build, cancel);
        var stem = System.IO.Path.GetFileNameWithoutExtension(DisplayName);
        var files = new List<string>();
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var empty = 0;
        for (var r = 0; r < data.Rows.Count; r++)
        {
            cancel.ThrowIfCancellationRequested();
            var row = data.Rows[r];
            if (row.All(c => c.Length == 0))
            {
                empty++;
                continue;
            }

            await using (var copy = await OpenAsync(template, null))
            {
                foreach (var group in copy.Fields.Where(f => matches.ContainsKey(f.Name)).GroupBy(f => f.Name))
                {
                    Fill([.. group], row[matches[group.Key]]);
                }

                if (flatten)
                {
                    await copy.FlattenAsync(forms: true, comments: false);
                }

                var name = nameColumn is { } c && c < row.Count && row[c].Length > 0 ? row[c] : $"{stem} - row {r + 2}";
                var path = Unique(folder, SafeFileName(name), taken);
                await copy.SaveAsync(path);
                files.Add(path);
            }

            progress?.Report(files.Count + empty);
        }

        return new FillCopiesResult(files, empty);
    }

    /// <summary>
    /// Puts a cell's text into a field (or a radio group): text and lists take it as it is; a
    /// check box is ticked by yes, true, x, 1, on, checked or its own on value; a radio group picks
    /// the button whose value the cell names.
    /// </summary>
    private static void Fill(List<FormField> widgets, string cell)
    {
        var first = widgets[0];
        switch (first.Kind)
        {
            case FieldKind.CheckBox:
                var on = cell.ToLowerInvariant() is "yes" or "y" or "true" or "x" or "1" or "on" or "checked" or "✓"
                    || (cell.Length > 0 && string.Equals(cell, first.ExportValue, StringComparison.OrdinalIgnoreCase));
                widgets.ForEach(w => w.Value = on ? w.ExportValue : "");
                break;
            case FieldKind.Radio:
                var picked = widgets.FirstOrDefault(w => string.Equals(w.ExportValue.Trim(), cell, StringComparison.OrdinalIgnoreCase));
                widgets.ForEach(w => w.Value = w == picked ? w.ExportValue : "");
                break;
            case FieldKind.Signature:
                break;
            default:
                widgets.ForEach(w => w.Value = cell);
                break;
        }
    }

    private static string SafeFileName(string name)
    {
        var bad = System.IO.Path.GetInvalidFileNameChars().Concat(['/', '\\', ':', '*', '?', '"', '<', '>', '|']).ToHashSet();
        var safe = new string([.. name.Select(ch => bad.Contains(ch) || char.IsControl(ch) ? '_' : ch)]).Trim().TrimEnd('.');
        return safe.Length == 0 ? "copy" : safe.Length > 120 ? safe[..120] : safe;
    }

    private static string Unique(string folder, string name, HashSet<string> taken)
    {
        for (var n = 1; ; n++)
        {
            var file = System.IO.Path.Combine(folder, (n == 1 ? name : $"{name} ({n})") + ".pdf");
            if (!File.Exists(file) && taken.Add(file))
            {
                return file;
            }
        }
    }
}
