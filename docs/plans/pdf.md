# FileHub PDF viewer and editor: plan (2026-12-21, for 0.3.217 onwards)

Research only; the spike code was throwaway and is not in the repo.

## 1. In short
- **Build it on PDFium, which FileHub already downloads.** It rendered, filled, annotated, rearranged, saved and printed in the spike. No new dependency. The Edge/WebView2 viewer is not a fit (section 4).
- **Run PDFium for the viewer in a separate helper process** (`FileHub.exe --pdf-host`), as videos already run in mpv. A bad PDF then closes one page view, not all of FileHub.
- **Seven releases.** 1-3 make a complete viewer, 4 fills forms and brings safe saving, 5-6 add markup and page management, 7 adds redaction and leftovers.
- **What it won't be:** Word for PDFs. Rewriting a paragraph in place isn't realistic. Forms that depend on scripts work only in part, and old "XFA" forms don't work.

## 2. What the spike proved (PDFium 161.0.8206.0, 471 exports, the DLL in `FileHub-Library`)
Test files: a hand-written form, a 40-page report printed by Windows, a 5,000-page file, a page with 20,000 curves, a password file. All are synthetic: **no real-world PDFs were tried**.

| Test | Result |
|---|---|
| Fill text, multi-line, comb, checkbox, radio, dropdown, list | Worked. Values read back after both a full and an incremental save, and they draw |
| Accents, Cyrillic, Japanese in a Helvetica field | Drawn. "✓" was stored but drew blank |
| Set field text without mouse input (focus, select all, replace) | Worked, and the field's length limit was kept |
| Writing a field's value directly (`SetStringValue "V"`) | **Trap:** the value changes but nothing is redrawn. Go through `FORM_*` |
| Total field (`AFSimple_Calculate`) | Stayed empty: this build has no JavaScript |
| Create annotations | 13 kinds can be created: note, link, free text, square, circle, highlight, underline, squiggly, strikeout, stamp, ink, popup, file attachment. No line, arrow, polygon or redact |
| 11 of those kinds saved and reloaded | All came back with a stored appearance (popup has none to draw), so other programs should show them |
| Free text | **Trap:** the colour fills the box; text drew only when set before `SetFontColor`. A stamp holding a text object drew correctly and moved correctly |
| Rotate, delete, move, import pages | Worked and survived a save |
| Merge a form **into** another PDF, or extract a form page | **Trap:** fields still draw, but the file is no longer a form. Importing a plain PDF into the form kept the form |
| Flatten | Worked: values became page text |
| Password file | Opens with the right password; error 4 otherwise. Can save with the password kept or removed. No export sets a new password |
| Incremental save | The original bytes stay untouched at the front of the file, also after deleting a page |
| Delete text, then save | Incremental: **the "removed" text is still in the file**. Full rewrite: gone |
| Change existing text | Letters missing from the embedded font became empty boxes ("Report QXZ#" showed "Report ▯▯▯▯") |
| Add text with a Windows font | Worked. Embedding Arial added 586 KB, or 10 KB with the "subset new fonts" save flag |
| Print through Windows' printer path | 2 pages in 1.6 s, looks right (checked by printing to a file) |
| 3,000 damaged copies (1,500 each of the form and the report) | No crash, no hang |

Not tested: a digitally signed file, a real scripted or XFA form, links and outline calls (exported, never called), and how our markup looks in Acrobat.

Speed (best of 4, in process, ms):

| Page | 20% | 100% | 300% | 1024 px tile at 600% |
|---|---|---|---|---|
| Report with a 2400x1600 photo | 4 | 18 | 30 | 5 |
| Text page of the 5,000-page file | 1 | 2 | 12 | 4 |
| 20,000 curves (a worst case, like a detailed map) | 278 | 1,073 | 4,304 | 304 |

- Opening the 5,000-page file took 2 ms and reading all its page sizes 31 ms. Search took about 0.85 ms a page there (about 4 s for all 5,000) and 2 ms a page in the report.
- Progressive rendering paused every ~15 ms (worst slice 18 ms) on the curve page, so a slow page can be abandoned on scroll.
- Copying a rendered page through shared memory: 0.4 ms. Open, annotate and snapshot a 1 MB file: 6 ms.
- **Found on the way:** drawing a page without the form module leaves out every form field. FileHub's PDF thumbnails do exactly that, so forms look blank there today.

