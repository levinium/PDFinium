# Cross-platform PDF editor: stack, layout and roadmap (for review)

Name: **PDFinium**.
Status: proposal, nothing built yet. Facts checked 2026-12-08.

---

## 1. Decision summary

| Decision | Recommendation |
|---|---|
| UI framework | **Stay with .NET 10 + Avalonia 12.** Nothing else is clearly better for this app, and the team already ships Avalonia apps with CI and Velopack. |
| PDF engine | **Hybrid: PDFium for rendering, text, search, page operations and markup annotations, plus our own AcroForm writer for form fields.** |
| Editing model | PDFium draws the page **without** annotations or fields. Fields, comments, text boxes and images are our own objects, drawn natively by Avalonia on an overlay and written to the PDF on save. That gives PDFgear-style direct manipulation and lossless undo. |
| Rejected | MuPDF.NET: its NuGet packages now carry the **Artifex Community License (non-commercial only)**, which is not an open-source license. Raw MuPDF is AGPL and would force the whole app to AGPL. |
| Project license | **MIT.** It is compatible with every dependency below (PDFium BSD-3/Apache-2.0, PdfPig Apache-2.0, Avalonia MIT, Velopack MIT). |
| Packaging | Velopack (Setup.exe + MSI, macOS .pkg, Linux AppImage, delta self-update from GitHub Releases), as in Tenantry. Add a signed .dmg, plus .deb and Flatpak, built separately. |

---

## 2. UI framework comparison

