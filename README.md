<img src="src/PDFinium.App/Assets/pdfinium-256.png" width="72" alt="">

# PDFinium

**Build forms, edit pages, redact and sign PDFs, free, on your own computer.**

A PDF editor for Windows, macOS and Linux. Your documents never leave your machine: text
recognition, redaction, signing and conversion all run locally, and the only thing the app ever
asks the internet is whether a newer version exists. If you can use Word, you can use PDFinium.

[![Latest release](https://img.shields.io/github/v/release/levinium/PDFinium?label=download&color=B23A48)](https://github.com/levinium/PDFinium/releases/latest)
[![Downloads](https://img.shields.io/github/downloads/levinium/PDFinium/total?color=B23A48)](https://github.com/levinium/PDFinium/releases)
![Platform](https://img.shields.io/badge/platform-Windows%20%7C%20macOS%20%7C%20Linux-555)
[![CI](https://github.com/levinium/PDFinium/actions/workflows/ci.yml/badge.svg)](https://github.com/levinium/PDFinium/actions/workflows/ci.yml)

![PDFinium finding the fields on a form](docs/screenshots/find-fields.png)

## Download

| For | Download |
| --- | --- |
| Windows, 64-bit (Intel or AMD) | **[PDFinium-win-x64-Setup.exe](https://github.com/levinium/PDFinium/releases/latest/download/PDFinium-win-x64-Setup.exe)** |
| Windows on ARM | **[PDFinium-win-arm64-Setup.exe](https://github.com/levinium/PDFinium/releases/latest/download/PDFinium-win-arm64-Setup.exe)** |
| Mac with Apple silicon (M1 and later) | **[PDFinium-osx-arm64-Setup.pkg](https://github.com/levinium/PDFinium/releases/latest/download/PDFinium-osx-arm64-Setup.pkg)** |
| Mac with an Intel processor | **[PDFinium-osx-x64-Setup.pkg](https://github.com/levinium/PDFinium/releases/latest/download/PDFinium-osx-x64-Setup.pkg)** |
| Linux, 64-bit | **[PDFinium-linux-x64.AppImage](https://github.com/levinium/PDFinium/releases/latest/download/PDFinium-linux-x64.AppImage)** |
| Linux on ARM | **[PDFinium-linux-arm64.AppImage](https://github.com/levinium/PDFinium/releases/latest/download/PDFinium-linux-arm64.AppImage)** |

Each download is about 80 to 90 MB, because the .NET runtime, the PDF engine and the text
recognition models are all inside it. Nothing else needs installing first.

Not sure which Mac you have? Open the Apple menu and choose **About This Mac**. A chip whose name
starts with "Apple M" means Apple silicon; a processor whose name includes Intel means Intel.

The [release page](https://github.com/levinium/PDFinium/releases/latest) also has a Windows
`.msi` for installing across an organization, and a `Portable.zip` for Windows and Mac that runs
from any folder without installing.

### Windows

Run the Setup file. It installs for you alone, so it needs no administrator password, and puts
PDFinium in the Start menu and in **Open with** for PDF files. Remove it from **Settings**, then
**Apps**, like any other app.

The installer is not code-signed yet, so Windows may say it protected your PC. Choose
**More info**, then **Run anyway**.

### Mac

Open the `.pkg` and follow the installer. PDFinium goes into **Applications**.

The installer is not notarized by Apple yet, so the first time macOS says it cannot verify it.
You only need to allow it once:

1. Choose **Done** (not Move to Trash).
2. Open **System Settings**, then **Privacy & Security**, and scroll down.
3. Choose **Open Anyway** next to the message about PDFinium, and confirm with your password.

On an Intel Mac, text recognition uses Apple's own Vision engine, because the one PDFinium carries
has no Intel Mac build. It reads just as well.

### Linux

Make the AppImage runnable and open it:

```sh
chmod +x PDFinium-linux-x64.AppImage
./PDFinium-linux-x64.AppImage
```

AppImages need FUSE 2. Most desktops have it; on Ubuntu 24.04 and later install `libfuse2t64`.
Without it, run it with `APPIMAGE_EXTRACT_AND_RUN=1` in front.

The Mac and Linux builds pass the same automatic checks as Windows on every release (described
under [How releases are checked](#how-releases-are-checked)), but they have had less hands-on use.
If something looks wrong on your system, please [open an issue](https://github.com/levinium/PDFinium/issues).

### Updates

Installed copies keep themselves up to date. PDFinium checks when it opens, every few hours while
it runs, and whenever you choose **Check for Updates** on the File tab. A new version downloads in
the background, usually only the part that changed, and a **Restart to Update** button then
appears at the right end of the tab row. Any open documents are closed first, asking about unsaved changes. Or keep
working: nothing changes until you choose it.

The check is one request for a public file in this repository. Nothing about you, your computer
or your documents is sent.

## Why not an online editor, or Acrobat?

Online PDF tools see every page you upload, which is the wrong place for a tax form, a contract or
a medical record. Acrobat does the job well but costs a subscription, and most free desktop
editors stop at filling forms in or stamp a watermark on what you save. PDFinium is free, open
source, works offline, and saves standard PDFs that Acrobat, browsers and Preview open as usual.

## What it does

### It fills forms in

Open any fillable PDF and click a field to type in it, tick a box or pick from a list, on any tab
but Forms. Save, and the answers are in the file as ordinary form values that every other PDF
app reads. The places to fill are tinted so empty ones are easy to spot; **Highlight Fields** on
the View tab turns that off to see the form as it will print.

Some forms add up totals or check entries with scripts that Acrobat runs. PDFinium doesn't run
them, and says so when a form has them, so you know to check those totals.

### It finds the fields for you

Open a printed form and choose **Find Fields**. PDFinium looks for blank lines, underscores,
empty boxes, table cells, check boxes and option circles on every page and proposes a field for
each, named and typed from its label: "Date of birth" becomes a date field called
`date_of_birth`, "Yes" and "No" circles become one radio group. Check them over, then keep or
remove them all.

Starting from a Word form? Open the `.docx`, `.doc`, `.rtf` or `.odt` and PDFinium turns it into
a PDF and finds its fields. That step uses Microsoft Word on Windows or the free
[LibreOffice](https://www.libreoffice.org/) anywhere.

### And lets you build the rest by hand

Text boxes, multi-line boxes, check boxes, radio buttons, dropdowns, list boxes, dates and
signature boxes: pick one, click the page, drag to size. Fields snap to each other, line up and
space out evenly from the ribbon, and copy with Ctrl+drag or **Across Pages**. Select several to
change them together. Check boxes and radio buttons take a **Style** (check, circle, cross,
diamond, square or star), and forms that already have one keep it. The tab order shows as numbers
on the page. **Preview & Fill** shows the form the way the person filling it in will see it.

Fields are drawn the way Acrobat and Chrome draw them: **Auto** text size fits the words to the
box, a long list scrolls to its chosen item, and a signature box keeps the look its form gave it.

![A field picked, with its settings beside it](docs/screenshots/form-fields.png)

**Fill Copies** fills one copy of the form for every row of a spreadsheet (CSV or Excel), matching
columns to fields by name, and names each file from the row.

### It edits the page itself

Choose **Edit** and click any text on the page. Change the words of a paragraph and it rewraps to
its width, in its own font or the closest standard one. Drag text, pictures, lines and boxes to move them, drag
a corner to resize, change colours and sizes in the panel on the right, or delete them. **Text**,
**Picture**, **Rectangle**, **Line** and the rest on the Home tab add new content that becomes part
of the page, as if it had always been there.

Text works the way it does in Word. Mix bold, italic, underline, colours, sizes, superscript and
subscript in one line, start new paragraphs and set their spacing. A text box can fit its words or
have a set width and height, with the words aligned to its top, middle or bottom, and its grips
stay on while you type.

**Link** turns words, a picture or a shape into a link to a web page, an email address or a phone
number. Pointing at a link shows where it goes; Ctrl+click (Cmd on a Mac) follows
it while editing. With **Select**, drag across the page's own text or double-click a word to copy it.

**Draw** lets you write or sketch freehand with a pen, a pencil or a highlighter, each keeping its
own colour and size. On the Home tab the ink goes into the page; on the Comment tab each stroke is a
comment you can move, recolour or delete. Any colour box has an eyedropper that takes a colour
straight from the page, and a full picker for any other: a saturation and brightness square
beside a hue strip, HSB, RGB and hex fields, the new colour over the one before, and the colours
you picked recently. The page follows as you drag, and the whole pick undoes as one step.

![Typing into a paragraph of the page](docs/screenshots/edit-text.png)

### Comments that other apps understand

Sticky notes, highlights, underlines, strikethroughs, text boxes, shapes, arrows, pictures and freehand drawing.
Reply to a note, mark it resolved, and put your own name on new ones. They are standard PDF
comments, so Acrobat, Edge, Chrome and Preview show them, and their comments show up here.
Text box comments have a faint yellow outline, so they never pass for text on the page, and their
settings are on hand while you type.

![A note with a reply, a highlight and a text box comment](docs/screenshots/comments.png)

### Redaction that really removes

Whiteout and black boxes only cover what is underneath; anyone can copy the text back out.
PDFinium's redaction takes everything under each mark out of the file, including any form
field or comment that touches it, then draws the black box. **Find and Mark** marks every Social Security number, email
address, phone number or card number in the document (card numbers are checked with their check
digit, so ordinary long numbers are left alone), plus any words you type. You review the marks
before **Apply** removes anything.

![Email addresses and phone numbers marked for redaction](docs/screenshots/redaction.png)

**Sanitize** goes further and writes a copy without what a file carries out of sight: earlier
saved versions, hidden data left by other programs, and, if you choose, its properties, scripts,
attachments and comments.

### Pages

Drag thumbnails to reorder. Rotate, duplicate, delete, insert a blank page or the pages of another
file, and **Add Page** at the end. Drop PDFs onto the thumbnails to put their pages in where they
land; dropped anywhere else, they open. **Combine Files** on the File tab joins several PDFs, in
the order you set, into one new document. Change page size, crop, or extract pages to a new file.
**Split** a file every few pages, at each bookmark, or wherever the words after a label change,
such as an invoice or account number, naming each file after it.

![Two pages picked in the Pages tab](docs/screenshots/pages.png)

Headers and footers with page numbers, Bates numbers, watermarks and backgrounds are on the same
tab. Bookmarks and links to other pages or to websites are in the side panel and on the Home tab.

### Signatures, simple and certified

**Sign** puts your signature on the page: typed in a handwriting style, drawn with the mouse, or
a picture of the real thing, kept for next time.

**Digital Signature** signs with a certificate, from your computer's store or a `.pfx` file, in
the standard PDF way (PAdES) that Acrobat checks. Put it in a signature field, in a box on the
page, or keep it invisible. The **Signatures** tab lists every certificate signature in a file,
says whether the document has changed since each was signed, and whether the certificate comes
from an authority your computer trusts. The one below was made with a home-made certificate, so
PDFinium says so.

![A certificate signature and the Signatures tab](docs/screenshots/signatures.png)

### It reads scans

**Recognize Text** finds the words on scanned pages and lays invisible text under them, so a scan
can be searched, copied from and redacted like any other PDF. It runs entirely on your computer
with [PaddleOCR](https://github.com/PaddlePaddle/PaddleOCR)'s models.

### And finishes the file

| On the File and Protect tabs | What it does |
| --- | --- |
| **Password** | An open password, and limits on printing, copying and changing, with AES-256 |
| **Flatten** | Draws fields and comments into the page so they can't be changed |
| **Save Smaller** | A compact copy, optionally aiming for a size such as "under 10 MB" for an email limit |
| **To Word** | A `.docx` of the text and pictures, by PDFinium's own writer, no Word needed |
| **Save as Pictures** | PNG or JPEG of each page |
| **Attach** | Carry a spreadsheet, a scan or any other file inside the PDF |
| **About This File** | Title, author, subject and keywords |
| **Print** | To any printer the system knows |

### It keeps your original safe

Saving adds your changes to the end of the file and leaves what was there untouched, which is also
what keeps earlier signatures valid. Every change can be undone. PDFinium saves a recovery copy as
you work and offers it back after a crash. Light and dark themes follow your system, or pick one.

![Dark theme](docs/screenshots/dark.png)

## Building from source

Needs the [.NET 10 SDK](https://dotnet.microsoft.com/download).

```sh
dotnet build PDFinium.slnx
dotnet test tests/PDFinium.Tests
dotnet run --project src/PDFinium.App
```

## How it is put together

```
src/PDFinium.Core/       the document session: forms, comments, page content, redaction,
                         signing, OCR, splitting, saving; no UI
src/PDFinium.Pdfium/     drawing pages and reading text through PDFium
src/PDFinium.App/        the Avalonia window, ribbon, panels and dialogs
src/PDFinium.VisionOcr/  the small Swift helper that uses Apple's Vision on Intel Macs
tests/PDFinium.Tests/    the tests; they run on Windows, macOS and Linux
tools/PDFinium.UiCheck/  drives the real window headlessly through the main flows
tools/PDFinium.Screenshots/  draws the screenshots in this README
```

### The design that matters

PDFinium never rewrites a file it opened. Its own writer appends each save as a new revision, the
way the PDF standard intends, so the bytes someone else signed stay byte for byte where they were,
and an earlier version of the file is always still inside it.

Drawing comes from [PDFium](https://pdfium.googlesource.com/pdfium/), the engine inside Chrome,
so pages look the way they will look to everyone else. What PDFinium adds on top (fields, comments,
the marks and handles you drag) is drawn by the app over PDFium's page, and saved as standard PDF
objects that any reader shows.

### How releases are checked

Every push builds and tests on Windows, macOS and Linux. The UI check opens the real window without
a screen and goes through placing, filling, editing, redacting, signing and saving, failing on
anything that doesn't do what a person would expect.

Every package, on all six platforms, then runs its own self-check from the finished installer
before it is published: it draws a page, recognizes the words in a sample, signs and verifies a
file, and saves and reopens it. An update test installs an older version, lets it update itself
from a local copy of the release feed, and runs the self-check again in the new copy. Certificate
signatures are also checked independently with [pyHanko](https://github.com/MatthiasValvekens/pyHanko).

### Where settings live

`%APPDATA%\PDFinium` on Windows, `~/.config/PDFinium` on macOS and Linux. It holds `settings.json`,
your kept signature, the recovery copies of unsaved work, and logs.

## Third-party components

| Package | Licence | Used for |
| --- | --- | --- |
| [Avalonia](https://avaloniaui.net/) | MIT | the window and controls, on every platform |
| [PDFium](https://pdfium.googlesource.com/pdfium/), via [bblanchon/pdfium-binaries](https://github.com/bblanchon/pdfium-binaries) | BSD-3-Clause / Apache 2.0 | drawing pages and reading their text |
| [PdfPig](https://github.com/UglyToad/PdfPig) | Apache 2.0 | reading PDF structure |
| [RapidOcrNet](https://github.com/BobLd/RapidOcrNet) with [PaddleOCR](https://github.com/PaddlePaddle/PaddleOCR) models | Apache 2.0 | recognizing text in scans |
| [ONNX Runtime](https://onnxruntime.ai/) | MIT | running the text recognition models |
| [SkiaSharp](https://github.com/mono/SkiaSharp) | MIT | pictures and page images |
| [CommunityToolkit.Mvvm](https://github.com/CommunityToolkit/dotnet) | MIT | view models |
| [FluentIcons.Avalonia](https://github.com/davidxuang/FluentIcons) | MIT | icons |
| [Velopack](https://velopack.io/) | MIT | installers and updates |

## License

MIT. See [LICENSE](LICENSE).
