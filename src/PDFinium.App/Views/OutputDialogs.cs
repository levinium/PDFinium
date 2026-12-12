using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using PDFinium.Core;

namespace PDFinium.App.Views;

/// <summary>What to flatten.</summary>
public sealed record FlattenChoice(bool Forms, bool Comments);

/// <summary>Pictures of pages: format, resolution, and which pages.</summary>
public sealed record ExportChoice(ExportOptions Options, IReadOnlyList<int> Pages);

/// <summary>What Find and Mark looks for.</summary>
public sealed record FindRedactChoice(IReadOnlyList<RedactionPattern> Patterns, IReadOnlyList<string> Phrases);

/// <summary>How Fill Copies names and finishes each copy.</summary>
public sealed record FillCopiesChoice(int? NameColumn, bool Flatten);

/// <summary>A print job for a CUPS printer (macOS and Linux).</summary>
public sealed record PrintRequest(nint Hdc, string? Printer, int Copies, IReadOnlyList<int> Pages);

/// <summary>Flatten, Save as Pictures, and the print question where the system has no dialog of its own.</summary>
public static partial class OutputDialogs
{
    public static async Task<FlattenChoice?> AskFlattenAsync(Window owner, int fields, int comments)
    {
        FlattenChoice? result = null;
        var window = Frame("Flatten");
        var forms = new CheckBox { Content = $"Form Fields ({fields})", IsChecked = fields > 0, IsEnabled = fields > 0 };
        var notes = new CheckBox { Content = $"Comments ({comments})", IsChecked = comments > 0, IsEnabled = comments > 0 };
        var (ok, cancel) = Buttons(FluentIcons.Common.Icon.LayerDiagonal, "Flatten");
        void Refresh() => ok.IsEnabled = forms.IsChecked == true || notes.IsChecked == true;
        forms.IsCheckedChanged += (_, _) => Refresh();
        notes.IsCheckedChanged += (_, _) => Refresh();
        Refresh();
        ok.Click += (_, _) =>
        {
            result = new FlattenChoice(forms.IsChecked == true, notes.IsChecked == true);
            window.Close();
        };
        cancel.Click += (_, _) => window.Close();
        window.Content = Layout("Flatten",
            Hint("Draws the chosen items into the pages, so they look the same in every reader and print as shown. Filled-in values can no longer be changed and comments can no longer be edited. Undo takes it back until you save.", 1),
            forms,
            notes,
            Hint("Links stay. Items with nothing to draw are kept as they are.", 0.75),
            ButtonRow(ok, cancel));
        await window.ShowDialog(owner);
        return result;
    }

    /// <summary>What a sanitized copy leaves out; earlier versions, thumbnails and private data always go.</summary>
    public static async Task<PDFinium.Core.Pdf.SanitizeParts?> AskSanitizeAsync(Window owner)
    {
        PDFinium.Core.Pdf.SanitizeParts? result = null;
        var window = Frame("Sanitize");
        var choices = new (CheckBox Box, PDFinium.Core.Pdf.SanitizeParts Part)[]
        {
            (new CheckBox { Content = "Title, Author and Other Properties", IsChecked = true }, PDFinium.Core.Pdf.SanitizeParts.Properties),
            (new CheckBox { Content = "Scripts and Actions That Open Programs", IsChecked = true }, PDFinium.Core.Pdf.SanitizeParts.Scripts),
            (new CheckBox { Content = "Attached Files", IsChecked = true }, PDFinium.Core.Pdf.SanitizeParts.Attachments),
            (new CheckBox { Content = "Comments", IsChecked = true }, PDFinium.Core.Pdf.SanitizeParts.Comments),
        };
        var (ok, cancel) = Buttons(FluentIcons.Common.Icon.SaveCopy, "Save Copy");
        ok.Click += (_, _) =>
        {
            result = choices.Where(c => c.Box.IsChecked == true).Aggregate(PDFinium.Core.Pdf.SanitizeParts.None, (all, c) => all | c.Part);
            window.Close();
        };
        cancel.Click += (_, _) => window.Close();
        window.Content = Layout("Sanitize",
            Hint("Saves a copy without what the file carries out of sight. Earlier saved versions, page thumbnails and private data left by other programs always go. Also take out:", 1),
            choices[0].Box, choices[1].Box, choices[2].Box, choices[3].Box,
            Hint("Form fields, their values and links stay. This document stays as it is. To take out words or pictures on the page, use Redact first.", 0.75),
            ButtonRow(ok, cancel));
        await window.ShowDialog(owner);
        return result;
    }

