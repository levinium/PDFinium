using System.Globalization;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PDFinium.App;
using PDFinium.App.Controls;
using PDFinium.App.Services;
using PDFinium.App.ViewModels;
using PDFinium.Core;
using PDFinium.Core.Annotations;
using PDFinium.Core.Signatures;
using PDFinium.Pdfium;

// Draws the README's screenshots from the real window, headlessly: made-up documents, a made-up
// name on comments and signatures, nothing from this computer.
// Usage: dotnet run --project tools/PDFinium.Screenshots -- docs/screenshots
var output = Path.GetFullPath(args.Length > 0 ? args[0] : "docs/screenshots");
Directory.CreateDirectory(output);
var work = Path.Combine(Path.GetTempPath(), "pdfinium-screenshots-" + Environment.ProcessId);
Directory.CreateDirectory(work);
AppPaths.Root = Path.Combine(work, "appdata");
SingleInstance.Channel = "screenshots-" + Guid.NewGuid().ToString("N")[..12];

AppBuilder.Configure<App>()
    .UseSkia()
    .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
    .WithInterFont()
    .SetupWithoutStarting();

void Pump(int ms = 300)
{
    var until = DateTime.UtcNow.AddMilliseconds(ms);
    while (DateTime.UtcNow < until)
    {
        Dispatcher.UIThread.RunJobs();
        Thread.Sleep(15);
    }

    Dispatcher.UIThread.RunJobs();
}

T Wait<T>(Task<T> task)
{
    var until = DateTime.UtcNow.AddSeconds(60);
    while (!task.IsCompleted && DateTime.UtcNow < until)
    {
        Dispatcher.UIThread.RunJobs();
        Thread.Sleep(10);
    }

    return task.IsCompleted ? task.GetAwaiter().GetResult() : throw new TimeoutException("Timed out.");
}

void WaitTask(Task task) => Wait(task.ContinueWith(_ => 0, TaskScheduler.Default));

var window = new MainWindow { Width = 1440, Height = 900 };
var model = new MainViewModel(window, new AppSettings { ShowThumbnails = true, ShowProperties = true }) { CommentAuthor = "Alex Rivera" };
window.DataContext = model;
window.Show();
Pump();
var ribbon = window.GetVisualDescendants().OfType<TabStrip>().First(t => t.Name == "RibbonTabs");

// The page view appears once a document is open.
PageCanvas Canvas() => window.GetVisualDescendants().OfType<PageCanvas>().Single();
ScrollViewer Scroller() => Canvas().FindAncestorOfType<ScrollViewer>()!;

void Shot(string name)
{
    Pump(600);
    var frame = window.CaptureRenderedFrame();
#pragma warning disable CS0618 // The options overload adds nothing for a PNG.
    frame?.Save(Path.Combine(output, name + ".png"));
#pragma warning restore CS0618
    Console.WriteLine("  " + name + ".png");
}

// From page points (top-left origin) on the first page to the window.
Point PagePoint(double x, double y)
{
    var doc = model.Current!;
    var scale = doc.Zoom * 96 / 72;
    var scroller = Scroller();
    var left = Math.Max(16, (Canvas().Bounds.Width - 612 * scale) / 2);
    return scroller.TranslatePoint(new Point(left + x * scale, 16 + y * scale - scroller.Offset.Y), window)!.Value;
}

void Click(Point p)
{
    window.MouseMove(p);
    window.MouseDown(p, MouseButton.Left, RawInputModifiers.LeftMouseButton);
    window.MouseUp(p, MouseButton.Left);
    Pump(200);
}

void DragTo(Point from, Point to)
{
    window.MouseMove(from);
    window.MouseDown(from, MouseButton.Left, RawInputModifiers.LeftMouseButton);
    for (var i = 1; i <= 6; i++)
    {
        window.MouseMove(new Point(from.X + (to.X - from.X) * i / 6, from.Y + (to.Y - from.Y) * i / 6), RawInputModifiers.LeftMouseButton);
        Pump(20);
    }

    window.MouseUp(to, MouseButton.Left);
    Pump(200);
}