| Criterion | **Avalonia 12 (.NET)** | Tauri (Rust + web) | Electron | Qt (C++ / PySide) |
|---|---|---|---|---|
| Rendering fidelity | PDFium: the Chrome engine, best free fidelity | pdf.js: good, weaker on some fonts and blend modes | pdf.js, or PDFium in Chromium (view only) | QtPdf is PDFium too, but view only |
| 100+ page performance | Native bitmaps, tile cache, virtualized pages | pdf.js in a WebView; slower on big scans | Same as Tauri | Very good |
| Form and annotation writing | PDFium plus our own writer (C#) | pdf-lib: good forms API, but upstream is unmaintained (forks only) | Same as Tauri | Our own writer, in C++ |
| UI polish and Word feel | Fluent theme; ribbon must be built (one-off) | Any web UI; easy ribbon | Same | Native look; ribbon must be built |
| Platform conventions | Native menu bar on macOS, native file dialogs, Ctrl/Cmd mapping | Good | Good | Very good |
| Accessibility | UIA on Windows, NSAccessibility on macOS, **AT-SPI2 on Linux, new in Avalonia 12** | WebView a11y; varies on Linux (WebKitGTK) | Chromium a11y: good | Good |
| Package size | ~50–60 MB self-contained (compressed single file) | ~10–20 MB, but WebKitGTK quirks on Linux | 120 MB+ | 40–80 MB |
| Team familiarity | **High** (Tenantry, Contactry) | Low (Rust) | Medium | Low |
| Licensing | MIT | MIT/Apache | MIT | LGPL/GPL or commercial |

**Verdict:** Avalonia. Tauri's smaller download doesn't justify a new language and pdf.js's weaker large-document performance. The one real Avalonia cost is printing (section 4).

## 3. PDF engine comparison

| Engine | License | Natives for Win/macOS/Linux, x64 + ARM64 | Render | Fill forms | **Create form fields** | Markup annotations | Page ops / merge | Edit existing text |
|---|---|---|---|---|---|---|---|---|
| **PDFium** (bblanchon/pdfium-binaries NuGet) | BSD-3 / Apache-2.0 | Yes, all six, rebuilt weekly | Excellent | Yes (form-fill API) | **No**: `FPDFPage_CreateAnnot` refuses widgets | Yes (highlight, ink, square, text, freetext, stamp…) | Yes (import, move, delete, rotate pages) | Partial: page-object API can change text objects and regenerate content |
| MuPDF / MuPDF.NET | AGPL (C library); NuGet = Artifex Community License, non-commercial | Windows-first; Linux/ARM64 unclear | Excellent | Yes | Yes | Yes | Yes | Partial |
| PDFsharp 6 | MIT up to 6.2.x; **AGPL-3.0 from 6.5.0** with a runtime license check (rejected) | Pure .NET | None | Low level | `AddTextField` exists; appearance-stream generation and other field types unconfirmed | Low level | Yes | No |
| PdfPig | Apache-2.0 | Pure .NET | None | Read only | No | Read only | Builder for new files only | No |
| pdf.js + pdf-lib | Apache-2.0 / MIT | JS | Good | Yes | Yes (pdf-lib) | Limited | Yes | No |
| iText | AGPL or commercial | Pure .NET | None | Yes | Yes | Yes | Yes | No |

**Recommendation: PDFium + our own `AcroFormWriter`.**

- PDFium covers viewing, search, thumbnails, page tools, merge, markup annotations and later text editing.
- Bindings: use the `bblanchon.PDFium.*` native packages with our own thin P/Invoke layer (~100 functions, source-generated `LibraryImport`). Existing wrappers (PDFiumCore, PdfiumViewer) are stale or Windows-only; owning the layer avoids that.
- **Form fields**: our writer emits the field and widget dictionaries **with real appearance streams** (`/AP`) for every field type. It also sets `/NeedAppearances` as a fallback. Appearance streams matter most for **macOS Preview**, which ignores `NeedAppearances`.
- **Save strategy (decided in Phase 0):** PdfPig (Apache-2.0) parses the file; PDFinium's own writer appends an **incremental update** with the field objects, the pages whose /Annots change, the AcroForm and the catalog. Original bytes and existing signatures stay intact. PDFsharp was dropped because 6.5.0 moved to AGPL-3.0 with a runtime license check.

**Known limits, stated up front:** no PDF JavaScript (calculated fields), no XFA forms (shown read-only with a notice), and whiteout is cosmetic, not secure redaction: Protect > Apply is the real redaction.

## 4. Platform-specific code (the only places)

| Area | Windows | macOS | Linux |
|---|---|---|---|
| Printing (Avalonia has none) | PDFium renders to a printer HDC via the Windows print dialog | Hand the PDF to PDFKit's print panel (small ObjC interop) | GTK print dialog, or CUPS `lp` (CUPS prints PDF directly) |
| File association / Open with | Registry ProgID written at install | `CFBundleDocumentTypes` in Info.plist + open-file event | `.desktop` file with `MimeType=application/pdf` |
| Single instance (second file opens as a tab) | Named pipe | OS does this; open-file event | Named pipe / socket |
| Menus | Ribbon with File tab | Native menu bar; ribbon without File tab (as Word for Mac) | Ribbon with File tab |
| Signing | Azure Trusted Signing (~$10/month) or none | Apple Developer ID ($99/year) for sign + notarize | None needed |

---

## 5. Main window sketch

Windows and Linux:

```
┌────────────────────────────────────────────────────────────────────────────────────┐
│ 💾 ↶ ↷ │ Contract.pdf - PDFinium                                 [Search commands…] _ □ ✕│ quick-access + title
├────────────────────────────────────────────────────────────────────────────────────┤
│  File   Home   Insert   Forms   Pages   Review   View                                │ ribbon tabs
├────────────────────────────────────────────────────────────────────────────────────┤
│ ┌Clipboard──┐┌Tools─────────────────────────┐┌Fill & Sign──┐┌Pages──────┐┌Zoom──────┐ │
│ │ 📋        ││ ⬚      ✋     T       🖍     💬 ││ ✎      ✍    ││ ⟳     🗑   ││ ↔  ▭  % │ │ big labelled
│ │Paste Cut… ││Select Hand Text Box Highlight ││Fill  Sign   ││Rotate Del ││Width Page│ │ buttons
│ └───────────┘└───────────────────────────────┘└─────────────┘└───────────┘└──────────┘ │
├────────────────────────────────────────────────────────────────────────────────────┤
│ Contract.pdf ● ×  │  W-9.pdf ×  │  +                                                  │ document tabs
├───────────┬──────────────────────────────────────────────────────┬─────────────────┤
│ Pages ▾   │                                                      │ Text Field      │
│ ┌───┐     │         ┌──────────────────────────────┐             │ Name  [full_name]│
│ │ 1 │     │         │ Name   ┌──────────────┐ ◄─────┼─ selected   │ Tooltip [……]    │
│ └───┘     │         │        └──────────────┘ ▫ ▫   │   (handles) │ ☑ Required      │
│ ┌───┐ ◄   │         │ Date   [ 12/08/2026 ]        │             │ ☐ Read-only     │
│ │ 2 │     │         │ ☐ I agree                     │             │ Default [ ]     │
│ └───┘     │         └──────────────────────────────┘             │ Font Helvetica ▾│
│ Fields ▸  │                 (continuous scroll)                  │ Size  Auto ▾    │
│ Comments ▸│                                                      │ Multiline ☐     │
├───────────┴──────────────────────────────────────────────────────┴─────────────────┤
│ Page 2 of 14 │  ◉ Edit  ○ Preview & Fill │ All changes saved          − ──●── + 125% │ status bar
└────────────────────────────────────────────────────────────────────────────────────┘
```

macOS differences: menu bar at the top of the screen (PDFinium, File, Edit, View, Insert, Forms, Pages, Window, Help); traffic-light buttons in the title bar; no File tab in the ribbon; Cmd shortcuts.

Empty state (no document open): a centered card with **Open a PDF**, **Create a blank PDF**, the recent-files list and "or drop a PDF here".

### Ribbon tabs

| Tab | Groups and buttons |
|---|---|
| **File** (Win/Linux) | Backstage page: New, Open, Recent, Save, Save As, Export as Image, Print, Close, Settings |
| **Home** | Clipboard (Paste, Cut, Copy) · Tools (Select, Hand, Text Box, Highlight, Comment) · Fill & Sign (Fill Form, Sign) · Pages (Rotate, Delete) · Zoom (Fit Width, Fit Page, Zoom %) |
| **Insert** | Text Box · Image · Shapes (Rectangle, Ellipse, Line, Arrow) · Whiteout · Signature · Date · Pages (Blank Page, From File) |
| **Forms** | Add Field (Text, Multi-line Text, Checkbox, Radio Group, Dropdown, List Box, Date, Signature) · Arrange (Align ▾, Distribute ▾, Same Size ▾) · Duplicate (Duplicate, Duplicate Across Pages) · Tab Order · Preview & Fill toggle · Clear Form |
| **Pages** | Insert ▾ · Delete · Rotate Left / Right · Extract · Combine Files · Move Up / Down |
| **Review** | Highlight · Underline · Strikethrough · Sticky Note · Comments Panel · Flatten |
| **View** | Single Page · Two Pages · Continuous · Fit Width · Fit Page · Actual Size · Panels (Pages, Fields, Comments, Properties) |

The ribbon shrinks group by group (large → small labelled → icon with tooltip) as the window narrows, like Word. Every button has a plain-language tooltip: "Text Box: click on the page to add text you can type into."

### Interaction rules

- Pick a field type, the cursor shows a crosshair; click places a default-sized field, drag draws one. The tool stays "sticky" with Shift held, like PowerPoint.
- Selection: click, Shift/Ctrl/Cmd-click to add, rubber-band drag. Handles resize; Shift keeps proportions; arrows nudge 1 pt, Shift+arrow 10 pt.
- Smart guides snap to page edges, centres and other fields' edges, with pink guide lines as in PowerPoint.
- Ctrl/Cmd+D duplicates with an offset; Ctrl/Cmd+drag copies.
- Right-click menus for fields, pages, thumbnails, comments and empty page area.
- Properties panel follows the selection; multi-select shows shared values and "Mixed".

---

## 6. Roadmap

| Phase | Scope | Done when |
|---|---|---|
| **0. Spikes** (short) | P/Invoke layer over PDFium natives on all 6 RIDs; render + tile cache on a 500-page PDF; writer prototype: one field of each type written with appearance streams, incremental save; ribbon control prototype | CI renders a page on Win/macOS/Linux; spike PDF fills correctly in Acrobat Reader, Chrome, Edge, Preview |
| **1. MVP** | Solution + CI from day one. Open (dialog, drag-drop, recent, command-line arg), tabs, continuous view, zoom, thumbnails, search. **Forms**: all 8 field types, place/move/resize/align/duplicate, properties panel, detect and edit existing fields, tab order, Preview & Fill, save/save as. Unlimited undo/redo, autosave to a recovery folder, crash recovery prompt. Light/dark, keyboard access, screen-reader names | Saved test forms open and fill in the 4 target viewers (checklist in section 8) |
| **2. Annotate** | Highlight, underline, strikethrough, sticky notes and comments panel, shapes, whiteout, text boxes with fonts, images | Annotations round-trip in Acrobat Reader |
| **3. Pages** | Drag-reorder thumbnails, insert, delete, rotate, extract, combine files | |
| **4. Fill & Sign + Output** | Typed/drawn/image signatures (stored locally), flatten, print (per-OS), export pages to PNG/JPEG | |
| **5. Packaging** | Velopack installers + self-update, file associations, single instance, signed/notarized .dmg, .deb, Flatpak | Fresh-machine install + update test on each OS |
| **6. Edit existing text** | Click existing text to edit where the font allows (embedded subset fonts often lack glyphs; fall back to whiteout + new text box, with a notice) | |

Packaging is phase 5, but CI produces runnable zip/tar builds for all platforms from Phase 1.

### Full editing (agreed order)

Everything a PDF holds should be editable. The work, in the order agreed, with a box ticked as
each lands:

**A. Page content** (first)
- [x] Edit a line of existing text (standard-font replacement, same size, colour, position)
- [x] One Edit tool that selects anything on the page: text, pictures, lines and boxes
- [x] Existing pictures: move, resize, delete
- [x] Existing pictures: replace with another file, rotate, flip
- [x] Existing lines, boxes and fills: move, resize, delete
- [x] Existing lines, boxes and fills: recolour, change line thickness, rotate, flip
- [x] Text: move, delete
- [x] Text: change font, size, colour, bold, italic
- [x] Paragraphs: several lines edited as one block that rewraps (the caret goes where the words were clicked)
- [x] Keep the file's own embedded font when it has every letter typed (letters already drawn in that font on the page; measured with its own widths)
- [x] Add new text, pictures and shapes as page content (not comments)
- [x] Bold and italic text wraps at its true width (AFM widths for every standard font, checked against PDFium)
- [x] Arrange: bring to front, bring forward, send backward, send to back (page content)
- [x] Arrange comments (text boxes, shapes, pictures) in front of or behind each other
- [x] Shapes (added and the file's own): a "no fill" choice, solid, dashed or dotted lines
- [x] Rotated text: read along its own baseline, edited in a box turned with it, redrawn at its angle
- [x] Text inside nested content (Form XObjects), one level deep: edited where it shows; the changed form's content comes out onto the page

**B. Pages and margins**
- [x] Reorder by dragging thumbnails; delete, duplicate, rotate (Pages tab, thumbnail menu; undoable)
- [x] Insert a blank page, or pages from another PDF; combine files
- [x] Extract or split pages into a new file
- [x] Page size, crop margins, scale content to a new size (comments and fields move with scaled content)

**C. Document-wide**
- [x] Bookmarks (outline) and links
- [x] Headers, footers, page numbers, Bates numbers
- [x] Watermarks and backgrounds
- [x] Redaction that truly removes what is underneath
- [x] Title, author, subject, keywords; file attachments
- [x] Password and permissions; shrink file size
- [x] Flatten forms and comments; print; export pages as images
- [x] Signatures (typed, drawn, picture)
- [x] PDF to Word (last)

### Beyond Acrobat (agreed order)

Tools Acrobat Pro has that PDFinium lacked, then things people ask Acrobat for and don't get.

**D. Quick wins**
- [x] Sanitize: a copy without earlier saved versions, thumbnails and private data, and (as chosen) properties and metadata, scripts, attached files and comments
- [x] Find and redact: words or phrases, or patterns (SSN, email, phone, card number with its check digit), marked on every page for review
- [x] Shrink to a target size ("under 10 MB"): search for the picture resolution and quality that fit

**E. Bulk work**
- [x] Fill from CSV or Excel: one filled PDF per row, named from a column (Forms > Bulk > Fill Copies; optional flatten)
- [x] Split by content: start a new file wherever the words after a label change (an invoice number), named after them; also every N pages and at top-level bookmarks

**F. Scans**
- [x] OCR: an invisible text layer over scanned pages, so they search, select and copy (Home > Find > Recognize Text). Bundled engine: RapidOcrNet running PaddleOCR's PP-OCRv5 Latin models through ONNX Runtime, about 13 MB of models plus the runtime. Each word is stretched to cover its picture; pages with text are left alone. Intel Macs, which ONNX Runtime has no build for, use Apple's Vision instead, through a small Swift helper (src/PDFinium.VisionOcr) built as a universal program on Mac builds. Hebrew left out: the only models for it add about 180 MB

**G. Certificate signatures**
- [x] Sign with a certificate (PAdES) from the system store or a .pfx file (Home > Sign > Digital Signature): ETSI.CAdES.detached CMS with SHA-256 and the signing-certificate-v2 attribute, the time in /M, in an appended update. Into an empty signature field, a box at the bottom right of the page (with the kept handwritten signature if wanted), or invisible. Password-protected files are refused
- [x] Signatures panel (left, beside Files): who signed and when, whether the signed bytes are intact, whether anything was saved after, and whether the certificate leads to an authority this computer trusts (no online revocation check). Signed fields and push buttons are now drawn by PDFium's form layer, so they show in the view

## 7. Solution structure

```
PDFinium/
  src/
    PDFinium.Pdfium/      P/Invoke layer (LibraryImport), safe handles, one thread owns PDFium
    PDFinium.Core/        Document model: pages, fields, annotations; commands + undo stack; AcroFormWriter; save pipeline
    PDFinium.App/         Avalonia UI: shell, ribbon, canvas/overlay, panels, view models
    PDFinium.Platform/    Printing, file association, single instance (per-OS code behind interfaces)
  tests/
    PDFinium.Core.Tests/  Writer round-trips (re-read with PDFium + pdf.js), undo, model
    PDFinium.App.Tests/   Headless Avalonia interaction checks
  tools/
    PDFinium.Snapshots/   Renders every screen light/dark (as Tenantry)
    FormCheck/             Fills saved forms with pdf.js and qpdf --check in CI
  .github/workflows/ci.yml       build + test on windows-latest, macos-latest, ubuntu-latest; artifacts for win-x64/arm64, osx-x64/arm64, linux-x64/arm64
  .github/workflows/release.yml  (Phase 5) Velopack packs on v* tags
```

Threading rule: PDFium is not thread-safe, so all PDFium calls go through one dedicated worker thread with a queue; rendering is cancellable when the user scrolls past a page.

## 8. Viewer verification

| Viewer | How |
|---|---|
| pdf.js (Firefox) | Automated in CI on Linux (ReaderCheckTests, tools/readcheck): forms, comments, password, flatten, redaction, stamps, info, attachments, page changes and a smaller copy are saved, then read back with pdf.js |
| Chrome / Edge | Same engine as PDFinium (PDFium), so little extra to learn from them |
| Acrobat Reader | Manual on Windows (or scripted if Reader is installed): fill, save, reopen |
| macOS Preview | Manual on a Mac (no reliable automation); a checklist PDF covering every field type |
| Structural | `qpdf --check` on every file ReaderCheckTests saves, in CI |

## 9. Risks

| Risk | Mitigation |
|---|---|
| Preview renders fields wrongly | Always write appearance streams; test every field type in Phase 0 |
| Saving breaks signed or encrypted PDFs | Incremental save; warn before editing a signed PDF; refuse to save encrypted files we can't re-encrypt, with a clear message |
| Editing existing text is unreliable | Last phase, with an honest fallback |
| PDFium native API changes | Pin the binaries version; P/Invoke tests run on all OSes in CI |
| Signing costs | Apple $99/year; Windows signing optional (SmartScreen warns without it) |
