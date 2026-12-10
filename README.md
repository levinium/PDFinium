# PDFinium

A free, open-source PDF editor for Windows, macOS and Linux. Open a PDF, add fillable form fields
by clicking where they go, and save a standard form that works in Acrobat Reader, browsers and
macOS Preview. If you can use Word, you can use PDFinium.

![PDFinium icon](src/PDFinium.App/Assets/pdfinium-256.png)

## What it does today

- **View**: page thumbnails, zoom, find, several documents in tabs, recent files, drag and drop.
- **Build forms** on an existing PDF or a new blank page: text boxes (single or multi-line),
  check boxes, radio buttons, dropdowns, list boxes, date fields and signature boxes. Pick a
  field type, click the page, drag to size; hold Shift to place several. Fields snap to each
  other; align, match sizes and space them evenly from the ribbon or the right-click menu.
- **Find fields automatically**: one click looks for blank lines, underscores, empty boxes,
  table cells, check boxes and option circles on every page and proposes a field for each,
  named from its label ("Date of birth" becomes a date field called `date_of_birth`). Review
  them, then keep or remove them all.
- **Start from a Word form**: open a Word document (.docx, .doc, .rtf or .odt) and PDFinium
  turns it into a PDF and finds its fields, so a form typed in Word becomes a fillable PDF.
  Converting uses Microsoft Word on Windows, or the free [LibreOffice](https://www.libreoffice.org/)
  on any system; one of them needs to be installed.
- **Comments**: add sticky notes from the Comment tab, or drag across text to highlight,
  underline or strike it through. Reply to any of them, mark them resolved, and drag notes
  around. They are standard PDF comments, so Acrobat, Edge, Chrome and Preview show
  them, and comments made in those apps show up here.
- **Add text anywhere**: the Text tool on the Comment tab types onto the page, for forms
  that have no fields. Pick its size and colour, drag its right edge to set the width, and
  double-click it to change the words.
- **Draw**: rectangles, ellipses, lines and arrows, in four colours and six thicknesses, and
  Whiteout to cover something with a white box. Drag the corners or ends to reshape them.
  Whiteout only covers: what is underneath stays in the file.
- **Pictures**: add a logo, stamp or scanned signature (PNG, JPEG, GIF, BMP or WebP) with
  Picture on the Comment tab, or drop the file on the page. Drag it into place and drag a
  corner to resize it; it keeps its proportions.
- **Edit the page itself**: choose Edit on the Home tab. Click a line of text and type to change
  its words; they are drawn in the standard font closest to the line's own (Helvetica, Times or
  Courier, bold or italic to match), at the same size, colour and position. Drag text, pictures,
  lines and boxes to move them, drag a corner to resize a picture or box, use the arrow keys to
  nudge, and press Delete to take what is picked off the page. The Properties panel changes
  what is picked: a line's font, size, colour, bold and italic; a picture's rotation and
  mirroring, or a different picture in its place; a line or box's colours and thickness.
- **Add to the page**: Text, Picture, Rectangle, Ellipse, Line and Arrow on the Home tab put new
  content into the page itself, as if it had always been part of the document (the tools on the
  Comment tab add comments instead). Drag out a text box to set the width it wraps to, or click for
  a usual width; the grips on its sides change the width and the four-arrow handle moves it, also
  while you type. New content can then be moved, resized and changed with Edit, in any colour,
  and brought in front of or sent behind the other things on the page.
- **Copy fields** with Ctrl+drag (Cmd+drag on a Mac), Duplicate, or Across pages to repeat a
  field on every page.
- **Change several fields at once**: select them and set Required, font, size or alignment
  in one go.
- **Edit existing forms**: fields already in a PDF are picked up and can be changed.
- **Tab order**: shown as numbers on the page, set automatically or by hand.
- **Preview & Fill**: try the form the way someone filling it in will see it.
- **Undo** for every change, **autosave** with recovery after a crash, light and dark themes.

Saves add the changes to the end of the file and leave the original content untouched.

## Download

Installers are on the [Releases](https://github.com/levinium/PDFinium/releases) page:

| System | File |
|---|---|
| Windows | `PDFinium-win-x64-Setup.exe` or `PDFinium-win-x64.msi`; `win-arm64` for ARM PCs |
| macOS | `PDFinium-osx-arm64-Setup.pkg` (Apple silicon) or `PDFinium-osx-x64-Setup.pkg` (Intel) |
| Linux | `PDFinium-linux-x64.AppImage` or `PDFinium-linux-arm64.AppImage` |

Installed copies update themselves. The builds are not code-signed yet, so Windows SmartScreen
("More info", then "Run anyway") and macOS Gatekeeper (right-click the app, then "Open") ask
before the first run.

## Build from source

Needs the [.NET 10 SDK](https://dotnet.microsoft.com/download).

```
dotnet build PDFinium.slnx
dotnet test PDFinium.slnx
dotnet run --project src/PDFinium.App
```

`tools/PDFinium.UiCheck` runs the app's window without a screen, goes through placing, filling
and saving a form, and writes screenshots: `dotnet run --project tools/PDFinium.UiCheck -- uicheck`.

## Built with

[Avalonia](https://avaloniaui.net/) (UI), [PDFium](https://pdfium.googlesource.com/pdfium/)
(page rendering, via [bblanchon/pdfium-binaries](https://github.com/bblanchon/pdfium-binaries)),
[PdfPig](https://github.com/UglyToad/PdfPig) (reading PDF structure),
[RapidOcrNet](https://github.com/BobLd/RapidOcrNet) with [PaddleOCR](https://github.com/PaddlePaddle/PaddleOCR)'s
models and [ONNX Runtime](https://onnxruntime.ai/) (recognizing text in scans; Apple's Vision on Intel Macs) and
[Velopack](https://velopack.io/) (installers and updates). The form writer is PDFinium's own.

## License

MIT. See [LICENSE](LICENSE).
