using System.Globalization;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;
using PDFinium.App;
using PDFinium.App.Controls;
using PDFinium.App.Services;
using PDFinium.App.ViewModels;
using PDFinium.Core.Annotations;
using PDFinium.Core.Forms;
using PDFinium.Core.Pdf;
using PDFinium.Pdfium;

// Runs the real main window headlessly, scripts the main flows (open, place fields, move, undo,
// fill, save) and saves a screenshot after each. Usage: PDFinium.UiCheck <output folder>
var output = Path.GetFullPath(args.Length > 0 ? args[0] : "uicheck");
Directory.CreateDirectory(output);
var work = Path.Combine(Path.GetTempPath(), "pdfinium-uicheck-" + Environment.ProcessId);
Directory.CreateDirectory(work);
AppPaths.Root = Path.Combine(work, "appdata");

// Its own single-instance channel, so the check never sends files to a PDFinium the user has open.
SingleInstance.Channel = "uicheck-" + Guid.NewGuid().ToString("N")[..12];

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

T Wait<T>(Task<T> task, int seconds = 20)
{
    var until = DateTime.UtcNow.AddSeconds(seconds);
    while (!task.IsCompleted && DateTime.UtcNow < until)
    {
        Dispatcher.UIThread.RunJobs();
        Thread.Sleep(10);
    }

    return task.IsCompleted ? task.GetAwaiter().GetResult() : throw new TimeoutException("Timed out.");
}

void WaitTask(Task task, int seconds = 20) => Wait(task.ContinueWith(_ => 0, TaskScheduler.Default), seconds);

var sample = Path.Combine(work, "Sample form.pdf");
File.WriteAllBytes(sample, SampleForm());

// Windows stay on the screen: 1280 by 860 centred on 1280 by 720 had its title bar above the top.
{
    var area = new PixelRect(0, 0, 1920, 1032);
    Check(WindowFit.Inside(new PixelRect(-12, -129, 1944, 1338), area) == area, "a window bigger than the screen is cut to it, title bar showing");
    Check(WindowFit.Inside(new PixelRect(100, 50, 800, 600), area) == new PixelRect(100, 50, 800, 600), "a window that fits stays where it is");
    Check(WindowFit.Inside(new PixelRect(-2600, -40, 800, 600), new PixelRect(-2560, 0, 2560, 1389)) == new PixelRect(-2560, 0, 800, 600), "a window off a second screen moves just onto it");

    WindowFit.Start();
    var huge = new Window { Width = 9000, Height = 7000, MinWidth = 5000, MinHeight = 4000 };
    WindowFit.BeforeOpen(huge);
    huge.Show();
    Pump();
    var room = huge.Screens.Primary!.WorkingArea;
    Check(huge.ClientSize.Width <= room.Width && huge.ClientSize.Height <= room.Height && huge.Position.Y >= room.Y,
        $"a window asking for more than the screen opens inside it ({huge.ClientSize} in {room})");
    huge.Close();
    Pump();
}

var window = new MainWindow { Width = 1400, Height = 900 };
var model = new MainViewModel(window, new AppSettings { ShowThumbnails = true, ShowProperties = true });
window.DataContext = model;
window.Show();
Pump();

void Shot(string name, Window? of = null)
{
    Pump(500);
    var frame = (of ?? window).CaptureRenderedFrame();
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
Check(PDFinium.App.Services.ReleaseFeedSource.ApiUrl("https://raw.githubusercontent.com/levinium/PDFinium/updates/", "win-x64")
        == "https://api.github.com/repos/levinium/PDFinium/contents/releases.win-x64.json?ref=updates"
    && PDFinium.App.Services.ReleaseFeedSource.ApiUrl("http://localhost:8080/", "win-x64") == null,
    "the update list is read through GitHub's API, which is never stale; other feeds are left alone");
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

// Ctrl+Enter (Cmd+Enter on a Mac) finishes text typed on the page: Enter starts a paragraph, as in Word.
RawInputModifiers FinishMods = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;

void Click(Point p, RawInputModifiers mods = RawInputModifiers.None)
{
    window.MouseMove(p, mods);
    window.MouseDown(p, MouseButton.Left, mods | RawInputModifiers.LeftMouseButton);
    window.MouseUp(p, MouseButton.Left, mods);
    Pump(150);
}

// Two clicks in quick succession at one spot: Avalonia counts the second as ClickCount 2.
void DoubleClick(Point p)
{
    window.MouseMove(p);
    window.MouseDown(p, MouseButton.Left, RawInputModifiers.LeftMouseButton);
    window.MouseUp(p, MouseButton.Left);
    window.MouseDown(p, MouseButton.Left, RawInputModifiers.LeftMouseButton);
    window.MouseUp(p, MouseButton.Left);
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

// Properties says which group a radio is in, and Add Button to Group places the next choice.
Pump(400);
var addToGroup = window.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => b.Name == "AddRadioToGroupButton");
Check(addToGroup is { IsEffectivelyVisible: true } && doc.RadioGroupSummary.Contains("One of 2 buttons"), $"a radio's properties show its group ({doc.RadioGroupSummary})");
if (addToGroup != null)
{
    Click(addToGroup.TranslatePoint(new Point(10, 10), window)!.Value);
    Pump(400);
}

var grouped = doc.Session.Fields.Where(f => f.Kind == FieldKind.Radio).ToList();
Check(grouped.Count == 3 && grouped.All(f => f.Name == radios[0].Name) && grouped.Select(f => f.ExportValue).Distinct().Count() == 3
    && Math.Abs(grouped[2].Rect.Left - grouped[1].Rect.Left - (grouped[1].Rect.Left - grouped[0].Rect.Left)) < 0.5 && Math.Abs(grouped[2].Rect.Top - grouped[1].Rect.Top) < 0.5
    && doc.Primary == grouped[2] && doc.RadioGroupSummary.Contains("One of 3 buttons"),
    $"Add Button to Group puts a third choice on along the row, picked ({doc.RadioGroupSummary})");
Shot("02b-radio-group");

// A lone radio button moves when dragged by its middle (its handles don't cover it).
var third = grouped[2];
var thirdBefore = third.Rect;
var thirdView = canvas.FieldViewRectForCheck(third);
DragTo(canvas.TranslatePoint(thirdView.Center, window)!.Value, canvas.TranslatePoint(thirdView.Center + new Vector(40, 0), window)!.Value);
Check(third.Rect.Left > thirdBefore.Left + 10 && Math.Abs((third.Rect.Right - third.Rect.Left) - (thirdBefore.Right - thirdBefore.Left)) < 0.5,
    $"dragging a radio button's middle moves it, same size ({thirdBefore.Left:0} -> {third.Rect.Left:0})");
doc.UndoCommand.Execute(null);
Pump();

// Radio buttons are round in a square box, and a group's buttons are all one size: dragging one
// button's corner sizes every button in the group, around their own centres.
Check(grouped.All(f => Math.Abs(f.Rect.Width - f.Rect.Height) < 0.01 && Math.Abs(f.Rect.Width - grouped[0].Rect.Width) < 0.01), "a group's radio buttons are square and one size");
var centresBefore = grouped.Select(f => (X: (f.Rect.Left + f.Rect.Right) / 2, Y: (f.Rect.Bottom + f.Rect.Top) / 2)).ToList();
thirdView = canvas.FieldViewRectForCheck(third);
var cornerGrip = canvas.TranslatePoint(thirdView.BottomRight + new Vector(5, 5), window)!.Value;
DragTo(cornerGrip, cornerGrip + new Point(30, 8));
Pump();
var sizes = grouped.Select(f => (W: f.Rect.Width, H: f.Rect.Height)).ToList();
Check(sizes.All(s => Math.Abs(s.W - s.H) < 0.01 && Math.Abs(s.W - sizes[0].W) < 0.01 && s.W > 30)
      && grouped.Take(2).Select((f, i) => Math.Abs((f.Rect.Left + f.Rect.Right) / 2 - centresBefore[i].X) < 0.5).All(b => b),
    $"resizing one radio button resizes its group, kept square ({string.Join(", ", sizes.Select(s => $"{s.W:0.#}x{s.H:0.#}"))})");
Shot("02d-radio-group-resized");
doc.UndoCommand.Execute(null);
Pump();
Check(Math.Abs(third.Rect.Width - 14) < 0.01 && Math.Abs(grouped[0].Rect.Width - 14) < 0.01, "one undo puts the whole group back to its size");

// Dragging out a box with the Radio tool makes a square button at its corner, not a box.
doc.Select(null);
doc.SetToolCommand.Execute(EditorTool.Radio);
DragTo(PagePoint(300, 330), PagePoint(420, 354));
Pump();
var drawnRadio = doc.Session.Fields[^1];
Check(drawnRadio is { Kind: FieldKind.Radio } && Math.Abs(drawnRadio.Rect.Width - 24) < 0.5 && Math.Abs(drawnRadio.Rect.Height - 24) < 0.5 && Math.Abs(drawnRadio.Rect.Left - 300) < 0.5,
    $"a radio dragged out as a box is a square at its corner ({drawnRadio.Rect.Width:0.#}x{drawnRadio.Rect.Height:0.#})");
doc.UndoCommand.Execute(null);
doc.Select(third);
Pump();

// Style: a radio button's picked mark goes to every button in its group, as one undo step.
var markStyle = window.GetLogicalDescendants().OfType<ComboBox>().FirstOrDefault(c => c.Name == "MarkStyle" && c.IsEffectivelyVisible);
Check(markStyle?.SelectedItem is 'l', $"a radio button's Style shows Circle, its usual mark ({markStyle?.SelectedItem})");
if (markStyle != null)
{
    markStyle.SelectedItem = 'H';
    Pump();
}

var styledGroup = doc.Session.Fields.Where(f => f.Kind == FieldKind.Radio && f.Name == third.Name).ToList();
Check(styledGroup.Count > 1 && styledGroup.All(f => f.OnMark == 'H'), $"picking Star gives every button in the group a star ({string.Concat(styledGroup.Select(f => f.OnMark))})");
Shot("05b-radio-star-style");
doc.Session.Undo.Undo();
Pump();
Check(styledGroup.All(f => f.OnMark == 'l') && markStyle?.SelectedItem is 'l', "and undoes as one step");

// The group's name tag picks the whole group; copied whole, it pastes as a new group.
var tagAt = canvas.RadioGroupTagForCheck(third);
Click(canvas.TranslatePoint(tagAt.Center, window)!.Value);
Pump();
Check(doc.Selected.Count == 3 && doc.Selected.All(f => f.Kind == FieldKind.Radio && f.Name == radios[0].Name), $"clicking the group's name tag selects all its buttons ({doc.Selected.Count})");

// The move grip beside the tag, as text has: dragging it moves every button in the group.
var groupBefore = doc.Selected.ToDictionary(f => f, f => f.Rect.Left);
var gripAt = canvas.TranslatePoint(new Point(tagAt.Left - 10, tagAt.Center.Y), window)!.Value;
DragTo(gripAt, gripAt + new Point(30, 0));
Check(groupBefore.All(kv => kv.Key.Rect.Left > kv.Value + 10) && groupBefore.Keys.Select(f => Math.Round(f.Rect.Left - groupBefore[f], 1)).Distinct().Count() == 1,
    "dragging the group's move grip moves all its buttons together");
doc.UndoCommand.Execute(null);
Pump();

// The group's box: its corners size the box alone; a click inside it, between the buttons, picks
// the whole group; a click on a button then picks just that button.
doc.Select(third);
Pump();
var buttonsBefore = grouped.ToDictionary(f => f, f => f.Rect);
var boxBefore = canvas.RadioGroupBoxForCheck(third);
var boxCorner = canvas.TranslatePoint(boxBefore.BottomRight, window)!.Value;
DragTo(boxCorner, boxCorner + new Point(60, 40));
Pump();
var boxAfter = canvas.RadioGroupBoxForCheck(third);
Check(boxAfter.Width > boxBefore.Width + 50 && boxAfter.Height > boxBefore.Height + 30 && buttonsBefore.All(kv => kv.Key.Rect == kv.Value)
      && grouped.All(f => f.GroupBox != null && f.GroupBox == grouped[0].GroupBox),
    $"dragging a group box's corner sizes the box only ({boxBefore.Width:0}x{boxBefore.Height:0} -> {boxAfter.Width:0}x{boxAfter.Height:0})");
Shot("02f-radio-group-box");
Click(canvas.TranslatePoint(boxAfter.BottomRight - new Vector(20, 20), window)!.Value);
Pump();
Check(doc.Selected.Count == grouped.Count && grouped.All(doc.Selected.Contains), $"a click inside the group box picks the whole group ({doc.Selected.Count})");
Click(canvas.TranslatePoint(canvas.FieldViewRectForCheck(third).Center, window)!.Value);
Pump();
Check(doc.Selected.Count == 1 && doc.Primary == third, "with the group picked, a click on a button picks just that button");
var outside = canvas.FieldViewRectForCheck(third);
Pump(700); // Pressing the same spot again at once would be a double-click.
DragTo(canvas.TranslatePoint(outside.Center, window)!.Value, canvas.TranslatePoint(new Point(boxAfter.Right + 40, outside.Center.Y), window)!.Value);
Pump();
var grown = canvas.RadioGroupBoxForCheck(third);
Check(grown.Contains(canvas.FieldViewRectForCheck(third)) && grown.Right > boxAfter.Right + 20 && grouped.All(f => f.GroupBox == third.GroupBox),
    $"moving a button out of the group box grows the box to hold it (button {outside.Left:0} -> {canvas.FieldViewRectForCheck(third).Left:0}, box right {boxAfter.Right:0} -> {grown.Right:0})");
doc.UndoCommand.Execute(null);
doc.UndoCommand.Execute(null);
Pump();
Check(grouped.All(f => f.GroupBox == null) && buttonsBefore.All(kv => kv.Key.Rect == kv.Value), "undo takes the group box back");

// The + under the group box adds a button after the last, spaced as the last two are.
doc.Select(third);
Pump(700);
int GroupCount() => doc.Session.Fields.Count(f => f.Kind == FieldKind.Radio && f.Name == third.Name);
var countBefore = GroupCount();
Click(canvas.TranslatePoint(canvas.RadioGroupAddForCheck(third), window)!.Value);
Pump();
var added = doc.Session.Fields[^1];
var lastStep = (X: third.Rect.Left - grouped[1].Rect.Left, Y: third.Rect.Top - grouped[1].Rect.Top);
Check(added is { Kind: FieldKind.Radio } && added.Name == third.Name && GroupCount() == countBefore + 1 && doc.Primary == added
      && Math.Abs(added.Rect.Left - third.Rect.Left - lastStep.X) < 0.5 && Math.Abs(added.Rect.Top - third.Rect.Top - lastStep.Y) < 0.5
      && canvas.RadioGroupBoxForCheck(third).Contains(canvas.FieldViewRectForCheck(added)),
    $"the group box's + adds a button after the last ({GroupCount()} buttons, step {lastStep:0.#})");
Shot("02g-radio-group-add");
doc.UndoCommand.Execute(null);
Pump();
Check(GroupCount() == countBefore && !doc.Session.Fields.Contains(added), "one undo takes the added button away");
doc.SelectRadioGroup(third);
Pump();

// Any fields picked together get the same outline and move grip.
doc.Select(agree);
doc.Select(radios[0], add: true);
Pump();
var pickedBefore = doc.Selected.ToDictionary(f => f, f => f.Rect);
var selectionGrip = canvas.SelectionGripForCheck();
Check(selectionGrip != null, "fields picked together show a move grip");
if (selectionGrip is { } sg)
{
    var gripPoint = canvas.TranslatePoint(sg, window)!.Value;
    DragTo(gripPoint, gripPoint + new Point(0, 30));
    Shot("02e-selection-grip");
}

Check(pickedBefore.Count == 2 && pickedBefore.All(kv => kv.Key.Rect.Top < kv.Value.Top - 10 && Math.Abs(kv.Key.Rect.Left - kv.Value.Left) < 0.5),
    "dragging that grip moves the fields together");
doc.UndoCommand.Execute(null);
doc.SelectRadioGroup(radios[0]);
Pump();
doc.CopyCommand.Execute(null);
doc.PasteCommand.Execute(null);
Pump();
var pastedGroup = doc.Selected.ToList();
Check(pastedGroup.Count == 3 && pastedGroup.Select(f => f.Name).Distinct().Count() == 1 && pastedGroup[0].Name != radios[0].Name
    && pastedGroup.Select(f => f.ExportValue).OrderBy(v => v).SequenceEqual(grouped.Select(f => f.ExportValue).OrderBy(v => v))
    && pastedGroup.Max(f => f.Rect.Top) < grouped.Min(f => f.Rect.Bottom),
    $"a whole group pastes as a new group below, same choices ({pastedGroup.FirstOrDefault()?.Name})");
Shot("02c-radio-group-pasted");
doc.UndoCommand.Execute(null);
Pump();

// One button copied from a bigger group adds a choice to that group.
doc.Select(third);
doc.CopyCommand.Execute(null);
doc.PasteCommand.Execute(null);
Pump();
Check(doc.Selected is [{ } one] && one.Name == radios[0].Name && doc.Session.Fields.Count(f => f.Name == radios[0].Name) == 4, "one button pasted joins its group as another choice");
doc.UndoCommand.Execute(null);
doc.UndoCommand.Execute(null);
Pump();
Check(doc.Session.Fields.Count(f => f.Kind == FieldKind.Radio) == 2, "undo takes the added buttons out");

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

// A date field opens with a calendar under it; picking a day writes it in the field's format.
// Days are clicked as someone would, on the calendar's own day buttons.
void ClickDay(DateTime day)
{
    var button = canvas.DatePickerForCheck?.GetVisualDescendants().OfType<Avalonia.Controls.Primitives.CalendarDayButton>()
        .FirstOrDefault(b => b.IsEffectivelyVisible && b.DataContext is DateTime d && d.Date == day.Date);
    if (button?.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), window) is { } at)
    {
        Pump(700); // Not a double-click with the click before.
        Click(at);
        Pump(300);
    }
}

Click(canvas.TranslatePoint(canvas.FieldViewRectForCheck(date).Center, window)!.Value);
Pump(400);
var datePicker = canvas.DatePickerForCheck;
Check(datePicker is { IsEffectivelyVisible: true }, "filling a date field shows a calendar");
Shot("04a2-date-picker");
if (datePicker != null)
{
    datePicker.DisplayDate = new DateTime(2026, 3, 1);
    Pump(200);
    ClickDay(new DateTime(2026, 3, 5));
}

Check(date.Value == "03/05/2026" && canvas.DatePickerForCheck == null, $"picking a day fills the date in the field's format and closes the calendar ({date.Value})");
Click(canvas.TranslatePoint(canvas.FieldViewRectForCheck(date).Center, window)!.Value);
Pump(400);
Check(canvas.DatePickerForCheck is { SelectedDate: { Month: 3, Day: 5 } }, "the calendar opens on the date already in the field");
window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
Pump();
Check(canvas.DatePickerForCheck == null && date.Value == "03/05/2026", "Escape closes the calendar and keeps the date");
Click(canvas.TranslatePoint(canvas.FieldViewRectForCheck(date).Center, window)!.Value);
Pump(400);
ClickDay(new DateTime(2026, 3, 5));
Check(canvas.DatePickerForCheck == null && date.Value == "03/05/2026", "clicking the day already picked closes the calendar too");
Pump(700);

// The year box jumps the calendar years at a time; Today fills in today's date.
Click(canvas.TranslatePoint(canvas.FieldViewRectForCheck(date).Center, window)!.Value);
Pump(400);
var (monthName, monthList, yearBox, todayButton) = canvas.DatePickerControlsForCheck;
Check(monthName is { IsEffectivelyVisible: true } && canvas.DateMonthNameForCheck.Text == "March" && monthList is { SelectedIndex: 2 } && yearBox is { IsEffectivelyVisible: true, Value: 2026 } && todayButton is { IsEffectivelyVisible: true },
    $"the calendar has a month list, a year box and a Today button ({monthList?.SelectedIndex}, {yearBox?.Value})");
Check(canvas.DatePickerForCheck?.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => b.Name == "PART_HeaderButton") is not { IsEffectivelyVisible: true },
    "the calendar's own title is hidden, so the month and year show once");
if (yearBox != null)
{
    yearBox.Value = 1990;
    Pump(200);
}

Check(canvas.DatePickerForCheck is { DisplayDate: { Year: 1990, Month: 3 } }, $"changing the year moves the calendar to that year ({canvas.DatePickerForCheck?.DisplayDate:yyyy-MM})");
if (monthName != null && monthList != null)
{
    // Clicked, as someone would: its list opens and the calendar stays.
    Click(monthName.TranslatePoint(new Point(monthName.Bounds.Width / 2, monthName.Bounds.Height / 2), window)!.Value);
    Pump(400);
    Check(canvas.DateMonthListOpenForCheck && canvas.DatePickerForCheck != null, $"clicking the month opens its list and keeps the calendar open (list {canvas.DateMonthListOpenForCheck}, calendar {canvas.DatePickerForCheck != null})");
    Shot("04a5-date-picker-month-list");
    monthList.SelectedIndex = 10;
    Pump(400);
    Check(!canvas.DateMonthListOpenForCheck && canvas.DatePickerForCheck != null, $"picking a month closes its list, not the calendar (list {canvas.DateMonthListOpenForCheck}, calendar {canvas.DatePickerForCheck != null})");
    Check(canvas.DateMonthNameForCheck is { Text: "November", Fits: true }, $"a long month name has room ({canvas.DateMonthNameForCheck})");
    var yearText = yearBox?.GetVisualDescendants().OfType<TextBox>().FirstOrDefault();
    Check(yearBox != null && yearBox.Bounds.Width < monthName.FindAncestorOfType<ButtonSpinner>()!.Bounds.Width && yearText != null && yearText.Bounds.Width >= yearText.DesiredSize.Width,
        $"the year box is only as wide as a year needs ({yearBox?.Bounds.Width:0}, month {monthName.FindAncestorOfType<ButtonSpinner>()!.Bounds.Width:0})");
}

Check(canvas.DatePickerForCheck is { DisplayDate: { Year: 1990, Month: 11 } }, $"picking a month moves the calendar to it ({canvas.DatePickerForCheck?.DisplayDate:yyyy-MM})");
var monthArrows = monthName?.FindAncestorOfType<ButtonSpinner>();
monthArrows?.RaiseEvent(new SpinEventArgs(ButtonSpinner.SpinEvent, SpinDirection.Increase));
monthArrows?.RaiseEvent(new SpinEventArgs(ButtonSpinner.SpinEvent, SpinDirection.Increase));
Pump(200);
Check(canvas.DatePickerForCheck is { DisplayDate: { Year: 1991, Month: 1 } } && canvas.DateMonthNameForCheck.Text == "January" && yearBox?.Value == 1991,
    $"the month's arrows step a month, into the next year ({canvas.DatePickerForCheck?.DisplayDate:yyyy-MM})");
Shot("04a3-date-picker-year");
var themeBefore = Application.Current!.RequestedThemeVariant;
Application.Current.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Dark;
Pump(300);
Shot("04a4-date-picker-dark");
Application.Current.RequestedThemeVariant = themeBefore;
Pump(300);
string Us(DateTime d) => d.ToString("MM'/'dd'/'yyyy", System.Globalization.CultureInfo.InvariantCulture);
todayButton?.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
Pump(300);
Check(canvas.DatePickerForCheck is { DisplayDate: var shown, SelectedDate: var chosen } && shown.Year == DateTime.Today.Year && shown.Month == DateTime.Today.Month
      && chosen == DateTime.Today && canvas.DateTypedForCheck == Us(DateTime.Today),
    $"from another month, Today fills in today and shows this month, the calendar still open ({canvas.DatePickerForCheck?.DisplayDate:yyyy-MM}, {canvas.DateTypedForCheck})");
ClickDay(DateTime.Today.AddDays(1));
Check(date.Value == Us(DateTime.Today.AddDays(1)) && canvas.DatePickerForCheck == null, $"then picking a day near today fills it in and closes the calendar ({date.Value})");
Click(canvas.TranslatePoint(canvas.FieldViewRectForCheck(date).Center, window)!.Value);
Pump(400);
canvas.DatePickerControlsForCheck.Today?.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
Pump(300);
Check(date.Value == Us(DateTime.Today) && canvas.DatePickerForCheck == null, $"on this month already, Today fills in today and closes the calendar ({date.Value})");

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

