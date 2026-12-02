---
title: Word-like text editing (plan)
permalink: /text-editing/
---

# Word-like text editing: the plan

**Goal:** edit the text of a PDF page the way you edit a Word document. Click into a paragraph and a
caret appears there. Type, select, delete, paste and format, and the paragraph re-wraps on the page
as you type, in its own fonts.

This page is the plan and its status. All five phases are done: the plan is complete.

## What exists today

The engine (`PdfEngine.Vector/Editing`) already edits by **paragraph**:

- **Reading.** `PdfContentEditor.Read` finds a page's paragraphs (`TextBlocks`): lines grouped by
  baseline spacing, size and alignment, with hard line breaks found.
- **Writing.** `PdfContentEditor.Apply` with `PdfReplaceText` replaces a paragraph's text.
  - `BlockLayout` re-wraps it within the paragraph's width and alignment. Each character takes the
    look of the old character it stands for.
  - The result is written as an incremental update. The rest of the page's content stream and its
    order are kept.
- **Fonts.** The document's own font is used when it has the glyph. Otherwise a close installed font
  is used, embedded as a subset.
- **Scripts and layout.** Right-to-left, Indic shaping, kerning and vertical writing are handled.
  New text (`PdfAddText`) takes a font, size, weight, slant and colour.

The apps:

- **Windows:** **Edit Text & Images** (`Ctrl+E`). Double-clicking a paragraph edits it on the page
  (phase 2): a caret and a selection, the paragraph re-wrapped in its own fonts as you type, and a
  formatting bar.
- **Android:** Edit text and images (phase 5): a tap edits a paragraph on the page, with the system
  keyboard, selection handles and the formatting bar.
- **Web viewer:** Edit text in the demo (phase 4): the same editor, drawn on the page.

## What "Word-like" adds

| Today | Goal |
| --- | --- |
| One style per paragraph is reported | Every run of text has its own font, size, bold, italic and colour |
| No way to change the format of existing text | Bold, italic, font, size, colour on any selection |
| Plain text box over the page | A caret and a selection drawn on the page itself |
| Result seen after commit | The paragraph re-wraps on the page as you type |
| One undo step per commit | Typing undo while editing; one document undo step per finished edit |
| Paragraphs are edited one at a time | Enter splits a paragraph, Backspace at its start joins it to the one above |
| Windows only, Android by dialog | Windows, web viewer and Android |

## Limits (as in other PDF editors)

- **Each paragraph is its own frame.** Text does not flow from one paragraph, column or page into the
  next. A paragraph that grows becomes taller and can overlap what is below it. The editor shows when
  it does.
- **Only text with fonts can be edited.** Scanned pages need OCR first. Text drawn as outlines is not
  text and cannot be edited.
- **Fonts may be replaced.** A character that the document's font does not have (a subset font) is
  written in a close installed font.
- **Edits invalidate signatures.** Editing a signed document makes the signature invalid. The app
  asks first, as it does today.

## Phases

Each phase is a pull request that is tested and usable on its own.

### 1. Engine: rich runs, format edits and a layout preview

- **Runs.** `PdfEditableText.Runs`: the paragraph's text as runs of one look each (font family,
  size, bold, italic, colour), with their offsets in `Text`.
- **Format edit.** `PdfFormatText(page, textId, start, length, format)`: a new look for a range of an
  existing paragraph, re-laid and written as other edits are. A run whose look changes is written in
  the matching installed font when the document's own font has no such face.
- **Preview.** `PdfContentEditor.Preview(page, textId, text, styles)`: lays the edited paragraph out
  as `Apply` would, without writing anything. It returns lines and caret stops (one per position in
  the text, so the stops also bound each character), so an editor can draw the caret and the
  selection and know where each character will land.
- **Tests:**
  - runs read from mixed-style paragraphs;
  - a format edit on a word, a line and a whole paragraph;
  - preview and apply give the same layout;
  - all existing editing tests still pass.

