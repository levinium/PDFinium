using System.Globalization;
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
using PDFinium.Core.Forms;
using PDFinium.Core.Pdf;

// Runs the real main window headlessly, scripts the main flows (open, place fields, move, undo,
// fill, save) and saves a screenshot after each. Usage: PDFinium.UiCheck <output folder>
var output = Path.GetFullPath(args.Length > 0 ? args[0] : "uicheck");
Directory.CreateDirectory(output);
var work = Path.Combine(Path.GetTempPath(), "pdfinium-uicheck-" + Environment.ProcessId);
Directory.CreateDirectory(work);
AppPaths.Root = Path.Combine(work, "appdata");

AppBuilder.Configure<App>()
    .UseSkia()
    .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
    .WithInterFont()
    .SetupWithoutStarting();

var failures = new List<string>();
void Check(bool ok, string what)
{
    Console.WriteLine((ok ? "PASS " : "FAIL ") + what);
    if (!ok)
    {
        failures.Add(what);
    }
}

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
    var until = DateTime.UtcNow.AddSeconds(20);
    while (!task.IsCompleted && DateTime.UtcNow < until)
    {
        Dispatcher.UIThread.RunJobs();
        Thread.Sleep(10);
    }

    return task.IsCompleted ? task.GetAwaiter().GetResult() : throw new TimeoutException("Timed out.");
}

void WaitTask(Task task) => Wait(task.ContinueWith(_ => 0, TaskScheduler.Default));

var sample = Path.Combine(work, "Sample form.pdf");
File.WriteAllBytes(sample, SampleForm());

var window = new MainWindow { Width = 1400, Height = 900 };
var model = new MainViewModel(window, new AppSettings { ShowThumbnails = true, ShowProperties = true });
window.DataContext = model;
window.Show();
Pump();

void Shot(string name)
{
    Pump(500);
    var frame = window.CaptureRenderedFrame();
#pragma warning disable CS0618 // The options overload adds nothing for a PNG check image.
    frame?.Save(Path.Combine(output, name + ".png"));
#pragma warning restore CS0618
    Console.WriteLine("  screenshot " + name + ".png");
}

Shot("01-empty");

WaitTask(model.OpenPathAsync(sample));
Pump(1200);
var doc = model.Current!;
Check(doc != null, "document opened");
Check(doc!.PageCount == 2, "two pages");
Shot("02-opened");

var canvas = window.GetVisualDescendants().OfType<PageCanvas>().Single();
var ribbon = window.GetVisualDescendants().OfType<TabStrip>().First(t => t.Name == "RibbonTabs");
ribbon.SelectedIndex = 2; // Forms.
Pump();

// Page 1's top-left in window coordinates, and a helper from page points (top-left origin) to window.
Point PagePoint(double x, double y)
{
    var scale = doc.Zoom * 96 / 72;
    var scroller = canvas.FindAncestorOfType<ScrollViewer>()!;
    var pageWidth = 612 * scale;
    var left = Math.Max(16, (canvas.Bounds.Width - pageWidth) / 2);
    var local = new Point(left + x * scale, 16 + y * scale - scroller.Offset.Y);
    return scroller.TranslatePoint(local, window)!.Value;
}

void Click(Point p, RawInputModifiers mods = RawInputModifiers.None)
{
    window.MouseMove(p, mods);
    window.MouseDown(p, MouseButton.Left, mods | RawInputModifiers.LeftMouseButton);
    window.MouseUp(p, MouseButton.Left, mods);
    Pump(150);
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
    Pump(150);
}

// Place: a click with the Text tool puts a default-size field at the click.
doc.SetToolCommand.Execute(EditorTool.Text);
Click(PagePoint(160, 140));
Check(doc.Session.Fields.Count == 1 && doc.Session.Fields[0].Kind == FieldKind.Text, "click places a text field");
var name = doc.Session.Fields[0];
name.Name = "full_name";
Check(doc.Tool == EditorTool.Select, "tool returns to Select after placing");

// Drag to size an email field.
doc.SetToolCommand.Execute(EditorTool.Text);
DragTo(PagePoint(160, 180), PagePoint(420, 200));
var email = doc.Session.Fields[^1];
Check(Math.Abs(email.Rect.Right - email.Rect.Left - 260) < 3, $"drag sets the field width ({email.Rect.Right - email.Rect.Left:0})");
email.Name = "email";

doc.SetToolCommand.Execute(EditorTool.CheckBox);
Click(PagePoint(72, 236));
var agree = doc.Session.Fields[^1];

doc.SetToolCommand.Execute(EditorTool.Radio);
Click(PagePoint(160, 276));
doc.SetToolCommand.Execute(EditorTool.Radio);
Click(PagePoint(240, 276));
var radios = doc.Session.Fields.Where(f => f.Kind == FieldKind.Radio).ToList();
Check(radios.Count == 2 && radios[0].Name == radios[1].Name && radios[0].ExportValue != radios[1].ExportValue, "second radio joins the first one's group");

doc.SetToolCommand.Execute(EditorTool.Dropdown);
Click(PagePoint(160, 316));
doc.SetToolCommand.Execute(EditorTool.Date);
Click(PagePoint(160, 356));