// A file that can't be saved where it is goes to Save As: read-only (as Outlook opens an
// attachment), or in Outlook's temporary attachment folder. An ordinary file saves in place.
File.SetAttributes(sample, File.GetAttributes(sample) | FileAttributes.ReadOnly);
var blockedReadOnly = MainViewModel.SaveInPlaceBlocked(sample);
File.SetAttributes(sample, File.GetAttributes(sample) & ~FileAttributes.ReadOnly);
Check(blockedReadOnly && MainViewModel.SaveInPlaceBlocked(Path.Combine(work, "INetCache", "Content.Outlook", "AB12CD34", "Invoice.pdf")) && !MainViewModel.SaveInPlaceBlocked(sample),
    "Save goes to Save As for a read-only file or an Outlook attachment, and saves an ordinary file in place");

// End to end, with a stand-in for the dialogs: Save on a read-only copy (as Outlook opens an
// attachment) asks where to save, starting in Documents, saves there and shows no error; the
// read-only original is left as it was.
var attachment = Path.Combine(work, "Attachment.pdf");
var savedElsewhere = Path.Combine(work, "Saved elsewhere.pdf");
File.Copy(sample, attachment, overwrite: true);
File.SetAttributes(attachment, FileAttributes.ReadOnly);
var attachmentBytes = File.ReadAllBytes(attachment);
var (stubShell, stub) = PDFinium.UiCheck.ShellStub.Create(savedElsewhere);
var stubModel = new MainViewModel(stubShell, new AppSettings());
WaitTask(stubModel.OpenPathAsync(attachment));
var attachmentDoc = stubModel.Current!;
attachmentDoc.Session.Fields.First(f => f.Name == "full_name").Value = "Grace Hopper";
var savedAttachment = Wait(stubModel.SaveAsync(attachmentDoc, saveAs: false));
Check(savedAttachment && stub.SaveAsks is [true] && stub.Messages.Count == 0 && attachmentDoc.Session.Path == savedElsewhere && !attachmentDoc.IsDirty
      && File.Exists(savedElsewhere) && File.ReadAllBytes(attachment).AsSpan().SequenceEqual(attachmentBytes),
    $"Save on a read-only file opens Save As in Documents and saves there, with no error (asked {stub.SaveAsks.Count}, messages {string.Join(" | ", stub.Messages)}, now {Path.GetFileName(attachmentDoc.Session.Path)})");
using (var source = PdfSource.Open(File.ReadAllBytes(savedElsewhere)))
{
    Check(FormReader.Read(source).Fields.Any(f => f.Name == "full_name" && f.Value == "Grace Hopper"), "the copy saved elsewhere has the change");
}

// Save again: it now saves in place, where it was saved, without asking.
attachmentDoc.Session.Fields.First(f => f.Name == "full_name").Value = "Grace B. Hopper";
Check(Wait(stubModel.SaveAsync(attachmentDoc, saveAs: false)) && stub.SaveAsks.Count == 1 && stub.Messages.Count == 0, $"saving again saves the new copy in place (asked {stub.SaveAsks.Count})");

// Cancelling Save As saves nothing and shows no error; the changes stay, unsaved.
var (cancelShell, cancelStub) = PDFinium.UiCheck.ShellStub.Create(null);
var cancelModel = new MainViewModel(cancelShell, new AppSettings());
WaitTask(cancelModel.OpenPathAsync(attachment));
cancelModel.Current!.Session.Fields.First(f => f.Name == "full_name").Value = "Ada";
Check(!Wait(cancelModel.SaveAsync(cancelModel.Current!, saveAs: false)) && cancelStub.SaveAsks is [true] && cancelStub.Messages.Count == 0 && cancelModel.Current!.IsDirty
      && File.ReadAllBytes(attachment).AsSpan().SequenceEqual(attachmentBytes),
    "cancelling that Save As saves nothing, shows no error and keeps the changes");
File.SetAttributes(attachment, FileAttributes.Normal);

// Off the Forms tab a form fills as it is, without Preview & Fill: Select and Hand type into
// fields and tick boxes; every other tool works on the page, even over a field.
ribbon.SelectedIndex = 1; // Home.
Pump();
Check(doc.FieldsFill && !doc.IsFillMode && doc.Selected.Count == 0, "on the Home tab fields fill, and none stays picked");
Click(PagePoint(200, 150));
var fillMods = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
window.KeyPress(Key.A, fillMods, PhysicalKey.A, null);
window.KeyTextInput("Grace Hopper");
window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
Pump();
Check(name.Value == "Grace Hopper" && doc.Selected.Count == 0, $"clicking a field on the Home tab types into it, it doesn't pick it ({name.Value})");
doc.SetToolCommand.Execute(EditorTool.Hand);
Click(PagePoint(79, 243));
Check(!agree.IsOn, "with Hand, clicking a check box unticks it");
var scrollBefore = canvas.FindAncestorOfType<ScrollViewer>()!.Offset;
DragTo(PagePoint(400, 400), PagePoint(400, 300));
Check(canvas.FindAncestorOfType<ScrollViewer>()!.Offset.Y > scrollBefore.Y + 50, "with Hand, dragging off a field still scrolls the page");
canvas.FindAncestorOfType<ScrollViewer>()!.Offset = scrollBefore;
doc.SetToolCommand.Execute(EditorTool.Select);
Pump();
Shot("04a-filling-on-home");
model.HighlightFields = false;
Pump();
Check(!doc.HighlightFields && !model.Settings.HighlightFields, "View > Highlight Fields off reaches the document and is remembered");
Shot("04b-no-highlight");
model.HighlightFields = true;

ribbon.SelectedIndex = 3; // Comment.
Pump();
var notesBefore = doc.Session.Comments.Count;
doc.SetToolCommand.Execute(EditorTool.Note);
Click(PagePoint(200, 150));
Check(doc.Session.Comments.Count == notesBefore + 1 && name.Value == "Grace Hopper", "a note dropped on a field is a note, not a fill");
doc.SetToolCommand.Execute(EditorTool.Select);
doc.UndoCommand.Execute(null);
doc.UndoCommand.Execute(null);
doc.UndoCommand.Execute(null);
Pump();
Check(doc.Session.Comments.Count == notesBefore && name.Value == "Ada Lovelace" && agree.IsOn, $"undo takes back the note and both fills ({name.Value})");

ribbon.SelectedIndex = 2; // Forms: fields are built and picked here.
Pump();
Check(!doc.FieldsFill, "on the Forms tab fields are for building again");
Click(PagePoint(200, 150));
Check(doc.Selected.Count == 1 && doc.Selected[0] == name, "on the Forms tab a click picks the field");
doc.Select(null);

// A form with scripts PDFinium doesn't run (a total here) says so, once, until dismissed.
var scripted = Path.Combine(work, "Scripted form.pdf");
File.WriteAllBytes(scripted, SampleForm(catalogExtra: "/AcroForm << /Fields [8 0 R] >>", annots: "/Annots [8 0 R]", extra:
[
    "<< /FT /Tx /T (total) /AA << /C << /S /JavaScript /JS (event.value = 1;) >> >> /Type /Annot /Subtype /Widget /Rect [150 420 300 440] /P 4 0 R >>",
]));
WaitTask(model.OpenPathAsync(scripted));
Pump(800);
var scriptDoc = model.Current!;
Check(scriptDoc.HasScriptNotice && scriptDoc.ScriptNotice.Contains("Acrobat", StringComparison.Ordinal), $"a form with a calculation says PDFinium doesn't run it ({scriptDoc.ScriptNotice})");
Shot("04c-script-notice");
window.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "DismissScriptNoticeButton").Command!.Execute(null);
Pump();
Check(!scriptDoc.HasScriptNotice, "Got It puts the notice away");
Check(!model.Documents.First(d => d != scriptDoc && d.Session.Path == sample).HasScriptNotice, "a form without scripts shows no notice");
WaitTask(model.CloseAsync(scriptDoc));
model.Current = doc;
Pump(600);

// The File tab, with the version and update status.
model.Update.Start();
ribbon.SelectedIndex = 0;
Shot("06-file-tab");
Check(model.Update.Text.Length > 0, $"update status is shown ({model.Update.Text})");

// Default PDF app: asking the system never fails, whatever it is (CI covers every OS). The
// button is then driven with stand-in answers, so this computer's default is never changed.
string defaultAnswer;
try
{
    defaultAnswer = $"offers {PDFinium.App.Services.DefaultPdfApp.CanOffer()}, default {PDFinium.App.Services.DefaultPdfApp.IsDefault()}";
}
catch (Exception e)
{
    defaultAnswer = "failed: " + e.Message;
}

Check(!defaultAnswer.StartsWith("failed", StringComparison.Ordinal), $"asking whether PDFinium opens PDFs works here ({defaultAnswer})");
var defaultNow = false;
var madeDefault = 0;
var realDefaultApp = model.DefaultApp;
model.DefaultApp = new DefaultAppViewModel(canOffer: true, isDefault: () => defaultNow, makeDefault: () => { madeDefault++; return false; });
Pump(300);
var makeDefaultButton = window.GetVisualDescendants().OfType<Button>().First(b => b.Name == "MakeDefaultButton");
Check(makeDefaultButton.IsEffectivelyVisible, "the File tab offers Make Default PDF App while PDFs open elsewhere");
Shot("06a-make-default");
makeDefaultButton.Command?.Execute(null);
Pump(200);
Check(madeDefault == 1 && model.DefaultApp.Hint.Length > 0, $"it asks the system and says what to do next ({model.DefaultApp.Hint})");
defaultNow = true;
model.DefaultApp.Refresh();
Pump(200);
Check(!makeDefaultButton.IsEffectivelyVisible && model.DefaultApp.IsDefault && model.DefaultApp.Hint == "",
    "once PDFinium is the default, the button goes and the tab says it opens your PDFs");
model.DefaultApp = new DefaultAppViewModel(canOffer: false);
Pump(300);
Check(!window.GetVisualDescendants().OfType<Button>().First(b => b.Name == "MakeDefaultButton").IsEffectivelyVisible, "a copy that can't offer it (not installed) shows no button");
model.DefaultApp = realDefaultApp;
Pump(300);

// A downloaded update: a button at the end of the tab row, on every tab, naming the version.
var restartButton = window.GetVisualDescendants().OfType<Button>().First(b => b.Name == "RestartToUpdateButton");
Check(!restartButton.IsEffectivelyVisible, "no update button until an update is ready");
model.Update.ShowReadyForCheck("9.9.9");
ribbon.SelectedIndex = 2;
Pump(400);
var restartAt = restartButton.TranslatePoint(new Point(0, 0), window)!.Value;
Check(restartButton.IsEffectivelyVisible && restartAt.Y < ribbon.TranslatePoint(new Point(0, ribbon.Bounds.Height), window)!.Value.Y
    && restartAt.X + restartButton.Bounds.Width > window.Bounds.Width - 40
    && restartButton.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == "Restart to Update to 9.9.9"),
    $"a ready update shows at the right end of the tab row ({restartAt.X:0},{restartAt.Y:0})");
Shot("06b-update-ready");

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

// ---- Editing extras ----------------------------------------------------------------------
var cmd = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
var scroller = canvas.FindAncestorOfType<ScrollViewer>()!;
scroller.Offset = new Vector(0, 0);
Pump();

void DragWith(Point from, Point to, RawInputModifiers mods)
{
    window.MouseMove(from, mods);
    window.MouseDown(from, MouseButton.Left, mods | RawInputModifiers.LeftMouseButton);
    for (var i = 1; i <= 6; i++)
    {
        window.MouseMove(new Point(from.X + (to.X - from.X) * i / 6, from.Y + (to.Y - from.Y) * i / 6), mods | RawInputModifiers.LeftMouseButton);
        Pump(20);
    }

    window.MouseUp(to, MouseButton.Left, mods);
    Pump(150);
}

// Multi-line text: a taller box that wraps.
doc.SetToolCommand.Execute(EditorTool.MultilineText);
Click(PagePoint(160, 420));
var notes = doc.Session.Fields[^1];
Check(notes.Multiline && Math.Abs(notes.Rect.Right - notes.Rect.Left - 220) < 1, "Multi-line places a wide wrapping text box");

// Shift keeps the tool for placing several in a row.
doc.SetToolCommand.Execute(EditorTool.CheckBox);
var before2 = doc.Session.Fields.Count;
Click(PagePoint(420, 236), RawInputModifiers.Shift);
Check(doc.Tool == EditorTool.CheckBox, "Shift+click keeps the tool");
Click(PagePoint(450, 236));
Check(doc.Session.Fields.Count == before2 + 2 && doc.Tool == EditorTool.Select, "a plain click places the last one and goes back to Select");

// Ctrl/Cmd+click adds to the selection and takes away again.
doc.Select(name);
Click(PagePoint(200, 190), cmd);
Check(doc.Selected.Count == 2 && doc.Selected.Contains(email), "Ctrl+click adds a field to the selection");
Click(PagePoint(200, 190), cmd);
Check(doc.Selected.Count == 1 && !doc.Selected.Contains(email), "Ctrl+click again takes it out");

// Ctrl/Cmd+drag copies; one undo takes the copy away.
var countBeforeCopy = doc.Session.Fields.Count;
var nameRect = name.Rect;
DragWith(PagePoint(200, 150), PagePoint(200, 480), cmd);
var copy = doc.Primary!;
Check(doc.Session.Fields.Count == countBeforeCopy + 1 && name.Rect == nameRect && copy != name && copy.Rect.Top < nameRect.Top - 200,
    $"Ctrl+drag copies the field and leaves the original ({copy.Name})");
doc.UndoCommand.Execute(null);
Pump();
Check(doc.Session.Fields.Count == countBeforeCopy, "one undo removes the copy");

// Several selected: shared settings, "Mixed" where they differ, one undo step.
doc.SelectMany([name, email], add: false);
email.Font = FieldFont.Times;
Pump();
Check(doc.Shared.Font == null && doc.Shared.Required == false, "two fields with different fonts show Mixed");
doc.Shared.Required = true;
Check(name.Required && email.Required, "Required set on both at once");
Shot("07-multi-select");
doc.UndoCommand.Execute(null);
Check(!name.Required && !email.Required, "one undo clears it on both");

// Duplicate across pages keeps the name, so the copies share the value.
doc.Select(email);
doc.DuplicateAcrossPagesCommand.Execute(null);
Check(doc.Session.Fields.Any(f => f.PageIndex == 1 && f.Name == "email" && f.Rect == email.Rect), "Across pages puts a copy on page 2");
doc.UndoCommand.Execute(null);

// Clear form, then undo it.
doc.ClearFormCommand.Execute(null);
Check(name.Value == "" && !agree.IsOn, "Clear form empties the fields");
doc.UndoCommand.Execute(null);
Check(name.Value == "Ada Lovelace" && agree.IsOn, "undo brings the values back");

// Cut and paste.
var countBeforeCut = doc.Session.Fields.Count;
doc.Select(date);
doc.CutCommand.Execute(null);
Check(doc.Session.Fields.Count == countBeforeCut - 1, "Cut removes the field");
doc.PasteCommand.Execute(null);
Check(doc.Session.Fields.Count == countBeforeCut, "Paste puts it back");

// Right-click on a field: the field menu.
doc.Select(null);
var at = PagePoint(200, 150);
window.MouseMove(at);
window.MouseDown(at, MouseButton.Right, RawInputModifiers.RightMouseButton);
window.MouseUp(at, MouseButton.Right);
Pump();
var headers = canvas.LastMenu?.ItemsSource?.OfType<MenuItem>().Select(m => m.Header as string).ToList() ?? [];
Check(canvas.LastMenu?.IsOpen == true && headers.Contains("Duplicate") && headers.Contains("Properties…") && doc.Primary == name,
    $"right-click on a field opens its menu ({string.Join(", ", headers)})");
canvas.LastMenu?.Close();
Pump();

// Hand: dragging scrolls the page.
doc.SetToolCommand.Execute(EditorTool.Hand);
var offset = scroller.Offset.Y;
DragWith(PagePoint(300, 380), PagePoint(300, 230), RawInputModifiers.None);
Check(scroller.Offset.Y > offset + 100, $"Hand drag scrolls ({offset:0} to {scroller.Offset.Y:0})");
doc.SetToolCommand.Execute(EditorTool.Select);
var panned = scroller.Offset.Y;

// Every button has a name a screen reader can say.
var unnamed = window.GetLogicalDescendants().OfType<Button>()
    .Where(b => string.IsNullOrEmpty(Avalonia.Automation.AutomationProperties.GetName(b)))
    .Select(b => b.Name ?? b.GetType().Name).ToList();
Check(unnamed.Count == 0, $"every button has an accessible name ({unnamed.Count} without: {string.Join(", ", unnamed.Take(5))})");

// New: a blank page to build on, savable as a form.
model.NewCommand.Execute(null);
Pump(800);
var blank = model.Current!;
Check(blank != doc && blank.PageCount == 1 && blank.Title.StartsWith("Untitled.pdf", StringComparison.Ordinal), $"New opens a blank page ({blank.Title})");
blank.AddField(FieldKind.Text, 0, new PdfRect(72, 700, 272, 722));
using (var built = PdfSource.Open(blank.Session.Build()))
{
    Check(FormReader.Read(built).Fields.Count == 1, "a field on the blank page saves");
}

Check(scroller.Offset.Y < 1, $"a new tab starts at the top ({scroller.Offset.Y:0})");
Shot("08-new-blank");
model.Current = doc;
Pump();
Check(model.Status == "", $"switching tabs clears the last tab's message ({model.Status})");
Check(Math.Abs(scroller.Offset.Y - panned) < 1, $"going back to a tab restores its scroll position ({scroller.Offset.Y:0} vs {panned:0})");

// A narrow window: the ribbon shows icons only, and every group still fits.
var body = window.GetVisualDescendants().OfType<RibbonBody>().Single();
ribbon.SelectedIndex = 2;
window.Width = 1400;
Pump(600);
var formsGroups = ((Panel)body.Children.First(c => c.IsVisible)).Children.Where(c => c.IsVisible && c.Classes.Contains("group")).ToList();
Check(formsGroups.Take(2).All(g => !g.Classes.Contains("compact-small")) && formsGroups.Any(g => g.Classes.Contains("compact-small")) == (body.Level > 0),
    $"at 1400 px the ribbon shrinks from the right and the first groups keep their labels (step {body.Level}: {string.Join(" ", formsGroups.Select(g => g.Classes.Contains("compact") ? "C" : g.Classes.Contains("compact-small") ? "s" : "-"))})");
window.Width = 900;
Pump(600);
var formsRow = body.Children.First(c => c.IsVisible);
Check(body.Level > 0 && formsRow.Bounds.Width <= body.Bounds.Width + 1,
    $"narrow window: icon-only ribbon fits ({formsRow.Bounds.Width:0} in {body.Bounds.Width:0})");
Shot("09-narrow");

// Tooltips still show their text in the icon-only ribbon (the label-hiding style must not reach them).
var tipButton = formsRow.GetLogicalDescendants().OfType<Button>().First(b => ToolTip.GetTip(b) is string);
ToolTip.SetIsOpen(tipButton, true);
Pump(300);
var tipTexts = TopLevel.GetTopLevel(window)!.GetVisualDescendants().Concat(window.GetVisualDescendants())
    .OfType<ToolTip>().SelectMany(t => t.GetVisualDescendants().OfType<TextBlock>()).ToList();
Check(tipTexts.Count > 0 && tipTexts.All(t => t.IsEffectivelyVisible && !string.IsNullOrEmpty(t.Text)),
    $"a ribbon tooltip shows its text in the narrow ribbon ({tipTexts.Count} text blocks, visible: {string.Join(",", tipTexts.Select(t => t.IsEffectivelyVisible))})");
ToolTip.SetIsOpen(tipButton, false);
Pump();
window.Width = 1600;
Pump(600);
Check(body.Level == 0, "wide again: labels come back");

// Find fields on a form drawn with lines, boxes, circles and a table.
var drawn = Path.Combine(work, "Drawn form.pdf");
File.WriteAllBytes(drawn, SampleForm(PDFinium.Tests.DrawnForm.Content()));
WaitTask(model.OpenPathAsync(drawn));
var formDoc = model.Current!;
ribbon.SelectedIndex = 2;
WaitTask(formDoc.FindFieldsCommand.ExecuteAsync(null));
Pump(400);
var foundFields = formDoc.Session.Fields.ToList();
Check(foundFields.Count == 17 && formDoc.HasProposals, $"Find fields proposes 17 fields ({foundFields.Count}: {string.Join(", ", foundFields.Select(f => f.Name).Distinct())})");
Check(foundFields.Any(f => f.Name == "date_of_birth" && f.Kind == FieldKind.Date)
      && foundFields.Count(f => f.Name == "member_before" && f.Kind == FieldKind.Radio) == 2
      && foundFields.Any(f => f.Name == "comments" && f.Multiline)
      && foundFields.Any(f => f.Name == "signature" && f.Kind == FieldKind.Signature),
    "found fields get names and kinds from their labels");
Check(formDoc.ProposalText.Contains("radio group", StringComparison.Ordinal) && formDoc.ProposalText.Contains("check box", StringComparison.Ordinal),
    $"the banner says how many of each type ({formDoc.ProposalText})");
Shot("10-find-fields");
window.Width = 1200;
Pump(600);
var removeAll = window.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "RemoveProposalsButton");
var removeRight = removeAll.TranslatePoint(new Point(removeAll.Bounds.Width, 0), window)!.Value.X;
var pagesRight = canvas.FindAncestorOfType<ScrollViewer>()!.TranslatePoint(new Point(canvas.FindAncestorOfType<ScrollViewer>()!.Bounds.Width, 0), window)!.Value.X;
Check(removeRight <= pagesRight + 0.5, $"a narrow window wraps the banner's words and keeps Remove All in view ({removeRight:0} of {pagesRight:0})");
window.Width = 1600;
Pump(600);
formDoc.RemoveProposalsCommand.Execute(null);
Check(formDoc.Session.Fields.Count == 0 && !formDoc.HasProposals, "Remove all takes them away");
formDoc.UndoCommand.Execute(null);
Check(formDoc.Session.Fields.Count == 17, "undo brings them back");
WaitTask(formDoc.FindFieldsCommand.ExecuteAsync(null));
Check(formDoc.Session.Fields.Count == 17, "finding again doesn't add fields where some already are");
formDoc.KeepProposalsCommand.Execute(null);
Check(!formDoc.HasProposals, "Keep all ends the review");

// Comments: place a note, type it, reply, resolve, move, delete and undo, save and read back.
model.Current = doc;
Pump(600);
canvas.FindAncestorOfType<ScrollViewer>()!.Offset = default;
ribbon.SelectedIndex = 3;
Pump();
var commentsPanel = window.GetVisualDescendants().OfType<PDFinium.App.Views.CommentsPanel>().Single();
Check(doc.ShowingComments && commentsPanel.IsEffectivelyVisible, "the Comment tab shows the Comments panel");
var commentsBefore = doc.Session.Comments.Count;
doc.SetToolCommand.Execute(EditorTool.Note);
Click(PagePoint(470, 60));
var note = doc.Session.Comments.Count == commentsBefore + 1 ? doc.Session.Comments[^1] : null;
Check(note != null && ReferenceEquals(doc.SelectedComment, note) && doc.Tool == EditorTool.Select && note.Author == model.CommentAuthor,
    $"a click with Note adds a comment from {note?.Author}, selected");
Pump(300);
var focused = TopLevel.GetTopLevel(window)!.FocusManager!.GetFocusedElement();
Check(focused is TextBox { Name: "NoteText" }, "the new comment's text box has the cursor");
window.KeyTextInput("Please check the totals");
Pump();
Check(note!.Text == "Please check the totals", "typing writes the comment");
var selectAllMods = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
window.KeyPress(Key.A, selectAllMods, PhysicalKey.A, null);
Pump();
Check(focused is TextBox { SelectedText: "Please check the totals" } && doc.Selected.Count == 0 && ReferenceEquals(doc.SelectedComment, note),
    "Ctrl+A in a comment selects its text, not the fields on the page");