DocumentViewModel Open(string name, byte[] bytes)
{
    var path = Path.Combine(work, name);
    File.WriteAllBytes(path, bytes);
    WaitTask(model.OpenPathAsync(path));
    Pump(1000);
    Scroller().Offset = default;
    Pump();
    return model.Current!;
}

// 1. Forms: Find Fields on a form drawn with lines, boxes, circles and a table.
var form = Open("Membership application.pdf", Pdf(PDFinium.Tests.DrawnForm.Content()));
ribbon.SelectedIndex = 2;
WaitTask(form.FindFieldsCommand.ExecuteAsync(null));
Shot("find-fields");

// 2. The fields kept, one picked, its settings beside it.
form.KeepProposalsCommand.Execute(null);
Pump();
var email = form.Session.Fields.First(f => f.Name == "email");
Click(PagePoint((email.Rect.Left + email.Rect.Right) / 2, 792 - (email.Rect.Top + email.Rect.Bottom) / 2));
Shot("form-fields");

// 3. The same, dark.
model.Theme = ThemeChoice.Dark;
Shot("dark");
model.Theme = ThemeChoice.Light;
Pump();

// 4. Editing the page's own words: a paragraph picked and typed into.
var letter = Open("Spring update.pdf", Pdf(Newsletter(), HandbookPage("Planting calendar", 1)));
ribbon.SelectedIndex = 1;
letter.SetToolCommand.Execute(EditorTool.EditContent);
var para = Wait(letter.Session.PageItemsAsync(0)).OfType<PDFinium.Core.Text.TextParagraph>().First(p => letter.Session.TextOf(p).StartsWith("The gates", StringComparison.Ordinal));
Click(PagePoint(para.Bounds.Left + 60, 792 - para.First.Y - 4));
window.KeyPress(Key.End, RawInputModifiers.Control, PhysicalKey.End, null);
Pump();
window.KeyTextInput(" Coffee is free.");
Shot("edit-text");
window.KeyPress(Key.Enter, RawInputModifiers.Control, PhysicalKey.Enter, null);
Pump();
letter.SetToolCommand.Execute(EditorTool.Select);
Pump(600);
while (letter.Session.Undo.CanUndo)
{
    letter.Session.Undo.Undo();
}

Pump(600);

// 5. Comments: a highlight, a note and a reply from someone else.
ribbon.SelectedIndex = 3;
Pump();
var text = Wait(letter.PageTextAsync(0));
var all = string.Concat(text.Chars.Select(c => (char)c.CodePoint));
var at = all.IndexOf("Plot renewals", StringComparison.Ordinal);
var (first, last) = (text.Chars[at].Box, text.Chars[at + "Plot renewals".Length - 1].Box);
letter.SetToolCommand.Execute(EditorTool.Highlight);
DragTo(PagePoint(first.Left + 1, 792 - (first.Bottom + first.Top) / 2), PagePoint(last.Right - 1, 792 - (first.Bottom + first.Top) / 2));
letter.SetToolCommand.Execute(EditorTool.Select);
var box = letter.NewTextBox(0, 340, 385, 576, PDFinium.Core.Text.TextSizing.AutoHeight);
box.Rect = box.Rect with { Right = 560 };
box.Text = "Ask the board about a second compost bin.";
letter.Session.Comments.Add(box);
letter.AddComment(0, 470, 600);
Pump();
var note = letter.Session.Comments.Last(c => c.Kind == CommentKind.Note);
note.Text = "Should the fee go up this year? Compost costs doubled.";
model.CommentAuthor = "Jordan Lee";
var thread = letter.Threads.Single(t => t.Note == note);
thread.ReplyDraft = "Let's keep it at forty and ask for donations instead.";
thread.PostReplyCommand.Execute(null);
model.CommentAuthor = "Alex Rivera";
letter.SelectComment(note, scroll: false);
Shot("comments");

