using PDFinium.Core.Text;
using PDFinium.Pdfium;

namespace PDFinium.Core;

/// <summary>Where Split starts a new file.</summary>
public abstract record SplitRule
{
    /// <summary>Every <paramref name="Count"/> pages (1: each page on its own).</summary>
    public sealed record EveryPages(int Count) : SplitRule;

    /// <summary>At each top-level bookmark; each file is named after its bookmark.</summary>
    public sealed record AtBookmarks : SplitRule;

    /// <summary>
    /// Where the words after <paramref name="Label"/> change (an invoice or account number). Pages
    /// without the label stay with the file before them; each file is named after the words.
    /// </summary>
    public sealed record WhereTextChanges(string Label) : SplitRule;
}

/// <summary>One file Split makes: its name (without .pdf) and its pages (from 0).</summary>
public sealed record SplitPart(string Name, IReadOnlyList<int> Pages);

/// <summary>Split by page count, bookmarks, or what the pages say.</summary>
public sealed partial class DocumentSession
{
    /// <summary>
    /// The files <paramref name="rule"/> makes from <paramref name="pages"/> (in order; all pages
    /// when null). Nothing is written.
    /// </summary>
    public async Task<IReadOnlyList<SplitPart>> PlanSplitAsync(SplitRule rule, IReadOnlyList<int>? pages = null, CancellationToken cancel = default)
    {
        var count = (await Pdfium.GetPageSizesAsync()).Length;
        var list = pages?.Where(p => p >= 0 && p < count).ToList() ?? [.. Enumerable.Range(0, count)];
        var stem = System.IO.Path.GetFileNameWithoutExtension(DisplayName);
        string Range(List<int> part) => part.Count == 1 ? $"{stem} page {part[0] + 1}" : $"{stem} pages {part[0] + 1}-{part[^1] + 1}";

        // Runs of pages: a new run starts where start(page) gives a name; the first run, before
        // any name, is named by its pages.
        var parts = new List<(string? Name, List<int> Pages)>();
        async Task Runs(Func<int, Task<string?>> start)
        {
            foreach (var page in list)
            {
                cancel.ThrowIfCancellationRequested();
                var name = await start(page);
                if (parts.Count == 0 || name != null)
                {
                    parts.Add((name, []));
                }

                parts[^1].Pages.Add(page);
            }
        }

        switch (rule)
        {
            case SplitRule.EveryPages every:
                foreach (var chunk in list.Chunk(Math.Max(1, every.Count)))
                {
                    parts.Add((null, [.. chunk]));
                }

                break;
            case SplitRule.AtBookmarks:
                var marks = Outline.GroupBy(b => b.PageIndex).ToDictionary(g => g.Key, g => g.First().Title.Trim());
                await Runs(page => Task.FromResult(marks.TryGetValue(page, out var title) && title.Length > 0 ? title : null));
                break;
            case SplitRule.WhereTextChanges changes:
                string? last = null;
                await Runs(async page =>
                {
                    var value = ValueAfter(await PageItemsAsync(page), changes.Label);
                    if (value == null || string.Equals(value, last, StringComparison.OrdinalIgnoreCase))
                    {
                        return null;
                    }

                    last = value;
                    return value;
                });
                break;
        }

        return [.. parts.Where(p => p.Pages.Count > 0).Select(p => new SplitPart(p.Name ?? Range(p.Pages), p.Pages))];
    }

    /// <summary>Writes each part as its own file in <paramref name="folder"/>; names already taken get a number.</summary>
    public async Task<IReadOnlyList<string>> SaveSplitAsync(IReadOnlyList<SplitPart> parts, string folder, IProgress<int>? progress = null, CancellationToken cancel = default)
    {
        var bytes = await Task.Run(Build, cancel);
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var files = new List<string>();
        foreach (var part in parts)
        {
            cancel.ThrowIfCancellationRequested();
            var path = Unique(folder, SafeFileName(part.Name), taken);
            await File.WriteAllBytesAsync(path, await PdfiumDocument.ExtractPagesAsync(bytes, part.Pages), cancel);
            files.Add(path);
            progress?.Report(files.Count);
        }

        return files;
    }

    /// <summary>
    /// The words after the first <paramref name="label"/> on the page (any case), on its line up
    /// to a wide gap, or the next line down when the label ends its line; null without the label.
    /// </summary>
    internal static string? ValueAfter(IEnumerable<PageItem> items, string label)
    {
        label = label.Trim();
        if (label.Length == 0)
        {
            return null;
        }

        // Lines of the page top to bottom; words far apart on a line (columns) are kept apart.
        var lines = items.SelectMany(i => i switch
        {
            TextParagraph p => p.Lines,
            TextLine l => [l],
            _ => (IEnumerable<TextLine>)[],
        }).Where(l => l.Text.Trim().Length > 0).OrderByDescending(l => l.Y).ThenBy(l => l.Bounds.Left).ToList();
        var rows = new List<(double Y, double Size, double Right, List<string> Cells)>();
        foreach (var line in lines)
        {
            var at = rows.FindLastIndex(r => Math.Abs(r.Y - line.Y) < 0.3 * Math.Max(r.Size, line.Size) && line.Bounds.Left >= r.Right - 1);
            if (at < 0)
            {
                rows.Add((line.Y, line.Size, line.Bounds.Right, [line.Text.Trim()]));
                continue;
            }

            var row = rows[at];
            if (line.Bounds.Left - row.Right > 2 * Math.Max(row.Size, line.Size))
            {
                row.Cells.Add(line.Text.Trim());
            }
            else
            {
                row.Cells[^1] = (row.Cells[^1] + " " + line.Text.Trim()).Trim();
            }

            rows[at] = (row.Y, Math.Max(row.Size, line.Size), line.Bounds.Right, row.Cells);
        }

        static string Clean(string s) => s.Trim().TrimStart(':', '#', '-', '–', ' ').Trim();
        for (var r = 0; r < rows.Count; r++)
        {
            var cells = rows[r].Cells;
            for (var c = 0; c < cells.Count; c++)
            {
                var at = cells[c].IndexOf(label, StringComparison.OrdinalIgnoreCase);
                if (at < 0)
                {
                    continue;
                }

                var value = Clean(cells[c][(at + label.Length)..]);
                if (value.Length == 0 && c + 1 < cells.Count)
                {
                    value = Clean(cells[c + 1]);
                }

                if (value.Length == 0 && r + 1 < rows.Count)
                {
                    value = Clean(rows[r + 1].Cells[0]);
                }

                return value.Length == 0 ? null : value.Length > 80 ? value[..80].Trim() : value;
            }
        }

        return null;
    }
}