((TextBox)focused!).ClearSelection();

var replyBox = window.GetVisualDescendants().OfType<TextBox>().First(t => t.Name == "ReplyBox" && t.IsEffectivelyVisible);
replyBox.Focus();
window.KeyTextInput("Done, they add up");
window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
Pump();
var reply = doc.Session.Comments.FirstOrDefault(c => ReferenceEquals(c.InReplyTo, note));
Check(reply?.Text == "Done, they add up" && doc.Threads.Single(t => t.Note == note) is { Replies.Count: 1, ReplyDraft: "" }, "Enter in the reply box posts a reply and empties the box");

var resolveButton = window.GetVisualDescendants().OfType<ToggleButton>()
    .First(b => b.DataContext is CommentThread t && t.Note == note && b.Command == t.ToggleResolvedCommand);
resolveButton.Command!.Execute(null);
Pump();
Check(note.Resolved && doc.CommentsHeader == "Comments", $"Resolve marks it done and the header stops counting it ({doc.CommentsHeader})");

var noteStart = note.Rect;
DragTo(PagePoint(475, 65), PagePoint(375, 165));
Check(Math.Abs(note.Rect.Left - (noteStart.Left - 100)) < 2 && Math.Abs(note.Rect.Top - (noteStart.Top - 100)) < 2, "dragging a note moves it");
Shot("12-comments");
doc.UndoCommand.Execute(null);
Check(note.Rect == noteStart, "undo puts the note back");

canvas.Focus();
window.KeyPress(Key.Delete, RawInputModifiers.None, PhysicalKey.Delete, null);
Pump();
Check(doc.Session.Comments.Count == commentsBefore, "Delete removes the note with its reply");
doc.UndoCommand.Execute(null);
Pump();
Check(doc.Session.Comments.Count == commentsBefore + 2 && doc.Threads.Any(t => t.Note == note && t.Replies.Count == 1), "undo brings both back");

// Highlight: drag across the page title with the Highlight tool.
var pageText = Wait(doc.PageTextAsync(0));
var allText = string.Concat(pageText.Chars.Select(c => (char)c.CodePoint));
var titleAt = allText.IndexOf("Membership application", StringComparison.Ordinal);
var titleFirst = pageText.Chars[titleAt].Box;
var titleLast = pageText.Chars[titleAt + "Membership application".Length - 1].Box;
var titleMiddle = 792 - (titleFirst.Bottom + titleFirst.Top) / 2;

// Picking the page's own text with Select (off the Forms tab): drag across words, double-click a
// word; Copy puts the words on the clipboard; a click off the text or Escape lets go.
doc.SetToolCommand.Execute(EditorTool.Select);
string? copiedText = null;
doc.CopyText = t => copiedText = t;
Check(doc.FieldsFill, "the comments are checked off the Forms tab, where Select picks text");
DragTo(PagePoint(titleFirst.Left + 1, titleMiddle), PagePoint(titleLast.Right - 1, titleMiddle));
Check(doc.PickedText is { Page: 0, Text: "Membership application", Lines.Count: 1 } && doc.Session.Comments.All(c => c.Kind != CommentKind.Highlight),
    $"dragging across the page's text with Select picks the words, without marking them ({doc.PickedText?.Text})");
Shot("12b-picked-text");
Check(doc.CopyCommand.CanExecute(null), "Copy is on for picked words");
doc.CopyCommand.Execute(null);
Check(copiedText == "Membership application", $"Copy puts the picked words on the clipboard ({copiedText})");
// In the margin left of the title: clear of the words and of the bar under them.
Click(PagePoint(titleFirst.Left - 30, titleMiddle));
Check(doc.PickedText == null, "a click off the text lets go of the words");
var applicationAt = pageText.Chars[titleAt + "Membership ".Length + 3].Box;
Pump(700);
DoubleClick(PagePoint((applicationAt.Left + applicationAt.Right) / 2, titleMiddle));
Pump(200);
Check(doc.PickedText is { Text: "application" }, $"a double-click picks a word ({doc.PickedText?.Text})");
canvas.Focus();
window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
Pump();
Check(doc.PickedText == null, "Escape lets go of the words");
Pump(700);

doc.SetToolCommand.Execute(EditorTool.Highlight);
DragTo(PagePoint(titleFirst.Left + 1, titleMiddle), PagePoint(titleLast.Right - 1, titleMiddle));
var highlight = doc.Session.Comments.LastOrDefault(c => c.Kind == CommentKind.Highlight);
Check(highlight is { Quote: "Membership application", Quads.Count: 1 } && ReferenceEquals(doc.SelectedComment, highlight) && doc.Tool == EditorTool.Highlight,
    $"dragging with Highlight marks the words and keeps the tool ({highlight?.Quote})");
Shot("13-highlight");
doc.SetToolCommand.Execute(EditorTool.Select);
doc.SelectComment(null);
Click(PagePoint((titleFirst.Left + titleLast.Right) / 2, titleMiddle));
Check(ReferenceEquals(doc.SelectedComment, highlight) && doc.Threads.Any(t => t.Note == highlight && t.KindLabel == "Highlight"), "clicking a highlight selects its card");

// Text on the page: click with the Text tool, type, click away; double-click to change it.
var undoBeforeTyping = doc.Session.Undo.UndoName;
doc.SetToolCommand.Execute(EditorTool.AddText);
Click(PagePoint(340, 120));
Pump();
window.KeyTextInput("Signed in person, see attached");
Pump();
Check(doc.SelectedComment is { IsTextBox: true, Text: "Signed in person, see attached" } && doc.Threads.Any(t => t.Note == doc.SelectedComment) && doc.Tool == EditorTool.Select && doc.Session.Undo.UndoName == undoBeforeTyping,
    "a text box being typed is picked and listed, so its settings show, but isn't an undo step until it is finished");
Check(canvas.TypingGripsForCheck().Count == 9 && canvas.TypingBoxForCheck == null,
    $"a text box being typed has the grips page text has, around one outline ({canvas.TypingGripsForCheck().Count} grips)");
Shot("14-typing-text");
Click(PagePoint(450, 330));
Pump();
var typed = doc.Session.Comments.FirstOrDefault(c => c.IsTextBox);
Check(typed is { Text: "Signed in person, see attached", FontSize: 12, Sizing: PDFinium.Core.Text.TextSizing.AutoWidth } && Math.Abs(typed.Rect.Left - 340) < 1.5
    && TextBoxLayout.Lines(typed).Count == 1,
    $"clicking away puts the text on the page where it was clicked, as wide and tall as its words ({typed?.Text}, {typed?.Sizing})");
DoubleClick(PagePoint(350, 126));
Pump();
window.KeyPress(Key.End, RawInputModifiers.None, PhysicalKey.End, null);
window.KeyTextInput(" today");
Click(PagePoint(450, 330));
Pump();
Check(typed?.Text == "Signed in person, see attached today", "double-clicking the text edits it in place");
if (typed?.Text == "Signed in person, see attached today")
{
    doc.Session.Undo.Undo();
}

Check(typed?.Text == "Signed in person, see attached", "the edit undoes as one step");
var typedThread = doc.Threads.FirstOrDefault(t => t.Note == typed);
typedThread?.SetColorCommand.Execute("1565C0");
if (typed != null)
{
    typed.FontSize = 16;
}

Pump();
if (typed != null)
{
    doc.SelectComment(typed);
    Pump();
    var edge = TextBoxLayout.Bounds(typed);
    var middle = (edge.Top + edge.Bottom) / 2;
    var widthBefore = edge.Width;
    var sideGrip = GripRightOf(edge.Right, 792 - middle);
    DragTo(sideGrip, new Point(sideGrip.X - 100 * doc.Zoom * 96 / 72, sideGrip.Y));
    Check(Math.Abs(TextBoxLayout.Bounds(typed).Width - (widthBefore - 100)) < 1.5 && TextBoxLayout.Lines(typed).Count > 1 && typed.Sizing == PDFinium.Core.Text.TextSizing.AutoHeight,
        $"dragging the right grip sets the text box's width, its words wrap and its height still fits them ({widthBefore:0} to {TextBoxLayout.Bounds(typed).Width:0}pt, {TextBoxLayout.Lines(typed).Count} lines, {typed.Sizing})");

    // The Comments panel: the width and height each fit the words or are set, and the words align in a set height.
    typedThread!.FitWidth = true;
    Check(typed.Sizing == PDFinium.Core.Text.TextSizing.AutoWidth && TextBoxLayout.Lines(typed).Count == 1 && typedThread.FitHeight,
        $"Fit to Words for the width puts the words on one line and leaves the height fitting them ({typed.Sizing})");
    typedThread.FitWidth = false;
    Check(typed.Sizing == PDFinium.Core.Text.TextSizing.AutoHeight && TextBoxLayout.Lines(typed).Count == 1, $"and off, the width is set where it was ({typed.Sizing})");
    typedThread.BoxWidth = widthBefore - 100;
    typedThread.FitHeight = false;
    typedThread.BoxHeight = 60;
    typedThread.SetVAlignCommand.Execute("Bottom");
    Pump();
    var setBox = TextBoxLayout.Bounds(typed);
    Check(typed is { Sizing: PDFinium.Core.Text.TextSizing.Fixed, VAlign: PDFinium.Core.Text.TextVAlign.Bottom } && Math.Abs(setBox.Height - 60) < 0.5
        && Math.Abs(TextBoxLayout.WordsTop(typed) - TextBoxLayout.Height(typed) - setBox.Bottom) < 0.5 && !typedThread.FitWidth && TextBoxLayout.Lines(typed).Count > 1,
        $"a set height of 60 with the words at its bottom, the width still set ({typed.Sizing}, {typed.VAlign}, {setBox.Height:0}pt)");
}

Shot("15-text");

// Shapes: drag to draw; the tool goes back to Select; click a line to select it; drag its end.
doc.SetToolCommand.Execute(EditorTool.Rectangle);
DragTo(PagePoint(60, 225), PagePoint(300, 262));
var drawnBox = doc.Session.Comments.LastOrDefault(c => c.Kind == CommentKind.Rectangle);
Check(drawnBox != null && Math.Abs(drawnBox.Rect.Left - 60) < 2 && Math.Abs(drawnBox.Rect.Top - (792 - 225)) < 2 && doc.Tool == EditorTool.Select
    && ReferenceEquals(doc.SelectedComment, drawnBox), "dragging with Rectangle draws one there and selects it");
doc.SetToolCommand.Execute(EditorTool.Arrow);
DragTo(PagePoint(480, 330), PagePoint(400, 300));
var arrow = doc.Session.Comments.LastOrDefault(c => c.Kind == CommentKind.Arrow);
Check(arrow != null && Math.Abs(arrow.Ends.Left - 480) < 2 && Math.Abs(arrow.Ends.Right - 400) < 2, "dragging with Arrow draws it from tail to tip");
doc.SelectComment(null);
Click(PagePoint(440, 315));
Check(arrow != null && ReferenceEquals(doc.SelectedComment, arrow), "clicking on the arrow selects it");
DragTo(PagePoint(400, 300), PagePoint(380, 280));
Check(arrow != null && Math.Abs(arrow.Ends.Right - 380) < 2 && Math.Abs(arrow.Ends.Left - 480) < 2, "dragging the arrow's tip moves only the tip");
doc.Session.Undo.Undo();
Check(arrow != null && Math.Abs(arrow.Ends.Right - 400) < 2, "moving the tip undoes as one step");
doc.SetToolCommand.Execute(EditorTool.Whiteout);
DragTo(PagePoint(66, 346), PagePoint(112, 370));
Check(doc.Session.Comments.Any(c => c.Kind == CommentKind.Whiteout), "Whiteout draws a white box");
Shot("16-shapes");

// Links: with nothing picked, Link lets you drag out an area; a popup under it asks where it
// goes, and a click with Select opens it.
doc.SelectComment(null);
doc.LinkCommand.Execute(null);
Check(doc.Tool == EditorTool.Link, "Link with nothing picked lets you drag out an area");
string? opened = null;
doc.OpenUrl = url => opened = url;
DragTo(PagePoint(150, 290), PagePoint(290, 312));
Pump(450);
var areaPopup = canvas.LinkPopupForCheck;
Check(areaPopup != null && !areaPopup.UnderlineToggle.IsEffectivelyVisible, "drawing a link opens the link popup under it (no underline for an area)");
if (areaPopup != null)
{
    areaPopup.Address.Text = "not an address";
    Pump();
    Check(!areaPopup.Done.IsEnabled && areaPopup.Hint.Text!.Contains("isn't", StringComparison.Ordinal), $"a link needs a real address ({areaPopup.Hint.Text})");
    areaPopup.Address.Text = "example.org/help";
    Pump();
    Shot("16b-link-popup");
    areaPopup.Done.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
    Pump(300);
}

var drawnLink = doc.Session.Comments.LastOrDefault(c => c.IsLink);
Check(drawnLink is { Link.Uri: "https://example.org/help" } && Math.Abs(drawnLink.Rect.Left - 150) < 2 && doc.Tool == EditorTool.Link,
    $"the link covers the area and opens the address, with https:// added ({drawnLink?.Link?.Uri})");
Check(!doc.Threads.Any(t => t.Note.IsLink), "links aren't listed as comments");
Shot("16c-links");
doc.SetToolCommand.Execute(EditorTool.Select);
doc.SelectComment(null);
window.MouseMove(PagePoint(400, 400));
Pump(100);
window.MouseMove(PagePoint(220, 301));
Pump(200);
Check(ReferenceEquals(canvas.HoverLinkForCheck, drawnLink), "pointing at a link outlines it and shows where it goes");
Shot("16d-link-hover");
window.MouseMove(PagePoint(400, 400));
Pump(100);
Check(canvas.HoverLinkForCheck == null, "moving off the link hides that again");
Click(PagePoint(220, 301));
Check(opened == "https://example.org/help", $"clicking a link with Select opens its address ({opened})");
Check(PDFinium.Core.Annotations.LinkTarget.IsSafeUri("tel:(212)%20744-4900") && PDFinium.App.Views.LinkDialog.WebAddress("tel:+12125551234") == "tel:+12125551234",
    "phone links open (in the computer's calling app)");
doc.Session.Undo.Undo();
Check(!doc.Session.Comments.Any(c => c.IsLink), "adding a link undoes");

// Linking words, as in Word: pick them with Select, Ctrl+K, type where it goes. The words are
// underlined in link blue by default; the underline isn't a comment of its own.
var termsText = Wait(doc.PageTextAsync(0));
var termsAll = string.Concat(termsText.Chars.Select(c => (char)c.CodePoint));
var termsAt = termsAll.IndexOf("agree to the terms", StringComparison.Ordinal);
var termsFirst = termsText.Chars[termsAt].Box;
var termsLast = termsText.Chars[termsAt + "agree to the terms".Length - 1].Box;
var termsMiddle = 792 - (termsFirst.Bottom + termsFirst.Top) / 2;
var cardsBefore = doc.Threads.Count;
doc.SetToolCommand.Execute(EditorTool.Select);
Pump(700);
DragTo(PagePoint(termsFirst.Left + 1, termsMiddle), PagePoint(termsLast.Right - 1, termsMiddle));
Check(doc.PickedText is { Text: "agree to the terms" }, $"the words to link are picked ({doc.PickedText?.Text})");
canvas.Focus();
var linkMods = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
window.KeyPress(Key.K, linkMods, PhysicalKey.K, null);
Pump(400);
var wordsPopup = canvas.LinkPopupForCheck;
Check(wordsPopup is { UnderlineToggle: { IsEffectivelyVisible: true, IsChecked: true }, Remove.IsVisible: false },
    "Ctrl+K on picked words opens the link popup, Underline on by default");
if (wordsPopup != null)
{
    wordsPopup.Address.Text = "212 555 0100";
    Pump();
    Check(wordsPopup.Target()?.Uri == "tel:2125550100" && wordsPopup.Hint.Text!.StartsWith("Calls", StringComparison.Ordinal), $"a phone number makes a phone link ({wordsPopup.Hint.Text})");
    wordsPopup.Address.Text = "ada@example.com";
    Pump();
    Check(wordsPopup.Target()?.Uri == "mailto:ada@example.com", "an email address makes an email link");
    wordsPopup.Address.Text = "example.com/terms";
    Pump();
    Shot("16e-link-words-popup");
    window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
    Pump(300);
}

var wordsLink = doc.Session.Comments.LastOrDefault(c => c.IsLink);
Check(canvas.LinkPopupForCheck == null && wordsLink is { Link.Uri: "https://example.com/terms", Quads.Count: 1 } && wordsLink.LinkMark is { Color: Comment.LinkBlue } mark && mark.MarkOf == wordsLink,
    $"Enter adds the link over just those words, underlined in link blue ({wordsLink?.Link?.Uri}, {wordsLink?.Quads.Count} line)");
Check(doc.Threads.Count == cardsBefore && doc.PickedText == null, "the underline isn't listed as a comment");
Shot("16f-linked-words");
opened = null;
Click(PagePoint((termsFirst.Left + termsLast.Right) / 2, termsMiddle));
Check(opened == "https://example.com/terms", $"a click on the linked words opens the address ({opened})");

// Right-click on a link: Edit, Open, Copy Address, Remove.
var linkSpot = PagePoint((termsFirst.Left + termsLast.Right) / 2, termsMiddle);
window.MouseMove(linkSpot);
window.MouseDown(linkSpot, MouseButton.Right, RawInputModifiers.RightMouseButton);
window.MouseUp(linkSpot, MouseButton.Right);
Pump(300);
var linkMenu = canvas.LastMenu?.ItemsSource?.OfType<MenuItem>().Select(m => m.Header as string).ToList() ?? [];
Check(canvas.LastMenu?.IsOpen == true && linkMenu.SequenceEqual(["Edit Link…", "Open Link", "Copy Address", "Remove Link"]), $"right-click on a link offers Edit, Open, Copy Address and Remove ({string.Join(", ", linkMenu)})");
canvas.LastMenu?.Close();
Pump();
string? copiedAddress = null;
doc.CopyText = t => copiedAddress = t;
doc.CopyLinkAddress(wordsLink!);
Check(copiedAddress == "https://example.com/terms", "Copy Address copies it");

// Picking linked words shows Edit Link and Remove Link on the bar; Remove Link takes it away.
DragTo(PagePoint(termsFirst.Left + 1, termsMiddle), PagePoint(termsLast.Right - 1, termsMiddle));
Pump(400);
var linkedBar = canvas.ActionBarForCheck;
Check(linkedBar.Select(b => b.Tag as string).SequenceEqual(["Copy", "Highlight", "Underline", "Strike", "Edit Link", "Remove Link"]),
    $"picked linked words offer Edit Link and Remove Link ({string.Join(", ", linkedBar.Select(b => b.Tag))})");
Shot("16g-linked-words-bar");
if (linkedBar.FirstOrDefault(b => (string?)b.Tag == "Remove Link") is { } removeButton)
{
    Click(removeButton.TranslatePoint(new Point(removeButton.Bounds.Width / 2, removeButton.Bounds.Height / 2), window)!.Value);
    Pump(300);
}

Check(!doc.Session.Comments.Any(c => c.IsLink || c.MarkOf != null), "Remove Link on the bar takes the link and its underline away");
doc.Session.Undo.Undo();
Check(doc.Session.Comments.Contains(wordsLink!) && doc.UnderlineOf(wordsLink!) != null, "undo brings the link back");
doc.PickedText = null;

// Edit Link: the popup shows it as it is; Underline off takes the underline away.
_ = doc.EditLinkAsync(wordsLink!);
Pump(400);
var editPopup = canvas.LinkPopupForCheck;
Check(editPopup is { Remove.IsVisible: true, UnderlineToggle.IsChecked: true } && editPopup.Address.Text == "https://example.com/terms", "Edit Link shows where it goes now, with Remove Link");
if (editPopup != null)
{
    editPopup.UnderlineToggle.IsChecked = false;
    editPopup.Done.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
    Pump(300);
}

Check(doc.UnderlineOf(wordsLink!) == null && !doc.Session.Comments.Any(c => c.MarkOf != null) && doc.Session.Comments.Contains(wordsLink!), "Underline off takes the underline away and keeps the link");
doc.Session.Undo.Undo();
Check(doc.UnderlineOf(wordsLink!) != null, "undo puts the underline back");

// Remove Link: the link and its underline go; the words stay.
_ = doc.EditLinkAsync(wordsLink!);
Pump(400);
canvas.LinkPopupForCheck?.Remove.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
Pump(300);
Check(!doc.Session.Comments.Any(c => c.IsLink || c.MarkOf != null), "Remove Link takes the link and its underline away");
doc.Session.Undo.Undo();
Check(doc.Session.Comments.Contains(wordsLink!) && doc.UnderlineOf(wordsLink!) != null, "undo brings both back");
doc.RemoveLink(wordsLink!);

// A picture, shape or text box can be linked as a whole; its link moves, stretches and goes
// with it.
var box = new Comment { Kind = CommentKind.Rectangle, PageIndex = 0, Rect = new PdfRect(300, 100, 400, 160), Color = 0x1565C0, LineWidth = 2 };
doc.Session.Comments.Add(box);
doc.SelectComment(box);
doc.LinkCommand.Execute(null);
Pump(400);
var boxPopup = canvas.LinkPopupForCheck;
Check(boxPopup is { UnderlineToggle.IsEffectivelyVisible: false }, "Link on a picked shape opens the popup (no underline choice)");
if (boxPopup != null)
{
    boxPopup.ToPage.IsChecked = true;
    Pump();
    boxPopup.Done.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
    Pump(300);
}

var boxLink = doc.Session.Comments.LastOrDefault(c => c.IsLink);
Check(boxLink is { Quads.Count: 0, Link.Page: >= 0 } && boxLink.Rect == box.Rect && boxLink.LinkMark == null, "the whole shape goes to the page");
using (doc.Session.Undo.Group("Move shape"))
{
    box.Rect = new PdfRect(320, 200, 520, 260);
}

Check(boxLink?.Rect == box.Rect, $"moving and stretching the shape takes its link along ({boxLink?.Rect})");
doc.Session.Undo.Undo();
Check(boxLink?.Rect == new PdfRect(300, 100, 400, 160) && box.Rect == boxLink.Rect, "undo puts both back");
doc.DeleteComment(box);
Check(!doc.Session.Comments.Any(c => c.IsLink), "deleting the shape deletes its link");
doc.Session.Undo.Undo();
Check(doc.Session.Comments.Contains(box) && doc.Session.Comments.Contains(boxLink!), "undo brings both back");
doc.DeleteComment(box);

// Comment layering: an ellipse drawn over the box is in front; Cmd/Ctrl+Shift+[ sends it behind,
// and then a click where their outlines cross picks the box. Shapes are picked by their outline.
doc.SetToolCommand.Execute(EditorTool.Ellipse);
DragTo(PagePoint(200, 215), PagePoint(330, 275));
var overBox = doc.Session.Comments.LastOrDefault(c => c.Kind == CommentKind.Ellipse);
doc.SelectComment(null);
Click(PagePoint(211.4, 262)); // Where the ellipse crosses the box's bottom edge.
Check(overBox != null && ReferenceEquals(doc.SelectedComment, overBox), "a click where two shapes overlap picks the one in front");
var overThread = doc.Threads.FirstOrDefault(t => t.Note == overBox);
Check(overThread is { ShowsOrder: true } && overThread.SendToBackCommand.CanExecute(null) && !overThread.BringToFrontCommand.CanExecute(null),
    "its card offers Order: it can go back, not further forward");
canvas.Focus();
window.KeyPress(Key.OemOpenBrackets, cmd | RawInputModifiers.Shift, PhysicalKey.BracketLeft, null);
Pump(300);
Check(overBox != null && drawnBox != null && doc.Session.Comments.IndexOf(overBox) < doc.Session.Comments.IndexOf(drawnBox),
    "Ctrl+Shift+[ (Cmd on a Mac) sends it behind the box");
Shot("16a-comment-order");
doc.SelectComment(null);
Click(PagePoint(211.4, 262)); // Where the ellipse crosses the box's bottom edge.
Check(ReferenceEquals(doc.SelectedComment, drawnBox), "then a click there picks the box");
doc.Session.Undo.Undo();
doc.Session.Undo.Undo();
Pump();
Check(!doc.Session.Comments.Contains(overBox!), "undo takes the order change and the ellipse away");