### 2. Windows: editing on the page

- **Editing on the page.** An editor surface replaces the text box over the paragraph:
  - **Caret and selection:** drawn on the page from the preview's caret stops.
  - **Keys:** arrows, `Ctrl`+arrows by word, `Home` and `End`, `Shift` to select, and mouse drag and
    double-click to select a word.
  - **Clipboard:** cut, copy and paste as plain text.
- **Live result.** The edited paragraph is drawn from the preview while you type: the actual fonts,
  wrapping and alignment, not an approximation. The page is written once, when the edit is done.
- **Formatting bar:** font, size, bold (`Ctrl+B`), italic (`Ctrl+I`), colour and alignment, on the
  selection or for the text you type next.
- **Undo:** `Ctrl+Z` undoes typing while editing. The finished edit is one step in the document's undo
  history.
- **Tests:** in `tests/PdfViewer.Tests`, for key handling, selection, formatting, commit and undo.

### 3. Paragraph operations

- **Enter** splits a paragraph into two with the same look. **Backspace** at the start of a
  paragraph joins it to the one above. **Delete** at its end joins the next one.
- **A new paragraph** below the current one, in its style.
- A paragraph that would overlap the text below it is outlined, so you can move one of them.

### 4. Web viewer

The same editor in the browser viewer, over the same engine preview. It is drawn on the page's
canvas, with the caret and selection in its overlay. It includes the formatting bar and keyboard
handling of phase 2.

### 5. Android

Editing on the page instead of the dialog:

- tap to place the caret;
- the system keyboard, with selection handles;
- the formatting bar of phase 2.

## Status

| Phase | Status |
| --- | --- |
| 1. Engine: runs, format edits, preview | Done |
| 2. Windows: editing on the page | Done |
| 3. Paragraph operations | Done |
| 4. Web viewer | Done |
| 5. Android | Done |

The plan is complete.

### Phase 1

The engine API (`PdfEngine.Vector.Editing`), all of it added beside the 1.0 API:

- `PdfEditableText.Runs`: `PdfTextRun(Start, Length, FontName, FontFamily, FontSize, Bold, Italic, Color)`.
  A space or line break belongs to the run before it.
- `PdfFormatText(page, textId, start, length, PdfTextStyle)`, and `PdfReplaceText.Styles`: ranges of
  the new text with a `PdfTextStyle` (family, size, bold, italic, colour; what is not set is kept).
  - A new size scales the character on its baseline, and a new colour is set for it. Lines break by
    the new widths.
  - A weight, slant or family the character's document font does not have is written in the
    installed face of that family. Without a family, the installed family that looks like the
    document's font is used. The whole word is written in installed faces, so one word never mixes
    designs.