## 3. Separate process or inside FileHub?
PDFium's own header says none of its functions are thread-safe: one call at a time ([fpdfview.h](https://pdfium.googlesource.com/pdfium/+/refs/heads/main/public/fpdfview.h)).

| | Inside FileHub, one lock | Helper process (recommended) |
|---|---|---|
| Damaged or hostile PDF crashes PDFium | Takes down the taskbar, Start menu and every window | The page area says "This PDF stopped the viewer" with Retry |
| Shares PDFium with the thumbnail indexer | Yes: a slow thumbnail page freezes the viewer | No: each has its own copy |
| Stuck page | Can't be stopped | End the process |
| Cost | None | A start-up wait, about 0.4 ms per page copy, a small message protocol |

Crafted PDFs that corrupt memory are found regularly: [CVE-2026-9958](https://nvd.nist.gov/vuln/detail/CVE-2026-9958), [CVE-2026-10002](https://nvd.nist.gov/vuln/detail/CVE-2026-10002), [CVE-2026-11304](https://nvd.nist.gov/vuln/detail/CVE-2026-11304). My clean fuzz run is small and doesn't outweigh that.

Design: one helper per open PDF (so no document ids, and ending the process is the cancel button), started from `Program.Main` before WPF loads, in the same kill-on-close job object mpv uses. Commands go over a named pipe, pixels through shared memory. **Unknown:** the real start time of the 141 MB exe as a helper. The small spike program started in about 50 ms. Measure it first in phase 1; if it's over 150 ms, keep one spare helper warm.

## 4. The WebView2 (Edge) alternative
| | WebView2 | PDFium in FileHub |
|---|---|---|
| View, search, print, basic forms | Yes; no script forms, no XFA ([Edge PDF reader](https://learn.microsoft.com/en-us/deployedge/microsoft-edge-pdf)) | Yes, we build the interface |
| Highlight, ink, comments | In Edge yes. In WebView2 Microsoft [removed them on purpose](https://github.com/MicrosoftEdge/WebView2Feedback/issues/1638) and in 2023 had "no plans to re-add" (I didn't retest) | Yes |
| Pages: delete, move, merge | Not offered | Yes |
| Control by FileHub | Hide [toolbar buttons](https://learn.microsoft.com/en-us/dotnet/api/microsoft.web.webview2.core.corewebview2pdftoolbaritems); find in PDFs [can't step to next/previous](https://learn.microsoft.com/en-us/microsoft-edge/webview2/concepts/overview-features-apis). I found no call that returns the edited file or an "unsaved" state | Full: theme, shortcuts, undo, save |
| Fits in the window | The normal control is a separate window over WPF, as with the video player. The [composition version](https://learn.microsoft.com/en-us/dotnet/api/microsoft.web.webview2.wpf.webview2compositioncontrol) works by screen capture, with lower frame rates | Plain WPF |
| Stability of the base | Being [switched to Adobe's engine](https://techcommunity.microsoft.com/blog/microsoftedgeinsider/microsoft-edge-and-adobe-partner-to-improve-the-pdf-experience/3733481) on Microsoft's schedule | We choose when to update |
| "Entirely self sufficient" | No: depends on an Edge component | Yes |

**Recommendation: PDFium.** WebView2 would give a viewer sooner, then stop at the part you asked for most.

## 5. What "replaces my PDF program" means
| Feature | When | Why |
|---|---|---|
| Continuous scroll, fit width/page, zoom, page box, rotate view | First pass (1) | Core |
| Select and copy text, search, links, outline, page thumbnails, passwords | First pass (2) | PDFium has it all |
| Print, open by double-click, settings | First pass (3) | Print worked in the spike |
| Fill and save forms, common totals | First pass (4) | Your main editing request |
| Highlight, underline, strikeout, pen, notes, shapes, add text or image, drawn/picture signature | First pass (5) | Spike-proven |
| Rotate, delete, reorder, insert, extract, merge pages | First pass (6) | Spike-proven |
| Redaction | First pass (7) | Only as "turn the page into a picture": the one method that surely removes what's underneath |
| Arrows and lines | First pass (5), drawn as ink | PDFium can't create line annotations |
| Fix a typo in existing text | Later, limited | Only when the embedded font has the letters; otherwise boxes. Never reflows |
| Rewrite paragraphs in place | Not realistic | A PDF stores placed letters, not paragraphs |
| Certificate (cryptographic) signing | Later | PDFium only reads signatures; we'd write that part of the file ourselves. A drawn signature is a picture, not proof |
| Check whether a signature is valid | Later | Phase 4 only shows "this file is signed" |
| OCR of scans | Later, if wanted | Done in the content index (Core\Indexing\OcrIndexer): Windows.Media.Ocr does work from FileHub's unpackaged exe, with no download, whatever Microsoft's page says about packaged apps. The viewer doesn't select or find OCR text |
| Create new form fields, set a password, compare files | Later or never | No PDFium export to set a password; the others are rare |
| XFA forms (some government and bank forms) | Not realistic | FileHub's PDFium is [built without JavaScript and XFA](https://github.com/bblanchon/pdfium-binaries/blob/master/steps/05-configure.sh). Adobe's desktop programs [still fill them](https://experienceleague.adobe.com/en/docs/experience-cloud-kcs/kbarticles/ka-44944) |

**Forms with scripts:** typing, ticking and choosing work. Automatic totals, date formatting, validation and "show this if" don't. PDFium does export each field's script, so phase 4 can handle the standard Acrobat ones itself (sum, average, product, min, max, number format) and show a bar when a form has others. The V8 build of the same project turns on both JavaScript and XFA. It means running scripts from files, so it stays a later option, and only inside the helper.

## 6. Never losing a file
1. The PDF is read into memory and the file closed, so FileHub never locks it (over 512 MB: view only, read from disk).
2. **Save:** write a temp file in the same folder, flush it, reopen it in a fresh helper and compare page count and field values, then swap with `File.Replace`. The spike kept the creation date and the "downloaded" mark. If any step fails, the original hasn't been touched.
3. **Open in another program:** the swap failed cleanly in the spike when the other program didn't allow it. FileHub then offers Save as and keeps the edits.
4. **Read-only, no permission, or changed on disk since opening:** Save as, or for a changed file a clear choice. Never overwrite silently. ([`File.Replace` refuses read-only files](https://learn.microsoft.com/en-us/dotnet/api/system.io.file.replace?view=net-8.0) and different drives.)
5. **Which save:** forms and markup save incrementally, which leaves a signed file's signed bytes alone. Page changes and redaction do a full rewrite, so removed content is really gone. A signed file warns before a full rewrite and defaults to Save as.
6. **Drafts:** after every edit the change goes to `FileHub-Data\pdf-drafts`. A helper crash, FileHub crash, update restart or Windows shutdown loses at most the last edit; the next open offers the draft.
7. **Leaving a file:** choosing another file keeps the draft and shows a bar ("report.pdf has unsaved changes: Save, Discard"). Closing its tab or window asks Save / Discard / Cancel. `--exit` never asks, because updates use it: it keeps drafts. `ExitApp` ends the process after 15 s, so drafts must already be on disk by then.
8. **Undo/redo:** each edit keeps the bytes an incremental save adds (0.4 MB in the largest spike case; the original is shared). Undo reloads that state. Up to 50 steps or 200 MB. One mechanism covers every kind of edit, page changes included.
9. **Sleeping drive:** shows the stored thumbnail and a View button, as pictures do. Only View or Save wakes it.

## 7. Phases (riskiest first)
Common to all: new files get a `/// <summary>` and a `docs\MAP.md` line; notes go in a new `docs\notes\pdf.md`; keys go in `Shortcuts.cs`. `MediaPane.xaml.cs` (813 lines) is over the limit already, so PDF wiring goes in a new `MediaPane.Pdf.cs`. `ExplorerWindow.xaml.cs` (795) and `App.xaml.cs` (790) are at the limit: split each before adding to it, in its own commit. The self-test runs the real helper on small PDFs embedded in the exe, but only where PDFium is installed.

### Phase 1: the helper and a fast viewer
- **Features:** a PDF shows in the media pane (side, full, fullscreen): continuous scroll, fit width, fit page, 10-600% zoom at the pointer, page box, view rotation, last position remembered during the session. Form fields and existing markup are drawn.
- **Files:** new `Core\Pdf\PdfNative.cs` (declarations), `PdfHost.cs` (helper side), `PdfClient.cs` (pipe, shared memory, restart), `UI\Controls\PdfView.cs`, `PdfLayout.cs` (page positions, plain logic), `MediaPane.Pdf.cs`. Touched: `Program.cs`, `MediaPane.xaml.cs`, `App.xaml.cs` (`--viewer` commands), `Shortcuts.cs`.
- **Design:** the pane draws only pages near the view. On zoom, the old picture is stretched at once and the sharp one swaps in. Pages over about 4,096 px draw in 1,024 px tiles. Renders are progressive and dropped when scrolled past. No WPF call ever waits on the pipe.
- **Bug risks:** native memory misuse (every buffer has one owner, and nothing native leaves the helper); stale pages after a quick file switch (each request carries a version number, as `MediaPane` does now); helpers left running (job object); blurry pages at 125/150% Windows scaling (render in device pixels and check `--snap` pixel sizes).
- **Background test:** `--viewer-state` gets a `pdf` part (page, zoom, helper id, last render ms). `--snap` for looks. Kill the helper and check Retry. Step through 200 PDFs with `--viewer hold`. Rerun the damaged-file loop against the real helper.
- **Real mouse only:** scroll and zoom feel, touchpad.

### Phase 2: read it properly
- **Features:** select and copy text, select all, search with a results count and marks, web and in-document links (web links show their address and open in the browser), outline, page thumbnails sidebar, password box (never stored), document properties.
- **Files:** new `PdfView.Text.cs`, `PdfView.Search.cs`, `PdfSidebar.cs`, `Core\Pdf\PdfText.cs`.
- **Design:** search starts at the current page and streams results, so the first hit shows long before a 5,000-page scan ends. Ctrl+F goes to the PDF only while the viewer has the focus.
- **Bug risks:** selection order in columns, rotated pages and right-to-left text (character boxes from PDFium; self-test on rotated and two-column samples); hostile links (only http, https and mailto; "launch a program" links are ignored).
- **Real mouse only:** drag selection, sidebar resizing.

### Phase 3: print, open by default, thumbnails
- **Features:** print (pages, copies, fit or actual size, two-sided, greyscale) with a preview; double-click opens in FileHub (your choice, section 8); PDF settings on the Media viewer page; blank form thumbnails fixed; thumbnails and text indexing move to their own helper.
- **Files:** new `Core\Pdf\PdfPrint.cs`, `UI\Tools\PrintWindow.cs`. Touched: `Core\Shell\Pdfium.cs`, `ThumbIndexer.cs`, `MediaViewerPage.cs`, `ExplorerPane.xaml.cs` (1,469 lines: split first).
- **Design:** the printer path doesn't draw form fields, so it prints a flattened copy made in memory. If a printer driver misbehaves, fall back to pictures at 300 dpi.
- **Bug risks:** landscape pages, margins and mixed page sizes (print each case to a file through "Microsoft Print to PDF" and compare); remaking thumbnails must cover PDFs only, inside the normal pass.
- **Owner only:** one page on the real printer.

### Phase 4: safe saving and forms
- **Features:** fill text, number, date-as-text, checkbox, radio, dropdown and list fields; Tab order; common totals; Save, Save as, Save a flattened copy; undo/redo; drafts; every rule in section 6; "signed" and "scripts not supported" bars.
- **Files:** new `Core\Pdf\PdfSave.cs`, `PdfDrafts.cs`, `PdfUndo.cs`, `PdfForms.cs`, `PdfCalc.cs`, `UI\Controls\PdfView.Forms.cs`. Touched: `ExplorerWindow` (close and tab prompts), `App.xaml.cs` (exit).
- **Design:** typing happens in a WPF text box placed over the field, then goes in through focus + select all + replace (spike-proven). That gives clipboard, input methods and screen-reader support for free, and `--set-text` can test it. Checkboxes and radios go straight to PDFium.
- **Bug risks:** losing a file (self-test: save over files that are locked, read-only or changed, and kill the process between every step, then check the original's hash); characters that draw blank such as "✓" (render check after typing, with a warning); same-named fields on several pages (redraw all visible pages).
- **Before release:** 10-15 real forms (tax, bank, government) opened, filled and saved, and one opened in another PDF program. This is the biggest gap in the spike.

### Phase 5: markup and signature
- **Features:** highlight, underline, strikeout, pen, arrow, box, circle, note, add text, add picture, saved signature (drawn or a picture); select, move, recolour, delete; list of comments.
- **Files:** new `Core\Pdf\PdfAnnots.cs`, `UI\Controls\PdfView.Markup.cs`, `PdfToolbar.cs`, `UI\Tools\SignatureWindow.cs`.
- **Design:** added text and pictures are stamps, not free text (section 2). Text falls back to a second font when a letter is missing. Added fonts are saved as subsets. Existing markup of kinds we can't edit is shown and left as it is.
- **Bug risks:** wrong place on rotated or cropped pages (one tested page-to-screen conversion used everywhere); how it looks in Acrobat (not checked in the spike).
- **Real mouse only:** pen smoothness, dragging handles, pen tablet if you have one.

### Phase 6: page manager
- **Features:** a page grid: reorder by dragging, rotate, delete, insert from another PDF, blank page or picture, extract, split; "Merge PDFs" in the right-click menu for several files.
- **Files:** new `UI\Tools\PdfPagesWindow.cs`, `Core\Pdf\PdfPages.cs`; one entry in the right-click tools.
- **Design:** full rewrite on save. Merging two forms can't keep both: the first stays a form and the others are flattened, and the window says so. Outline entries that point to deleted pages need checking.
- **Bug risks:** order mistakes when moving several pages (plain logic, self-tested); lost fields (compare the field list before and after).
- **Real mouse only:** drag reordering.

### Phase 7: redaction and polish
- **Features:** redaction (mark areas; that page becomes a 300 dpi picture with the areas painted over, and loses its selectable text); fix a typo where the font allows, refused with a reason otherwise; reduce file size; fixes from real use.
- **Design:** also remove comments, attachments and document details on request. After saving, search the new file's text for the redacted words.
- **Bug risks:** the serious one is text left behind, so it never uses an incremental save, and always writes a new file, never over the original.

## 8. Decisions for the owner
| # | Question | Recommendation |
|---|---|---|
| 1 | PDFium, or the Edge viewer? | PDFium |
| 2 | Separate helper process? | Yes, one per open PDF, thumbnails too from phase 3 |
| 3 | Double-click opens PDFs in FileHub? | Yes from phase 3, with its own switch, and Open with still there |
| 4 | Switching files with unsaved changes: ask each time, or keep a draft and show a bar? | Keep a draft; ask only when closing |
| 5 | Keep a copy of the original on the first save of each file? | Yes: in `FileHub-Data\pdf-backups` for 30 days, up to 1 GB |
| 6 | Forms with their own scripts: common totals only, or the larger script-running PDFium? | Common totals first. Look again after your real forms are tried |
| 7 | Redaction by turning the page into a picture? | Yes: it's the safe way |
| 8 | Certificate signing and OCR: do you use either? | Leave both out until you say you need them |
| 9 | Can you name 10-15 PDFs you really use, especially forms? | Needed before phase 4 is released. They stay on this PC |

## 9. Size (rough guesses from the feature lists, not measured)
| Phase | Subagent tokens | | Phase | Subagent tokens |
|---|---|---|---|---|
| 1 Helper and viewer | 350-450k | | 5 Markup | 300-400k |
| 2 Text, search, sidebar | 250-350k | | 6 Pages | 200-300k |
| 3 Print, thumbnails | 200-300k | | 7 Redaction | 150-250k |
| 4 Saving and forms | 350-450k | | **Total** | **1.8-2.5M** |

One phase per run, one after another (they share files), all on the chat's own model. By your "about two features per 5-hour window" rule, that's four windows or so.

**Owner's answers (2026-12-21):** accepted the recommended answers in section 8 ("Start step 1"). Build order: file split, PDF phases 1-3, snap layout, PDF phases 4-7. Still needed before phase 4 ships: 10-15 real PDFs and forms.