// Pictures: a PNG with a see-through corner goes in the middle of the page, selected; a corner
// drag resizes it keeping its proportions.
var picturePath = Path.Combine(work, "logo.png");
var logo = new Avalonia.Media.Imaging.WriteableBitmap(new PixelSize(200, 100), new Vector(96, 96), Avalonia.Platform.PixelFormat.Rgba8888, Avalonia.Platform.AlphaFormat.Unpremul);
using (var pixels = logo.Lock())
{
    var row = new byte[200 * 4];
    for (var y = 0; y < 100; y++)
    {
        for (var x = 0; x < 200; x++)
        {
            (row[x * 4], row[x * 4 + 1], row[x * 4 + 2], row[x * 4 + 3]) = ((byte)(x + 40), 90, (byte)(200 - y), (byte)(x < 20 && y < 20 ? 0 : 255));
        }

        System.Runtime.InteropServices.Marshal.Copy(row, 0, pixels.Address + y * pixels.RowBytes, row.Length);
    }
}

logo.Save(picturePath, Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
var jpegPath = Path.Combine(work, "photo.jpg");
logo.Save(jpegPath, Avalonia.Media.Imaging.JpegBitmapEncoderOptions.Default);
var photo = ImageLoader.Load(jpegPath);
Check(photo is { Width: 200, Height: 100, Jpeg: not null, Rgba: null }, "a JPEG is kept as it is, not decoded");
var loaded = ImageLoader.Load(picturePath);
Check(loaded is { Width: 200, Height: 100, Rgba: not null, HasAlpha: true }, "a PNG loads as pixels with its transparency");
// Red and blue differ here: Skia decodes to RGBA on a Mac and BGRA on Windows, and a swap must show.
var probe = loaded.Rgba == null ? (0, 0, 0) : (loaded.Rgba[(80 * 200 + 150) * 4], loaded.Rgba[(80 * 200 + 150) * 4 + 1], loaded.Rgba[(80 * 200 + 150) * 4 + 2]);
Check(probe == (190, 90, 120), $"a PNG's pixels keep red and blue apart on every platform ({probe})");
WaitTask(model.InsertImageAsync(picturePath));
Pump();
var picture = doc.Session.Comments.LastOrDefault(c => c.IsImage);
Check(picture != null && ReferenceEquals(doc.SelectedComment, picture) && Math.Abs(picture.Rect.Right - picture.Rect.Left - 150) < 1
    && Math.Abs((picture.Rect.Left + picture.Rect.Right) / 2 - 306) < 1, "Picture puts it in the middle of the page at its own size, selected");
if (picture != null)
{
    var corner = (X: picture.Rect.Left, Y: 792 - picture.Rect.Top);
    DragTo(PagePoint(corner.X, corner.Y), PagePoint(corner.X - 50, corner.Y - 18));
    var (pw, ph) = (picture.Rect.Right - picture.Rect.Left, picture.Rect.Top - picture.Rect.Bottom);
    Check(pw > 190 && Math.Abs(pw / ph - 2) < 0.02, $"dragging a corner resizes it and keeps its shape ({pw:0} x {ph:0} pt)");
}

Shot("17-picture");

// Edit text: click the page's own title, type new words, Enter. The page is drawn again with them.
doc.SelectComment(null);
doc.SetToolCommand.Execute(EditorTool.EditContent);
var titleLine = Wait(doc.Session.TextLinesAsync(0)).First(l => l.Text.StartsWith("Membership", StringComparison.Ordinal));
Pump();
Click(PagePoint(titleLine.Bounds.Left + 30, 792 - (titleLine.Bounds.Top + titleLine.Bounds.Bottom) / 2));
Pump();
window.KeyTextInput("Membership renewal");
window.KeyPress(Key.Enter, FinishMods, PhysicalKey.Enter, null);
Pump(800);
Check(doc.Session.TextOf(titleLine) == "Membership renewal",
    $"clicking the title with Edit text and typing replaces its words ({doc.Session.TextOf(titleLine)})");
var redrawn = Wait(doc.Session.Pdfium.ReadPageContentAsync(0));
Check(string.Concat(redrawn.Chars.Select(c => (char)c.CodePoint)).Contains("Membership renewal", StringComparison.Ordinal),
    "the page shows the new words before saving");
// Drag a line to move it; pick one and press Delete to take it off the page.
var lines = Wait(doc.Session.TextLinesAsync(0));
var nameLine = lines.First(l => l.Text == "Name");
var emailLine = lines.First(l => l.Text == "Email");
var nameMid = 792 - (nameLine.Bounds.Top + nameLine.Bounds.Bottom) / 2;
DragTo(PagePoint(nameLine.Bounds.Left + 8, nameMid), PagePoint(nameLine.Bounds.Left + 8 + 40, nameMid));
Pump(600);
Check(Math.Abs(doc.Session.BoundsOf(nameLine).Left - nameLine.Bounds.Left - 40) < 1 && doc.Session.TextOf(nameLine) == "Name",
    $"dragging a line with Edit moves it ({doc.Session.BoundsOf(nameLine).Left - nameLine.Bounds.Left:0.0}pt)");
var emailMid = 792 - (emailLine.Bounds.Top + emailLine.Bounds.Bottom) / 2;
Click(PagePoint(emailLine.Bounds.Left + 8, emailMid));
Pump();
window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
Pump();
window.KeyPress(Key.Delete, RawInputModifiers.None, PhysicalKey.Delete, null);
Pump(600);
Check(doc.Session.EditOf(emailLine).Deleted, "picking a line and pressing Delete removes it");

// Linking one word of a line being edited: pick it in the edit box, then click the ribbon's
// Link button with the mouse. The word stays picked, and the popup opens under it.
var linkButton = window.GetVisualDescendants().OfType<Avalonia.Controls.Primitives.ToggleButton>().FirstOrDefault(b => b.Name == "LinkButton")
    ?? window.FindControl<Avalonia.Controls.Primitives.ToggleButton>("LinkButton");
var ribbonBefore = ribbon.SelectedIndex;
for (var i = 0; i < ribbon.ItemCount && linkButton?.IsEffectivelyVisible != true; i++)
{
    ribbon.SelectedIndex = i;
    Pump(150);
    linkButton = window.GetVisualDescendants().OfType<Avalonia.Controls.Primitives.ToggleButton>().FirstOrDefault(b => b.Name == "LinkButton");
}

var renewalMid = 792 - (titleLine.Bounds.Top + titleLine.Bounds.Bottom) / 2;
Click(PagePoint(titleLine.Bounds.Left + 30, renewalMid));
Pump(300);
var typingBox = canvas.TypingBoxForCheck;
Check(typingBox?.Text == "Membership renewal", $"clicking the title with Edit opens its words to edit ({typingBox?.Text})");
if (typingBox != null && linkButton != null)
{
    typingBox.SelectionStart = 11;
    typingBox.SelectionEnd = 18;
    Pump(300);
    var typingBar = canvas.ActionBarForCheck.Select(b => b.Tag as string).ToList();
    Check(typingBar.SequenceEqual(["Copy", "Bold (Ctrl+B)", "Italic (Ctrl+I)", "Colour", "Link"]), $"picking a word while editing shows Copy, Bold, Italic, Colour and Link under it ({string.Join(", ", typingBar)})");
    Shot("17a-editing-bar");
    Click(linkButton.TranslatePoint(new Point(linkButton.Bounds.Width / 2, linkButton.Bounds.Height / 2), window)!.Value);
    Pump(800);
    var editPick = canvas.LinkPopupForCheck;
    Check(editPick is { UnderlineToggle.IsChecked: true } && doc.Tool == EditorTool.EditContent && linkButton.IsChecked != true,
        $"the ribbon's Link button links the word picked in the edit box (popup {editPick != null}, tool {doc.Tool}, button {linkButton.IsChecked})");
    if (editPick != null)
    {
        editPick.Address.Text = "example.org/renew";
        Pump();
        Shot("17b-link-edited-word");
        editPick.Done.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Pump(300);
    }

    var renewChars = Wait(doc.PageTextAsync(0));
    var renewAll = string.Concat(renewChars.Chars.Select(c => (char)c.CodePoint));
    var renewAt = renewAll.IndexOf("renewal", StringComparison.Ordinal);
    var renewLink = doc.Session.Comments.LastOrDefault(c => c.IsLink);
    var wordLeft = renewAt >= 0 ? renewChars.Chars[renewAt].Box.Left : double.NaN;
    var wordRight = renewAt >= 0 ? renewChars.Chars[renewAt + 6].Box.Right : double.NaN;
    Check(renewLink is { Link.Uri: "https://example.org/renew", Quads.Count: 1 } && Math.Abs(renewLink.Quads[0].Left - wordLeft) < 1.5 && Math.Abs(renewLink.Quads[0].Right - wordRight) < 1.5
        && doc.Session.TextOf(titleLine) == "Membership renewal",
        $"just that word is linked, where the page draws it ({renewLink?.Quads.FirstOrDefault().Left:0.0}-{renewLink?.Quads.FirstOrDefault().Right:0.0} vs {wordLeft:0.0}-{wordRight:0.0})");

    // While editing, a plain click on the linked word edits it; Ctrl+click opens the link.
    var renewPoint = PagePoint((wordLeft + wordRight) / 2, renewalMid);
    opened = null;
    window.MouseMove(renewPoint);
    Pump(200);
    Check(canvas.HoverLinkForCheck == renewLink, "pointing at the link while editing shows where it goes and how to open it");
    Shot("17d-edit-link-hover");
    Click(renewPoint);
    Pump(300);
    Check(opened == null && canvas.TypingBoxForCheck != null, "a plain click on a link while editing edits the words");
    if (canvas.TypingBoxForCheck is { } caretBox)
    {
        caretBox.SelectionStart = caretBox.SelectionEnd = 14;
        Pump(300);
        var caretBar = canvas.ActionBarForCheck.Select(b => b.Tag as string).ToList();
        Check(caretBar.SequenceEqual(["Edit Link", "Remove Link"]), $"the caret in a linked word, nothing picked, offers Edit Link and Remove Link ({string.Join(", ", caretBar)})");
        Shot("17e-caret-in-link");
        caretBox.SelectionStart = caretBox.SelectionEnd = 3;
        Pump(300);
        Check(canvas.ActionBarForCheck.Count == 0, "the caret in words with no link shows no bar");
    }

    window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
    Pump(200);
    Click(renewPoint, OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control);
    Pump(300);
    Check(opened == "https://example.org/renew" && canvas.TypingBoxForCheck == null, $"Ctrl+click on a link while editing opens it ({opened})");

    // Moving the line with Edit takes its link along; undo brings both back.
    var renewBefore = renewLink!.Rect;
    Click(PagePoint(titleLine.Bounds.Left + 30, renewalMid));
    Pump(200);
    window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
    Pump(200);
    canvas.Focus();
    window.KeyPress(Key.Down, RawInputModifiers.Shift, PhysicalKey.ArrowDown, null);
    Pump(300);
    Check(Math.Abs(renewLink.Rect.Bottom - (renewBefore.Bottom - 10)) < 0.5 && Math.Abs(renewLink.Rect.Left - renewBefore.Left) < 0.5, $"nudging the line moves its link with it ({renewLink.Rect.Bottom - renewBefore.Bottom:0.0}pt)");
    var pieceBar = canvas.ActionBarForCheck.Select(b => b.Tag as string).ToList();
    Check(pieceBar.SequenceEqual(["Edit Link", "Remove Link", "Delete"]), $"a line with a linked word, picked with Edit, offers Edit Link, Remove Link and Delete ({string.Join(", ", pieceBar)})");
    doc.Session.Undo.Undo();
    Check(renewLink.Rect == renewBefore, "undo puts the link back with the line");

    // Ctrl+K in the edit box, and its right-click menu.
    Click(PagePoint(titleLine.Bounds.Left + 30, renewalMid));
    Pump(300);
    var keyBox = canvas.TypingBoxForCheck;
    var menuWords = (keyBox?.ContextFlyout as MenuFlyout)?.Items.OfType<MenuItem>().Select(m => m.Header as string).ToList() ?? [];
    Check(menuWords.SequenceEqual(["Cut", "Copy", "Paste", "Link…"]), $"right-click in the edit box offers Link… ({string.Join(", ", menuWords)})");
    if (keyBox != null)
    {
        keyBox.SelectionStart = 0;
        keyBox.SelectionEnd = 10;
        Pump();
        window.KeyPress(Key.K, OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control, PhysicalKey.K, null);
        Pump(800);
        Check(canvas.LinkPopupForCheck != null && doc.PickedText?.Text == "Membership", $"Ctrl+K in the edit box links the picked word ({doc.PickedText?.Text})");
        window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        Pump(300);
        Check(canvas.LinkPopupForCheck == null && doc.Session.Comments.Count(c => c.IsLink) == 1, "Escape closes it without a link");
    }

    doc.RemoveLink(renewLink);
}

// Words picked with Select show the bar: Highlight marks them in one click.
doc.SetToolCommand.Execute(EditorTool.Select);
Pump(600);
var barChars = Wait(doc.PageTextAsync(0));
var barAll = string.Concat(barChars.Chars.Select(c => (char)c.CodePoint));
var barAt = barAll.IndexOf("agree", StringComparison.Ordinal);
if (barAt >= 0)
{
    var barMid = 792 - (barChars.Chars[barAt].Box.Bottom + barChars.Chars[barAt].Box.Top) / 2;
    DoubleClick(PagePoint(barChars.Chars[barAt].Box.Left + 2, barMid));
    Pump(400);
}

var wordsBar = canvas.ActionBarForCheck;
Check(wordsBar.Select(b => b.Tag as string).SequenceEqual(["Copy", "Highlight", "Underline", "Strike", "Link"]),
    $"picked words show Copy, Highlight, Underline, Strike and Link under them ({string.Join(", ", wordsBar.Select(b => b.Tag))}; picked {doc.PickedText?.Text}, at {barAt}, fill {doc.FieldsFill}, tool {doc.Tool})");
Shot("17c-words-bar");
var highlightsBefore = doc.Session.Comments.Count(c => c.Kind == CommentKind.Highlight);
if (wordsBar.FirstOrDefault(b => (string?)b.Tag == "Highlight") is { } highlightButton)
{
    Click(highlightButton.TranslatePoint(new Point(highlightButton.Bounds.Width / 2, highlightButton.Bounds.Height / 2), window)!.Value);
    Pump(300);
}

Check(doc.Session.Comments.Count(c => c.Kind == CommentKind.Highlight) == highlightsBefore + 1 && doc.PickedText == null && canvas.ActionBarForCheck.Count == 0,
    "clicking Highlight on the bar marks the words and the bar goes");
doc.Session.Undo.Undo();
ribbon.SelectedIndex = ribbonBefore;
Pump();
doc.SetToolCommand.Execute(EditorTool.EditContent);
Pump();

// Rich text: words picked while typing take their own look, from Ctrl+B, the bar and the panel.
Click(PagePoint(titleLine.Bounds.Left + 30, 792 - (titleLine.Bounds.Top + titleLine.Bounds.Bottom) / 2));
Pump(300);
if (canvas.TypingBoxForCheck is PDFinium.App.Controls.RichTextBox rich)
{
    rich.SelectionStart = 0;
    rich.SelectionEnd = 10;
    Pump(200);
    var command = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
    window.KeyPress(Key.B, command, PhysicalKey.B, null);
    Pump(200);
    Check(rich.Runs.Count == 2 && rich.Runs[0] is { Text: "Membership", Style.Bold: true } && !rich.Runs[1].Style.Bold,
        $"Ctrl+B while typing makes just the picked word bold ({string.Join(" | ", rich.Runs.Select(r => r.Text + (r.Style.Bold ? " (bold)" : "")))})");
    Check(doc.ItemSettings?.Bold == true, "the panel shows the picked word's look");
    if (canvas.ActionBarForCheck.FirstOrDefault(b => (string?)b.Tag == "Italic (Ctrl+I)") is { } italicButton)
    {
        Click(italicButton.TranslatePoint(new Point(italicButton.Bounds.Width / 2, italicButton.Bounds.Height / 2), window)!.Value);
        Pump(300);
    }

    Check(canvas.TypingBoxForCheck == rich && rich.Runs[0].Style.Italic && !rich.Runs[1].Style.Italic,
        $"Italic on the bar makes the picked word italic and typing goes on (box {canvas.TypingBoxForCheck == rich}, bar {string.Join(",", canvas.ActionBarForCheck.Select(b => b.Tag))}, runs {string.Join(" | ", rich.Runs.Select(r => r.Text + (r.Style.Italic ? " (italic)" : "")))}, focus {rich.IsFocused}, sel {rich.SelectionStart}-{rich.SelectionEnd})");
    if (doc.ItemSettings is { } typingSettings)
    {
        typingSettings.SetColorCommand.Execute("C62828");
        Pump(300);
    }

    Check(canvas.TypingBoxForCheck == rich && rich.Runs[0].Style.Color == 0xC62828 && rich.Runs[1].Style.Color != 0xC62828,
        $"a colour in the panel colours just the picked word, and typing goes on ({rich.Runs[0].Style.Color:X6})");
    rich.SelectionStart = rich.SelectionEnd = 10;
    Pump(100);
    Check(doc.ItemSettings?.Bold == true, "the panel shows the look at the caret");
    Shot("17f-rich-typing");
    window.KeyPress(Key.Enter, FinishMods, PhysicalKey.Enter, null);
    Pump(400);
    var richSaved = doc.Session.RunsOf(titleLine);
    Check(richSaved.Count == 2 && richSaved[0] is { Text: "Membership", Style: { Bold: true, Italic: true, Color: 0xC62828 } } && richSaved[1].Text.Trim() == "renewal" && !richSaved[1].Style.Bold,
        $"Enter puts the words on the page in their looks ({string.Join(" | ", richSaved.Select(r => $"{r.Text} {r.Style.Bold} {r.Style.Italic} {r.Style.Color:X6}"))})");
    Shot("17g-rich-on-page");
    doc.Session.Undo.Undo();
    Pump(200);
    Check(!doc.Session.IsMixed(titleLine), "one undo takes the looks back");
}
else
{
    Check(false, "clicking text with Edit opens the rich editor");
}

// A line being typed in has a move grip too: dragging it moves the line and typing goes on.
var titleBefore = doc.Session.BoundsOf(titleLine);
Click(PagePoint(titleLine.Bounds.Left + 30, 792 - (titleLine.Bounds.Top + titleLine.Bounds.Bottom) / 2));
Pump(300);
var lineMoveGrip = canvas.TypingMoveGripForCheck();
Check(lineMoveGrip != null, "a line being typed in shows a move grip");
if (lineMoveGrip is { } tg && canvas.TypingBoxForCheck is { } movingBox)
{
    var lineGripAt = canvas.TranslatePoint(tg, window)!.Value;
    DragTo(lineGripAt, lineGripAt + new Point(40, 30));
    Pump(200);
    Shot("17h-typing-move-grip");
    Check(canvas.TypingBoxForCheck == movingBox && movingBox.IsFocused, "after the move the line is still being typed in");
    window.KeyPress(Key.Enter, FinishMods, PhysicalKey.Enter, null);
    Pump(400);
    var titleAfter = doc.Session.BoundsOf(titleLine);
    Check(titleAfter.Left > titleBefore.Left + 5 && titleAfter.Top < titleBefore.Top - 5 && Math.Abs(titleAfter.Width - titleBefore.Width) < 0.5,
        $"dragging the grip moves the line ({titleBefore} to {titleAfter})");
    doc.Session.Undo.Undo();
    Pump(200);
    Check(doc.Session.BoundsOf(titleLine).Equals(titleBefore), "one undo puts the line back");
}

// Enter starts a paragraph and Shift+Enter a line within one, as in Word; Ctrl+Enter finishes.
Click(PagePoint(titleLine.Bounds.Left + 30, 792 - (titleLine.Bounds.Top + titleLine.Bounds.Bottom) / 2));
Pump(300);
if (canvas.TypingBoxForCheck is PDFinium.App.Controls.RichTextBox breaking)
{
    breaking.CaretIndex = breaking.Text?.Length ?? 0;
    window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
    window.KeyTextInput("Second paragraph");
    window.KeyPress(Key.Enter, RawInputModifiers.Shift, PhysicalKey.Enter, null);
    window.KeyTextInput("on a new line");
    Pump(200);
    Check(canvas.TypingBoxForCheck == breaking && breaking.Text == "Membership renewal\nSecond paragraph\u2028on a new line" && breaking.Paragraphs.Count == 2,
        $"Enter and Shift+Enter add a paragraph and a line while typing ({breaking.Text?.Replace("\n", "[P]").Replace("\u2028", "[L]")}, {breaking.Paragraphs.Count} paragraphs)");
    Shot("17i-typing-paragraphs");

    // The editor's own keys: Up to the line above, Home to its start, Shift+Left to pick, Backspace, and Ctrl+Z.
    var afterAll = breaking.Text!.Length;
    window.KeyPress(Key.Up, RawInputModifiers.None, PhysicalKey.ArrowUp, null);
    var upAt = breaking.CaretIndex;
    window.KeyPress(Key.Home, RawInputModifiers.None, PhysicalKey.Home, null);
    var homeAt = breaking.CaretIndex;
    Check(upAt > 19 && upAt <= 35 && homeAt == 19, $"Up goes to the line above and Home to its start ({upAt}, {homeAt})");
    window.KeyPress(Key.End, RawInputModifiers.None, PhysicalKey.End, null);
    window.KeyPress(Key.Left, RawInputModifiers.Shift, PhysicalKey.ArrowLeft, null);
    window.KeyPress(Key.Left, RawInputModifiers.Shift, PhysicalKey.ArrowLeft, null);
    Check(breaking.Range == (33, 35), $"Shift+Left picks letters ({breaking.Range})");
    window.KeyPress(Key.Back, RawInputModifiers.None, PhysicalKey.Backspace, null);
    Pump(100);
    Check(breaking.Text == "Membership renewal\nSecond paragra\u2028on a new line", $"Backspace deletes the picked letters ({breaking.Text?.Replace("\n", "[P]").Replace("\u2028", "[L]")})");
    window.KeyPress(Key.Z, FinishMods, PhysicalKey.Z, null);
    Pump(100);
    Check(breaking.Text!.Length == afterAll && breaking.Range == (33, 35), "Ctrl+Z in the editor puts them back, picked");
    breaking.CaretIndex = afterAll;
    window.KeyPress(Key.Enter, FinishMods, PhysicalKey.Enter, null);
    Pump(400);
    var broken = doc.Session.LayOut(titleLine).Select(l => l.Text).ToList();
    Check(canvas.TypingBoxForCheck == null && broken.SequenceEqual(["Membership renewal", "Second paragraph", "on a new line"]),
        $"Ctrl+Enter puts the lines on the page ({string.Join(" | ", broken)})");
    Check(doc.Session.BoundsOf(titleLine).Height > 2.5 * doc.Session.StyleOf(titleLine).Size, "the line grows down to hold its new lines");
    Shot("17j-paragraphs-on-page");
    doc.Session.Undo.Undo();
    Pump(200);
    Check(doc.Session.TextOf(titleLine) == "Membership renewal", "one undo takes the new lines away");
}
else
{
    Check(false, "clicking the title opens the editor again");
}

// The properties panel shows what is picked, and changes it.
var planLine = lines.First(l => l.Text == "Plan");
Click(PagePoint(planLine.Bounds.Left + 8, 792 - (planLine.Bounds.Top + planLine.Bounds.Bottom) / 2));
Pump();
window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
Pump();
var settings = doc.ItemSettings;
Check(settings is { IsText: true } && ReferenceEquals(settings.Item, planLine)
    && window.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == settings.Hint && t.IsEffectivelyVisible),
    "picking a line shows its settings in the properties panel");
if (settings != null)
{
    settings.Bold = true;
    settings.FontSize = 16;
    settings.SetColorCommand.Execute("C62828");
    Pump(600);
    var planEdit = doc.Session.EditOf(planLine);
    Check(planEdit is { Bold: true, Size: 16, Color: 0xC62828 } && settings.Bold && settings.FontSize == 16,
        "bold, size and colour from the panel change the line");
}