- `PdfContentEditor.Preview(document, page, textId, text, styles)`: a `PdfTextPreview` with `Lines`,
  `Carets` (one per position, 0 to the text's length), `Bounds`, `Overflows` and `Warnings`. It runs the
  same layout as `Apply`, and drops the fonts and objects it makes.

Tests: `ContentEditingRichTests` (runs, format edits on a word, a line and a whole paragraph, styled
replacement, preview against apply). The test project targets Windows, where the whole suite runs in
CI. While this phase was written, the new tests and the existing editing tests (content, kerning,
cursive, Indic, shaping, vertical and tate-chu-yoko editing) also ran on Linux against the engine's
net10.0 build, with Liberation and DejaVu fonts and the engine's own text extraction in place of
PDFium. The new tests passed there. The existing ones gave the same results before and after the
change; the ones that failed need Windows fonts. Edits without styles write the same bytes as before.

Known limits:

- Lines keep the paragraph's line spacing, so a much larger word can touch the line above it.
- A word made more than about a quarter larger than the rest of its line can read back as a
  paragraph of its own (paragraphs are grouped by size).
- A bold or italic face is taken from the installed fonts, even when the page has that face of the
  font for other text.

### Phase 2

The engine, added beside the 1.0 API:

- `PdfReplaceText.Alignment`: a new alignment for the paragraph. Every line is laid out again in it,
  from the paragraph's left edge (a first-line indent is not kept).
- `PdfContentEditor.Preview(document, PdfReplaceText, options)`: the preview of a replacement, with its
  styles and alignment.

The Windows app:

- **`ParagraphEditor`** (`PdfViewer/Editing`, no WPF): the text, the look of every character (its base
  from the paragraph's runs, and the change made while editing), the caret and the selection, the
  pending look for the next typed text, and typing undo.
  - Moves: by character and word, `Home` and `End` on the laid-out lines, `Up` and `Down` keeping the
    position along the line, the text's start and end, `Shift` to extend.
  - Edits: typing over the selection, `Backspace` and `Delete` (`Ctrl`: by word), cut, copy and paste
    as plain text through `ITextClipboard`, a word or everything selected.
  - Format: bold, italic, family, size and colour of the selection or the pending look, and the
    alignment (`Ctrl+L`, `E`, `R`, `J`, as in Word). Typed text takes the look of the character before it.
  - Clicks: the nearest caret stop on the line clicked, from the stops' baselines, so turned text
    works too.
  - Undo: consecutive typing (or deleting) is one step; a move, a format or a paste starts a new one.
  - The edit: one `PdfReplaceText`, with `Styles` only for characters whose look changed. An edit
    that formats nothing writes what a plain replacement writes.
- **`ParagraphEditSession`** (view model): after each change it asks the engine for a preview
  (through the revision's open document, off the UI thread, one at a time, the newest change winning).
  It gives the caret, the selection areas, the lines and the characters normalized to the page, and
  the look at the caret for the formatting bar. Ending it makes one revision, or none when nothing
  changed; `Esc` drops it. A write that is declined (a signed document) or fails leaves the edit open
  with its text. Save, closing, opening another file, form edits and OCR write an open edit first, so
  the save-or-discard prompt covers it. An edit begun while the last one is written waits for it and
  starts on the paragraph as the new revision has it.
- **Live result.** `LiveParagraphRenderer`: 150 ms after typing pauses, the edit is applied to the
  revision's open document without recording it. The result is opened, and only the paragraph's part of
  the page is drawn from it through the Direct2D path at the screen's scale, then the copy is closed. A
  newer change cancels the drawing under way. Until it arrives, or without Direct2D, the characters are
  drawn by WPF at the preview's caret stops, in each run's family, size, weight, slant and colour, over a
  backdrop that hides the paragraph as it was.
- **On the page.** `ParagraphEditorSurface` replaces the text box. It draws a blinking caret (the
  system's width and blink time) and the selection, and takes keys and text input, so IME and dead keys
  work. Mouse: click, drag, double-click for a word, triple-click for the paragraph. Clicking elsewhere
  or `Ctrl+Enter` keeps the edit; `Esc` cancels it. Screen readers see an edit box whose value is the
  text.
- **`TextFormatBar`** above the paragraph: font (the installed families), size, bold, italic, colour
  and alignment. Mixed values show blank.
- **New text** (Add Text) is still typed into a text box.

Tests: `ParagraphEditorTests` (keys and moves, `Home`, `End`, `Up` and `Down` over wrapped lines,
selection, clicks on straight and turned lines, typing over a selection, the clipboard, formats on a
selection and as the pending look, alignment, undo grouping, composing) and `ParagraphEditingViewerTests`
(the session over the engine's layout, a commit that is one undo step and reads back with its runs,
alignment, cancel and no-change make no revision, a turned paragraph). In `ContentEditingRichTests`,
a new alignment laid out as previewed. The editor's tests and the engine's editing tests also ran on
Linux against net10.0; the view model tests need Windows.

Known limits:

- Moves are logical: in right-to-left text, `Left` and `Right` go by the text's order, not visually.
- The live drawing makes the edit on a copy of the whole file each time, so on a very large document it
  comes later. The drawing from the layout shows meanwhile.
- The backdrop while the live drawing is not there is white (black in night mode), not the page.
- A one-line paragraph has no width of its own, so its alignment only decides which way it grows.
- The formatting bar turns with a rotated page's view only about its corner.

### Phase 3

The engine, added beside the 1.0 API:

- `PdfContentEditor.ParagraphSeparator` (U+2029) in `PdfReplaceText.NewText` ends a paragraph. The text
  after it is laid out below in the same frame (look, width, alignment, line spacing, direction), a
  paragraph's spacing further down: the document's own spacing to the nearest paragraph above or below,
  else a blank line, and never so little that the two read back as one. Read returns two paragraphs. A
  text ending with a separator has an empty line in the preview, for the caret.
- `PdfReplaceText.Joins`: paragraphs joined onto this one. Their text follows its text (each after a
  separator) as the edit's old text, their glyphs are the templates of their characters (so each keeps
  its look), and all of their lines are laid out again in the first paragraph's frame and taken out where
  they were, in the same text object too. A paragraph that runs another way is refused (Preview throws;
  Apply warns and leaves the paragraph as it was). `Preview(document, PdfReplaceText)` lays joins out too.

The Windows app:

- `ParagraphEditor`: `Enter` puts a separator at the caret (the caret goes on at the new paragraph's
  start); `Shift+Enter` is the line break `Enter` was. `Backspace` at the start of the edit joins the
  paragraph above (it becomes the edited one; the caret at the join); `Delete` at its end joins the one
  below. `FindParagraph` says which: `ParagraphNeighbours` takes the nearest text directly above or below,
  beside it along the lines; none when that one runs another way. `NewParagraphBelow` (formatting bar
  and context menu) ends the paragraph the caret is in. Empty paragraphs are left out of the edit
  written, so an empty new paragraph writes nothing. Splits and joins are in-session undo steps.
- The edit is still one `PdfReplaceText` (of the first paragraph, joining the others), so a split, a
  join or a new paragraph and the typing with it are one document undo step ("Split Paragraph",
  "Join Paragraphs").
- Overlaps: while the edited paragraph's layout reaches over a paragraph or image it did not reach
  before, that one is outlined in `WarningBrush` with a tooltip, and the status bar says so. The written
  paragraph does the same for the new revision's items.

Tests: `ParagraphOperationTests` (a split read back as two paragraphs with their runs and positions, a
split keeping mixed looks, a new styled paragraph, joins in separate and in one text object, a join
keeping looks, a join split again where it met, a refused join, split then join giving the text back); `ParagraphEditorTests` (Enter,
Shift+Enter, empty paragraphs, new paragraph below, joins with a fake neighbour finder, no neighbour,
undo); `ParagraphOperationViewerTests` (split and its caret, Shift+Enter, joins both ways in one undo
step, no neighbour, an empty new paragraph writes nothing, the overlap outline). The engine and editor
tests ran on Linux against net10.0, with a scratch test of the editor over the real engine; the view
model tests need Windows.

Known limits:

- A pasted line break stays a line break, not a new paragraph.
- A two-line paragraph split off a justified one reads back as left-aligned (justified needs three lines).
- A one-line paragraph has no width of its own: text joined onto it stays on one line.
- A paragraph's shadow (a twin drawn a hair off) joins only where the joined paragraph has a twin too.
- Paragraphs below are not moved down by a split; they are outlined when overlapped.

### Phase 4

- **Shared model.** `src/PdfViewer.Editing` (net9.0, trimmable): `ParagraphEditor`, `TextLook`,
  `ParagraphNeighbours`, `ITextClipboard`, moved from the Windows app, which references it, as does
  the web engine layer (and so the Android app). Namespaces did not change.
- **Engine layer** (`PdfViewer.Web.Engine`, UI-free):
  - `ViewerDocument` text edits: `ReadParagraphsAsync`, `PreviewTextAsync`, `ApplyTextEditAsync`,
    `UndoTextEditAsync` and `RedoTextEditAsync`, `RenderTextEditAsync`, `CanEditText`, `TextRevision`,
    `EditFonts`. Text edits have a base of their own (each an incremental update with an undo step;
    the history keeps the last 50 steps and at most 256 MB, dropping the oldest);
    the reader's annotations and form values are written over it again, so the current revision
    always has both. A region render fetches the faces it needs, as a page render does.
  - `ViewerTextEdit`: the paragraph session of the desktop app for a viewer: the editor, the engine's
    layout (one at a time, the newest change winning), and the caret, selection, characters, edit area
    and overlapped paragraphs and images in points of the page as shown (rotated pages too); the live
    drawing of the edited area; the edit written, refused when the document's text changed since its
    paragraphs were read.
- **Web viewer** (`Viewer.TextEdit.cs`, `wwwroot/js/text-edit.js`, `text-input.js`): Edit text in the
  toolbar (and the More menu). Paragraphs are outlined on hover; a double-click or a double tap edits
  one. A hidden text field has the focus, so input methods, dead keys and phone keyboards type into
  it; the clipboard goes through the browser's copy, cut and paste events (no permission prompt).
  The keys and the formatting bar are those of the desktop app. The caret, the selection and the
  characters (canvas `fillText` at the layout's positions, in the bundled Liberation faces) are
  drawn on a layer of the page; 250 ms after typing pauses the engine draws the edited area from a
  speculative edit (dropped after), which then shows instead, unless a newer change came. A click
  elsewhere, Done or `Ctrl+Enter` writes the edit; `Esc` drops it. In Edit text, undo and redo are
  the text edits'. Save and download write the current revision (an edit in progress first); the
  render worker reopens the new bytes.
- **Fonts.** A browser has none installed: the 12 Liberation files are written to the runtime's
  in-memory file system when Edit text starts, and given to the engine as its catalog.

Tests: `WebTextEditTests` in `PdfEngine.Vector.Skia.Tests` (an edit written as one text edit with undo
and redo, an edit of an older revision refused, an empty new paragraph writes nothing, a rotated page,
the live drawing, a join and a split, the overlapped paragraph, the reader's annotations kept over
text edits and their undo), and `tests/sdk/text-input.test.mjs` (keys, commands, mobile input types,
click counts, double taps). The model tests stay in `tests/PdfViewer.Tests`. The engine-layer tests
also ran on Linux (Skia's Linux native library), and the published app was driven in Chromium with
Playwright: edit mode, a double-click, typing, bold, Enter for a new paragraph, commit, download
(read back: the new text, the bold run, the new paragraph, an incremental update); and on an emulated
phone, a double tap, typed text and an input method's composition.

Known limits:

- Only the demo has Edit text; the embed SDK does not offer it.
- New characters come from the Liberation fonts: Latin, Greek and Cyrillic. Other scripts (Arabic,
  CJK) typed into a paragraph whose font lacks them are written without a glyph (the engine warns).
- The live drawing does not show the reader's annotations over the edited area.
- Text undo and annotation undo are separate: in Edit text, `Ctrl+Z` is the text edits'.
- An input method's composing text is drawn at the caret, underlined, in the look typed text takes;
  it goes into the paragraph (and is laid out) when it is committed.
- Text edit undo keeps the last 50 steps (and at most 256 MB of revisions).

### Phase 5

- **Shared pieces.** `TextInputBridge` (`src/PdfViewer.Editing`): a soft keyboard's calls on a
  `ParagraphEditor` (committed and composing text, the composing region, deleting around the caret in
  UTF-16 units or code points, setting the selection) in the offsets the keyboard sees, paragraph ends
  as `'\n'`; a `'\n'` it sends ends the paragraph. A surrogate pair is never cut. `ParagraphEditor.ReplaceRange`
  is the keyboard's replacement: a word being composed is one typing undo step and keeps the pending
  format. `ViewerTextEdit` takes the UI thread's `SynchronizationContext`: then its layouts and live
  drawings run on workers and are applied through it; `CaretAt(index)` places a selection's ends.
- **Android** (`ContentEditView.Text.cs`, `ParagraphInputConnection.cs`, `MainActivity.EditContentText.cs`):
  in Edit text and images a tap on a paragraph puts the caret there and shows the keyboard (a long
  press, or a double tap while editing, selects a word). The view is the editor: `OnCreateInputConnection`
  gives a `BaseInputConnection` over the bridge (text, multi-line, no full-screen editor, no Done key),
  composing text is underlined, and `InputMethodManager.UpdateSelection` follows every caret move
  (a change made another way, such as Undo or the bar, restarts the input). A hardware keyboard's keys
  are the desktop's: arrows, `Shift` to select, `Ctrl+B`, `I`, `Z`, `Y`, `A`, `X`, `C`, `V`, the
  alignments, `Enter` a new paragraph and `Shift+Enter` a line break, `Esc` finishes. A caret handle and
  start and end handles follow the finger (the page as shown, zoomed and rotated, and text that runs
  at an angle); a floating menu has Cut, Copy, Paste and Select all on the system clipboard (read only
  when Paste is chosen; nothing is copied from a document that forbids copying). Two fingers zoom and
  move the page, which is drawn again sharp at that zoom; editing zooms in so lines are at least 16 dp,
  and the caret stays above the keyboard (the window resizes for it, the page keeps its size).
- **Live result.** The characters are drawn at the layout's positions in the device's sans serif,
  serif or monospace face; 250 ms after typing pauses the engine draws the edited area with the edit
  made (a worker thread), shown while it is still of the edit as it is. Paragraphs and pictures the
  edited paragraph now reaches over are outlined in red.
- **Formatting bar** over the keyboard: Done, font (the paragraph's own or Arial, Times New Roman,
  Courier New), size, bold, italic, colour, alignment, new paragraph below, redo, and Move… (writes the
  edit and selects the paragraph's box to drag or delete). Each has a content description; bold and
  italic say whether they are on.
- **Ending.** A tap outside the paragraph (which then edits or selects what was tapped), Done, or Back
  writes the edit as one edit of the screen, one step of its Undo; the first Back closes the keyboard.
  While editing, Undo undoes typing. An edit that cannot be written (or a signed document's warning
  declined) stays open as typed. Save, another page, leaving the screen and closing or replacing the
  document write it first.
- **TalkBack.** While editing the view is an editable text: its node has the text, the selection, and
  the set-selection, set-text, clipboard and movement-by-character, word and line actions; text changes
  and caret moves are sent as text events.

Tests: `TextInputBridgeTests` in `tests/PdfViewer.Tests` (composing and committing, the cursor
position rule, corrections, the selection replaced, Enter, deleting around the caret and the
selection kept, emoji, the composing region shrinking, accents composed, the pending format, reading
around the caret) and `WebTextEditTests` (layouts on workers applied through the UI context). The
Maestro flow `42-edit-text` taps a paragraph, types, splits it with Enter, finishes, checks both
paragraphs in the List and saves the copy. On an Android 9 emulator (1080 × 2160, the AOSP keyboard)
the flow and the editing flows ran, and composing, the floating menu, Select all, bold on a selection,
the live drawing, the first Back closing the keyboard and the second writing the edit were checked by hand.

Known limits:

- The characters drawn before the engine's drawing comes are in the device's faces, not the paragraph's.
- An edit in progress is not kept if Android ends the app in the background (nor are the screen's
  other edits; they are kept until Save).
- The live drawing covers the edited area with white until it comes; a coloured background shows
  again with the engine's drawing.
- Text the keyboard sends with line ends (a multi-line paste from its clipboard) becomes paragraphs; Paste
  from the menu keeps line breaks.
- Handles are not dragged past the edge of the screen (the page does not scroll while one is held).
