# PdfViewer.Android: the engine on a phone

An Android app that runs **the project's own C# PDF engine, `PdfEngine.Vector`, on the device**,
and draws pages with the same portable Skia renderer (`PdfEngine.Vector.Skia`) as the browser
demo. One pure-C# engine runs on Windows, in the browser and on Android.

Status: **version 0.5.1, [on Google Play](https://play.google.com/store/apps/details?id=io.github.ramanacr.pdfviewer)** (see docs/android-release.md). Phase 1 reads,
phase 2 fills forms and annotates. Later changes add shapes, text boxes, stamps and **Save** into
the opened file. The document tools (pages, forms, security and signatures, redaction, convert,
create, read mode, read aloud, checks) bring it to the Windows app's features, except those listed
in [Not on Android](#not-on-android). It builds, the reader has been run on an Android 13
emulator, and every document tool is driven end to end by the Maestro suite in [`e2e/`](e2e/README.md)
on an Android 9 emulator (see [what is verified](#what-is-verified)). It has not been run on a
physical phone yet.

- **No permissions at all.** The manifest has no `INTERNET` permission and no storage
  permission. A document comes through the system document picker, which grants access to the
  one file the user picks (read access, and write access where the provider allows it); the app
  keeps that grant for its recent list. **Save** writes edits back only to a file Android granted
  write access to. A copy with edits is written through the system's save dialog, which grants
  access to the one file the user names.
  Backups are off (`android:allowBackup="false"`).
- **No telemetry.** No analytics, no crash reporting, no network code.
- **Document JavaScript never runs.** The engine has no script interpreter.
- Messages on screen are written for users or name an exception type. They never quote
  document text.

## Features

| Feature | Notes |
|---|---|
| Open a PDF | **Open** starts the system document picker (Storage Access Framework, `ACTION_OPEN_DOCUMENT`). Other apps can also hand the app a PDF: "Open with" (`ACTION_VIEW` on a `content:` URI) or their share sheet (`ACTION_SEND`). Files up to 256 MB are read into memory. |
| Rendering | `SkiaVectorRenderer` on a worker thread, page by page, nearest the current page first, plus one screen above and below. |
| Scrolling | Vertical continuous scroll with fling. |
| Zoom | Pinch zoom around the fingers, double tap for 2.5× or back to fit width (0.5× to 8×). A keyboard's + and − zoom by steps, 0 fits the width. |
| Keyboard shortcuts | With a hardware keyboard (a Chromebook, a keyboard cover), the Windows app's shortcuts: `Ctrl+O` open, `Ctrl+S` save, `Ctrl+Shift+S` save a copy, `Ctrl+P` print, `Ctrl+F` search, `F3` and `Shift+F3` next and previous match, `Ctrl+C` copy, `Ctrl+A` select the page's text, `Ctrl+Z` and `Ctrl+Y` undo and redo, `Ctrl+D` document properties, `Ctrl+E` edit text and images, `Ctrl+1` fit width, `Ctrl+4` read mode, `Ctrl+B` page grid, `Ctrl+Shift+N` night pages, `Ctrl+R` and `Ctrl+Shift+R` rotate the view, `Ctrl+W` close the document, `F11` full screen, `Alt+Left` and `Alt+Right` back and forward through jumps, `PageDown`, `PageUp`, `Home` and `End` between pages, `Delete` the chosen annotation, the arrow keys nudge it 1 point (`Shift`: 10) the way the screen shows, `Enter` opens its comment, `Tab` and `Shift+Tab` choose the next and previous annotation, and `Esc` lets go of it, or acts as Back within the app (it never leaves it). A form field's dialog takes `Enter` as Next. |
| Close document | **⋮ → Close document** (`Ctrl+W`) goes back to the start screen; unsaved edits ask first (save, discard or cancel). |
| Deep zoom | Each page has one bitmap of at most 2.4 megapixels. At a deeper zoom, the part of the page in view is drawn over it in 512 × 512 tiles at the zoom's own scale (`PageTiles`), nearest the centre first, so 8× stays sharp. Tiles are kept in a 48 MB LRU cache (`TileCache`), bitmaps in a 96 MB one; while a pinch runs, the last tiles are stretched. |
| Outline | **⋮ → View → Outline**: the document's bookmarks as an indented list; tap one to go to its page. |
| Pages | **⋮ → View → Pages**: a grid of page thumbnails, the current page marked; tap one to go to it. |
| Text selection | Long press selects the word under the finger. Two handles extend the selection, also onto earlier and later pages; the pages scroll while a handle is held near the top or bottom edge. **Copy** puts it on the clipboard (each page's part in reading order, joined by line breaks); **All** takes every page the selection is on. Highlight, underline and strike-out mark every page the selection spans, one annotation per page, as one undo step; **Redact** marks every page too. The rules are the desktop viewer's (`ViewerTextLayout`, `ViewerTextSpan`): lines, words, selection bands, line-end hyphens removed. A document that does not allow copying (its permissions, ISO 32000-2 Table 22) selects nothing and says so. |
| Share | **⋮ → Share**: the system share sheet with the document's own content URI and read access for the chosen app. No file is copied and no permission is needed. It sends the file **as saved**: with unsaved edits the app says so first and offers to save them (then shares), share without them, or cancel. Where the file cannot be written, Save offers a copy (share that copy to send the edits). |
| Recent files | The empty screen and **⋮ → Recent files** list up to 12 documents with their last page; long press removes one. The app keeps the picker's grant (`takePersistableUriPermission`) and gives it back when a file leaves the list. The list (`files/recent.json`) holds locations, file names and positions only: no document text, no passwords. A file opened with `ACTION_VIEW` has no grant to keep and is not listed. |
| Restore | When Android ends the process in the background, the saved state reopens the document at the same page, place and zoom (a password is asked again; it is never stored). Unsaved edits come back too (see **Kept edits**). |
| Kept edits | When the app goes to the background with unsaved annotations or form values, they are written to one file per document in the app's private storage (`files/edits/<key>.<length>.<hash>.json`: the key from the SHA-256 of the document's location, the length and hash of the bytes the edits were made on; at most 8 documents keep edits, the oldest one no window shows goes first; an older single `pending.json` is moved to its document once) (`onSaveInstanceState` and `onStop`; a `ViewerEditSnapshot`: the changed and new annotations, the form values the reader set, the document's location and the SHA-256 of its bytes as opened; a file's annotation that did not change is kept by its id only). The snapshot is taken on the UI thread; the hash (computed at open), the JSON and the write run on a worker thread, and a snapshot larger than 32 MB is not kept. A new process that reopens the document from the saved state gives the edits back, still unsaved, with one undo step back to the file as opened. A document opened any other way (after the app was closed, from the recent list or `Open with`) whose bytes fit kept edits offers them: **Restore** or **Discard**. They fit only the same bytes, or those bytes with incremental updates after them (a save here appends one); after process death, if the file changed otherwise, the reader is told and the edits are dropped. The file is deleted when its edits are saved (before the write, so a crash after it cannot give saved edits back twice) or discarded, when a restore fails or the file can no longer be read; other documents' kept edits stay. An encrypted document's edits are not kept (they would be stored unencrypted). Nothing of it is logged; backups are off. |
| Page indicator | "3 / 24" in the toolbar. Tap it to go to a page. |
| Search | The engine's text extraction and search rules (the same as the desktop and the web demo). Highlights on the page, match count, previous and next. |
| Encrypted PDFs | Password prompt; a wrong password is refused. |
| Night pages | **⋮ → View → Night pages**: the engine's night mode, each page inverted after drawing. |
| Dark mode | The toolbar follows the system's dark theme, also when it switches while the app is open. |
| Rotation | The document stays open; the page at the top of the view stays there. |
| CMYK images | CMYK and YCCK JPEG images are decoded (the Skia backend's managed decoder) and drawn as on Windows. |
| Existing annotations and fields | The engine draws each annotation's and widget's appearance into the page. Fillable fields are tinted light blue (read-only ones are not). |
| Form filling | Tap a field. A text field opens a dialog with the soft keyboard: one line or several, hidden for a password field, at most the field's `/MaxLen` characters. **Next** (and the keyboard's Next key) keeps the value and opens the next field the reader can fill, page by page in each page's order, as Tab does on Windows; a check box or radio button is pointed to instead, since tapping it switches it. A check box or radio button switches at once. A combo box or list box offers its options (several for a multi-select list; an editable combo box also takes typed text). Read-only fields say so and do not change. After each value the engine writes it with a new appearance and recalculates calculated fields (formats, ranges and simple sums, the desktop's rules, **without** running the document's JavaScript); a value that a field's rule refuses goes back and the rule's message is shown. |
| Markup | Select text (long press, handles), then **Highlight**, **Underline** or **Strike** in the selection bar. |
| Ink and notes | **✎** opens the annotation bar. Its tools, then colour, undo, redo, reply, move, delete and close, are one strip that scrolls sideways (it fits a 360 dp phone). **Draw**: one finger draws on a page, two fingers still zoom. **Note**: tap where a sticky note goes, then type its comment. A note's icon stays 20 points (its `/Rect` does not change), but a tap within a 48 dp square around it chooses it at any zoom; an annotation under the finger that is smaller than the note, or another note's icon, keeps the tap, and of two notes the nearer one wins. |
| Colours | **Colour** in the annotation bar opens the web viewer's palette: Yellow, Green, Red, Blue and Black, each named (TalkBack reads the name and "checked") with a swatch, and **Default** (the kind's own colour). With a tool on, it sets the colour of that tool's new annotations; with an annotation chosen, it recolours that one (one undo step; not stamps); with neither, it first asks for which kind (highlights, underlines, strike-throughs, drawings, notes, text boxes and callouts, rectangles, ellipses, lines and arrows). The last choice for each kind is kept in app-private preferences (`annotation-colours`) and stays after a restart. The button and the markup buttons show the colour as a swatch; a stroke or shape is drawn in it while it is dragged. |
| Shapes | **Rectangle**, **Ellipse**, **Line** and **Arrow**: drag with one finger from one corner (or end) to the other; two fingers still zoom, and the page does not scroll while the tool is on. A drag shorter than 4 points adds nothing. Red by default (see Colours), 2 points wide, as in the web viewer; an arrow is a line with `/LE [/None /OpenArrow]`. |
| Text boxes | **Text**: tap where the box goes, then type. 12-point Helvetica, black by default (see Colours), on no background, at most 220 points wide and as tall as its text. The box is sized with the fonts and line wrap that the saved appearance uses, so no line is cut off; on a turned page the text reads upright as shown. Tap the box to change its text; the box fits the new text. Text with a character that no font on the device can draw is refused with a message (see limits). |
| Callouts | **Callout**: tap the spot the callout points to (a ring marks it), then tap where its text box goes, then type. A tap on another page starts again there. The text box is as wide as a text box and as tall as its text, with a 1-point border; the line has an open arrow at the spot and a knee next to the box, laid out on the page as shown (on a turned page too). Saved as Acrobat writes a callout: free text with `/IT /FreeTextCallout`, `/CL`, `/LE /OpenArrow` and `/RD` for the text box, with an appearance stream. The chosen callout shows a ring at its spot. **Move** then asks whether the text box or the spot moves, and the next tap says where; moving the box keeps the spot, and the line meets the box again. Each change is one undo step. The text follows the text box rules (a character without a font is refused). The rules live in the shared `ViewerEditSession` (`AddCallout`, `MoveCalloutAnchor`), the same as the web viewer. |
| Stamps | **Stamp**: choose one from the list, then tap where it goes. The list is the engine's stamps (`PdfStamps`): Approved, Completed, Confidential, Draft, Final, For Comment, For Public Release, Information Only, Not Approved, Not For Public Release, Preliminary Results, Received, Reviewed, Revised, Void, Expired, Top Secret and As Is, then the dynamic ones (Approved, Confidential, Received, Reviewed, Revised) with a second line "By *name* at 10:42, 25 Oct 2026". The name is asked once (or with **Your name…** in the list) and kept in the app's private preferences (backups are off); it goes into the document only. The stamp is centred on the tap at the engine's usual size for its label, kept on the page, and saved as `/Subtype /Stamp` with its `/Name` and the engine's designed appearance; on a turned page the appearance is turned by its form's `/Matrix`, so the stamp reads upright as shown. Tap it to choose it; **Delete**, undo and redo work as for other annotations. Move it with **Move** (see below); stamps cannot be resized yet. Resize it with its corner handles and turn it with the round handle above it: it turns about its centre and snaps to 15° steps within 4°, one undo step each (`ViewerEditSession.TurnStamp`); the turn is written into the appearance form's `/Matrix`, and a stamp from the file keeps its own appearance. |
| Custom stamps | The stamp list's **Custom stamp: a picture or PDF page…** opens the system picker (Storage Access Framework, `ACTION_OPEN_DOCUMENT` for `image/png`, `image/jpeg` and `application/pdf`; no permission). For a PDF of several pages the app asks which page. The shared core makes the stamp (`ViewerCustomStamp`: at most 20 MB of file, 10 MB and 12 million pixels for a picture, decoded at most 4 million pixels, 12 MB for the stamp made; a damaged picture or an encrypted PDF is refused, a JPEG loses its metadata, a PDF page keeps only its content and resources) on a worker thread, then asks whether to keep it. A failure, out of memory included, is told in a message. A tap places it, centred, 2 inches across its longer side, kept to its shape and on the page, upright on a turned page. It is written as a `/Stamp` named `Custom` whose appearance draws the picture or page as a form XObject, as the desktop app and the web viewer write one (a page stays vector content). Kept stamps are in the app's private files (`files/stamps`, `ViewerStampLibrary`: at most 30 stamps and 64 MB; backups are off), read back and checked again, listed in the stamp list with "(saved)", and **Delete a saved stamp…** removes one (stamps already placed stay in their documents). Kept edits (below) keep custom stamps too, each picture or page once. When they would pass the 32 MB cap, the stamps that do not fit are left out (with their replies), the other edits are kept, and the reader is told to save to keep those stamps. |
| Choose, move, edit, delete | Tap an annotation to choose it (outlined); a note (or any annotation with text, replies or a status) opens its thread. **Move** in the annotation bar, then a tap, puts the chosen annotation's top-left corner there (on its page; a callout asks first whether its text box or the spot it points to moves); one undo step. While Move waits, the bar shows what to tap and **Cancel**; a tap on another page keeps it waiting, and closing the bar or opening another document cancels it. **Delete** removes the chosen one with its replies. |
| Replies and status | The thread dialog shows the comment and its replies, indented, each with author, date and text, and the review status. **Reply** posts the text in the box; **Edit** changes the comment's text, and the reader's own replies have **Edit** and **Delete**; **Status…** sets Accepted, Rejected, Cancelled, Completed or None. **Reply** in the annotation bar opens the thread of the chosen annotation (a highlight or shape too). Replies and statuses carry the reader's name (asked once, the name stamps use, kept in private preferences). A reply is the reader's own (Edit, Delete) only when it was written on this device under that name (`files/edits/made-here.txt` keeps those ids): an imported or received reply with the same name is not. Deleting a reply or an annotation with replies under it asks first and says how many go and how many other people wrote. Written as the desktop viewer and Acrobat write them: a reply is a note with `/IRT`, `/RT /R`, the `Comment` icon and `/F 28`; a status is a hidden reply (`/F 30`) with `/State` and `/StateModel /Review`, "Accepted set by *name*". Each change is one undo step; deleting a comment deletes its replies and statuses. Lines are TalkBack headings and text in reading order; buttons are 48 dp. |
| XFDF | **⋮ → Comments → Export comments (XFDF)** writes every annotation with its replies (`name`, `inreplyto`, `replyType="reply"`) and statuses (`state`, `statemodel`) through the system's save dialog (`ACTION_CREATE_DOCUMENT`), then offers to share the file. **⋮ → Comments → Import comments (XFDF)** picks a file (`ACTION_OPEN_DOCUMENT`, at most 24 MB of file and the engine's 8 million characters) and adds its annotations as one undo step: names in use get new ids, replies are linked to their parents in the file or the document, annotations off the document's pages or outside the limits are left out and counted. The engine's reader takes no DTD and no external entities. No storage permission is needed. |
| Undo and redo | **↶** and **↷** in the annotation bar, for every annotation change (the store keeps 100 steps). |
| Annotation list | **⋮ → Comments → Annotation list**: every annotation with its page, kind, review status and the start of its text, replies under the annotation they answer; tap one to go to it (a comment or reply opens its thread). |
| Save | **⋮ → Save** (enabled with unsaved edits) writes the edits back into the opened file. It works when Android granted write access to that file: the document picker (`ACTION_OPEN_DOCUMENT`, with a persistable read and write grant where the provider allows it) or "Open with" with write access; a document provider that marks the file read-only (no `FLAG_SUPPORTS_WRITE`) counts as no access. The access check and the provider queries run on a worker thread. Without access, Save says so and offers **Save a copy**. While a save runs, a "Saving…" dialog that cannot be cancelled covers the app, so no edit, Back, Open or Share comes in between, and the saved state keeps no document (a new instance does not read a half-written file). The complete new bytes (the file as opened plus one incremental update, so signatures stay valid) are made first, then written in one go with mode `"wt"`; a provider that refuses `"wt"` is tried with `"w"` and `"rw"`, and a longer old file is cut to the new length. A provider behind a pipe can report its failure (`ParcelFileDescriptor.checkError`). The written length is checked where the descriptor tells it; where it cannot (a pipe), the save counts but is reported as unconfirmed, never as damage. If no mode opens the file, nothing was written: the reader is told the file is unchanged and is offered a copy. If writing fails part-way or the length differs, the bytes the file had (as read, or as last saved) are written back once, and the reader is told whether that worked and is offered a copy; the edits stay open and unsaved. A failure is reported even if the document was closed meanwhile. The provider's size and last-modified time are taken when the bytes are read; if they changed by Save time, Save asks first: replace, save a copy, or cancel. After this app's own save only the written size is compared, because a cloud or pipe provider may set its time later. After a save the document is not reloaded (its bytes are already what was written), the dirty state is cleared and the undo history stays, as in the desktop and web viewers. If an edit came in after the bytes were taken, the pending action (open, leave, share) asks again. Opening another file, leaving or sharing with unsaved edits asks first: save, discard, or cancel; when Save offers a copy instead, the pending open or leave goes on once the copy is saved. |
| Save a copy | **⋮ → Save a copy** opens the system's save dialog (`ACTION_CREATE_DOCUMENT`) with "*name* (edited).pdf". The bytes are the file as opened plus one incremental update with the edits (a damaged file is written whole, as on the web). A copy does **not** count as saving the opened file: the edits stay "not saved in this file", leaving still asks, and Share and the recent list still use the opened file as it is. Save writes the edits into the opened file only when the reader chooses Save. If writing fails, the unfinished file is removed. If Android ends the app while the save dialog is open, the edits are gone: the file the dialog created is removed and the reader is told, never written with other bytes. |
| Signed and certified files | The web viewer's rules (Acrobat's): a certification that allows no changes allows no edits, one for form filling allows only that, and a signed file is changed only by an incremental update, so its signatures stay valid. Before the first change the reader is told that changes are added as a new revision. A document whose permissions do not allow annotations or form filling is not changed. |
| Menu and Tools | The ⋮ menu has Save, Save a copy, Share and Print, then **View** (outline, pages, page layout, read mode, night pages, full screen, read aloud, rotate view) and **Comments** (annotation list, XFDF), then **Tools…**, **Document properties** and **Recent files**. **Tools** lists every document tool by what it is for (Pages, Forms, Protect and sign, Convert and export, Create, Read and accessibility, Inspect), each with a line that says what it does; a tool that needs a document is dimmed without one. The start screen offers **Open a PDF**, **PDF from pictures**, **Merge PDFs** and **All tools**. A tool that changes the document writes a **new PDF** through the system's save dialog and then offers to open it; the opened file is never changed by a tool. Long work runs on a worker thread behind a "working" dialog with **Cancel**; a cancelled or failed tool removes the file it started. Files come from the system picker and go to the save dialog or a folder you pick (Storage Access Framework): no permission is needed. |
| Windows (documents) | Android's form of the Windows app's tabs: each document can have a window of its own (a task: `FLAG_ACTIVITY_NEW_DOCUMENT` with `FLAG_ACTIVITY_MULTIPLE_TASK`, `ACTION_VIEW` with the read grant, and write when held). **⋮ → Open in new window…** opens a picked PDF or a recent file there; in split screen it takes the other half (`FLAG_ACTIVITY_LAUNCH_ADJACENT`), on a tablet or Chromebook it is a free-form window captioned with the file name. Recents shows each window by its file name. A document is open in one window at most: opening it again (picker, recent list, another app, a tool) brings its window forward (`ActivityManager.AppTask.moveToFront`, no permission). **⋮ → Documents** lists the open documents, the current one marked; tap one to switch, **✕** closes its window (one with unsaved edits comes forward and asks Save, Discard or Cancel). Each window has its own saved state, so a restore after Android ended the app reopens each window's document. `files/windows.json` keeps which task shows which document (location and file name only). One recent list for all windows. |
| Output preview | **Tools → Output preview**, as on Windows: the page separated into its process and spot plates by the engine (`PdfSeparationRenderer`, drawn by `SkiaDisplayListRasterizer`), 1000 px on the longest side. A list with a swatch per plate turns plates on and off; overprint simulation can be turned off; areas over a total ink limit (300 % to start, − / + or typed) are shown in green. Tap or drag on the page to read each plate's ink and the total there. The summary gives the most total ink and how much of the page is over the limit. ‹ › changes page; a new page cancels the render in progress. |
| Print | **⋮ → Print**: the system print dialog (printer, copies, pages, colour, paper), with the document as shown, edits included. An encrypted document is sent decrypted (the print service cannot open it); a document that does not allow printing is not printed. |
| Document properties | **⋮ → Document properties**: title, author, subject, keywords, dates, application, producer, PDF version, pages, page size, file size, tags, encryption, permissions and signatures. |
| Full screen | **⋮ → View → Full screen** hides the bars and the system bars; Back brings them back. |
| Page layout | **⋮ → View → Page layout…**: Continuous, Single page, Two pages (facing) and Two pages with cover, as on Windows. The choice applies to the open document and the next ones, kept in app preferences (`view-mode`) and in the saved state; changing it keeps the page in view at zoom 1. On a phone held upright the two-page choices say they are best in landscape or on a tablet. Rotate view works in every layout. |
| Single page | One page at a time, fitted to the screen's width and height. Swipe sideways to turn the page, as in e-book readers: it follows the finger with the next page beside it; a fling, or letting go more than a quarter of the screen out, turns it, less slides it back. Swiping up or down past the end of the page turns it too. Zoomed in, a drag scrolls the page first and turns it only at the edge. Pinch and double tap zoom; the page indicator follows. |
| Two pages (facing) | Pages side by side in rows of two, fitted to the widest row; each row centred and as tall as its taller page. With cover: page 1 alone, then 2–3, 4–5… Pinch, scroll and fling as in continuous; the indicator shows the page under the middle of the screen. |
| Rotate view | **⋮ → View → Rotate view right** or **left** (a keyboard's `Ctrl+R` and `Ctrl+Shift+R`, as on Windows) turns every page in the view by a quarter; the document does not change. The page in view stays in view. Pages are laid out turned in the chosen page layout (`ContinuousPageLayout.Rotation`); the pages and their deep-zoom tiles are drawn upright and turned on the screen, so no page is drawn again. Taps, selection, search highlights, links, annotations, handles and redaction marks follow the turn: they keep their points on the page. The turn stays when Android ends the app in the background; a newly opened document starts upright. The page grid shows pages upright. |
| Navigation history | Back (or `Alt+Left`) returns to where a link, an outline entry, the page grid or **Go to page** was used from, before it leaves the document; `Alt+Right` goes forward again. Ordinary scrolling is not kept, so Back never undoes reading (as `Alt+Left` on Windows). |
| Read mode | **⋮ → View → Read mode**: the text reflowed to the screen, page by page as you scroll, from the page in view ("Show earlier pages" adds those before it). Headings, paragraphs, lists, figure alternate text, quotes, code and table cells come from the document's tags; an untagged page is laid out from its lines (headings by larger text, list items by their marker). **A−** and **A+** change the size (kept). It follows dark mode and night pages; "Page 3 of 20" goes back to that page. It needs the document's permission to extract text for accessibility; text is selectable only when copying is allowed. Headings are TalkBack headings. |
| Read aloud | **⋮ → View → Read aloud**: the device's text-to-speech voice (no permission) reads from the page in view onward, and the pages follow. A bar at the bottom has **Pause**/**Resume** and **Stop**. Pages without text are skipped and counted. It stops when another document opens. |
| Accessibility check | **Tools → Accessibility check**: PDF/UA-1 issues (Matterhorn Protocol) by category and checkpoint, with how often, the pages, and how to fix them. Copy, or save as text. **Show the issues on their pages** lists them by page; a tap goes to the page and marks the element's place, until Back. |
| Make accessible | **Tools → Make accessible** asks for the language (the document's or the device's) and, for a tagged document, whether to replace its tags, then saves a tagged copy (`PdfAutoTagger`) and says what still needs a person. |
| Compare with another PDF | **Tools → Compare**: each page's text compared line by line with the page of the same number: a summary, then each page's added, deleted and changed lines (lines shown only when both documents allow copying). Pages are matched by number, so an inserted page shows the pages after it as changed. **See visual differences** shows each page pair drawn at the same scale as This PDF, Other PDF or Differences (both pages in light grey, differing pixels in red, deeper the more they differ; colour differences under a threshold, 10 % to start, are ignored), with the share of the page that differs; **All pages** gives that share for every page as a report. |
| Preflight | **Tools → Preflight**: Digital printing (basic) or PDF/X-1a readiness: fonts, image resolution, colour, ink, hairlines, transparency, spot colours, page boxes, output intent. The report never has page text. Total ink is measured on rendered plates at 36 dpi with overprint simulated, as on Windows. **Save as JSON** writes the report as the desktop's JSON export. |
| Search options | **Aa** (match case) and **\|ab\|** (whole word), "Match 2 of 14 (page 3)", and **List**: every match with its page and the text around it; tap one to go to it. |
| Polygons and connected lines | **Polygon** and **Lines** in the annotation bar: tap each point (a drag aims, with a dashed line from the last point; the point goes where the finger lifts). The bar shows the count, **↶** (take back a point), **Done** and **✕**; **Done** or a double tap finishes (a polygon needs 3 points, connected lines 2). Written with `ViewerEditSession.AddPolyline` in the kind's colour, one undo step. |
| Shape style | **Style** in the annotation bar, for a chosen rectangle, ellipse, line, arrow, polygon or connected lines: **Fill** (none or a palette colour), **Line** (solid, dashed, dotted) and, for lines and connected lines, **Start** and **End** (None, Open arrow, Closed arrow, Circle, Square, Diamond, Bar, Reversed open arrow, Reversed closed arrow, Slash), the desktop's list. A line's fill shows only with a closed ending. A file's own fill or dash stays "As it is" until changed. One undo step (`SetShapeStyle`). |
| Resize and drag | A chosen annotation shows handles (48 dp touch targets). Corner handles resize a rectangle, ellipse, text box, callout (its spot stays) or stamp; point handles move one point of a line, arrow, polygon or connected lines (`MoveVertex`). A drag that starts on the chosen annotation moves it. A dashed outline shows the result while dragging; each change is one undo step. Notes and ink are moved, not resized. |
| Measure | **Measure** in the annotation bar, or **Tools → Measure** (also for a document that does not allow annotations: the bar then has only Measure): Distance, Perimeter, Area, or the scale ("1 in = 10 ft"). Points are placed as for a polygon, with the result shown live. The scale is the page's own where a measuring viewport (`/VP` with `/Measure`) covers the first point, otherwise yours (kept on this device). The result dialog has **Copy** and, where annotations are allowed, **Add to page**: a measurement annotation as the desktop app and Acrobat write one (Line, PolyLine or Polygon with `/Measure` and `/IT`, the result as its label; `ViewerEditSession.AddMeasurement`), in measurement blue, one undo step. Moving one of its points measures it again. Points snap to the ends, middles and lines of the page's drawing within 12 dp, with a marker (a square on an end, a triangle on a middle, a diamond on a line; `PdfSnapIndex`, as on the desktop); dragging a measurement's point snaps too. **Snap to drawing: On/Off** in the Measure list places points freely instead, as Shift does on the desktop (kept with the scale). |
| Redact | **Tools → Redact** opens a redaction bar: mark count, **Area** (drag marks an area), **Find** (marks every match of a word or phrase), **↶**, **Apply** and **✕**; while redacting, **Redact** in the selection bar marks the selected text. Marks are red boxes; a tap removes one. **Apply** says what happens, then writes a new copy (`PdfRedactor.Apply`, the desktop's): the text, picture pixels, drawings, annotations and fields under the marks are removed for good and the areas filled black; the open file is unchanged. Marks are kept in memory only. |
| Edit text and images | **Tools → Edit text and images** (`Ctrl+E`), the desktop's editing (`PdfContentEditor`): one page at a time, from the current page, with ‹ › to change page; paragraphs and pictures are outlined. Tap a paragraph to edit it on the page, as in a word processor: the caret goes where you tapped and the system keyboard types into the paragraph, which re-wraps in its own fonts as you type (the engine draws the edited area once typing pauses). A long press (or a double tap while editing) selects a word; drag the handles to change the selection, and the floating menu has Cut, Copy, Paste and Select all. The bar over the keyboard sets the font, size, bold, italic, colour and alignment of the selection or of the text typed next, adds a paragraph below, and **Move…** selects the paragraph to drag or delete it. Enter starts a new paragraph, Backspace at the start joins the paragraph above and Delete (a hardware keyboard) at the end the one below; a paragraph that grows over another or a picture outlines it in red. With a hardware keyboard: arrows, Shift to select, `Ctrl+B`, `Ctrl+I`, `Ctrl+Z`, `Ctrl+Y`, `Shift+Enter` a line break, `Esc` to finish. A tap outside the paragraph, **Done** or Back (after a first Back closes the keyboard) writes the edit, one step of **Undo**; while editing, **Undo** undoes typing. Two fingers zoom and move the page; editing zooms in until the text is big enough. TalkBack reads the paragraph as an editable text. Drag the chosen paragraph or picture to move it. A picture can be resized (corner handle, or **Bigger**/**Smaller**), turned 90°, replaced with a picture from the device or deleted. **Add text** (tap where, then size, font, colour and bold) and **Add picture** (pick, then tap where). **List** picks items for TalkBack. **Undo** steps back one edit at a time. **Save** writes the edits as an incremental update in a new PDF; the open document is not changed. Not offered when the permissions or a certification forbid changes; a signed document is warned about first. An edit in progress is written before Save, another page or leaving the screen. |
| Organize pages | **Tools → Organize pages**: a grid of page thumbnails (drawn on a worker thread, the pages in view first, at most 160 kept). Tap pages to select them; a long press selects the run from the last selected one. Turn left or right, move earlier or later, **Move to…** (after a page; 0 puts them first), duplicate, add a blank page (the size of the page before it), delete (one page must stay), select all or none; each change is one undo step. **Save as…** writes a new PDF with the edits (`PdfPageAssembler.Build`) and offers to open it. Back with changes asks first. |
| Insert pages from a PDF | Pick a PDF (its password is asked when it has one) and the page its pages go after (the page shown by default; 0 puts them first). Saved as a new PDF. |
| Extract pages | Pages such as `1-3, 5` (the page shown by default), in the order typed, saved as a new PDF. |
| Split | Every N pages, or by ranges (`1-3, 4-6, 7-`, a file each), into a folder you pick: "*name* part 1.pdf" and so on. If it fails or is cancelled, the parts already written are deleted. |
| Merge PDFs | Also without an open document (the start screen offers it). Pick PDFs, then order them (move up, move down, remove, add more); the open document is first when one is open. Protected files ask for their password; a file that forbids page assembly is refused by name. One new PDF with a bookmark for each file. |
| Headers, footers and watermarks | **Tools → Headers, footers and watermarks** reads the marks the document has and starts from their settings. **Header and footer**: six text boxes with codes for the page number, page count, date and file name, font size, margins and the first number. **Bates numbering**: prefix, first number, digits, position and size, with an example. **Watermark**: text, opacity, angle, size, colour, in front or behind. Existing marks of a kind are replaced (or kept, when unticked). **Remove marks** removes the kinds ticked. Each result is a new PDF. Marks go on every page; watermarks are text only. |
| Protect with password | **Tools → Protect with password** saves a copy encrypted with AES-256: an open password (typed twice) and, optionally, a permissions password with print, copy, change, fill forms and comment boxes (copying for accessibility stays allowed). A document not opened with its permissions password asks for it first. Signatures in the copy are no longer valid, and the dialog says so. Unsaved edits are included. |
| Remove security | **Tools → Remove security** saves a copy without password or restrictions, with the permissions password (asked and checked when not known). Certificate (recipient) encryption is refused. |
| Sign | **Tools → Sign**: pick a `.pfx` or `.p12` file and type its password; the certificate is loaded in memory only and never kept. Reason and location are optional. The signature is visible in a corner of a chosen page (bottom right by default, upright on a turned page) or invisible. It is written as an incremental update into a new copy. There is no timestamp (the app has no internet permission). Refused when the permissions or a certification do not allow it. A visible signature can show a picture left of its details (`PdfSignatureLayout.ImageAndText`): **Draw…** opens a pad to sign on with a finger or stylus (the strokes are cut to their extent, on a transparent background), **Picture…** takes a picture of a signature or seal from the device. |
| Verify signatures | **Tools → Verify signatures**: an offline report for each signature: verdict, signer, time, whether the signer is trusted on this device, revocation from data in the document only, what it covers, changes after signing, certification level, reason, location and page. Copy, or save as text. |
| Document safety | **Tools → Document safety** lists scripts, launch actions, embedded files and links, with **Save clean copy** and **Embedded files**. |
| Save clean copy | A copy without active content, inspected again before it is written, then a list of what was removed and what was lost (bookmarks, encryption). |
| Embedded files | Attachments of the document and of its pages, with size and page. Tap one to save it through the save dialog; it is never opened. Program and script files get a warning. |
| Form data | **Tools → Import form data** (XFDF or FDF) puts the values into matching fields as unsaved edits and reports how many were filled, unchanged, unknown, read-only or refused (never naming fields). **Export form data** writes XFDF or FDF with the current values. **Reset form** (after asking) puts every field that is not read-only back to its default value. |
| Flatten | **Tools → Flatten** saves a copy with form fields and comments, form fields only, or comments only drawn into the pages. |
| Make scanned pages searchable | **Tools → Make scanned pages searchable**, as the desktop's OCR: the pages without text are drawn at 300 dpi and read on the device by Tesseract (English, `tessdata_fast` 4.1.0; Tesseract4Android 4.8.0, bound from its AAR), word by word, words read with little confidence left out. The words are added over the pages as invisible text (`PdfTextLayerWriter`, the desktop's), so search, selection, copy and read aloud work while the pages look as they did; pages that already have text are left alone. The result is a new PDF. Offline, no permission; the model ships in the app (about 4 MB, its SHA-256 checked at build time) and is copied to `files/tessdata` the first time. Refused when the permissions do not allow changes. |
| Export to Word, Excel, PowerPoint | **Tools → Export to Word / Excel / PowerPoint**: the engine's `DocxExporter`, `XlsxExporter` and `PptxExporter` (the desktop app's), from the document with its edits, on a worker thread, with "page n of N" and Cancel. The file goes through the save dialog; then **Open** or **Share**. A document that does not allow copying is not exported, as on Windows. |
| Export text | Each page's text in reading order under a "--- Page n ---" line (the desktop format), as a UTF-8 `.txt` file. A document with no text is probably scanned, and the app says so. |
| Export pages as images | PNG, JPEG (quality 90, 75 or 60), TIFF (Deflate-compressed RGB) or BMP, as on Windows, at 72, 150, 300 or 600 dpi, all pages, this page or a list such as `1-3, 5`. Each page is drawn with its edits within 9 megapixels (a larger page at less, and the app says so). One page goes through the save dialog; several into a folder you pick, as "*name*_page_0001.png" and so on. |
| PDF/A: check and convert | `PdfAValidator` checks the level the document claims (or PDF/A-2b), and lists each broken rule by ISO 19005 clause; **Other level…** checks 1b, 2b, 2u, 3b or 3u. **Convert a copy…** makes PDF/A-1b, -2b (default) or -3b with `PdfAConverter` (for 1b, transparency is flattened by the Skia renderer) and lists what could not be fixed. |
| Reduce file size | Keep pictures, 300, 150 (default) or 96 ppi, as on Windows. `PdfOptimizer` runs first, so the sizes before and after are shown before the save dialog; a copy that would not be smaller is not offered. Signed documents get a warning. An encrypted copy stays encrypted. |
| PDF from pictures | Also from the start screen, without an open document. **Choose pictures** or **Take photos** (the device's camera app, one photo after another, "Take another" or "Done"; served to it through the app's own non-exported provider in `cache/camera`, deleted once the PDF is saved, fails or is cancelled; no camera permission). Pick pictures, put them in order, choose A4 or Letter (by region; turned to the picture) or the picture's own size. JPEGs are carried as they are, without their metadata, and turned upright by their EXIF orientation; PNG, GIF and BMP are stored losslessly; WebP and HEIC as JPEG quality 90. At most 64 MB a file and 50 million pixels. A TIFF brings every page (at most 30 million pixels a page and 256 MB decoded from one file), each at its own resolution and turned by its orientation (`ViewerTiffReader`: uncompressed, PackBits, LZW, Deflate, CCITT Group 3 and 4 fax, JPEG; grey, black and white, RGB, palette, CMYK); a page it cannot read is left out and named in the done message. |
| PDF from a text file | A `text/plain` file (at most 32 MB) laid out on A4 or Letter in an embedded monospaced font (`PdfTextDocument`), so the text stays searchable. |
| Combine files | PDFs and pictures together, in the order you set. A picture is a page; a PDF brings its pages, bookmarks and form fields. One bookmark per file, named after it. Protected PDFs ask for their password. At most 256 MB in all. A TIFF brings a page for each of its pages, as in PDF from pictures. |

### Not on Android

What the Windows app has and this app does not, and why:

- **Signature timestamps and long-term validation (PAdES-B-LT, B-LTA).** They need a timestamp server and revocation data from the network, and this app keeps asking for no permission, internet included. Signatures are made without a timestamp and checked offline.
- **Office files** as a source for Create PDF (there is no Microsoft Office on a phone). A scanner's place is taken by the camera (**Take photos**).

## Architecture

```
 Android app (PdfViewer.Android, net10.0-android)
 ┌───────────────────────────────────────────────────────────────────────────┐
 │ MainActivity     toolbar, menu, search and selection bars, document       │
 │                  picker, outline, share, recent files, saved state;       │
 │                  .Edits: fields, markup, ink, notes, list, save, copy     │
 │                  .Colours: colour of new annotations, recolour            │
 │                  .Markup, .Measure: polygons, style, handles, measuring   │
 │                  .Tools: Tools sheet, pickers, save dialogs, print        │
 │                  .Pages*, .Convert*, .Security*, .Forms, .Reading*,       │
 │                  .Redaction: the document tools on the engine's APIs      │
 │ PageView         gestures, selection handles, render loop, tiles,         │
 │                  field tint, ink strokes, taps on fields and annotations  │
 │ ThumbnailView    page grid                                                │
 │ SkiaView         a View that Skia draws into (Android bitmap pixels)      │
 ├───────────────────────────────────────────────────────────────────────────┤
 │ PdfViewer.Web.Engine (net9.0, no UI; shared with the browser demo)        │
 │   ViewerDocument        open, render, search, outline                     │
 │   ContinuousPageLayout  page column, zoom anchoring, saved view           │
 │   PageTiles, TileCache  deep-zoom tiles within a byte budget              │
 │   PageImageCache<T>     rendered pages within a byte budget               │
 │   ViewerTextLayout      selection geometry and copied text                │
 │   ThumbnailGridLayout, ViewerOutline, RecentDocuments                     │
 │   ViewerEditSession     edits, their rules, writing, undo (shared store)  │
 ├───────────────────────────────────────────────────────────────────────────┤
 │ PdfEngine.Vector        parser, content interpreter → display list, text  │
 │ PdfEngine.Vector.Skia   Skia replay of the display list                   │
 │ libSkiaSharp.so         SkiaSharp.NativeAssets.Android 3.116.1            │
 └───────────────────────────────────────────────────────────────────────────┘
```

1. **The same engine layer as the web demo.** `ViewerDocument` was written for the browser
   but uses no browser API, so the app uses it as it is. The layout and the image cache are new,
   platform-neutral classes in the same project, so the tests run them on Windows
   (`tests/PdfEngine.Vector.Skia.Tests/AndroidViewerTests.cs`).
2. **Threads.** Unlike the browser, Android has threads: `PdfPlatform.CanStartThreads` is true,
   the engine's text prefetcher runs, and rendering and search run with `Task.Run` off the UI
   thread. `ViewerDocument` still runs one engine operation at a time.
3. **Drawing.** The renderer writes BGRA pixels. Each page or tile is copied once into an
   `SKImage` (native memory, not the Java heap) and kept in an LRU cache by bytes. A tile is the
   renderer's pixel region of the page (`ViewerDocument.RenderRegionAsync`); the renderer keeps
   each page's analysis, so its images are decoded once, not once per tile. `SkiaView` draws the
   visible pages and the search highlights with Skia into the pixels of an Android bitmap, which
   is then put on the view's canvas. SkiaSharp's own `SKCanvasView` does the same; it is in a
   separate package (`SkiaSharp.Views`), which the app does not need for this.
4. **No MAUI.** Plain .NET for Android keeps the dependencies to the engine, SkiaSharp and its
   Android native library, and keeps the APK small.

### Fonts

Android keeps its fonts in `/system/fonts`, under other family names than Windows: Roboto, Noto
Serif, Droid Sans Mono, Noto Sans CJK, Noto Sans Symbols and others. On Android:

1. `PdfPlatform.InstalledFontDirectory` is `/system/fonts` (`OperatingSystem.IsAndroid()`).
2. `SystemFontCatalog.Installed` is `SystemFontCatalog.ForAndroid()`: the fonts of that folder,
   with **family aliases** (`SystemFontCatalog.AndroidFamilyAliases`). When substitution asks for
   a Windows family that is not there, the alias names the Android family that stands in:

   | Asked for | Drawn with |
   |---|---|
   | Arial, Helvetica, Segoe UI, Verdana, Tahoma, Calibri … | Roboto (then Noto Sans, Droid Sans) |
   | Times New Roman, Georgia, Cambria, Palatino … | Noto Serif (then Droid Serif) |
   | Courier New, Consolas | Droid Sans Mono (then Cutive Mono) |
   | Monotype Corsiva, Segoe Script | Dancing Script |
   | Microsoft YaHei, JhengHei, Yu Gothic, Malgun Gothic | Noto Sans CJK SC, TC, JP, KR |
   | Segoe UI Symbol, Cambria Math | Noto Sans Symbols 2, Noto Sans Math |

3. `SkiaFontSource.MatchFamily` uses the same aliases when Skia's font manager does not have
   the family, so the Unicode fallback chain of the Skia backend works too.
4. **CFF fonts are catalogued too** (`.otf` files, and CFF faces in `.ttc` collections such as
   Noto Sans CJK): the Skia backend, the only renderer on Android, loads them itself. On the
   Android 13 emulator the catalog has 218 faces, 41 of them from `.otf` files and 14 Noto CJK
   faces. The Windows catalog reads them too (installed `.otf` fonts, drawn by DirectWrite and WPF).
   New text (text boxes, form fields, page text) can use a CFF face too. The engine embeds it as a
   CID-keyed CFF subset (`CIDFontType0`, `FontFile3 /CIDFontType0C`) with only the glyphs used and
   the subroutines they call. When a TrueType face can stand in, it is used first; a CFF face is
   used for the characters that only it has, such as Chinese, Japanese and Korean in Noto Sans CJK.
5. **Roboto's real bold.** Android 12 and later ship Roboto as one variable font. SkiaSharp
   3.116 has no API to set a variation axis, but Android's font manager reads
   `/system/etc/fonts.xml`, which names an axis value for each weight. `SkiaFontSource.LoadInstance`
   takes the bold instance from it (the style whose font data, the `head` table, is the same
   file) instead of emboldening the regular. On the emulator, "Weight" at 100 px has 7607 dark
   pixels regular, 10306 emboldened and 11140 with the bold instance.

Each substituted glyph is still placed and fitted by the document's `/Widths`, as on Windows.
Windows is unchanged: its catalog has no aliases, and every new path is behind
`PdfPlatform.IsAndroid`. Tests simulate Android on Windows (`PlatformGuardTests`).
### Cryptography

.NET for Android implements `System.Security.Cryptography` with the platform's own providers, so
MD5, SHA-1, SHA-256, AES and RSA are all available. The engine's `PortableCrypto` uses the
platform implementation wherever it works, and keeps its managed MD5 and AES only for runtimes
without them (browser WebAssembly).

## Build and install

Prerequisites: the .NET 10 SDK, its `android` workload, the Android SDK with platform 36, and
JDK 17 or 21. The app targets API level 36 (`net10.0-android`), which Google Play requires
(docs/android-release.md).

```powershell
dotnet workload install android
dotnet build src/PdfViewer.Android -f net10.0-android -c Release -p:AndroidPackageFormat=apk `
  -p:AndroidSdkDirectory="<Android SDK>" -p:JavaSdkDirectory="<JDK>"
adb install -r src/PdfViewer.Android/bin/Release/net10.0-android/io.github.ramanacr.pdfviewer-Signed.apk
```

- **Package format.** A Release build makes an Android App Bundle (`.aab`) for Google Play;
  `-p:AndroidPackageFormat=apk` makes an APK to install with `adb`. Debug builds make an APK.
- **SDK 10.** If several SDKs are installed, pin SDK 10 (a `global.json` that you do not commit),
  so that the net10.0-android workload is used. CI does this too. Without the SDK 10 workload,
  `-p:AndroidNet9=true` builds `net9.0-android` with the .NET 9 workload (API 35): fine for the
  emulator and `adb`, refused by Play.
- **Signing.** The build signs the package with the .NET SDK's per-user debug key, which is outside
  the repository. That is what `adb install` needs. The repository holds no keystore. The store
  release (`.github/workflows/android-release.yml`) signs with the upload key from GitHub secrets;
  see docs/android-release.md.
- **Windows path length.** The Release build compiles the startup code ahead of time (Mono AOT).
  From a very deep checkout path, that step fails with `Precompiling failed … condition 'corlib'
  not met`. Build from a short path (for example `subst P: <checkout>`).
- **CI.** `.github/workflows/android.yml` builds the APK on Ubuntu, checks that the manifest
  asks for no permission, and uploads the APK as the `pdf-viewer-android-apk` artifact. It is a
  separate workflow that runs only when the app or the code it is built from changes, so the
  main CI job is not slowed down. It also checks that the target API level is 36 and that the
  store listing in `fastlane/metadata/android/en-US/` is within the stores' length limits.
- **Store images.** `scripts/android_store_images.ps1` makes the launcher icons
  (`Resources/mipmap-*`) and the 512 × 512 store icon from `assets/app_icon.png`, and runs
  `scripts/android_feature_graphic.py` for the 1024 × 500 feature graphic (the icon, the name and
  the first phone screenshot). `scripts/convert_icons.ps1` renders the icon from the SVG master
  `assets/app_icon.svg` (original project art) and runs the store-images script.

### Size

The Release APK holds two ABIs, `arm64-v8a` (phones) and `x86_64` (emulators): **24.7 MB**
(23.5 MiB; 24.1 MB for the proof of concept). The largest parts, per ABI, as measured for the
proof of concept: `libSkiaSharp.so` about 9 MB, the .NET assemblies about 5.2 MB, the Mono runtime about 3.2 MB, ahead-of-time code for
`System.Private.CoreLib` 1.7 MB. An arm64-only APK would be about half that size. OCR adds Tesseract's native libraries (about 7.5 MB per ABI: Tesseract, Leptonica, libjpeg, libpng) and the 4 MB English model; the sizes above were measured before it. Google Play delivers one ABI per device from the app bundle.

## What is verified

On the development machine (Windows 11), with the Android 13 emulator image (Pixel 3a, API 33,
x86_64, 1080 × 2220), the Release APK was installed with `adb` and driven with `adb shell input`.
The test PDFs were written in code (6 pages with an outline, a CMYK JPEG, bold and 2 pt text;
and one encrypted without the copy permission). Screenshots were taken, not committed. The store
screenshots (`fastlane/metadata/android/en-US/images/phoneScreenshots/`, 30 November 2026) are
taken by `e2e/store/shots.sh` on an Android 9 emulator at 1080 × 2160 (see `store/play/README.md`).

| Checked | Result |
|---|---|
| Install and start | Starts, shows the empty state. |
| Document picker | **Open** shows the system picker; the chosen file opens. |
| Rendering and fonts | A 3-page test PDF with non-embedded Helvetica, Helvetica-Bold, Times-Roman and Courier draws all text: Roboto, Noto Serif and Droid Sans Mono, fitted to the widths. Shapes and colours are correct. |
| Roboto bold | The bold instance is found ("sans-serif", weight 700) and used for Helvetica-Bold; see Fonts for its ink. |
| CMYK JPEG | The image draws in its colours (yellow to red in its left half, cyan to blue in its right half), not black and not blank. |
| Deep zoom | Double tap to 2.5×, then + three times to 8×: a 10 pt label is drawn with pixel-sharp edges (one pixel of antialiasing), no seams seen between tiles. |
| Outline | **⋮ → Outline** lists "Chapter 1: Start (1)", "Chapter 2: Middle (3)", indented "Section 2.1 (4)", "Appendix (6)"; tapping Section 2.1 shows page 4. |
| Pages | **⋮ → Pages** shows the 6 thumbnails in 3 columns with page 4 marked; tapping page 2 shows page 2. |
| Selection and copy | A long press selects "fox"; dragging the end handle extends it to "dog." and then to the end of the next line; **Copy**, then a paste into the search field, gives the selected text (checked for one word and for two lines). |
| Copy permission | In the PDF without the copy permission a long press selects nothing and shows "This document does not allow copying its text." |
| Share | **⋮ → Share** shows the system share sheet with the file's name (Bluetooth, Drive, Gmail, Messages offered). Nothing was sent. |
| Recent files | After a restart the empty state lists the file with its last page; tapping it opens it there. The page follows scrolling (recorded when the app goes to the background). **⋮ → Recent files** lists both test files. |
| Restore after process death | At 8× on page 1: Home, `adb shell am kill`, the process is gone; starting the app again gives a new process that shows the same document at 8× at the same place. |
| Encrypted PDF | The AES-128 fixture (`tests/PdfViewer.Tests/Fixtures/encrypted.pdf`) asks for its password, refuses a wrong one, opens with the right one and renders (proof of concept run). |
| Search | "android" finds 6 matches on 3 pages; highlights sit on the words; next match works (proof of concept run). |
| Night pages, dark mode, rotation | Pages are inverted; dark mode and landscape keep the document open (proof of concept run). |
| Permissions | The merged manifest has no `uses-permission` element (also checked by CI); `dumpsys package` lists no runtime permission. |
| Logs | No crash, no unhandled exception and no SELinux denial for the app in `logcat` during the run. |
| Form filling (phase 2) | With a test form written in code: a tap on the name field opens the dialog with the soft keyboard; "Ada Lovelace" is drawn into the field. The comb field with `/MaxLen 5` takes only "12345" of nine typed digits. The check box and a radio button switch on a tap; the combo box changes from Paris to Rome; the list box selects Banana. Fields are tinted. |
| Save a copy (phase 2) | **⋮ → Save a copy** offers "form (edited).pdf" in the system's save dialog. The saved file starts with the original bytes unchanged and adds one incremental update. After saving, opening another file does not ask about unsaved changes. With the app ended (`am kill`) while the save dialog was open, **Save** leaves no file behind and the reader is told the changes were lost. With unsaved edits, **Share** first says that it sends the file as opened. |
| Annotations (phase 2) | A long press and **Highlight** or **Strike** mark a word; **Draw** draws a stroke with one finger; **Note** and a tap place a note after its text is typed. A tap on the drawing outlines it; **Delete** removes it and **↶** brings it back. **⋮ → Annotations** lists "Highlight", "Strike-through", "Drawing" and "Note · Check this". With unsaved changes, **Open** asks to save a copy, discard or cancel (since **Save** was added, the question offers Save instead). |
| Save (into the opened file) | **Not yet run on the emulator or a phone.** Checked by `AndroidSaveTests` on the desktop and by the Android compile check only. |
| Document tools (Maestro suite) | All 41 flows in [`e2e/flows/`](e2e/flows) pass in one run on an Android 9 emulator (API 28, x86_64, software rendering), 30 November 2026: every tool on the Tools sheet, the View and Comments menus, OCR, Output Preview, compare, print, the camera and **Open in new window**. Each flow checks the file a tool writes (by name and, where it matters, by its text) or what the screen shows. Documents are opened with `ACTION_VIEW` intents. |
| Editing text on the page | On the Android 9 emulator (AOSP keyboard), 2 December 2026: a tap on a paragraph shows the caret and the keyboard; the keyboard's composing text is underlined and typed text re-wraps the paragraph, drawn by the engine once typing pauses; the floating menu (Paste, Select all, then Cut, Copy, Paste); bold on a selection; the first Back closes the keyboard, the second writes the edit. The Maestro flow `42-edit-text` (tap, type, Enter, Done, List, Save) and the editing flows 04, 13, 20 and 22 pass. |

The runs found these bugs, all fixed: the soft keyboard service was asked for under the wrong
name (`InputService` instead of `InputMethodService`), which crashed the search bar; SELinux
logged a denied file lock for every font read, now avoided with `System.IO.DisableFileLocking`;
the page indicator and the recent list could take the last page while the page view had no size
yet; the selection handles of a short word overlapped; the selection bar pushed the pages down
(it is now drawn over them).

## What is not verified

1. **Each feature on a physical phone.** The checks above ran on the x86_64 emulator. The Google
   Play closed test (November to December 2026) ran the app, arm64 builds included, on about 20
   testers' phones from Android 9 to 17 (Samsung, Pixel, Xiaomi, OnePlus, vivo, Huawei, Infinix)
   with no crash or ANR in Play's vitals, but testers did not report on each feature.
2. **Pinch zoom**, and with it the stretched tiles while a pinch runs and the two-finger zoom
   while the draw tool is on. `adb` cannot send a
   two-finger gesture. The pinch code uses Android's `ScaleGestureDetector`; the zoom-anchoring
   math and the tile geometry are unit-tested.
3. **"Open with" from another app's own chooser**, sharing and restoring such a file (its grant
   comes with the intent), and the go-to-page dialog. The e2e suite opens files with `ACTION_VIEW`
   from `adb`, not through another app.
4. **Android 14 and 15.** On Android 15 apps are drawn edge to edge; the layout uses
   `fitsSystemWindows`, which should keep the toolbar below the status bar, but it was not seen.
5. **Restore through the system's recent-apps screen** (only a new start from the launcher
   intent was tried), and restore of a password-protected file (the password is asked again).
6. **Performance and memory** on real documents: large pages, many images, CJK text, a large
   CMYK JPEG (the managed decoder is slower than a native one), memory under pressure.
7. **Certificate-encrypted PDFs.** RSA is available on Android, but the app has no certificate
   store and was not tested with such a file.
8. **The colour choice and the note tap target on a device.** The Colour button, its dialogs (the
   swatches, TalkBack, the dark theme), the kept choice after a restart and the 48 dp note target
   were built by CI but not run on an emulator or phone; the shared logic is unit-tested
   (`AndroidColourTests.cs`).

## Known gaps

1. **Fonts.** Emoji fonts are bitmaps and are not used. A variable font other than those that
   `fonts.xml` lists by weight still gets simulated bold.
2. **Rendering** has the Skia backend's gaps (see its README): arithmetic-coded and 12-bit JPEG
   images are not decoded, and small text has slightly less ink than Direct2D draws.
3. **Selection** spans at most 200 pages. No floating copy toolbar: the bar over the pages holds the actions.
4. **Annotations:** a custom stamp is placed with a tap at its usual size (the web viewer also takes a dragged box); turning a stamp is by touch only (no TalkBack or keyboard route). Text
   with a character that no font on the device has is refused with a message. CFF2 (variable CFF)
   fonts are not used for new text.
5. **Recent files** lists only files with a persistable grant (the document picker gives one);
   a file another app handed over with `ACTION_VIEW` is opened but not listed.
6. **Kept edits** are kept for at most 8 documents. The undo history before Android ended the app is not
   kept (one undo step goes back to the file as opened). **Save** needs write access to the opened file: a file from the recent
   list that was opened before this version (a read-only grant), or from an app that handed over
   read access only, can only be saved as a copy. A content URI cannot be replaced atomically,
   so a write that fails part-way can leave the file incomplete when writing the previous bytes
   back fails too (the reader is told and offered a copy). Save over a provider that changes a
   file without changing its size or last-modified time cannot tell that it changed, and after
   this app's own save only the size is compared until the file is opened again. If Android
   ends the process during a save, the write stops part-way and the file may be incomplete.
7. **Markup needs a text selection**, so a document that does not allow copying cannot be
   highlighted. A note's larger tap target (48 dp) can take a tap meant for a link or a larger
   annotation next to the icon. With the draw tool on,
   one finger only draws: scrolling needs the tool off.

## Tests

- `tests/PdfEngine.Vector.Tests/PlatformGuardTests.cs`: Android simulated on Windows (font folder,
  alias catalog, threads), family aliases in `Match`, `FindFamily` and `Fallbacks`, the alias
  table covering every family that substitution asks for, and CFF faces in the Android and
  desktop catalogs.
- `tests/PdfEngine.Vector.Tests/CffSubstituteFontTests.cs` and
  `tests/PdfEngine.Vector.Skia.Tests/CffSubstituteRenderTests.cs`: a CFF font built in code
  (as Noto Sans CJK) is loaded, shaped, measured, embedded as a CFF subset and drawn back.
- `tests/PdfEngine.Vector.Skia.Tests/AndroidViewerTests.cs`: the page layout (fit width, visible
  and current pages, zoom anchoring, rotation, search rectangles), the image cache, non-embedded
  text drawn with an aliased stand-in through `ViewerDocument`, and a variable font's bold
  instance from the font manager (Windows' Bahnschrift).
- `tests/PdfEngine.Vector.Skia.Tests/AndroidAppTests.cs`: tiles (which ones cover the view, cut
  edges, stretched during a pinch, stitched tiles equal to the whole page), the tile cache, word
  selection and handles, the copy permission, the outline list, the thumbnail grid, the recent
  list (order, capacity, a restart, damaged files) and a saved view restored in a new size.
- `tests/PdfEngine.Vector.Skia.Tests/AndroidEditTests.cs`: touches mapped to page points (gaps and
  margins on no page, zoomed and scrolled), the form value rules (/MaxLen, line breaks, read-only,
  options, states), fields written, drawn and saved as an incremental update, a value refused by the
  field's rule, certified documents (no changes; form filling only, with the notice once), notes, ink
  and highlights made from touches and read back from the saved file, rectangles, ellipses,
  lines, arrows and text boxes saved with their appearance streams (short drags add nothing), editing and deleting a file's
  own annotation, undo and redo, the annotation list, and one save at a time.
- `tests/PdfEngine.Vector.Skia.Tests/AndroidColourTests.cs`: the palette and its names, one preference
  key per kind (none for stamps and replies), a kept colour read back only when it is a `#RRGGBB`
  colour, notes, ink, shapes and markup made with a colour (and without one, the default) read back
  from the saved file, recolouring with undo, and the note tap target (grown to 48 points only for
  notes, the smallest annotation still winning, a smaller neighbour keeping its taps, the nearer of
  two notes winning).
- `tests/PdfEngine.Vector.Skia.Tests/CustomStampTests.cs`: custom stamps in the shared core: a picture
  and a PDF page placed, drawn where expected (pixels) and saved as `/Stamp` `Custom`, a page as
  vector content, the shape kept, a turned page and a turned source page, undo, move and delete,
  the limits (too large, too many pixels, damaged, bad page, encrypted, huge PDF), no script or
  external link copied, kept edits with custom stamps (each once, checked when read, too large not
  kept), and the stamp library in a folder (`ViewerStampLibrary`).
- `tests/PdfEngine.Vector.Skia.Tests/AndroidStampTests.cs`: the stamp tool's list, every standard stamp
  placed with a tap and saved (Save a copy) as `/Stamp` with its `/Name` and appearance, dynamic stamps
  with the name and date (refused without a name), stamps upright on pages turned 90, 180 and 270
  degrees, kept on the page, undo, redo and delete, and a stamp saved into a certified file as an
  incremental update after the unchanged signed revision (the current verdict is pinned; see known
  gap 8).
- `tests/PdfEngine.Vector.Skia.Tests/AndroidCommentTests.cs`: replies and review statuses written as
  the desktop writes them (`/IRT`, `/RT /R`, `/F 28`, the Comment icon; a status `/F 30` with `/State`
  and `/StateModel /Review`) and read back by another reader, `None` clearing a status, own replies
  edited and deleted with undo, a file's status shown as the comment's status, an XFDF export imported
  into another document as one undo step (threads and statuses kept, annotations off its pages left out),
  and kept edits: JSON round trip, given back to the same bytes (or those bytes with an update after them),
  form values, damaged or invalid kept edits refused without a change.
- `tests/PdfEngine.Vector.Skia.Tests/AndroidSaveTests.cs`: **Save** (`ViewerSaveBack`): nothing
  to save, no write access, a file changed since it was opened (and replacing it), one save at a
  time, the bytes written being the file as opened plus an incremental update, the dirty state
  cleared and the undo history kept, a failed or short write that leaves the edits unsaved, and a
  certified file saved back with its signature still valid; a file that cannot be opened for
  writing left unchanged, the previous bytes written back after a failed or short write, an
  unconfirmed length, a copy that leaves the opened file unsaved, and the stamp after a save.
- `tests/PdfEngine.Vector.Skia.Tests/CmykJpegTests.cs`: the CMYK and YCCK JPEG decoder.