    /// <summary>Patterns and phrases to find and mark for redaction.</summary>
    public static async Task<FindRedactChoice?> AskFindRedactAsync(Window owner)
    {
        FindRedactChoice? result = null;
        var window = Frame("Find and Mark");
        var choices = new (CheckBox Box, RedactionPattern Pattern)[]
        {
            (new CheckBox { Content = "Social Security Numbers", IsChecked = true }, RedactionPattern.SocialSecurity),
            (new CheckBox { Content = "Email Addresses", IsChecked = true }, RedactionPattern.Email),
            (new CheckBox { Content = "Phone Numbers", IsChecked = true }, RedactionPattern.Phone),
            (new CheckBox { Content = "Card Numbers", IsChecked = true }, RedactionPattern.CardNumber),
        };
        var phrases = new TextBox { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Height = 76, HorizontalAlignment = HorizontalAlignment.Stretch, PlaceholderText = "One per line, such as a name or an account number" };
        var (ok, cancel) = Buttons(FluentIcons.Common.Icon.DocumentSearch, "Find and Mark");
        IReadOnlyList<string> Phrases() => [.. (phrases.Text ?? "").Split('\n').Select(p => p.Trim()).Where(p => p.Length > 0)];
        void Refresh() => ok.IsEnabled = choices.Any(c => c.Box.IsChecked == true) || Phrases().Count > 0;
        foreach (var (box, _) in choices)
        {
            box.IsCheckedChanged += (_, _) => Refresh();
        }

        phrases.TextChanged += (_, _) => Refresh();
        ok.Click += (_, _) =>
        {
            result = new FindRedactChoice([.. choices.Where(c => c.Box.IsChecked == true).Select(c => c.Pattern)], Phrases());
            window.Close();
        };
        cancel.Click += (_, _) => window.Close();
        window.Content = Layout("Find and Mark",
            Hint("Marks every place these appear, on every page. Nothing is taken out until you check the marks and choose Apply on the Protect tab.", 1),
            choices[0].Box, choices[1].Box, choices[2].Box, choices[3].Box,
            Head("Words or Phrases"), phrases,
            Hint("Card numbers are marked only when their check digit is right. Words are found in any case. Text that is part of a picture, such as a scan, can't be found.", 0.75),
            ButtonRow(ok, cancel));
        await window.ShowDialog(owner);
        return result;
    }

    /// <summary>
    /// Fill Copies: which field each column fills, how each copy is named, and whether to flatten.
    /// </summary>
    public static async Task<FillCopiesChoice?> AskFillCopiesAsync(Window owner, string fileName, PDFinium.Core.Data.SheetData data, IReadOnlyDictionary<string, int> matches, IReadOnlyList<string> unmatched)
    {
        FillCopiesChoice? result = null;
        var window = Frame("Fill Copies");
        var rows = data.Rows.Count(r => r.Any(c => c.Length > 0));
        var pairs = new StackPanel { Spacing = 2 };
        foreach (var (field, column) in matches.OrderBy(m => m.Value))
        {
            pairs.Children.Add(new TextBlock { Text = $"{data.Columns[column]}  →  {field}", FontSize = 13 });
        }

        var names = new ComboBox { MinWidth = 240, ItemsSource = data.Columns.Select(c => c.Length > 0 ? c : "(no heading)").Append("Row Number").ToList(), SelectedIndex = 0 };
        var flatten = new CheckBox { Content = "Flatten Each Copy" };
        var (ok, cancel) = Buttons(FluentIcons.Common.Icon.FolderOpen, "Choose Folder");
        ok.Click += (_, _) =>
        {
            result = new FillCopiesChoice(names.SelectedIndex >= 0 && names.SelectedIndex < data.Columns.Count ? names.SelectedIndex : null, flatten.IsChecked == true);
            window.Close();
        };
        cancel.Click += (_, _) => window.Close();
        var controls = new List<Control>
        {
            Hint($"{(rows == 1 ? "1 row" : $"{rows} rows")} in \"{fileName}\": each becomes its own filled copy of this form, saved in a folder you choose. This document stays as it is.", 1),
            Head("Columns and the Fields They Fill"),
            new ScrollViewer { MaxHeight = 160, Content = pairs },
        };
        if (unmatched.Count > 0)
        {
            controls.Add(Hint($"Left as they are, since no column has their name: {string.Join(", ", unmatched)}.", 0.75));
        }

        controls.AddRange(
        [
            Head("Name Each Copy By"),
            names,
            flatten,
            Hint("Flattened copies show the values as part of the page, so they can't be changed. Files already in the folder are never replaced: a copy with the same name gets a number.", 0.75),
            ButtonRow(ok, cancel),
        ]);
        window.Content = Layout("Fill Copies", [.. controls]);
        await window.ShowDialog(owner);
        return result;
    }