Shot("18-edit-text");

// Add to the page: a rectangle drawn into the page (then filled from the panel), and new text.
doc.SetToolCommand.Execute(EditorTool.PageRectangle);
DragTo(PagePoint(470, 100), PagePoint(540, 130));
var newBox = doc.Session.Added.OfType<PDFinium.Core.Text.AddedShape>().LastOrDefault();
Check(newBox != null && doc.Tool == EditorTool.EditContent && ReferenceEquals(doc.SelectedItem, newBox) && doc.ItemSettings is { HasFill: true },
    "dragging with the page Rectangle adds one to the page and picks it with Edit");
doc.ItemSettings?.SetColorCommand.Execute("1565C0");
if (doc.ItemSettings is { } boxSettings && newBox != null)
{
    // Line style and No Fill: the current choice shows pressed, not greyed out.
    Check(boxSettings is { IsSolid: true, IsDashed: false, IsUnfilled: false } && boxSettings.ClearFillCommand.CanExecute(null),
        "a filled solid box shows Solid pressed and offers No Fill");
    boxSettings.SetDashCommand.Execute("Dashed");
    boxSettings.ClearFillCommand.Execute(null);
    Pump(400);
    Check(doc.Session.EditOf(newBox) is { Dash: PDFinium.Core.Text.LineDash.Dashed, NoFill: true } && boxSettings is { IsDashed: true, IsSolid: false, IsUnfilled: true },
        "Dashed and No Fill change the box, and their buttons then show pressed");
    Shot("19d-dashed-no-fill");
    doc.Session.Undo.Undo();
    doc.Session.Undo.Undo();
    Pump(400);
    Check(doc.Session.EditOf(newBox) is { Dash: null, NoFill: false, Color: 0x1565C0 }, "undo puts the fill and solid line back");
}

doc.SetToolCommand.Execute(EditorTool.PageText);
Click(PagePoint(420, 40));
Pump();
window.KeyTextInput("Hello page, this wraps");
Pump();
Click(PagePoint(500, 70));
Pump(600);
var newText = doc.Session.Added.OfType<PDFinium.Core.Text.AddedText>().LastOrDefault();
Check(newText != null && doc.Session.TextOf(newText) == "Hello page, this wraps" && doc.Tool == EditorTool.EditContent && ReferenceEquals(doc.SelectedItem, newText),
    $"clicking with the page Text tool and typing adds text to the page ({(newText == null ? "none" : doc.Session.TextOf(newText))})");
if (newText != null)
{
    // Added text resizes from its side edges only: narrower wraps it, the top stays put.
    var textBefore = doc.Session.BoundsOf(newText);
    var textMid = 792 - (textBefore.Top + textBefore.Bottom) / 2;
    // The grip sits a little outside the right edge.
    Point SideGrip(double x, double y) { var at = PagePoint(x, y); return new Point(at.X + 9.5, at.Y); }
    // Mid-drag the preview shows the words rewrapped, not a stretched picture of them.
    window.MouseMove(SideGrip(textBefore.Right, textMid));
    window.MouseDown(SideGrip(textBefore.Right, textMid), MouseButton.Left, RawInputModifiers.LeftMouseButton);
    for (var i = 1; i <= 6; i++)
    {
        window.MouseMove(SideGrip(textBefore.Right - 80 * i / 6.0, textMid), RawInputModifiers.LeftMouseButton);
        Pump(20);
    }

    Shot("19a-text-resizing");
    window.MouseUp(SideGrip(textBefore.Right - 80, textMid), MouseButton.Left);
    Pump(150);
    Pump(600);
    var textAfter = doc.Session.BoundsOf(newText);
    var wrapped = doc.Session.LinesOf(newText).Count;
    Check(Math.Abs(textAfter.Width - (textBefore.Width - 80)) < 1 && Math.Abs(textAfter.Top - textBefore.Top) < 0.01 && Math.Abs(textAfter.Left - textBefore.Left) < 0.01 && wrapped > 1
        && Math.Abs(textAfter.Height - wrapped * 12 * 1.15) < 0.1,
        $"dragging added text's right edge narrows it and rewraps it under the same top ({textBefore.Width:0} to {textAfter.Width:0}pt, {wrapped} lines)");

    // The move handle off its top-left corner moves it; pressing its border doesn't start typing.
    var moveFrom = canvas.TranslatePoint(canvas.ItemGripsForCheck().First(g => g.Code == 10).P, window)!.Value;
    DragTo(moveFrom, new Point(moveFrom.X + 30 * doc.Zoom * 96 / 72, moveFrom.Y));
    Pump(600);
    var moved = doc.Session.BoundsOf(newText);
    Check(Math.Abs(moved.Left - (textAfter.Left + 30)) < 1 && Math.Abs(moved.Top - textAfter.Top) < 0.5 && canvas.TypingBoxForCheck == null,
        $"dragging the move handle of picked text moves it without starting to type ({textAfter.Left:0} to {moved.Left:0})");
    var border = PagePoint(moved.Left, 792 - (moved.Top + moved.Bottom) / 2);
    Click(new Point(border.X - 3, border.Y));
    Pump();
    Check(canvas.TypingBoxForCheck == null && ReferenceEquals(doc.SelectedItem, newText), "clicking the border of text picks it without starting to type");

    // The full colour picker sets any colour.
    if (doc.ItemSettings is { } textSettings)
    {
        textSettings.PickedColor = Avalonia.Media.Color.FromRgb(0x80, 0x20, 0xA0);
        Pump();
        Check(doc.Session.StyleOf(newText).Color == 0x8020A0, $"the colour picker gives text any colour ({doc.Session.StyleOf(newText).Color:X6})");
        var picker = window.GetVisualDescendants().OfType<ColorButton>().FirstOrDefault(c => c.IsEffectivelyVisible);
        Check(picker != null, "the Properties panel has a full colour picker beside the swatches");
        if (picker != null)
        {
            uint TextColour() => doc.Session.StyleOf(newText).Color;
            Check(picker.Color == Avalonia.Media.Color.FromRgb(0x80, 0x20, 0xA0), $"the colour button shows the colour in use ({picker.Color})");
            Click(picker.TranslatePoint(new Point(picker.Bounds.Width / 2, picker.Bounds.Height / 2), window)!.Value);
            Pump(400);
            var chooser = picker.Chooser;
            Check(chooser is { IsEffectivelyVisible: true }, "clicking the colour button opens the picker");
            if (chooser != null)
            {
                // Hue strip, then the square: the text follows each step of the drag.
                chooser.DragHue(0.5);
                chooser.DragSquare(1, 0);
                Pump();
                Check(TextColour() == 0x00FFFF, $"dragging the hue strip and the square recolours the text live ({TextColour():X6})");
                chooser.DragSquare(1, 0.5);
                Pump();
                Check(TextColour() == 0x008080, $"the square sets saturation and brightness ({TextColour():X6})");
                chooser.TypeInto("Hex", "#369");
                Pump();
                Check(TextColour() == 0x336699, $"a short hex code is taken ({TextColour():X6})");
                chooser.TypeInto("R", "300");
                Pump();
                Check(TextColour() == 0xFF6699, $"an RGB field is clamped to 255 ({TextColour():X6})");
                chooser.TypeInto("H", "120");
                chooser.TypeInto("S", "100");
                chooser.TypeInto("V", "50");
                Pump();
                Check(TextColour() == 0x008000, $"the HSB fields set the colour ({TextColour():X6})");
                Shot("19c-colour-picker");
                chooser.PickCurrent();
                Pump();
                Check(TextColour() == 0x8020A0, $"clicking Current goes back to the colour before ({TextColour():X6})");
                chooser.TypeInto("Hex", "336699");
                Pump();
                window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
                Pump(300);
                Check(picker.Chooser == null && picker.Color == Avalonia.Media.Color.FromRgb(0x33, 0x66, 0x99), "Esc closes the picker and the button shows the new colour");
                doc.Session.Undo.Undo();
                Pump();
                Check(TextColour() == 0x8020A0 && doc.Session.Undo.UndoName != null, $"everything done in the picker is one undo step ({TextColour():X6}, {doc.Session.Undo.UndoName})");
                doc.Session.Undo.Redo();
                Pump();

                // Opened again: the colour just picked is in Recent, and the eyedropper takes one from the page.
                picker.Open();
                Pump(400);
                Check(picker.Chooser?.RecentShown >= 1, "the colours picked appear under Recent");
                var drop = picker.Chooser?.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => Avalonia.Automation.AutomationProperties.GetName(b) == "Take a colour from the page");
                Check(drop != null, "the picker has an eyedropper");
                drop?.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                Pump(300);
                Check(picker.Chooser == null && doc.ColorPickTarget != null, "the picker's eyedropper closes it and waits for a click on the page");
                doc.TakePickedColor(0x123456);
                Pump();
                Check(TextColour() == 0x123456, $"the colour taken from the page goes to the text ({TextColour():X6})");
            }
        }
    }

    // Paragraph settings and spacing from the panel: for all of the picked text, then while typing for the paragraph at the caret.
    if (doc.ItemSettings is { } layoutSettings)
    {
        Check(window.GetVisualDescendants().OfType<ToggleButton>().Any(b => b.Name == "AlignCenter" && b.IsEffectivelyVisible), "the panel offers paragraph alignment for picked text");
        layoutSettings.Layout.AlignCommand.Execute("Center");
        Pump(400);
        var centredWidth = doc.Session.BoundsOf(newText).Width;
        var centred = doc.Session.LayOut(newText);
        Check(doc.Session.ParagraphsOf(newText)[0].Align == PDFinium.Core.Text.ParagraphAlign.Center && layoutSettings.Layout.IsCenter
            && centred.All(l => Math.Abs(l.Left - (centredWidth - l.Width) / 2) < 0.5),
            $"Centre in the panel centres the picked text's lines ({string.Join(", ", centred.Select(l => $"{l.Left:0.#}"))})");
        layoutSettings.Layout.LetterSpacing = 2;
        Pump(400);
        Check(doc.Session.RunsOf(newText).All(r => r.Style.LetterSpacing == 2) && layoutSettings.Layout.LetterSpacing == 2, "Letter spacing in the panel spaces out the picked text");
        Shot("19e-text-centred-spaced");

        var centreOf = doc.Session.BoundsOf(newText);
        Click(PagePoint((centreOf.Left + centreOf.Right) / 2, 792 - (centreOf.Top - 8)));
        Pump(300);
        if (canvas.TypingBoxForCheck is PDFinium.App.Controls.RichTextBox paraBox)
        {
            paraBox.CaretIndex = paraBox.Text?.Length ?? 0;
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            window.KeyTextInput("Second");
            Pump(200);
            doc.ItemSettings?.Layout.AlignCommand.Execute("Right");
            Pump(300);
            Check(canvas.TypingBoxForCheck == paraBox && paraBox.Paragraphs.Count == 2
                && paraBox.Paragraphs[0].Align == PDFinium.Core.Text.ParagraphAlign.Center && paraBox.Paragraphs[1].Align == PDFinium.Core.Text.ParagraphAlign.Right,
                $"while typing, alignment in the panel sets just the paragraph at the caret ({string.Join(", ", paraBox.Paragraphs.Select(p => p.Align))})");
            // Indents show in the editor while typing, where the page will put the words.
            doc.ItemSettings!.Layout.RightIndent = 20;
            Pump(300);
            var typedLast = paraBox.Layout.Lines[^1];
            Check(Math.Abs(typedLast.Carets[^1] - (paraBox.Layout.Width - 20)) < 0.5,
                $"a right indent set while typing shows in the editor at once ({typedLast.Carets[^1]:0.#} of {paraBox.Layout.Width:0.#})");
            Shot("19f-typing-paragraph-aligned");
            window.KeyPress(Key.Enter, FinishMods, PhysicalKey.Enter, null);
            Pump(400);
            Check(doc.Session.ParagraphsOf(newText).Select(p => p.Align).SequenceEqual([PDFinium.Core.Text.ParagraphAlign.Center, PDFinium.Core.Text.ParagraphAlign.Right])
                && doc.Session.TextOf(newText).EndsWith("\nSecond", StringComparison.Ordinal),
                $"Ctrl+Enter keeps each paragraph's alignment ({doc.Session.TextOf(newText).Replace("\n", "[P]")})");
            var pageLast = doc.Session.LayOut(newText)[^1];
            Check(Math.Abs(pageLast.Right - (doc.Session.BoundsOf(newText).Width - 20)) < 0.5, $"the page puts the indented line where the editor showed it ({pageLast.Right:0.#})");
            Shot("19g-paragraphs-aligned-on-page");
        }
        else
        {
            Check(false, "clicking added text with Edit opens the editor on it");
        }
    }
}

// An added line moves one end at a time.
doc.SetToolCommand.Execute(EditorTool.PageLine);
DragTo(PagePoint(430, 300), PagePoint(540, 300));
var newLine = doc.Session.Added.OfType<PDFinium.Core.Text.AddedShape>().LastOrDefault(a => a.IsLine);
if (newLine != null)
{
    DragTo(PagePoint(540, 300), PagePoint(540, 340));
    Pump(600);
    var ends = doc.Session.EndsOf(newLine);
    Check(Math.Abs(ends.Left - 430) < 1 && Math.Abs(ends.Bottom - 492) < 1 && Math.Abs(ends.Right - 540) < 1 && Math.Abs(ends.Top - 452) < 1,
        $"dragging an added line's end moves only that end ({ends.Left:0},{ends.Bottom:0} to {ends.Right:0},{ends.Top:0})");
}
else
{
    Check(false, "dragging with the page Line adds a line");
}

// While typing new text, Properties shows how it looks, and it changes as you pick.
doc.SetToolCommand.Execute(EditorTool.PageText);
Pump();
Check(doc.ShowsNewText && !doc.ShowsPropertiesHint && doc.SidePanel == SidePanel.Properties, "the Text tool shows the new text's look in Properties");
Click(PagePoint(300, 300));
Pump();
window.KeyTextInput("Styled ");
Pump();
var newFont = window.GetVisualDescendants().OfType<ComboBox>().First(c => c.Name == "NewTextFont");
newFont.SelectedItem = FieldFont.Times;
Pump();
window.GetVisualDescendants().OfType<ToggleButton>().First(c => c.Name == "NewTextBold").IsChecked = true;
Pump();
doc.NewText.FontSize = 20;
doc.NewText.SetColorCommand.Execute("C62828");
Pump();
window.KeyTextInput("words");
Pump();
Shot("19a-new-text-style");
Click(PagePoint(500, 120));
Pump(600);
var styledText = doc.Session.Added.OfType<PDFinium.Core.Text.AddedText>().LastOrDefault();
var styled = styledText == null ? null : doc.Session.StyleOf(styledText);
Check(styledText != null && doc.Session.TextOf(styledText) == "Styled words" && styled is { Family: FieldFont.Times, Bold: true, Size: 20, Color: 0xC62828 },
    $"text being typed takes the font, bold, size and colour picked meanwhile (\"{(styledText == null ? "" : doc.Session.TextOf(styledText))}\", {styled})");
doc.UndoCommand.Execute(null);
doc.PageTextStyle = new PDFinium.Core.Text.TextStyle(FieldFont.Helvetica, 12, false, false, 0);
Pump();

// Text drawn to a size, and made wider while still typing in it.
// The width grip sits a little outside the right edge, level with the middle of the text.
Point GripRightOf(double x, double middle)
{
    var at = PagePoint(x, middle);
    return new Point(at.X + 9, at.Y);
}

var viewScale = doc.Zoom * 96 / 72;
doc.SetToolCommand.Execute(EditorTool.PageText);
DragTo(PagePoint(60, 200), PagePoint(180, 230));
Pump();
window.KeyTextInput("Drawn to size and it wraps");
Pump();
var typingGrip = GripRightOf(180, 200 + 13.8);
DragTo(typingGrip, new Point(typingGrip.X + 100 * viewScale, typingGrip.Y));
Pump();
window.KeyTextInput(" more");
Pump();
Shot("19b-typing-resize");

// The move handle moves the text while typing, and typing carries on.
var typingMove = canvas.TranslatePoint(canvas.TypingMoveGripForCheck()!.Value, window)!.Value;
DragTo(typingMove, new Point(typingMove.X, typingMove.Y + 40 * viewScale));
Pump();
window.KeyTextInput("!");
Pump();
Click(PagePoint(500, 120));
Pump(600);
var drawnText = doc.Session.Added.OfType<PDFinium.Core.Text.AddedText>().LastOrDefault();
var sizedBox = drawnText == null ? default : doc.Session.BoundsOf(drawnText);
Check(drawnText != null && doc.Session.TextOf(drawnText) == "Drawn to size and it wraps more!"
    && Math.Abs(sizedBox.Left - 60) < 1 && Math.Abs(sizedBox.Top - 552) < 1 && Math.Abs(sizedBox.Width - 220) < 1.5,
    $"page text takes the dragged width, the side grip widens it and the move handle moves it while typing ({sizedBox.Width:0}pt wide, \"{(drawnText == null ? "" : doc.Session.TextOf(drawnText))}\")");

// Clicked text grows as wide as its words; a side grip dragged while typing gives it a width it wraps to.
doc.SetToolCommand.Execute(EditorTool.PageText);
Click(PagePoint(60, 400));
Pump();
window.KeyTextInput("One long line that keeps on going well past where clicked text used to wrap");
Pump();
var autoLines = canvas.TypingBoxForCheck?.Layout.Lines.Count ?? 0;
var autoWide = canvas.TypingBoxForCheck?.Layout.Width ?? 0;
Check(autoLines == 1 && autoWide > 300, $"clicked text grows as wide as its words while typing ({autoLines} line, {autoWide:0}pt)");
Check(canvas.TypingBoxForCheck?.BorderBrush == null && canvas.TypingGripsForCheck().Count == 9,
    $"text being typed has one outline and the grips it has when picked ({canvas.TypingGripsForCheck().Count} grips)");
if (canvas.TypingSideGripForCheck() is { } widthGrip)
{
    var widthFrom = canvas.TranslatePoint(widthGrip, window)!.Value;
    DragTo(widthFrom, new Point(widthFrom.X - 200 * viewScale, widthFrom.Y));
    Pump();
}

window.KeyTextInput(" and on");
Pump();
Shot("19h-typing-auto-width-to-wrap");
Click(PagePoint(500, 120));
Pump(600);
var autoText = doc.Session.Added.OfType<PDFinium.Core.Text.AddedText>().LastOrDefault();
Check(autoText != null && doc.Session.SizingOf(autoText) == PDFinium.Core.Text.TextSizing.AutoHeight && Math.Abs(doc.Session.BoundsOf(autoText).Width - (autoWide - 200)) < 2
    && doc.Session.LayOut(autoText).Count > 1 && doc.Session.TextOf(autoText).EndsWith("and on"),
    $"a side grip dragged while typing sets the width the words wrap to ({(autoText == null ? "none" : $"{doc.Session.SizingOf(autoText)}, {doc.Session.BoundsOf(autoText).Width:0}pt, {doc.Session.LayOut(autoText).Count} lines")})");

if (autoText != null)
{
    // Picked: a corner grip sets the width and height; the box stays that tall with room to spare.
    Check(doc.Tool == EditorTool.EditContent, "finishing new text leaves Edit on, with the text picked");
    doc.SelectedItem = autoText;
    Pump();
    var textGrips = canvas.ItemGripsForCheck();
    Check(textGrips.Count(g => g.Code is >= 0 and <= 3) == 4 && textGrips.Count(g => g.Code is 4 or 5 or 8 or 9) == 4, $"picked text has four corner grips and a grip on each side ({textGrips.Count} grips)");
    var sizedFrom = doc.Session.BoundsOf(autoText);
    var cornerGripAt = textGrips.FirstOrDefault(g => g.Code == 2).P;
    var cornerAt = canvas.TranslatePoint(cornerGripAt, window)!.Value;
    DragTo(cornerAt, new Point(cornerAt.X + 40 * viewScale, cornerAt.Y + 80 * viewScale));
    Pump(600);
    var sizedTo = doc.Session.BoundsOf(autoText);
    Check(doc.Session.SizingOf(autoText) == PDFinium.Core.Text.TextSizing.Fixed && Math.Abs(sizedTo.Width - (sizedFrom.Width + 40)) < 1.5 && Math.Abs(sizedTo.Height - (sizedFrom.Height + 80)) < 1.5
        && Math.Abs(sizedTo.Top - sizedFrom.Top) < 0.01,
        $"a corner grip sets text's width and height ({sizedFrom.Width:0}x{sizedFrom.Height:0} to {sizedTo.Width:0}x{sizedTo.Height:0}, {doc.Session.SizingOf(autoText)})");

    // The panel: underlineButton from its button, then back to as wide as its words.
    var underlineButton = window.GetVisualDescendants().OfType<ToggleButton>().FirstOrDefault(b => b.Name == "ItemUnderline" && b.IsEffectivelyVisible);
    Check(underlineButton != null, "the panel has an Underline button for picked text");
    if (underlineButton != null)
    {
        underlineButton.IsChecked = true;
        Pump(600);
    }

    Check(doc.Session.RunsOf(autoText).All(r => r.Style.Underline), "the Underline button underlines the picked text");

    // A set height: the words sit in the middle of the room to spare, and Fit Height closes the box on them where they are.
    var boxHeight = window.GetVisualDescendants().OfType<NumericUpDown>().FirstOrDefault(b => b.Name == "BoxHeight" && b.IsEffectivelyVisible);
    var fitHeight = window.GetVisualDescendants().OfType<ToggleSwitch>().FirstOrDefault(b => b.Name == "FitHeight" && b.IsEffectivelyVisible);
    var middleButton = window.GetVisualDescendants().OfType<ToggleButton>().FirstOrDefault(b => b.Name == "VAlignMiddle" && b.IsEffectivelyVisible);
    Check(boxHeight != null && Math.Abs((double)(boxHeight.Value ?? 0) - sizedTo.Height) < 0.1 && fitHeight is { IsChecked: false } && middleButton is { IsEffectivelyEnabled: true },
        $"the panel shows the set height, Fit to Words off for it ({boxHeight?.Value:0.#}pt)");
    var topBaseline = doc.Session.OriginOf(autoText).Baseline;
    middleButton!.Command!.Execute(middleButton.CommandParameter);
    Pump(600);
    var middleBaseline = doc.Session.OriginOf(autoText).Baseline;
    Check(doc.Session.VAlignOf(autoText) == PDFinium.Core.Text.TextVAlign.Middle && topBaseline - middleBaseline > 20 && Math.Abs(doc.Session.BoundsOf(autoText).Top - sizedTo.Top) < 0.01,
        $"Middle puts the words in the middle of the box, the box staying put ({topBaseline - middleBaseline:0.#}pt down)");
    Shot("19i-text-panel");
    fitHeight!.IsChecked = true;
    Pump(600);
    Check(doc.Session.SizingOf(autoText) == PDFinium.Core.Text.TextSizing.AutoHeight && Math.Abs(doc.Session.OriginOf(autoText).Baseline - middleBaseline) < 0.05 && doc.Session.BoundsOf(autoText).Height < sizedTo.Height - 20 && middleButton.IsEffectivelyEnabled,
        $"Fit to Words for the height closes the box on its words where they are, still aligned ({doc.Session.BoundsOf(autoText).Height:0.#}pt tall)");

    // Anchored on its middle, a box as tall as its words grows both ways as lines are added.
    var anchoredFrom = doc.Session.BoundsOf(autoText);
    var wordsBefore = doc.Session.TextOf(autoText);
    doc.Session.EditText(autoText, wordsBefore + "\n" + "Another line" + "\n" + "And one more");
    Pump(300);
    var anchoredTo = doc.Session.BoundsOf(autoText);
    Check(anchoredTo.Height > anchoredFrom.Height + 10 && Math.Abs((anchoredTo.Top + anchoredTo.Bottom) / 2 - (anchoredFrom.Top + anchoredFrom.Bottom) / 2) < 0.05,
        $"a box aligned to its middle grows both ways as lines are added ({anchoredFrom.Height:0} to {anchoredTo.Height:0}pt)");
    doc.Session.EditText(autoText, wordsBefore);
    Pump(300);

    // The top grip gives it a height again (the bottom one, near the window's edge here, works the same way).
    var heightFrom = doc.Session.BoundsOf(autoText);
    var topGripAt = canvas.TranslatePoint(canvas.ItemGripsForCheck().First(g => g.Code == 8).P, window)!.Value;
    DragTo(topGripAt, new Point(topGripAt.X, topGripAt.Y - 50 * viewScale));
    Pump(600);
    var heightTo = doc.Session.BoundsOf(autoText);
    Check(doc.Session.SizingOf(autoText) == PDFinium.Core.Text.TextSizing.Fixed && Math.Abs(heightTo.Height - (heightFrom.Height + 50)) < 1.5 && Math.Abs(heightTo.Bottom - heightFrom.Bottom) < 0.01 && Math.Abs(heightTo.Width - heightFrom.Width) < 0.6,
        $"dragging the top grip sets a height, the bottom and width kept ({heightFrom.Height:0} to {heightTo.Height:0}pt)");

    // Width in the panel: a width typed wraps the words in it, and Fit to Words puts them back on one line.
    var boxWidth = window.GetVisualDescendants().OfType<NumericUpDown>().FirstOrDefault(b => b.Name == "BoxWidth" && b.IsEffectivelyVisible);
    Check(boxWidth != null && Math.Abs((double)(boxWidth.Value ?? 0) - doc.Session.BoundsOf(autoText).Width) < 0.1, $"the panel shows the box's width ({boxWidth?.Value:0.#}pt)");
    fitHeight.IsChecked = true;
    Pump(600);
    if (boxWidth != null)
    {
        boxWidth.Value = 120;
        Pump(600);
    }

    Check(Math.Abs(doc.Session.BoundsOf(autoText).Width - 120) < 0.1 && doc.Session.LayOut(autoText).Count > 2, $"a width typed in the panel rewraps the words ({doc.Session.LayOut(autoText).Count} lines)");
    var fitWidth = window.GetVisualDescendants().OfType<ToggleButton>().First(b => b.Name == "FitWidth" && b.IsEffectivelyVisible);
    fitWidth.IsChecked = true;
    Pump(600);
    Check(fitHeight is { IsChecked: true } && middleButton is { IsEffectivelyEnabled: true }, "Fit to Words for the width leaves the height as it was, and it can still be aligned");

    // The width and height are each their own: the width fitting the words with a height of its own.
    fitHeight.IsChecked = false;
    Pump(600);
    Check(doc.Session.SizingOf(autoText) == PDFinium.Core.Text.TextSizing.FixedHeight && fitWidth.IsChecked == true && doc.Session.LayOut(autoText).Count == 1,
        $"Fit to Words off for the height leaves the width fitting the words ({doc.Session.SizingOf(autoText)})");
    fitHeight.IsChecked = true;
    Pump(600);
    Check(doc.Session.SizingOf(autoText) == PDFinium.Core.Text.TextSizing.AutoWidth && doc.Session.LayOut(autoText).Count == 1 && Math.Abs(doc.Session.BoundsOf(autoText).Left - sizedFrom.Left) < 0.01,
        $"Auto Width in the panel puts the words back on one line, where they start ({doc.Session.LayOut(autoText).Count} lines)");
    Shot("19j-text-panel-auto-width");
    var lightTheme = Application.Current!.RequestedThemeVariant;
    Application.Current.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Dark;
    Pump(300);
    Shot("19j-text-panel-dark");
    Application.Current.RequestedThemeVariant = lightTheme;
    Pump(300);
    if (window.GetVisualDescendants().OfType<PDFinium.App.Views.PropertiesPanel>().FirstOrDefault()?.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault() is { } panelScroll)
    {
        panelScroll.Offset = new Vector(0, 520);
        Pump();
        Shot("19k-text-panel-paragraph");
        panelScroll.Offset = default;
        Pump();
    }
}

// While typing, the box's grips work as they do when it is picked: the bottom grip gives it a height, and typing carries on.
doc.SetToolCommand.Execute(EditorTool.PageText);
var addedBeforeTall = doc.Session.Added.Count;
Click(PagePoint(520, 190));
Pump();
window.KeyTextInput("Tall");
Pump();
var bottomGrip = canvas.TypingGripsForCheck().Where(g => g.Code == 9).Select(g => (Point?)g.P).FirstOrDefault();
var typingHeightFrom = canvas.TypingBoxForCheck?.Layout.Height ?? 0;
if (bottomGrip is { } bottomGripAt)
{
    var from = canvas.TranslatePoint(bottomGripAt, window)!.Value;
    DragTo(from, new Point(from.X, from.Y + 40 * viewScale));
    Pump();
}

Check(canvas.TypingBoxForCheck != null, "dragging a grip of text being typed keeps typing");
window.KeyTextInput("er");
Pump();
Shot("19l-typing-set-height");
Click(PagePoint(500, 120));
Pump(600);
var tallText = doc.Session.Added.Count > addedBeforeTall ? doc.Session.Added.OfType<PDFinium.Core.Text.AddedText>().LastOrDefault() : null;
Check(tallText != null && doc.Session.TextOf(tallText) == "Taller" && doc.Session.SizingOf(tallText) == PDFinium.Core.Text.TextSizing.FixedHeight
    && Math.Abs(doc.Session.BoundsOf(tallText).Height - (typingHeightFrom + 40)) < 2,
    $"the bottom grip dragged while typing sets the height, the width still fitting the words ({(tallText == null ? "none" : $"{doc.Session.TextOf(tallText)}, {doc.Session.SizingOf(tallText)}, {doc.Session.BoundsOf(tallText).Height:0}pt")})");
if (tallText != null)
{
    doc.Session.DeleteItem(tallText);
    Pump();
}

doc.SetToolCommand.Execute(EditorTool.AddText);
DragTo(PagePoint(60, 280), PagePoint(200, 320));
Pump();
window.KeyTextInput("Comment box drawn");
Pump();
var boxGrip = GripRightOf(200, 280 + (2 * TextBoxLayout.Inset + doc.TextBoxSize * TextBoxLayout.LineSpacing) / 2);
DragTo(boxGrip, new Point(boxGrip.X + 60 * viewScale, boxGrip.Y));
Pump();
window.KeyTextInput(" wider");
Pump();
var boxBottomGrip = canvas.TypingGripsForCheck().Where(g => g.Code == 9).Select(g => (Point?)g.P).FirstOrDefault();
var boxHeightFrom = 2 * TextBoxLayout.Inset + doc.TextBoxSize * TextBoxLayout.LineSpacing;
if (boxBottomGrip is { } boxBottomAt)
{
    var from = canvas.TranslatePoint(boxBottomAt, window)!.Value;
    DragTo(from, new Point(from.X, from.Y + 40 * viewScale));
    Pump();
}

Shot("19m-typing-comment-box");
Click(PagePoint(500, 120));
Pump();
var drawnComment = doc.Session.Comments.LastOrDefault(c => c.IsTextBox);
Check(drawnComment is { Text: "Comment box drawn wider" } && Math.Abs(drawnComment.Rect.Left - 60) < 1 && Math.Abs(drawnComment.Rect.Right - 260) < 1.5,
    $"a text box comment takes the dragged size, and widens while typing ({drawnComment?.Rect.Left:0} to {drawnComment?.Rect.Right:0}, \"{drawnComment?.Text}\")");
Check(drawnComment is { Sizing: PDFinium.Core.Text.TextSizing.Fixed } && Math.Abs(TextBoxLayout.Bounds(drawnComment).Height - (boxHeightFrom + 40)) < 1.5,
    $"and its bottom grip dragged while typing sets its height ({drawnComment?.Sizing}, {(drawnComment == null ? 0 : TextBoxLayout.Bounds(drawnComment).Height):0}pt)");

// A new text box's size picked in the Comments panel while it is typed: the words take it and the typing goes on.
var undoBeforeDraft = doc.Session.Undo.UndoName;
doc.SetToolCommand.Execute(EditorTool.AddText);
Click(PagePoint(60, 345));
Pump();
window.KeyTextInput("Sized while typed");
Pump();
var draftBox = doc.SelectedComment;
var sizeBox = window.GetVisualDescendants().OfType<ComboBox>()
    .FirstOrDefault(c => c.Name == "TextSize" && c.IsEffectivelyVisible && c.DataContext is CommentThread t && ReferenceEquals(t.Note, draftBox));
Check(draftBox is { IsTextBox: true } && sizeBox != null && doc.Session.Undo.UndoName == undoBeforeDraft,
    $"a new text box's settings show in the Comments panel while it is typed ({sizeBox != null}, {doc.Session.Undo.UndoName})");
if (sizeBox != null)
{
    sizeBox.Focus();
    Pump();
    sizeBox.SelectedItem = 24.0;
    Pump();
}

window.KeyTextInput(" and more");
Pump();
Check(canvas.TypingGripsForCheck().Count == 9 && draftBox is { FontSize: 24 },
    $"picking its size there keeps it being typed, at the new size ({canvas.TypingGripsForCheck().Count} grips, {draftBox?.FontSize})");
Shot("19n-comment-size-while-typing");
Click(PagePoint(500, 120));
Pump();
Check(draftBox is { Text: "Sized while typed and more", FontSize: 24 } && doc.Session.Comments.Contains(draftBox),
    $"clicking away keeps the words at that size (\"{draftBox?.Text}\", {draftBox?.FontSize})");
doc.SelectComment(null);
window.MouseMove(PagePoint(70, 352));
Pump();
Check(ReferenceEquals(canvas.HoverBoxForCheck, draftBox), "pointing at a text box comment shows its speech bubble");
Shot("19o-comment-bubble");
window.MouseMove(PagePoint(500, 120));
Pump();
Check(canvas.HoverBoxForCheck == null, "and pointing away hides it");
doc.Session.Undo.Undo();
Pump();
Check(draftBox != null && !doc.Session.Comments.Contains(draftBox) && doc.Session.Undo.UndoName == undoBeforeDraft, "and one undo takes the whole box off");
doc.SetToolCommand.Execute(EditorTool.AddText);
Click(PagePoint(60, 345));
Pump();
var emptyDraft = doc.SelectedComment;
Click(PagePoint(500, 120));
Pump();
Check(emptyDraft != null && !doc.Session.Comments.Contains(emptyDraft) && doc.Session.Undo.UndoName == undoBeforeDraft, "a text box left empty leaves nothing behind, not even an undo step");

// Arrange: the filled box goes behind everything, then back in front with Ctrl+Shift+].
if (newBox != null)
{
    doc.SetToolCommand.Execute(EditorTool.EditContent);
    doc.SelectedItem = newBox;
    Pump();
    var layered = doc.ItemSettings!;
    var startLayer = doc.Session.LayerOf(newBox);
    var canBack = layered.SendToBackCommand.CanExecute(null);
    layered.SendToBackCommand.Execute(null);
    Pump(600);
    var others = doc.Session.AddedOn(0).Where(a => !ReferenceEquals(a, newBox) && !doc.Session.EditOf(a).Deleted).Select(doc.Session.LayerOf).ToList();
    Check(canBack && doc.Session.LayerOf(newBox) < startLayer && others.All(l => l > doc.Session.LayerOf(newBox)) && !doc.ItemSettings!.SendToBackCommand.CanExecute(null),
        $"Send to back puts the box behind the rest, and then can't go further ({startLayer:0} to {doc.Session.LayerOf(newBox):0.#})");
    canvas.Focus();
    window.KeyPress(Key.OemCloseBrackets, cmd | RawInputModifiers.Shift, PhysicalKey.BracketRight, null);
    Pump(600);
    Check(others.All(l => l < doc.Session.LayerOf(newBox)) && !doc.ItemSettings!.BringToFrontCommand.CanExecute(null),
        $"Ctrl+Shift+] (Cmd on a Mac) brings it to the front ({doc.Session.LayerOf(newBox):0.#})");
}

Shot("19-add-to-page");
doc.SetToolCommand.Execute(EditorTool.Select);
doc.SetToolCommand.Execute(EditorTool.Select);

var commented = Path.Combine(work, "Commented.pdf");
WaitTask(doc.Session.SaveAsync(commented));
var reread = Wait(PDFinium.Core.DocumentSession.OpenAsync(commented));
var readNote = reread.Comments.FirstOrDefault(c => c.Text == "Please check the totals");
Check(readNote is { Resolved: true } && reread.Comments.Any(c => ReferenceEquals(c.InReplyTo, readNote) && c.Text == "Done, they add up"),
    "the saved file has the comment, its reply and its resolved state");
Check(reread.Comments.Any(c => c.Kind == CommentKind.Highlight && c.Quads.Count == 1), "and the highlight");
Check(reread.Comments.Count(c => c.IsShape) == 3, "and the shapes");
Check(reread.Comments.Any(c => c is { IsImage: true, Image: { Width: 200, Height: 100, HasAlpha: true } }), "and the picture, with its transparency");
Check(reread.Comments.Any(c => c is { IsTextBox: true, Text: "Signed in person, see attached", FontSize: 16, Color: 0x1565C0, Sizing: PDFinium.Core.Text.TextSizing.Fixed, VAlign: PDFinium.Core.Text.TextVAlign.Bottom }
    && Math.Abs(TextBoxLayout.Bounds(c).Height - 60) < 0.5), "and the text, with its size, colour, set height and alignment");
var savedText = Wait(reread.Pdfium.ReadPageContentAsync(0));
Check(string.Concat(savedText.Chars.Select(c => (char)c.CodePoint)).Contains("Membership renewal", StringComparison.Ordinal)
    && !doc.Session.Undo.CanUndo, "and the edited title, after which the edit is part of the file");
var savedLines = Wait(reread.TextLinesAsync(0));
Check(savedLines.Any(l => l.Text == "Name" && Math.Abs(l.X - nameLine.X - 40) < 1) && savedLines.All(l => l.Text != "Email"),
    "and the moved line, without the deleted one");
var savedItems = Wait(reread.PageItemsAsync(0));
Check(savedItems.Any(i => i.IsText && reread.TextOf(i).StartsWith("Hello page", StringComparison.Ordinal))
    && savedItems.OfType<PDFinium.Core.Text.PageGraphic>().Any(g => g.Fill == 0x1565C0),
    "and the text and filled rectangle added to the page");
WaitTask(reread.DisposeAsync().AsTask());
ribbon.SelectedIndex = 2;
Pump();

// A paragraph of the file's own text: click it, type at the end, and it rewraps; its side grip narrows it.
var paraPath = Path.Combine(work, "Paragraph.pdf");
File.WriteAllBytes(paraPath, SampleForm(
    "BT /F1 12 Tf 72 700 Td (The quick brown fox jumps over the lazy dog and keeps) Tj ET "
    + "BT /F1 12 Tf 72 686 Td (running across the open field until it reaches) Tj ET "
    + "BT /F1 12 Tf 72 672 Td (the river.) Tj ET BT /F1 12 Tf 72 620 Td (Total) Tj ET "
    + "BT /F1 16 Tf 0.7071 0.7071 -0.7071 0.7071 420 560 Tm (Turned words) Tj ET"));
WaitTask(model.OpenPathAsync(paraPath));
doc = model.Current!;
Pump(800);
canvas.FindAncestorOfType<ScrollViewer>()!.Offset = default;
Pump();
doc.SetToolCommand.Execute(EditorTool.EditContent);
var para = Wait(doc.Session.PageItemsAsync(0)).OfType<PDFinium.Core.Text.TextParagraph>().FirstOrDefault();
Check(para is { Lines.Count: 3 }, $"three lines one under another read as one paragraph ({para?.Lines.Count})");
if (para != null)
{
    var paraTop = 792 - para.First.Y - 4;
    Click(PagePoint(para.Bounds.Left + 40, paraTop));
    Pump();
    Check(doc.ItemSettings is { KindLabel: "Paragraph on the Page" }, "clicking it picks the whole paragraph");
    // The caret goes where the words were clicked: here, just after "The quick".
    var caretAt = canvas.TypingBoxForCheck is { IsFocused: true } clickedBox ? clickedBox.CaretIndex : (int?)null;
    Check(caretAt is >= 6 and <= 12, $"the caret goes where the words were clicked ({caretAt})");
    var paraEditor = canvas.TypingBoxForCheck;
    if (paraEditor != null)
    {
        paraEditor.CaretIndex = paraEditor.Text?.Length ?? 0;
    }

    window.KeyTextInput(" Then it rests by the water for the afternoon.");
    Pump();
    Shot("20a-paragraph-typing");
    Click(PagePoint(400, 250));
    Pump(600);
    var paraText = doc.Session.TextOf(para);
    Check(paraText.EndsWith("the river. Then it rests by the water for the afternoon.", StringComparison.Ordinal) && doc.Session.Rewraps(para)
        && doc.Session.LinesOf(para).Count == 3,
        $"typing in it changes the paragraph, which rewraps to its width ({doc.Session.LinesOf(para).Count} lines)");
    var paraBefore = doc.Session.BoundsOf(para);
    var paraMid = 792 - (paraBefore.Top + paraBefore.Bottom) / 2;
    Point ParaGrip(double x) { var at = PagePoint(x, paraMid); return new Point(at.X + 9.5, at.Y); }
    DragTo(ParaGrip(paraBefore.Right), ParaGrip(paraBefore.Right - 120));
    Pump(600);
    var paraAfter = doc.Session.BoundsOf(para);
    Check(Math.Abs(paraAfter.Width - (paraBefore.Width - 120)) < 2 && Math.Abs(paraAfter.Top - paraBefore.Top) < 0.5 && doc.Session.LinesOf(para).Count > 4,
        $"its side grip narrows it and the words rewrap under the same top ({paraAfter.Width:0} pt, {doc.Session.LinesOf(para).Count} lines)");
    Shot("20-paragraph");
    doc.Session.Undo.Undo();
    doc.Session.Undo.Undo();
    Pump(600);
    Check(doc.Session.TextOf(para) == para.Text && !doc.Session.Rewraps(para), "undo puts the paragraph back as it was");
}

// Text at an angle: click it and type; the box being typed in is turned with it.
var turnedLine = Wait(doc.Session.TextLinesAsync(0)).FirstOrDefault(l => l.Angle != 0);
Check(turnedLine is { Text: "Turned words" } && Math.Abs(turnedLine.Angle - 45) < 0.5, $"text at 45 degrees reads as a line ({turnedLine?.Text}, {turnedLine?.Angle:0.#})");
if (turnedLine != null)
{
    // A point on the words: a little way along the baseline and up from it.
    var along = 30.0;
    var (ax, ay) = (turnedLine.X + along * 0.7071 - 5 * 0.7071, turnedLine.Y + along * 0.7071 + 5 * 0.7071);
    Click(PagePoint(ax, 792 - ay));
    Pump();
    window.KeyTextInput("Sideways words");
    Pump();
    var turnedEditor = canvas.TypingBoxForCheck;
    Check(turnedEditor?.RenderTransform is Avalonia.Media.RotateTransform { Angle: < -44 and > -46 }, "the box being typed in is turned with the words");
    Shot("20b-turned-typing");
    window.KeyPress(Key.Enter, FinishMods, PhysicalKey.Enter, null);
    Pump(600);
    Check(doc.Session.TextOf(turnedLine) == "Sideways words", $"Enter puts the new words at the same angle ({doc.Session.TextOf(turnedLine)})");
    Shot("20c-turned");
}

// Pages: the Pages tab and the thumbnails add, copy, turn, move and delete pages, and undo puts them back.
var pagesPath = Path.Combine(work, "Pages.pdf");
File.WriteAllBytes(pagesPath, SampleForm("BT /F1 30 Tf 72 700 Td (First) Tj ET"));
WaitTask(model.OpenPathAsync(pagesPath));
doc = model.Current!;
Pump(600);
ribbon.SelectedIndex = 4;
Pump();
var thumbs = window.GetVisualDescendants().OfType<ListBox>().Single(l => l.Name == "Thumbs");
Button RibbonButton(string label) => window.GetVisualDescendants().OfType<Button>()
    .First(b => b.IsEffectivelyVisible && b.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == label));