// Snap: drag the date field near the dropdown's left edge; it lines up.
var date = doc.Session.Fields[^1];
var dropdown = doc.Session.Fields[^2];
var before = date.Rect;
DragTo(PagePoint(170, 362), PagePoint(173, 372));
Check(Math.Abs(date.Rect.Left - dropdown.Rect.Left) < 0.01, $"move snaps to a neighbour's edge (left {date.Rect.Left:0.##} vs {dropdown.Rect.Left:0.##})");
doc.UndoCommand.Execute(null);
Pump();
Check(date.Rect == before, "undo puts the moved field back");
doc.RedoCommand.Execute(null);

doc.ShowTabOrder = true;
doc.Select(email);
Shot("03-fields-placed");
doc.ShowTabOrder = false;

// Fill mode: type into the name field, tick the box, pick a radio.
doc.IsFillMode = true;
Pump();
Click(PagePoint(200, 150));
window.KeyTextInput("Ada Lovelace");
Pump();
window.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
Pump();
window.KeyTextInput("ada@example.com");
window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
Pump();
Check(name.Value == "Ada Lovelace", $"typing fills the field ({name.Value})");
Check(email.Value == "ada@example.com", $"Tab moves to the next field ({email.Value})");
Click(PagePoint(79, 243));
Check(agree.IsOn, "clicking a check box ticks it");
Click(PagePoint(247, 283));
Check(radios[1].IsOn && !radios[0].IsOn, "clicking a radio selects only it");
Shot("04-filled");

// Save in place, then read the file back as a fresh reader would.
doc.IsFillMode = false;
var saved = Wait(model.SaveAsync(doc, saveAs: false));
Check(saved, "save succeeds");
// Kept for opening in other viewers (Acrobat, Preview, browsers).
File.Copy(sample, Path.Combine(output, "saved-form.pdf"), overwrite: true);
Check(!doc.IsDirty, "document is clean after saving");
using (var source = PdfSource.Open(File.ReadAllBytes(sample)))
{
    var read = FormReader.Read(source);
    Check(read.Fields.Count == 7, $"saved file has 7 widgets ({read.Fields.Count})");
    Check(read.Fields.Any(f => f.Name == "full_name" && f.Value == "Ada Lovelace"), "saved value reads back");
}

// The File tab, with the version and update status.
model.Update.Start();
ribbon.SelectedIndex = 0;
Shot("06-file-tab");
Check(model.Update.Text.Length > 0, $"update status is shown ({model.Update.Text})");
ribbon.SelectedIndex = 2;

// A second launch hands its files to this window (not on macOS, which does it itself).
if (!OperatingSystem.IsMacOS())
{
    var received = new TaskCompletionSource<IReadOnlyList<string>>();
    SingleInstance.Listen(paths => received.TrySetResult(paths));
    Thread.Sleep(300);
    Check(SingleInstance.TryForward(["second.pdf", "--flag"]), "a second launch finds the running copy");
    var forwarded = Wait(received.Task);
    Check(forwarded.Count == 1 && forwarded[0] == Path.GetFullPath("second.pdf"), $"it forwards full paths ({string.Join(", ", forwarded)})");
}

// File association: writes to the current user's registry, so only on CI runners.
if (OperatingSystem.IsWindows() && Environment.GetEnvironmentVariable("CI") == "true")
{
    FileAssociation.Register();
    using (var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Classes\PDFinium.Document\shell\open\command"))
    {
        var command = key?.GetValue("") as string ?? "";
        Check(command.Contains("\"%1\"", StringComparison.Ordinal), $"Open with command is registered ({command})");
    }

    using (var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Classes\.pdf\OpenWithProgids"))
    {
        Check(key?.GetValueNames().Contains("PDFinium.Document") == true, ".pdf lists PDFinium under Open with");
    }

    FileAssociation.Unregister();
    using (var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Classes\PDFinium.Document"))
    {
        Check(key == null, "uninstall removes the association");
    }
}

model.Theme = ThemeChoice.Dark;
doc.Select(dropdown);
Shot("05-dark");
model.Theme = ThemeChoice.Light;

Console.WriteLine(failures.Count == 0 ? "ALL PASSED" : $"{failures.Count} FAILED");
try
{
    Directory.Delete(work, recursive: true);
}
catch (IOException)
{
}

return failures.Count == 0 ? 0 : 1;

// A two-page Letter document with labels where fields would go.
static byte[] SampleForm()
{
    string Page(int n) => n == 1
        ? "BT /F1 22 Tf 72 720 Td (Membership application) Tj ET " +
          "BT /F1 12 Tf 72 646 Td (Name) Tj ET BT /F1 12 Tf 72 606 Td (Email) Tj ET " +
          "BT /F1 12 Tf 92 546 Td (I agree to the terms) Tj ET BT /F1 12 Tf 72 510 Td (Plan) Tj ET " +
          "BT /F1 12 Tf 72 470 Td (Size) Tj ET BT /F1 12 Tf 72 430 Td (Date) Tj ET"
        : "BT /F1 22 Tf 72 720 Td (Page two) Tj ET";
    var objects = new List<string>
    {
        "<< /Type /Catalog /Pages 2 0 R >>",
        "<< /Type /Pages /Kids [4 0 R 5 0 R] /Count 2 /MediaBox [0 0 612 792] >>",
        "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>",
        "<< /Type /Page /Parent 2 0 R /Resources << /Font << /F1 3 0 R >> >> /Contents 6 0 R >>",
        "<< /Type /Page /Parent 2 0 R /Resources << /Font << /F1 3 0 R >> >> /Contents 7 0 R >>",
    };
    foreach (var n in new[] { 1, 2 })
    {
        var text = Page(n);
        objects.Add($"<< /Length {text.Length} >>\nstream\n{text}\nendstream");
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