    /// <summary>Where Split starts each new file.</summary>
    public static async Task<SplitRule?> AskSplitAsync(Window owner, string pagesText, bool hasBookmarks)
    {
        SplitRule? result = null;
        var window = Frame("Split");
        var each = new RadioButton { GroupName = "split", Content = "Every Page", IsChecked = true };
        var count = new NumericUpDown { Value = 2, Minimum = 1, Maximum = 10000, Increment = 1, FormatString = "0", Width = 120 };
        var every = new RadioButton
        {
            GroupName = "split",
            Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { new TextBlock { Text = "Every", VerticalAlignment = VerticalAlignment.Center }, count, new TextBlock { Text = "Pages", VerticalAlignment = VerticalAlignment.Center } } },
        };
        var bookmarks = new RadioButton { GroupName = "split", Content = "At Each Top-Level Bookmark", IsEnabled = hasBookmarks };
        var label = new TextBox { PlaceholderText = "Invoice Number:", HorizontalAlignment = HorizontalAlignment.Stretch, Margin = new Thickness(28, 0, 0, 0) };
        var byText = new RadioButton
        {
            GroupName = "split",
            Content = new StackPanel
            {
                Spacing = 4,
                Children =
                {
                    new TextBlock { Text = "Where the Words After a Label Change" },
                    new TextBlock { Text = "Type the label as the pages show it. Each file is named after the words that follow it, such as an invoice or account number; pages without the label stay with the file before them.", FontSize = 12, Opacity = 0.75, TextWrapping = TextWrapping.Wrap, MaxWidth = 360 },
                },
            },
        };
        count.ValueChanged += (_, _) => every.IsChecked = true;
        label.GotFocus += (_, _) => byText.IsChecked = true;
        var (ok, cancel) = Buttons(FluentIcons.Common.Icon.FolderOpen, "Choose Folder");
        void Refresh() => ok.IsEnabled = byText.IsChecked != true || (label.Text ?? "").Trim().Length > 0;
        label.TextChanged += (_, _) => Refresh();
        byText.IsCheckedChanged += (_, _) => Refresh();
        ok.Click += (_, _) =>
        {
            result = every.IsChecked == true ? new SplitRule.EveryPages((int)(count.Value ?? 1))
                : bookmarks.IsChecked == true ? new SplitRule.AtBookmarks()
                : byText.IsChecked == true ? new SplitRule.WhereTextChanges((label.Text ?? "").Trim())
                : new SplitRule.EveryPages(1);
            window.Close();
        };
        cancel.Click += (_, _) => window.Close();
        window.Content = Layout("Split",
            Hint($"Saves {pagesText} as several PDFs in a folder you choose. This document stays as it is.", 1),
            Head("Start a New File"),
            each, every, bookmarks, byText, label,
            Hint(hasBookmarks ? "Files already in the folder are never replaced: a file with the same name gets a number." : "This document has no bookmarks. Files already in the folder are never replaced.", 0.75),
            ButtonRow(ok, cancel));
        await window.ShowDialog(owner);
        return result;
    }

    public static async Task<ExportChoice?> AskExportAsync(Window owner, int pageCount, int currentPage, IReadOnlyList<int> picked)
    {
        ExportChoice? result = null;
        var window = Frame("Save as Pictures");
        var png = new RadioButton { Content = "PNG: sharp text and lines", GroupName = "format", IsChecked = true };
        var jpeg = new RadioButton { Content = "JPEG: smaller files for photos and scans", GroupName = "format" };
        var dpis = new (string Label, int Dpi)[] { ("Screen (72 dots per inch)", 72), ("Standard (150 dots per inch)", 150), ("Print (300 dots per inch)", 300) };
        var dpiRadios = dpis.Select(d => new RadioButton { Content = d.Label, GroupName = "dpi", IsChecked = d.Dpi == 150 }).ToList();
        var (all, current, chosen) = PageRadios(pageCount, currentPage, picked);
        var (ok, cancel) = Buttons(FluentIcons.Common.Icon.ImageMultiple, "Choose Folder");
        ok.Click += (_, _) =>
        {
            var dpi = dpis[Math.Max(0, dpiRadios.FindIndex(r => r.IsChecked == true))].Dpi;
            result = new ExportChoice(new ExportOptions(jpeg.IsChecked == true ? ImageFormat.Jpeg : ImageFormat.Png, dpi), Pages(all, current, chosen, pageCount, currentPage, picked));
            window.Close();
        };
        cancel.Click += (_, _) => window.Close();
        window.Content = Layout("Save as Pictures",
            Head("Format"), png, jpeg,
            Head("Resolution"), dpiRadios[0], dpiRadios[1], dpiRadios[2],
            Head("Pages"), all, current, chosen,
            Hint("Each page becomes one picture named after the document and the page, such as \"Report - page 1.png\". Filled-in fields and comments are included.", 0.75),
            ButtonRow(ok, cancel));
        await window.ShowDialog(owner);
        return result;
    }

    /// <summary>Which pages go into the Word file; asked only when there is more than one page.</summary>
    public static async Task<IReadOnlyList<int>?> AskWordPagesAsync(Window owner, int pageCount, int currentPage, IReadOnlyList<int> picked)
    {
        IReadOnlyList<int>? result = null;
        var window = Frame("To Word");
        var (all, current, chosen) = PageRadios(pageCount, currentPage, picked);
        var (ok, cancel) = Buttons(FluentIcons.Common.Icon.DocumentText, "Choose File");
        ok.Click += (_, _) =>
        {
            result = Pages(all, current, chosen, pageCount, currentPage, picked);
            window.Close();
        };
        cancel.Click += (_, _) => window.Close();
        window.Content = Layout("To Word",
            Head("Pages"), all, current, chosen,
            Hint("Each page starts a new page in Word. The text flows, so the layout can differ from the PDF.", 0.75),
            ButtonRow(ok, cancel));
        await window.ShowDialog(owner);
        return result;
    }

    /// <summary>Which pages Recognize Text reads.</summary>
    public static async Task<IReadOnlyList<int>?> AskRecognizeTextAsync(Window owner, int pageCount, int currentPage, IReadOnlyList<int> picked)
    {
        IReadOnlyList<int>? result = null;
        var window = Frame("Recognize Text");
        var (all, current, chosen) = PageRadios(pageCount, currentPage, picked);
        var (ok, cancel) = Buttons(FluentIcons.Common.Icon.ScanText, "Recognize");
        ok.Click += (_, _) =>
        {
            result = Pages(all, current, chosen, pageCount, currentPage, picked);
            window.Close();
        };
        cancel.Click += (_, _) => window.Close();
        window.Content = Layout("Recognize Text",
            Head("Pages"), all, current, chosen,
            Hint("Scanned pages get hidden text over their words, so you can search, select and copy them. The pages look the same. Pages that already have text are left as they are. Reads English and other languages written in Latin letters.", 0.75),
            ButtonRow(ok, cancel));
        await window.ShowDialog(owner);
        return result;
    }

    /// <summary>The print question for CUPS printers: which printer, how many copies, which pages.</summary>
    public static async Task<PrintRequest?> AskPrintAsync(Window owner, IReadOnlyList<string> printers, string? defaultPrinter, int pageCount, int currentPage, IReadOnlyList<int> picked)
    {
        PrintRequest? result = null;
        var window = Frame("Print");
        var printer = new ComboBox { ItemsSource = printers, SelectedItem = defaultPrinter ?? printers.FirstOrDefault(), Width = 280 };
        var copies = new NumericUpDown { Value = 1, Minimum = 1, Maximum = 999, Increment = 1, FormatString = "0", Width = 130, HorizontalAlignment = HorizontalAlignment.Left };
        var (all, current, chosen) = PageRadios(pageCount, currentPage, picked);
        var (ok, cancel) = Buttons(FluentIcons.Common.Icon.Print, "Print");
        ok.Click += (_, _) =>
        {
            result = new PrintRequest(0, printer.SelectedItem as string, (int)(copies.Value ?? 1), Pages(all, current, chosen, pageCount, currentPage, picked));
            window.Close();
        };
        cancel.Click += (_, _) => window.Close();
        window.Content = Layout("Print",
            Row("Printer", printer),
            Row("Copies", copies),
            Head("Pages"), all, current, chosen,
            Hint("Pages larger than the paper are shrunk to fit.", 0.75),
            ButtonRow(ok, cancel));
        await window.ShowDialog(owner);
        return result;
    }

    private static (RadioButton All, RadioButton Current, RadioButton Picked) PageRadios(int pageCount, int currentPage, IReadOnlyList<int> picked) => (
        new RadioButton { Content = $"All {pageCount} pages", GroupName = "pages", IsChecked = picked.Count <= 1 },
        new RadioButton { Content = $"This page ({currentPage + 1})", GroupName = "pages" },
        new RadioButton { Content = $"The {picked.Count} picked pages", GroupName = "pages", IsChecked = picked.Count > 1, IsVisible = picked.Count > 1 });

    private static IReadOnlyList<int> Pages(RadioButton all, RadioButton current, RadioButton chosen, int pageCount, int currentPage, IReadOnlyList<int> picked) =>
        chosen.IsChecked == true ? [.. picked.Order()] : current.IsChecked == true ? [currentPage] : [.. Enumerable.Range(0, pageCount)];

    private static Window Frame(string title) => new()
    {
        Title = title, SizeToContent = SizeToContent.WidthAndHeight, CanResize = false,
        ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.CenterOwner,
    };

    private static Control Layout(string title, params Control[] rows)
    {
        var panel = new StackPanel { Margin = new Thickness(22, 18, 22, 18), Spacing = 8, Width = 440 };
        panel.Children.Add(new TextBlock { Text = title, FontSize = 17, FontWeight = FontWeight.SemiBold });
        panel.Children.AddRange(rows);
        return panel;
    }

    private static (Button Ok, Button Cancel) Buttons(FluentIcons.Common.Icon icon, string text) => (
        new Button { Content = Words(icon, text), MinWidth = 90, IsDefault = true, Classes = { "accent" } },
        new Button { Content = Words(FluentIcons.Common.Icon.Dismiss, "Cancel"), MinWidth = 90, IsCancel = true });

    private static Control ButtonRow(Button ok, Button cancel) =>
        new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 6, 0, 0), Children = { ok, cancel } };

    private static object Words(FluentIcons.Common.Icon i, string text) => new StackPanel
    {
        Classes = { "iconText" },
        Children = { new FluentIcons.Avalonia.FluentIcon { Icon = i }, new TextBlock { Text = text } },
    };

    private static TextBlock Head(string text) => new() { Text = text, FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 6, 0, 0) };

    private static TextBlock Hint(string text, double opacity) => new() { Text = text, TextWrapping = TextWrapping.Wrap, FontSize = opacity < 1 ? 12 : 13, Opacity = opacity };

    private static Control Row(string label, Control field) => new StackPanel
    {
        Orientation = Orientation.Horizontal, Spacing = 10,
        Children = { new TextBlock { Text = label, Width = 80, VerticalAlignment = VerticalAlignment.Center }, field },
    };

    /// <summary>Page numbers as CUPS reads them: "1-3,5".</summary>
    public static string Ranges(IReadOnlyList<int> pages)
    {
        var parts = new List<string>();
        var sorted = pages.Distinct().Order().ToList();
        for (var i = 0; i < sorted.Count;)
        {
            var j = i;
            while (j + 1 < sorted.Count && sorted[j + 1] == sorted[j] + 1)
            {
                j++;
            }

            parts.Add(i == j ? (sorted[i] + 1).ToString(CultureInfo.InvariantCulture) : string.Create(CultureInfo.InvariantCulture, $"{sorted[i] + 1}-{sorted[j] + 1}"));
            i = j + 1;
        }

        return string.Join(',', parts);
    }
}