void WaitPages()
{
    for (var i = 0; i < 100 && doc.IsChangingPages; i++)
    {
        Pump(50);
    }

    Pump(300);
}

Point ThumbPoint(int index, double down = 0.5)
{
    var item = thumbs.ContainerFromIndex(index)!;
    return item.TranslatePoint(new Point(item.Bounds.Width / 2, item.Bounds.Height * down), window)!.Value;
}

string[] PageWords() => [.. Enumerable.Range(0, doc.PageCount).Select(i => Wait(doc.Session.TextLinesAsync(i)).FirstOrDefault()?.Text ?? "")];

doc.Session.Fields.Add(new FormField { Name = "name", Kind = FieldKind.Text, PageIndex = 0, Rect = new PdfRect(72, 600, 300, 620), Value = "Ana" });
Pump();
Click(ThumbPoint(0));
Check(doc.PagesSummary == "Page 1", $"clicking a thumbnail picks its page ({doc.PagesSummary})");
Click(RibbonButton("Duplicate").TranslatePoint(new Point(20, 20), window)!.Value);
WaitPages();
Check(PageWords().SequenceEqual(["First", "First", "Page two"]), $"Duplicate puts a copy straight after ({string.Join(", ", PageWords())})");
Check(doc.PagesSummary == "Page 2", $"the copy is picked ({doc.PagesSummary})");
Check(doc.Session.Fields.Count == 2 && doc.Session.Fields.Any(f => f is { Name: "name2", PageIndex: 1, Value: "Ana" }),
    $"the copy's field is a field of its own ({string.Join(", ", doc.Session.Fields.Select(f => f.Name + " p" + (f.PageIndex + 1)))})");
Click(RibbonButton("Blank Page").TranslatePoint(new Point(20, 20), window)!.Value);
WaitPages();
Check(PageWords().SequenceEqual(["First", "First", "", "Page two"]), $"Blank Page adds an empty page after ({string.Join(", ", PageWords())})");
Click(ThumbPoint(0));
Click(RibbonButton("Right").TranslatePoint(new Point(20, 20), window)!.Value);
WaitPages();
Check(doc.Session.Pages[0].Geometry.Rotate == 90 && doc.Session.Pages[1].Geometry.Rotate == 0, "Rotate Right turns only the picked page");

// Drag the last page's thumbnail to the top.
thumbs.ScrollIntoView(3);
Pump();
DragTo(ThumbPoint(3), ThumbPoint(0, 0.1));
WaitPages();
Check(PageWords().SequenceEqual(["Page two", "First", "First", ""]), $"dragging a thumbnail moves its page ({string.Join(", ", PageWords())})");
Shot("21-pages");

// Pick two with Ctrl-click and delete them with the Delete key; undo brings them back.
// The list's own toggle key: Cmd on a real Mac, but the headless platform may use Ctrl there.
var ctrl = Avalonia.Application.Current?.PlatformSettings?.HotkeyConfiguration.CommandModifiers.HasFlag(KeyModifiers.Meta) == true
    ? RawInputModifiers.Meta
    : RawInputModifiers.Control;
Click(ThumbPoint(1));
Click(ThumbPoint(2), ctrl);
Check(doc.SelectedPages.SequenceEqual([1, 2]) && doc.PagesSummary == "2 pages", $"Ctrl-click picks more pages ({doc.PagesSummary})");
thumbs.Focus();
window.KeyPress(Key.Delete, RawInputModifiers.None, PhysicalKey.Delete, null);
WaitPages();
Check(PageWords().SequenceEqual(["Page two", ""]), $"Delete takes the picked pages out ({string.Join(", ", PageWords())})");
doc.UndoCommand.Execute(null);
WaitPages();
Check(PageWords().SequenceEqual(["Page two", "First", "First", ""]), $"undo puts them back ({string.Join(", ", PageWords())})");
Click(ThumbPoint(0));
Check(!doc.MovePagesUpCommand.CanExecute(null) && doc.MovePagesDownCommand.CanExecute(null), "Move Up can't act on the first page; Move Down can");

// Add Page under the thumbnails always adds at the end; the menus name the page they insert next to.
Check(doc.InsertBeforeLabel == "Insert Blank Page Before Page 1" && doc.InsertAfterLabel == "Insert Blank Page After Page 1",
    $"the menu names where a blank page goes ({doc.InsertAfterLabel})");