// 6. Redaction: Find and Mark for email addresses and phone numbers.
ribbon.SelectedIndex = 5;
var marks = Wait(letter.Session.FindToRedactAsync([RedactionPattern.Email, RedactionPattern.Phone], [], null));
letter.Session.SetRedactionMarks([.. marks], "Find and mark");
letter.SelectedComment = null;
Shot("redaction");

// 7. Pages: a handbook's thumbnails, two picked.
var handbook = Open("Garden handbook.pdf", Pdf(
    Newsletter(), HandbookPage("Planting calendar", 1), HandbookPage("Volunteer schedule", 2),
    HandbookPage("Tool library", 3), HandbookPage("Composting guide", 4), HandbookPage("Plot map", 5)));
ribbon.SelectedIndex = 4;
var thumbs = window.GetVisualDescendants().OfType<ListBox>().Single(l => l.Name == "Thumbs");
thumbs.Selection.Select(2);
thumbs.Selection.Select(3);
Shot("pages");

// 8. A certificate signature and the Signatures tab.
var signedPath = Path.Combine(work, "Signed update.pdf");
File.WriteAllBytes(signedPath, Pdf(Newsletter()));
using (var key = RSA.Create(2048))
{
    var request = new CertificateRequest("CN=Alex Rivera, O=Riverside Community Garden", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
    request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
    using var certificate = request.CreateSelfSigned(DateTimeOffset.Now.AddDays(-1), DateTimeOffset.Now.AddYears(1));
    var signing = Wait(DocumentSession.OpenAsync(signedPath));
    WaitTask(signing.SignWithCertificateAsync(new SignRequest(certificate, new SignPlacement.OnPage(0, new PdfRect(340, 40, 576, 100)))
    {
        Reason = "Approved for printing",
        Location = "Riverside",
    }));
    WaitTask(signing.DisposeAsync().AsTask());
}

ribbon.SelectedIndex = 1;
WaitTask(model.OpenPathAsync(signedPath));
Pump(1000);
var signed = model.Current!;
signed.ZoomMode = ZoomMode.FitPage;
signed.LeftPanel = LeftPanel.Signatures;
Shot("signatures");

Console.WriteLine("Done: " + output);
try
{
    Directory.Delete(work, recursive: true);
}
catch (IOException)
{
}

return 0;

// The first page of a garden's spring newsletter, with contact details to redact.
static string Newsletter()
{
    var c = new StringBuilder();
    void T(double x, double y, string font, double size, string s) => c.Append(Inv($"BT /{font} {size} Tf {x} {y} Td ({s}) Tj ET\n"));
    T(72, 712, "F2", 26, "Riverside Community Garden");
    T(72, 688, "F1", 13, "Spring update for members and neighbours");
    c.Append("0.75 G 1 w 72 674 m 540 674 l S 0 G\n");
    string[][] sections =
    [
        ["Opening day", "The gates open on Saturday, April 12, at nine in the morning. Bring gloves,", "a trowel if you have one, and a friend. Seedlings from the greenhouse go", "to members first, then to anyone who asks before noon."],
        ["Plot renewals", "Renewals are due by March 31. The fee stays at forty dollars a season,", "and anyone who volunteers six hours gets half of it back in the autumn.", "Unclaimed plots go to the waiting list on April 1."],
        ["Contact", "Questions? Write to hello@riversidegarden.example or call (555) 014-2368.", "Our volunteer lead, Sam Okafor, answers at sam.okafor@riversidegarden.example", "or (555) 014-7730 on weekday evenings."],
    ];
    var y = 640.0;
    foreach (var s in sections)
    {
        T(72, y, "F2", 14, s[0]);
        y -= 20;
        foreach (var line in s.Skip(1))
        {
            T(72, y, "F1", 11.5, line);
            y -= 15.5;
        }

        y -= 22;
    }

    c.Append("0.94 g 72 200 468 110 re f 0 g\n");
    T(90, 284, "F2", 12, "Workdays this spring");
    T(90, 264, "F1", 11, "Saturdays 9 to 12:  April 19, May 3, May 17, May 31");
    T(90, 248, "F1", 11, "Wednesdays 5 to 7:  April 23, May 7, May 21");
    T(90, 224, "F1", 10, "Sign up at the shed noticeboard, or reply to this newsletter.");
    return c.ToString();
}

// A handbook page: a title, a few lines and a simple table, different on each page.
static string HandbookPage(string title, int n)
{
    var c = new StringBuilder();
    void T(double x, double y, string font, double size, string s) => c.Append(Inv($"BT /{font} {size} Tf {x} {y} Td ({s}) Tj ET\n"));
    T(72, 712, "F2", 22, title);
    c.Append("0.75 G 1 w 72 698 m 540 698 l S 0 G\n");
    T(72, 668, "F1", 11.5, "Everything on this page is kept in the shed binder as well.");
    T(72, 652, "F1", 11.5, "Ask a volunteer lead if anything here is unclear.");
    var rows = 6 + n % 3;
    for (var r = 0; r <= rows; r++)
    {
        c.Append(Inv($"0.6 G 0.5 w 72 {600 - r * 28} m 540 {600 - r * 28} l S\n"));
        if (r < rows)
        {
            T(80, 582 - r * 28, r == 0 ? "F2" : "F1", 11, r == 0 ? "Item" : $"{title} entry {r}");
            T(330, 582 - r * 28, r == 0 ? "F2" : "F1", 11, r == 0 ? "Notes" : (r % 2 == 0 ? "Weekly" : "As needed"));
        }
    }

    c.Append(Inv($"0.9 g 72 {200 - n * 10} 220 120 re f 0.85 g 320 {200 - n * 10} 220 120 re f 0 g\n"));
    return c.ToString();
}

static string Inv(FormattableString s) => s.ToString(CultureInfo.InvariantCulture);

// Letter pages with Helvetica (F1) and Helvetica-Bold (F2).
static byte[] Pdf(params string[] pages)
{
    var objects = new List<string>
    {
        "<< /Type /Catalog /Pages 2 0 R >>",
        $"<< /Type /Pages /Kids [{string.Join(" ", pages.Select((_, i) => $"{5 + i * 2} 0 R"))}] /Count {pages.Length} /MediaBox [0 0 612 792] >>",
        "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>",
        "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica-Bold /Encoding /WinAnsiEncoding >>",
    };
    for (var i = 0; i < pages.Length; i++)
    {
        objects.Add($"<< /Type /Page /Parent 2 0 R /Resources << /Font << /F1 3 0 R /F2 4 0 R >> >> /Contents {6 + i * 2} 0 R >>");
        objects.Add($"<< /Length {Encoding.ASCII.GetByteCount(pages[i])} >>\nstream\n{pages[i]}\nendstream");
    }

    var sb = new StringBuilder("%PDF-1.7\n");
    var offsets = new List<int>();
    for (var i = 0; i < objects.Count; i++)
    {
        offsets.Add(sb.Length);
        sb.Append(CultureInfo.InvariantCulture, $"{i + 1} 0 obj\n{objects[i]}\nendobj\n");
    }

    var xref = sb.Length;
    sb.Append(CultureInfo.InvariantCulture, $"xref\n0 {objects.Count + 1}\n0000000000 65535 f\r\n");
    foreach (var o in offsets)
    {
        sb.Append(CultureInfo.InvariantCulture, $"{o:D10} 00000 n\r\n");
    }

    sb.Append(CultureInfo.InvariantCulture, $"trailer\n<< /Size {objects.Count + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
    return Encoding.ASCII.GetBytes(sb.ToString());
}
