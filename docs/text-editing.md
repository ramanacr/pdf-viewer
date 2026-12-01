---
title: Word-like text editing (plan)
permalink: /text-editing/
---

# Word-like text editing: the plan

**Goal:** edit the text of a PDF page the way you edit a Word document. Click into a paragraph and a
caret appears there. Type, select, delete, paste and format, and the paragraph re-wraps on the page
as you type, in its own fonts.

This page is the plan and its status. It is updated as each phase lands.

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

- **Windows:** **Edit Text & Images** (`Ctrl+E`). Double-clicking a paragraph opens a plain text box
  over it, and the page shows the result only after the edit is committed.
- **Android:** a dialog.
- **Web viewer:** no text editing.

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
| 2. Windows: editing on the page | Planned |
| 3. Paragraph operations | Planned |
| 4. Web viewer | Planned |
| 5. Android | Planned |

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