var addPage = window.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "AddPageButton");
Check(addPage.IsEffectivelyVisible && addPage.IsEffectivelyEnabled, "Add Page shows under the thumbnails");
Click(addPage.TranslatePoint(new Point(20, 10), window)!.Value);
WaitPages();
Check(doc.PageCount == 5 && PageWords()[^1] == "" && doc.SelectedPages.SequenceEqual([4]), $"Add Page adds a blank page at the end and picks it ({doc.PageCount})");
Shot("21b-add-page");
doc.UndoCommand.Execute(null);
WaitPages();
Click(ThumbPoint(1));
doc.InsertBlankPageBeforeCommand.Execute(null);
WaitPages();
Check(PageWords().SequenceEqual(["Page two", "", "First", "First", ""]), $"Insert Before puts the blank page in front ({string.Join(", ", PageWords())})");
doc.UndoCommand.Execute(null);
WaitPages();
Click(ThumbPoint(0));

// PDFs dropped on the thumbnails go in where they land; dropped anywhere else, they open.
var alpha = Path.Combine(work, "Alpha.pdf");
var bravo = Path.Combine(work, "Bravo.pdf");
File.WriteAllBytes(alpha, SampleForm("BT /F1 22 Tf 72 720 Td (Alpha) Tj ET"));
File.WriteAllBytes(bravo, SampleForm("BT /F1 22 Tf 72 720 Td (Bravo) Tj ET"));
var wordsBeforeDrop = PageWords();
var secondThumb = thumbs.ContainerFromIndex(1)!;
WaitTask(window.DropFilesAsync([alpha], secondThumb.TranslatePoint(new Point(secondThumb.Bounds.Width / 2, 3), thumbs)!.Value));
WaitPages();
var wordsAfterDrop = PageWords();
Check(wordsAfterDrop.Length == wordsBeforeDrop.Length + 2 && wordsAfterDrop[0] == wordsBeforeDrop[0] && wordsAfterDrop[1] == "Alpha" && wordsAfterDrop[2] == "Page two",
    $"a PDF dropped between the first two thumbnails goes in there ({string.Join(", ", wordsAfterDrop)})");
doc.UndoCommand.Execute(null);
WaitPages();
Check(PageWords().SequenceEqual(wordsBeforeDrop), "undo takes the dropped pages out");
var openBeforeDrop = model.Documents.Count;
WaitTask(window.DropFilesAsync([bravo], new Point(-40, -40)));
Pump(800);
Check(model.Documents.Count == openBeforeDrop + 1 && model.Current!.Session.Path == bravo && doc.PageCount == wordsBeforeDrop.Length,
    "a PDF dropped away from the thumbnails opens in its own tab");
WaitTask(model.CloseAsync(model.Current!));
model.Current = doc;
Pump(600);

// Combine Files: the files in the order set, joined into one new unsaved document.
var combining = window.AskCombineAsync([alpha, bravo]);
Pump(600);
var combineDialog = window.OwnedWindows.LastOrDefault();
var combineList = combineDialog?.GetVisualDescendants().OfType<ListBox>().FirstOrDefault(l => l.Name == "CombineList");
Button? CombineButton(string name) => combineDialog?.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => b.Name == name);
Check(combineList != null && CombineButton("CombineOk")?.IsEnabled == true && CombineButton("CombineUp")?.IsEnabled == false,
    "Combine Files lists the picked files; Combine is on, Move Up waits for a pick");
if (combineList != null)
{
    combineList.SelectedIndex = 1;
    Pump();
    CombineButton("CombineUp")!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
    Pump();
    Check(combineList.Items.Cast<string>().SequenceEqual([bravo, alpha]) && CombineButton("CombineUp")!.IsEnabled == false && CombineButton("CombineDown")!.IsEnabled,
        "Move Up puts Bravo first, and Move Up turns off at the top");
    Shot("21c-combine-files", combineDialog);
    CombineButton("CombineOk")!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
}

var combineOrder = Wait(combining);
Check(combineOrder != null && combineOrder.SequenceEqual([bravo, alpha]), "Combine returns the files in the order set");
var alphaBytes = File.ReadAllBytes(alpha);
WaitTask(model.CombineAsync(combineOrder ?? []));
Pump(800);
var combined = model.Current!;
var combinedWords = Enumerable.Range(0, combined.PageCount).Select(i => Wait(combined.Session.TextLinesAsync(i)).FirstOrDefault()?.Text ?? "").ToArray();
Check(combined != doc && combined.Session.Path == null && combined.Session.DisplayName == "Combined.pdf"
    && combinedWords.SequenceEqual(["Bravo", "Page two", "Alpha", "Page two"]) && File.ReadAllBytes(alpha).SequenceEqual(alphaBytes),
    $"the new document holds both files in that order, and the files are untouched ({string.Join(", ", combinedWords)})");
Shot("21d-combined");
model.Current = doc;
Pump(600);
thumbs.Selection.Clear();
thumbs.ScrollIntoView(0);
Pump(600);
Click(ThumbPoint(0));
Check(doc.SelectedPages.SequenceEqual([0]), $"back on the first document, one click picks one page ({string.Join(",", doc.SelectedPages)})");

// Bookmarks: the left panel's second list. Add names a bookmark after the words at the top of
// the view and lets the name be typed over; a click goes to it.
Click(window.GetVisualDescendants().OfType<ToggleButton>().First(t => t.Name == "BookmarksTab").TranslatePoint(new Point(10, 10), window)!.Value);
Check(doc.ShowingBookmarks && !doc.HasBookmarks, "the Bookmarks tab shows the bookmarks, none yet");
var bookmarkPanel = window.GetVisualDescendants().OfType<TreeView>().Single(t => t.Name == "BookmarkTree").FindAncestorOfType<DockPanel>()!;
Point PanelButton(string label) => bookmarkPanel.GetVisualDescendants().OfType<Button>()
    .First(b => b.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == label)).TranslatePoint(new Point(10, 10), window)!.Value;
doc.GoToPage(1);
Pump(600);
Click(PanelButton("Add"));
Pump(600);
Check(doc.SelectedBookmark is { Title: "First", IsEditing: true }, $"Add names the bookmark after the words in view ({doc.SelectedBookmark?.Title})");
window.KeyTextInput("Chapter One");
window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
Pump();
Check(doc.Session.Outline is [{ Title: "Chapter One", PageIndex: 1 }], $"typing renames it ({string.Join(", ", doc.Session.Outline.Select(b => b.Title))})");
doc.GoToPage(0);
Pump(600);
Click(PanelButton("Add"));
Pump(600);
window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
Pump();
Click(PanelButton("Move Up"));
Check(doc.Session.Outline.Select(b => b.Title).SequenceEqual(["Page two", "Chapter One"]), $"Move Up moves it ({string.Join(", ", doc.Session.Outline.Select(b => b.Title))})");
doc.SelectedBookmark = doc.Bookmarks[1];
Click(PanelButton("Indent"));
Check(doc.Session.Outline is [{ Title: "Page two", Children: [{ Title: "Chapter One" }] }], "Indent puts it under the one above");
Pump();
var chapter = window.GetVisualDescendants().OfType<TextBlock>().First(t => t.Text == "Chapter One" && t.IsEffectivelyVisible);
Click(chapter.TranslatePoint(new Point(5, 5), window)!.Value);
Pump(600);
Check(doc.CurrentPage == 2, $"clicking a bookmark goes to its page ({doc.CurrentPage})");
Shot("23-bookmarks");
doc.ShowLeftPanelCommand.Execute(LeftPanel.Pages);
Pump();

// Header and Footer: six places for words; Insert puts a page number where the typing is.
var addedBefore = doc.Session.Added.Count;
var stamping = model.AddHeaderFooterCommand.ExecuteAsync(null);
Pump(600);
var hfDialog = window.OwnedWindows.LastOrDefault();
var hfSlots = hfDialog?.GetVisualDescendants().OfType<TextBox>().Where(t => t.FindAncestorOfType<NumericUpDown>() == null).ToList() ?? [];
Check(hfSlots.Count >= 6 && hfSlots[4].Text == "Page {page} of {pages}", "Header and Footer starts with a page number in the footer");
if (hfDialog != null && hfSlots.Count >= 6)
{
    hfSlots[0].Focus();
    hfSlots[0].Text = "Draft ";
    hfSlots[0].CaretIndex = 6;
    Pump();
    var dateButton = hfDialog.GetVisualDescendants().OfType<Button>().First(b => b.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == "Date"));
    dateButton.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
    Pump();
    Check(hfSlots[0].Text == "Draft {date}", $"Insert puts the token where the typing is ({hfSlots[0].Text})");
    var hfFrame = hfDialog.CaptureRenderedFrame();
#pragma warning disable CS0618
    hfFrame?.Save(Path.Combine(output, "22a-header-footer.png"));
#pragma warning restore CS0618
    hfDialog.GetVisualDescendants().OfType<Button>().First(b => b.IsDefault).RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
}

WaitTask(stamping);
Pump(600);
Check(doc.Session.Added.Count - addedBefore == 6, $"the header and footer go on every upright page, the turned one left out ({doc.Session.Added.Count - addedBefore} added; {model.Status})");
Shot("22b-header-footer");

// Watermark and Background: the questions add them to every page; Remove can act once there is one.
Check(!doc.RemoveWatermarksCommand.CanExecute(null), "Remove can't act while there is no watermark");
var marking = model.AddWatermarkCommand.ExecuteAsync(null);
Pump(600);
var wmDialog = window.OwnedWindows.LastOrDefault();
var wmText = wmDialog?.GetVisualDescendants().OfType<TextBox>().FirstOrDefault(t => t.FindAncestorOfType<NumericUpDown>() == null && t.IsEffectivelyVisible);
Check(wmText?.Text == "CONFIDENTIAL", $"Watermark starts with CONFIDENTIAL ({wmText?.Text})");
if (wmDialog != null && wmText != null)
{
    wmText.Text = "DRAFT";
    Pump();
    var wmFrame = wmDialog.CaptureRenderedFrame();
#pragma warning disable CS0618
    wmFrame?.Save(Path.Combine(output, "22c-watermark.png"));
#pragma warning restore CS0618
    wmDialog.GetVisualDescendants().OfType<Button>().First(b => b.IsDefault).RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
}

WaitTask(marking);
Pump(800);
Check(model.Status == "Added a watermark to 4 pages." && doc.RemoveWatermarksCommand.CanExecute(null), $"the watermark goes on every page and Remove can act ({model.Status})");
var backing = model.AddBackgroundCommand.ExecuteAsync(null);
Pump(600);
var bgDialog = window.OwnedWindows.LastOrDefault();
if (bgDialog != null)
{
    var bgFrame = bgDialog.CaptureRenderedFrame();
#pragma warning disable CS0618
    bgFrame?.Save(Path.Combine(output, "22d-background.png"));
#pragma warning restore CS0618
    bgDialog.GetVisualDescendants().OfType<Button>().First(b => b.IsDefault).RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
}

WaitTask(backing);
Pump(800);
Check(model.Status == "Added a background to 4 pages.", $"the background goes on every page ({model.Status})");
// The thumbnails draw the pages again: the first one's corner is the background's colour now.
// Only thumbnails in view are drawn, so show the first; drawing is in the background, so wait
// for it (at most 10 seconds, for slow machines).
var thumbList = window.GetVisualDescendants().OfType<ListBox>().First(l => l.Name == "Thumbs");
thumbList.ScrollIntoView(0);
var thumbCorner = 0xFFFFFFu;
for (var tries = 0; tries < 50 && thumbCorner == 0xFFFFFF; tries++)
{
    Pump(200);
    thumbCorner = model.Current!.Thumbnails.GetValueOrDefault(0) is Avalonia.Media.Imaging.WriteableBitmap thumbBitmap ? CornerPixel(thumbBitmap) : 0xFFFFFFu;
}

var thumbZero = thumbList.GetVisualDescendants().OfType<PDFinium.App.Controls.PageThumbnail>().FirstOrDefault(t => t.PageIndex == 0);
Check(thumbCorner != 0xFFFFFF,
    $"the thumbnails show the background straight away (corner {thumbCorner:X6}; drawn {model.Current!.Thumbnails.ContainsKey(0)}, old kept {model.Current!.StaleThumbnails.ContainsKey(0)}, first thumbnail shown {thumbZero?.IsEffectivelyVisible})");
Shot("22e-watermark-on-page");

static uint CornerPixel(Avalonia.Media.Imaging.WriteableBitmap bitmap)
{
    using var frame = bitmap.Lock();
    var bgra = new byte[4];
    System.Runtime.InteropServices.Marshal.Copy(frame.Address + 4 * frame.RowBytes + 16, bgra, 0, 4);
    return (uint)(bgra[2] << 16 | bgra[1] << 8 | bgra[0]);
}

// Redaction: Area marks a drag; Apply asks first, then the words under the mark are gone.
ribbon.SelectedIndex = 5; // Protect.
doc.GoToPage(0);
Pump(600);
Check(!doc.ApplyRedactionsCommand.CanExecute(null), "Apply can't act before anything is marked");
doc.SetToolCommand.Execute(EditorTool.RedactArea);
DragTo(PagePoint(60, 62), PagePoint(260, 106));
Pump();
Check(doc.Session.RedactionMarks is [{ PageIndex: 0 }] && doc.ApplyRedactionsCommand.CanExecute(null), $"dragging with Area marks the page ({doc.Session.RedactionMarks.Count} marks)");
Shot("22f-redaction-marked");
var redacting = doc.ApplyRedactionsCommand.ExecuteAsync(null);
Pump(600);
var redactDialog = window.OwnedWindows.LastOrDefault();
var redactButton = redactDialog?.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => b.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == "Redact") || b.Content as string == "Redact");
Check(redactButton != null, "Apply asks before redacting");
redactButton?.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
WaitTask(redacting);
Pump(800);
var redactedWords = Wait(doc.Session.TextLinesAsync(0)).Select(l => l.Text.Trim()).ToList();
Check(!redactedWords.Contains("Page two") && doc.Session.RedactionMarks.Count == 0, $"the words under the mark are gone ({string.Join(", ", redactedWords)}; {model.Status})");
Shot("22g-redacted");
doc.SetToolCommand.Execute(EditorTool.Select);
ribbon.SelectedIndex = 4;
Pump();

// Attachments: the Files list beside Pages and Bookmarks; Properties edits the title and author.
doc.Session.Attach("totals.csv", System.Text.Encoding.UTF8.GetBytes("name,amount;A,1"));
doc.ShowLeftPanelCommand.Execute(LeftPanel.Attachments);
Pump();
var attachmentList = window.FindControl<ListBox>("AttachmentList");
Check(attachmentList is { IsEffectivelyVisible: true, ItemCount: 1 } && !doc.SaveAttachmentCommand.CanExecute(null), "the Files list shows the attached file, and Save Copy waits for a pick");
doc.SelectedAttachment = doc.AttachmentItems[0];
Pump();
Check(doc.SaveAttachmentCommand.CanExecute(null) && doc.OpenAttachmentCommand.CanExecute(null) && doc.DeleteAttachmentCommand.CanExecute(null), "picking the file lets Save Copy, Open and Delete act");
Shot("22h-attachments");
ribbon.SelectedIndex = 0;
var asking = model.PropertiesCommand.ExecuteAsync(null);
Pump(600);
var propertiesDialog = window.OwnedWindows.LastOrDefault();
var titleBox = propertiesDialog?.GetVisualDescendants().OfType<TextBox>().FirstOrDefault();
Check(titleBox != null, "Properties opens");
if (titleBox != null)
{
    titleBox.Text = "Four Pages";
    propertiesDialog!.GetVisualDescendants().OfType<Button>().First(b => b.IsDefault).RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
}

WaitTask(asking);
Pump();
Check(doc.Session.Info.Title == "Four Pages" && doc.Session.HasInfoChanges, "Properties changes the title");
doc.Session.Undo.Undo();
doc.Session.Undo.Undo();
Pump();
Check(doc.Session.Attachments.Count == 0 && doc.Session.Info.Title != "Four Pages", "undo takes back the title and the attachment");
doc.ShowLeftPanelCommand.Execute(LeftPanel.Pages);
ribbon.SelectedIndex = 4;
Pump();

// Password: the dialog checks the passwords match before Protect can act, and the protection waits for Save.
ribbon.SelectedIndex = 5;
var protecting = model.SetPasswordCommand.ExecuteAsync(null);
Pump(600);
var protectDialog = window.OwnedWindows.LastOrDefault();
var protectBoxes = protectDialog?.GetVisualDescendants().OfType<CheckBox>().ToList() ?? [];
var secrets = protectDialog?.GetVisualDescendants().OfType<TextBox>().ToList() ?? [];
var protectButton = protectDialog?.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => b.IsDefault);
Check(protectBoxes.Count >= 2 && secrets.Count == 4 && protectButton != null, "Password opens its dialog");
if (protectDialog != null && protectButton != null)
{
    protectBoxes[0].IsChecked = true;
    secrets[0].Text = "open sesame";
    secrets[1].Text = "open sesamE";
    Pump();
    Check(!protectButton.IsEnabled, "Protect waits while the two passwords differ");
    Shot("22i-password-mismatch", protectDialog);
    secrets[1].Text = "open sesame";
    Pump();
    Check(protectButton.IsEnabled, "matching passwords let Protect act");
    protectButton.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
}

WaitTask(protecting);
Pump();
Check(doc.Session.PendingProtection is { OpenPassword: "open sesame" } && doc.Session.Protection.Pending, "the password waits for Save");
Shot("22j-password-pending");
doc.Session.Undo.Undo();
Pump();
Check(!doc.Session.HasProtectionChanges, "undo takes back the password");
ribbon.SelectedIndex = 4;
Pump();

// Save Smaller: medium pictures picked to start; Cancel saves nothing.
ribbon.SelectedIndex = 0;
Pump();
Shot("22k-file-tab");
var shrinking = model.SaveSmallerCommand.ExecuteAsync(null);
Pump(600);
var shrinkDialog = window.OwnedWindows.LastOrDefault();
var shrinkChoices = shrinkDialog?.GetVisualDescendants().OfType<RadioButton>().ToList() ?? [];
Check(shrinkChoices.Count == 5 && shrinkChoices[2].IsChecked == true, "Save Smaller offers five choices (the last a size to fit under), medium picked");
if (shrinkDialog != null)
{
    Shot("22l-save-smaller", shrinkDialog);
    shrinkDialog.GetVisualDescendants().OfType<Button>().First(b => b.IsCancel).RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
}

WaitTask(shrinking);
ribbon.SelectedIndex = 4;
Pump();

// Flatten: a filled-in field becomes page text; undo brings the field back.
doc.Session.Fields.Add(new PDFinium.Core.Forms.FormField { Name = "flatme", Kind = PDFinium.Core.Forms.FieldKind.Text, PageIndex = 1, Rect = new PdfRect(72, 400, 300, 424), Value = "Flattened words" });
Pump();
ribbon.SelectedIndex = 5;
Pump();
Check(doc.CanFlatten, "Flatten can act once there is a field");
var fieldsBeforeFlatten = doc.Session.Fields.Count;
var flattening = model.FlattenCommand.ExecuteAsync(null);
Pump(600);
var flattenDialog = window.OwnedWindows.LastOrDefault();
var flattenBoxes = flattenDialog?.GetVisualDescendants().OfType<CheckBox>().ToList() ?? [];
Check(flattenBoxes.Count == 2 && flattenBoxes[0].IsChecked == true, "Flatten asks which: fields picked");
if (flattenDialog != null)
{
    Shot("22m-flatten", flattenDialog);
    flattenDialog.GetVisualDescendants().OfType<Button>().First(b => b.IsDefault).RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
}

WaitTask(flattening, 60);
Pump(800);
var flatWords = Wait(doc.Session.TextLinesAsync(1)).Select(l => l.Text.Trim()).ToList();
Check(doc.Session.Fields.Count == 0 && flatWords.Contains("Flattened words"), $"the field's value is page text now ({string.Join(", ", flatWords)}; {model.Status})");
var undoName = doc.Session.Undo.UndoName;
doc.Session.Undo.Undo();
for (var i = 0; i < 50 && doc.Session.Fields.Count != fieldsBeforeFlatten; i++)
{
    Pump(200);
}

Check(doc.Session.Fields.Count == fieldsBeforeFlatten, $"undo brings the fields back ({undoName}; {doc.Session.Fields.Count} fields)");
doc.Session.Fields.Remove(doc.Session.Fields.First(f => f.Name == "flatme"));
Pump();

// Save as Pictures: PNG at 150 dots per inch to start; Cancel saves nothing.
ribbon.SelectedIndex = 0;
var exporting = model.ExportPicturesCommand.ExecuteAsync(null);
Pump(600);
var exportDialog = window.OwnedWindows.LastOrDefault();
var exportRadios = exportDialog?.GetVisualDescendants().OfType<RadioButton>().ToList() ?? [];
Check(exportRadios.Count >= 7 && exportRadios[0].IsChecked == true && exportRadios[3].IsChecked == true, "Save as Pictures starts on PNG at 150 dots per inch");
if (exportDialog != null)
{
    Shot("22n-save-as-pictures", exportDialog);
    exportDialog.GetVisualDescendants().OfType<Button>().First(b => b.IsCancel).RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
}

WaitTask(exporting);
Shot("22o-file-tab-output");

// Sanitize: every choice starts ticked; Cancel saves nothing.
var sanitizing = model.SanitizeCommand.ExecuteAsync(null);
Pump(600);
var sanitizeDialog = window.OwnedWindows.LastOrDefault();
var sanitizeBoxes = sanitizeDialog?.GetVisualDescendants().OfType<CheckBox>().ToList() ?? [];
Check(sanitizeBoxes.Count == 4 && sanitizeBoxes.All(b => b.IsChecked == true), "Sanitize starts with every choice ticked");
if (sanitizeDialog != null)
{
    Shot("22u-sanitize", sanitizeDialog);
    sanitizeDialog.GetVisualDescendants().OfType<Button>().First(b => b.IsCancel).RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
}

WaitTask(sanitizing);

// Find and Mark: patterns start ticked; Cancel marks nothing.
var finding = model.FindAndMarkCommand.ExecuteAsync(null);
Pump(600);
var findDialog = window.OwnedWindows.LastOrDefault();
var findBoxes = findDialog?.GetVisualDescendants().OfType<CheckBox>().ToList() ?? [];
Check(findBoxes.Count == 4 && findBoxes.All(b => b.IsChecked == true), "Find and Mark starts with every pattern ticked");
if (findDialog != null)
{
    Shot("22v-find-and-mark", findDialog);
    findDialog.GetVisualDescendants().OfType<Button>().First(b => b.IsCancel).RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
}

WaitTask(finding);

// Fill Copies: the Forms tab button is on for a form; the dialog pairs columns with fields.
var fillNames = doc.Session.Fields.Where(f => f.Kind != PDFinium.Core.Forms.FieldKind.Signature).Select(f => f.Name).Distinct().ToList();
Check(fillNames.Count > 0 && doc.CanFillCopies, $"Fill Copies is on for a form ({fillNames.Count} fields)");
var sheet = new PDFinium.Core.Data.SheetData([.. fillNames, "Unused"], [[.. fillNames.Select(n => "Value for " + n), "x"], [.. fillNames.Select(_ => ""), ""]]);
var fillMatches = doc.Session.MatchColumns(sheet.Columns);
Check(fillMatches.Count == fillNames.Count, $"each heading named after a field fills it ({fillMatches.Count} of {fillNames.Count})");
var askingFill = PDFinium.App.Views.OutputDialogs.AskFillCopiesAsync(window, "people.csv", sheet, fillMatches, []);
Pump(600);
var fillDialog = window.OwnedWindows.LastOrDefault();
if (fillDialog != null)
{
    Shot("22w-fill-copies", fillDialog);
    fillDialog.GetVisualDescendants().OfType<Button>().First(b => b.IsCancel).RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
}

WaitTask(askingFill);

// Split: Every Page to start; the label choice needs a label.
var splitting = model.SplitPagesCommand.ExecuteAsync(null);
Pump(600);
var splitDialog = window.OwnedWindows.LastOrDefault();
var splitRadios = splitDialog?.GetVisualDescendants().OfType<RadioButton>().ToList() ?? [];
Check(splitRadios.Count == 4 && splitRadios[0].IsChecked == true, "Split offers four ways, Every Page first");
if (splitDialog != null)
{
    splitRadios[3].IsChecked = true;
    Pump();
    var splitOk = splitDialog.GetVisualDescendants().OfType<Button>().First(b => b.IsDefault);
    Check(!splitOk.IsEnabled, "Split by label waits for a label");
    splitRadios[0].IsChecked = true;
    Pump();
    Shot("22x-split", splitDialog);
    splitDialog.GetVisualDescendants().OfType<Button>().First(b => b.IsCancel).RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
}

WaitTask(splitting);

// Recognize Text: beside Find, asks which pages, and says what it does.
ribbon.SelectedIndex = 1;
Pump();
var ocrButton = window.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => b.Command == model.RecognizeTextCommand);
Check(ocrButton is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true }, "Home > Find has Recognize Text");
var recognizing = model.RecognizeTextCommand.ExecuteAsync(null);
Pump(600);
var ocrDialog = window.OwnedWindows.LastOrDefault();
var ocrRadios = ocrDialog?.GetVisualDescendants().OfType<RadioButton>().Where(r => r.IsVisible).ToList() ?? [];
Check(ocrRadios.Count >= 2 && ocrRadios[0].IsChecked == true, "Recognize Text asks which pages, all of them first");
if (ocrDialog != null)
{
    Shot("22y-recognize-text", ocrDialog);
    ocrDialog.GetVisualDescendants().OfType<Button>().First(b => b.IsCancel).RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
}

WaitTask(recognizing);

// The OCR engine itself loads and reads a page, started from a folder other than the app's
// (dotnet run starts here in the project folder, as a double-clicked app starts elsewhere).
var ocrFile = Path.Combine(work, "ocr.pdf");
File.WriteAllBytes(ocrFile, SampleForm());
var ocrSession = Wait(PDFinium.Core.DocumentSession.OpenAsync(ocrFile));
PDFinium.Core.OcrReport? ocrReport = null;
string? ocrError = null;
try
{
    ocrReport = Wait(ocrSession.RecognizeTextAsync([1], null, CancellationToken.None));
}
catch (InvalidOperationException e)
{
    ocrError = e.Message;
}

Check(ocrReport is { Pages: 1 } && Environment.CurrentDirectory.TrimEnd(Path.DirectorySeparatorChar) != AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar),
    $"OCR runs when the app starts outside its own folder ({ocrError ?? $"{ocrReport?.Words} words"})");
WaitTask(ocrSession.DisposeAsync().AsTask());

// Through the command: once it ends, the status bar says what it did, not a late "page 2 of 2…".
var beforeOcr = model.Current;
WaitTask(model.OpenPathAsync(ocrFile));
Pump(600);
var ocrDoc = model.Current!;
var runOcr = model.RecognizeTextCommand.ExecuteAsync(null);
Pump(600);
if (window.OwnedWindows.LastOrDefault() is { } ocrAsk)
{
    ocrAsk.GetVisualDescendants().OfType<Button>().First(b => b.IsDefault).RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
}

WaitTask(runOcr);
Pump(400);
Check(model.Status.StartsWith("Recognized", StringComparison.Ordinal) || model.Status.StartsWith("Found no words", StringComparison.Ordinal),
    $"after Recognize Text the status bar gives the result ({model.Status})");
ocrDoc.Session.Undo.Undo();
WaitTask(model.CloseAsync(ocrDoc));
model.Current = beforeOcr;
Pump();

// Digital Signature: beside Sign; the dialog signs only once a certificate is chosen.
var certButton = window.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => b.Command == model.SignWithCertificateCommand);
Check(certButton is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true }, "Home > Sign has Digital Signature");
var askingCert = PDFinium.App.Views.OutputDialogs.AskCertificateSignAsync(window, ["Pat Example (from Example CA, until 12/31/2027)"], ["Approval"], 0, true);
Pump(600);
var certDialog = window.OwnedWindows.LastOrDefault();
if (certDialog != null)
{
    var certOk = certDialog.GetVisualDescendants().OfType<Button>().First(b => b.IsDefault);
    Check(certOk.IsEnabled, "a certificate on this computer can sign straight away");
    var fileRadio = certDialog.GetVisualDescendants().OfType<RadioButton>().First(r => (r.Content as string ?? "").StartsWith("A Certificate File", StringComparison.Ordinal));
    fileRadio.IsChecked = true;
    Pump();
    Check(!certOk.IsEnabled, "a certificate file needs a file chosen first");
    certDialog.GetVisualDescendants().OfType<RadioButton>().First().IsChecked = true;
    Pump();
    Shot("22z-digital-signature", certDialog);
    certDialog.GetVisualDescendants().OfType<Button>().First(b => b.IsCancel).RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
}

WaitTask(askingCert);

// The Signatures tab on a signed file: the signature, and that it holds.
var signedFile = Path.Combine(work, "signed.pdf");
File.WriteAllBytes(signedFile, SampleForm());
using (var key = System.Security.Cryptography.RSA.Create(2048))
using (var selfMade = new System.Security.Cryptography.X509Certificates.CertificateRequest("CN=Pat Example", key,
    System.Security.Cryptography.HashAlgorithmName.SHA256, System.Security.Cryptography.RSASignaturePadding.Pkcs1).CreateSelfSigned(DateTimeOffset.Now.AddDays(-1), DateTimeOffset.Now.AddDays(1)))
{
    var toSign = Wait(PDFinium.Core.DocumentSession.OpenAsync(signedFile));
    WaitTask(toSign.SignWithCertificateAsync(new PDFinium.Core.Signatures.SignRequest(selfMade,
        new PDFinium.Core.Signatures.SignPlacement.OnPage(0, new PdfRect(340, 60, 560, 120))) { Reason = "Approved" }));
    WaitTask(toSign.DisposeAsync().AsTask());
}

var beforeSigned = model.Current;
WaitTask(model.OpenPathAsync(signedFile));
Pump(800);
var signedDoc = model.Current!;
signedDoc.LeftPanel = LeftPanel.Signatures;
Pump(600);
Check(signedDoc.SignatureItems.Count == 1 && signedDoc.SignatureItems[0].Check.Intact && signedDoc.SignatureItems[0].Signer == "Pat Example",
    $"the Signatures tab lists the signature as intact ({signedDoc.SignatureItems.Count})");
Check(window.FindControl<ToggleButton>("SignaturesTab") is { IsEffectivelyVisible: true, IsChecked: true }, "the Signatures tab is shown");
Shot("22z2-signatures-panel");
WaitTask(model.CloseAsync(signedDoc));
model.Current = beforeSigned;
Pump();

// To Word: the button is there, and the document converts (opened in Word separately).
ribbon.SelectedIndex = 0;
Pump();
var wordButton = window.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => b.Command == model.SaveAsWordCommand);
Check(wordButton is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true }, "File > Output has To Word");
var wordFile = Path.Combine(output, "converted.docx");
doc.Session.AddPicture(2, new PDFinium.Core.Annotations.ImageData(2, 2, [200, 40, 40, 255, 40, 200, 40, 255, 40, 40, 200, 255, 240, 240, 40, 255], null), new PdfRect(72, 300, 272, 400));
var wordResult = Wait(doc.Session.SaveAsWordAsync(wordFile));
var wordPages = Wait(doc.Session.SaveAsWordAsync(Path.Combine(output, "converted-page-3.docx"), [2]));
Check(wordPages.Pages == 1 && wordPages.Pictures == 1, $"one page converts on its own ({wordPages})");
doc.Session.Undo.Undo();
Pump();
Check(wordResult.Pages == doc.PageCount && wordResult.Pictures == 1 && new FileInfo(wordFile).Length > 1000, $"the document converts to Word ({wordResult})");
Shot("22t-file-tab-to-word");

// Sign: type a name, place it, and keep it; it comes back as a kept signature, and signs a field.
ribbon.SelectedIndex = 1;
Pump();
var commentsBeforeSign = doc.Session.Comments.Count;
var signing = model.SignCommand.ExecuteAsync(null);
Pump(600);
var signDialog = window.OwnedWindows.LastOrDefault();
Check(signDialog != null, "Sign opens its dialog");
if (signDialog != null)
{
    var signName = signDialog.GetVisualDescendants().OfType<TextBox>().First();
    signName.Text = "Ada Lovelace";
    var place = signDialog.GetVisualDescendants().OfType<Button>().First(b => b.IsDefault);
    for (var i = 0; i < 30 && !place.IsEnabled; i++)
    {
        Pump(100);
    }

    var typedList = signDialog.GetVisualDescendants().OfType<ListBox>().First();
    Check(place.IsEnabled, $"a typed name can be placed (tab {signDialog.GetVisualDescendants().OfType<TabControl>().First().SelectedIndex}, font {typedList.SelectedIndex})");
    Shot("22p-sign-type", signDialog);
    var signTabs = signDialog.GetVisualDescendants().OfType<TabControl>().First();
    signTabs.SelectedIndex = 1;
    Pump(300);
    Check(!place.IsEnabled, "an empty pad can't be placed");
    var pad = signDialog.GetVisualDescendants().OfType<PDFinium.App.Views.InkPad>().First();
    pad.AddStroke([new(40, 120), new(80, 60), new(120, 120), new(160, 60), new(200, 110), new(260, 90)]);
    Pump(300);
    Check(place.IsEnabled, "a drawn signature can be placed");
    Shot("22q-sign-draw", signDialog);
    signTabs.SelectedIndex = 0;
    Pump(300);
    place.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
}

WaitTask(signing);
Pump(400);
var placed = doc.Session.Comments.Count == commentsBeforeSign + 1 ? doc.Session.Comments[^1] : null;
Check(placed is { Kind: PDFinium.Core.Annotations.CommentKind.Image } && placed.Rect.Right - placed.Rect.Left <= 181, $"the signature is placed as a picture about 2.5 inches wide ({placed?.Rect})");
var kept = Directory.GetFiles(Path.Combine(AppPaths.Root, "Signatures"), "*.png").Length;
Check(kept == 1, $"the signature is kept on this computer ({kept})");
Shot("22r-signed");

var signField = new PDFinium.Core.Forms.FormField { Name = "signhere", Kind = PDFinium.Core.Forms.FieldKind.Signature, PageIndex = 0, Rect = new PdfRect(300, 500, 480, 540) };
doc.Session.Fields.Add(signField);
Pump();
// Clicking the field, as someone filling the form would, asks for the signature.
ribbon.SelectedIndex = 0;
doc.SetToolCommand.Execute(EditorTool.Select);
Pump(300);
var ownedBefore = window.OwnedWindows.Count;
Click(canvas.TranslatePoint(canvas.FieldViewRectForCheck(signField).Center, window)!.Value);
Pump(600);
Check(window.OwnedWindows.Count == ownedBefore + 1, $"clicking a signature field off the Forms tab asks for a signature ({ownedBefore} -> {window.OwnedWindows.Count}, tab {ribbon.SelectedIndex}, fill {doc.FieldsFill})");
window.OwnedWindows.LastOrDefault()?.Close();
Pump(400);
var commentsBeforeField = doc.Session.Comments.Count;
var fieldSigning = doc.SignField!(signField);
Pump(600);
var keptDialog = window.OwnedWindows.LastOrDefault();
var keptButton = keptDialog?.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => b.Content is Image);
Check(keptButton != null, "the kept signature is offered");
if (keptDialog != null)
{
    Shot("22s-sign-kept", keptDialog);
    keptButton?.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
}

WaitTask(fieldSigning);
Pump(400);
Check(signField.SignatureImage != null && doc.Session.Comments.Count == commentsBeforeField,
    $"signing a field puts the signature in the field, not loose on the page ({doc.Session.Comments.Count - commentsBeforeField} pictures added)");
Shot("22t-signed-field");
doc.UndoCommand.Execute(null);
Pump();
Check(signField.SignatureImage == null, "undo takes the field's signature away");
doc.Session.Comments.Remove(placed!);
doc.Session.Fields.Remove(signField);
Pump();
ribbon.SelectedIndex = 4;
Pump();

// Page Size: the question fills in the page's size; A4 with scaling makes the page A4.
Click(ThumbPoint(2));
var sizing = model.ResizePagesCommand.ExecuteAsync(null);
Pump(600);
var sizeDialog = window.OwnedWindows.LastOrDefault();
var sizeBoxes = sizeDialog?.GetVisualDescendants().OfType<NumericUpDown>().ToList() ?? [];
Check(sizeBoxes.Count == 2 && sizeBoxes[0].Value == 8.5m && sizeBoxes[1].Value == 11m, $"Page Size starts from the page's size ({string.Join(" x ", sizeBoxes.Select(b => b.Value))})");
var paperBox = sizeDialog?.GetVisualDescendants().OfType<ComboBox>().FirstOrDefault();
if (sizeDialog != null && paperBox != null)
{
    Check(paperBox.SelectedIndex == 0, "Letter is picked for a Letter page");
    paperBox.SelectedIndex = 4;
    Pump();
    var sizeFrame = sizeDialog.CaptureRenderedFrame();
#pragma warning disable CS0618
    sizeFrame?.Save(Path.Combine(output, "22-page-size.png"));
#pragma warning restore CS0618
    var apply = sizeDialog.GetVisualDescendants().OfType<Button>().First(b => b.IsDefault);
    apply.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
}

WaitTask(sizing);
WaitPages();
var a4 = doc.Session.Pages[2].Geometry;
Check(Math.Abs(a4.Width - 595.3) < 1 && Math.Abs(a4.Height - 841.9) < 1, $"Apply makes the page A4 ({a4.Width:0.#} x {a4.Height:0.#})");

WaitTask(model.SaveCommand.ExecuteAsync(null));
var pagesSaved = Wait(PDFinium.Core.DocumentSession.OpenAsync(pagesPath));
Check(pagesSaved.Pages.Count == 4 && pagesSaved.Pages[1].Geometry.Rotate == 90, "the changed pages are saved");
Check(Wait(pagesSaved.TextLinesAsync(0)).Any(l => l.Text.Trim() == "Page 1 of 4"), "the page numbers are saved");
Check(pagesSaved.Outline is [{ Title: "Page two", PageIndex: 0, Children: [{ Title: "Chapter One", PageIndex: 1 }] }], "the bookmarks are saved");
var savedMarks = Wait(PDFinium.Pdfium.PdfiumDocument.FindArtifactsAsync(File.ReadAllBytes(pagesPath)));
Check(savedMarks.Count(a => a.Subtype == "Watermark") == 4 && savedMarks.Count(a => a.Type == "Background") == 4, $"the watermarks and backgrounds are saved, marked as such ({savedMarks.Count})");
Check(Wait(pagesSaved.TextLinesAsync(0)).Any(l => l.Text.Trim() == "DRAFT"), "the watermark's words are saved");
WaitTask(pagesSaved.DisposeAsync().AsTask());

// Draw: freehand ink as comments on the Comment tab, or into the page on the Home tab, with a
// pen, pencil or highlighter that each keep their own colour and size.
var inkPath = Path.Combine(work, "Ink.pdf");
File.WriteAllBytes(inkPath, SampleForm("BT /F1 22 Tf 72 720 Td (Ink) Tj ET"));
WaitTask(model.OpenPathAsync(inkPath));
var inkDoc = model.Current!;
Pump(800);
Point InkPoint(double x, double y)
{
    var scale = inkDoc.Zoom * 96 / 72;
    var scroller = canvas.FindAncestorOfType<ScrollViewer>()!;
    var left = Math.Max(16, (canvas.Bounds.Width - 612 * scale) / 2);
    return scroller.TranslatePoint(new Point(left + x * scale, 16 + y * scale - scroller.Offset.Y), window)!.Value;
}

void Stroke(params (double X, double Y)[] points)
{
    var first = InkPoint(points[0].X, points[0].Y);
    window.MouseMove(first);
    window.MouseDown(first, MouseButton.Left, RawInputModifiers.LeftMouseButton);
    foreach (var (x, y) in points.Skip(1))
    {
        window.MouseMove(InkPoint(x, y), RawInputModifiers.LeftMouseButton);
        Pump(20);
    }

    window.MouseUp(InkPoint(points[^1].X, points[^1].Y), MouseButton.Left);
    Pump(200);
}

Point Named(string name) => window.GetVisualDescendants().OfType<Control>().First(b => b.Name == name && b.IsEffectivelyVisible).TranslatePoint(new Point(8, 8), window)!.Value;
var pens = InkSettings.Current;
ribbon.SelectedIndex = 3; // Comment.
Pump();
Click(Named("CommentDrawButton"));
Check(inkDoc.Tool == EditorTool.Ink && window.GetVisualDescendants().OfType<Control>().Any(c => c.Name == "InkPenButton" && c.IsEffectivelyVisible),
    "Comment > Draw turns drawing on and shows the Pen choices");
Stroke((100, 200), (130, 220), (160, 200), (190, 220), (220, 200));
var penStroke = inkDoc.Session.Comments.LastOrDefault();
Check(penStroke is { Kind: CommentKind.Ink, LineWidth: 1.5, Color: 0x1F3A93 } && penStroke.InkStrokes[0].Count >= 3 && inkDoc.Tool == EditorTool.Ink,
    $"a drag draws a pen stroke as an ink comment, and Draw stays on ({penStroke?.Kind}, {penStroke?.InkStrokes.FirstOrDefault()?.Count} points)");
Click(Named("InkHighlighterButton"));
Check(pens is { IsHighlighter: true, Width: 12, Color: 0xFFE14D } && Math.Abs(pens.Opacity - 0.35) < 0.01, "the highlighter is wide, yellow and see-through");
Stroke((90, 270), (200, 272), (320, 270));
Check(inkDoc.Session.Comments.Last() is { Kind: CommentKind.Ink, Opacity: < 0.5, LineWidth: 12 }, "a highlighter stroke is see-through");
Click(Named("InkPenButton"));
pens.SetColorCommand.Execute("C62828");
Click(Named("InkHighlighterButton"));
Click(Named("InkPenButton"));
Check(pens is { IsPen: true, Color: 0xC62828, Width: 1.5 }, "each pen keeps its own colour");
pens.SetColorCommand.Execute("1F3A93");
Shot("23-draw-comments");

// The eyedropper takes a colour from the page.
Click(Named("InkEyedropperButton"));
Check(inkDoc.ColorPickTarget != null, "the eyedropper waits for a click on the page");
window.MouseMove(InkPoint(420, 380));
Pump(200);
Shot("23a-eyedropper");
Click(InkPoint(420, 380));
Check(pens.Color == 0xFFFFFF && inkDoc.ColorPickTarget == null, $"clicking the page takes its colour ({pens.Color:X6})");
pens.SetColorCommand.Execute("1F3A93");

// Home > Draw draws into the page itself.
ribbon.SelectedIndex = 1;
Pump();
Click(Named("PageDrawButton"));
Stroke((100, 400), (140, 430), (180, 400), (220, 430));
Pump(800);
Check(inkDoc.Tool == EditorTool.PageInk && inkDoc.Session.Added.Any(a => a is PDFinium.Core.Text.AddedShape { Kind: CommentKind.Ink }), "Home > Draw draws into the page");
Shot("23b-draw-page");
canvas.Focus();
window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
Pump();
Check(inkDoc.Tool == EditorTool.Select, "Esc puts the pen down");

WaitTask(model.SaveCommand.ExecuteAsync(null));
Pump(600);
var inkSaved = Wait(PDFinium.Core.DocumentSession.OpenAsync(inkPath));
var savedInk = inkSaved.Comments.Where(c => c.Kind == CommentKind.Ink).ToList();
var savedPageInk = Wait(inkSaved.PageItemsAsync(0)).OfType<PDFinium.Core.Text.PageGraphic>().Where(g => g.Stroke == 0x1F3A93).ToList();
Check(savedInk.Count == 2 && savedPageInk.Count == 1, $"the ink comments and the ink in the page are saved ({savedInk.Count}, {savedPageInk.Count})");
WaitTask(inkSaved.DisposeAsync().AsTask());
WaitTask(model.CloseAsync(inkDoc));
Pump(400);

// From Word: a Word form becomes a PDF with proposed fields. Converting needs Word or LibreOffice,
// so that part runs only where one is installed (not on CI runners).
var wordForm = Path.Combine(AppContext.BaseDirectory, "assets", "volunteer-form.docx");
Check(DocumentConverter.CanConvert(wordForm) && DocumentConverter.CanConvert("a.RTF") && !DocumentConverter.CanConvert("a.pdf"), "Word, RTF and OpenDocument files count as convertible");
var converters = new List<ConverterKind>();
if (OperatingSystem.IsWindows() && Type.GetTypeFromProgID("Word.Application") != null)
{
    converters.Add(ConverterKind.Word);
}

if (DocumentConverter.FindLibreOffice() != null)
{
    converters.Add(ConverterKind.LibreOffice);
}

foreach (var kind in converters)
{
    var started = DateTime.Now;
    Console.WriteLine($"  converting with {DocumentConverter.Describe(kind)}…");
    var converted = Wait(DocumentConverter.ConvertAsync(wordForm, kind), 150);
    var pdfOk = converted.Pdf.Length > 1000 && Encoding.ASCII.GetString(converted.Pdf, 0, 5) == "%PDF-";
    // Not "await using": an await here would wait for a UI thread nothing is running.
    var session = Wait(PDFinium.Core.DocumentSession.OpenAsync(converted.Pdf, path: null));
    var content = Wait(session.Pdfium.ReadPageContentAsync(0));
    var found = FieldDetector.Detect(content, session.Pages[0].Geometry).Fields.Count;
    WaitTask(session.DisposeAsync().AsTask());

    Check(pdfOk && found >= 14, $"{DocumentConverter.Describe(kind)} converts the Word form, and Find fields finds {found} fields ({(DateTime.Now - started).TotalSeconds:0.0}s)");
}

if (converters.Count > 0)
{
    var tabsBefore = model.Documents.Count;
    WaitTask(model.OpenPathAsync(wordForm), 150);
    var imported = model.Current!;
    Check(model.Documents.Count == tabsBefore + 1 && imported.Session.Path == null && imported.Session.DisplayName == "volunteer-form.pdf",
        $"opening a .docx imports it as an unsaved PDF named after it ({imported.Session.DisplayName})");
    Check(imported.HasProposals && imported.Session.Fields.Any(f => f.Name == "comments" && f.Multiline),
        $"the import runs Find fields ({imported.Session.Fields.Count} fields: {string.Join(", ", imported.Session.Fields.Select(f => f.Name))})");
    Shot("11-from-word");
}
else
{
    Console.WriteLine("SKIP From Word conversion: neither Word nor LibreOffice is installed");
}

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
// Extra objects are numbered from 8; annots go on page one.
static byte[] SampleForm(string? firstPage = null, string catalogExtra = "", string annots = "", string[]? extra = null)
{
    string Page(int n) => n == 1
        ? firstPage ?? "BT /F1 22 Tf 72 720 Td (Membership application) Tj ET " +
          "BT /F1 12 Tf 72 646 Td (Name) Tj ET BT /F1 12 Tf 72 606 Td (Email) Tj ET " +
          "BT /F1 12 Tf 92 546 Td (I agree to the terms) Tj ET BT /F1 12 Tf 72 510 Td (Plan) Tj ET " +
          "BT /F1 12 Tf 72 470 Td (Size) Tj ET BT /F1 12 Tf 72 430 Td (Date) Tj ET"
        : "BT /F1 22 Tf 72 720 Td (Page two) Tj ET";
    var objects = new List<string>
    {
        $"<< /Type /Catalog /Pages 2 0 R {catalogExtra} >>",
        "<< /Type /Pages /Kids [4 0 R 5 0 R] /Count 2 /MediaBox [0 0 612 792] >>",
        "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>",
        $"<< /Type /Page /Parent 2 0 R /Resources << /Font << /F1 3 0 R >> >> /Contents 6 0 R {annots} >>",
        "<< /Type /Page /Parent 2 0 R /Resources << /Font << /F1 3 0 R >> >> /Contents 7 0 R >>",
    };
    foreach (var n in new[] { 1, 2 })
    {
        var text = Page(n);
        objects.Add($"<< /Length {text.Length} >>\nstream\n{text}\nendstream");
    }

    objects.AddRange(extra ?? []);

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
