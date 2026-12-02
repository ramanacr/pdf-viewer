# End-to-end scenarios (Maestro)

Scripted runs of the app on a device or emulator, for checking it after a change without
watching the screen. Each flow in `flows/` drives one feature with [Maestro](https://maestro.dev)
(open-source, YAML); `run.sh` gives each flow a clean start on its document, runs it, checks the
files tools save on the host (`# expect-file`, `# expect-grep` in the flow's header) and the app's
crash log, and prints one line per flow:

```
PASS 05-organize
FAIL 11-output-preview: Assertion is false: ".*Cyan.*" is visible  [screen: e2e/out/11-output-preview.png, log: …]
13 passed, 1 failed
```

A screenshot is taken only when a flow fails.

## Run

Needs `adb` with one device or emulator, the app installed (or `--install <apk>`), Maestro's CLI
(`curl -Ls https://get.maestro.mobile.dev | bash`, Java 17 or later) and Python 3 with Pillow (it
makes the image-only scan the OCR flow reads).

```bash
src/PdfViewer.Android/e2e/run.sh --install src/PdfViewer.Android/bin/Debug/net10.0-android/io.github.ramanacr.pdfviewer-Signed.apk
```

A filter runs some flows only: `run.sh ocr`. A Debug build for this must embed its assemblies
(`-p:EmbedAssembliesIntoApk=true`), since Fast Deployment needs Visual Studio or `dotnet run`.

The test documents are `samples/SampleDocument.pdf` and the generated scan; they are pushed to
`/sdcard/Documents/pdfviewer-e2e` (out of reach of the `expect-file` clean-up in `/sdcard/Download`) and opened through the media store, as another app's "Open with" would. Waits are
long (minutes for Output preview and OCR) so the flows also pass on an emulator without hardware
acceleration.

## Flows

| Flow | Checks |
|---|---|
| 01-open-properties | The document opens; Document properties shows its version and 7 pages. |
| 02-view-menu | Outline, read mode (A+), single-page layout and a swipe to page 2, back to continuous, rotate view right and left. |
| 03-search | A search finds "Keyboard"; the results list shows it. |
| 04-annotate | A note and a rectangle; undo and redo; the note is in the annotation list. |
| 05-organize | Page 3 turned right and saved: the file has `/Rotate 90`. |
| 06-extract | Extract pages saves a PDF. |
| 07-protect | Protect with password saves a copy with `/Encrypt`. |
| 08-reduce | Reduce file size reports a smaller copy, or that the file is compact already. |
| 09-export-text | Export text saves a .txt with the document's text. |
| 10-checks | Accessibility check, Document safety and Preflight (with Save as JSON) show their reports. |
| 11-output-preview | The page's plates are listed (Cyan, Magenta). |
| 12-ocr | Make scanned pages searchable recognizes words; the copy has a ToUnicode text layer. |
| 13-redact | An area redaction saves a redacted copy. |
| 14-close-document | Close document goes back to the start screen. |
| 15-headers-footers | Header and footer (page numbers) saves a new PDF. |
| 16-split | Split, a PDF per page, into the Downloads folder (7 parts). |
| 17-insert-pages | Insert pages from a PDF (the scan) saves a combined PDF. |
| 18-merge | Merge PDFs (the open document and the scan) saves `Merged.pdf`. |
| 19-export-form-data | Export form data saves an XFDF with the form's fields. |
| 20-import-form-data | Import form data fills a field from an XFDF fixture (the dialog says 1 field filled). |
| 21-reset-form | Import, then Reset form, then Export: the exported XFDF no longer has the imported value. |
| 22-flatten | Flatten (form fields only) saves a flattened copy. |
| 23-sign | Sign with a certificate (`test.pfx`, password `test`) saves a copy with `/ByteRange`. |
| 24-verify-signatures | Signs, opens the signed copy from the Saved dialog; Verify signatures names the signer and says the document is intact. |
| 25-export-word | Export to Word saves a .docx. |
| 26-export-excel | Export to Excel saves an .xlsx. |
| 27-export-powerpoint | Export to PowerPoint saves a .pptx. |
| 28-export-images | Export pages as images (this page, PNG) saves a PNG. |
| 29-pdfa | PDF/A: check, then Convert a copy saves a copy with `pdfaid` metadata. |
| 30-pdf-from-pictures | PDF from pictures (a PNG fixture) saves a PDF with an image. |
| 31-pdf-from-text | PDF from a text file (a .txt fixture) saves a PDF. |
| 32-combine | Combine files (a picture and the scan) saves `Combined.pdf` with bookmarks. |
| 33-read-aloud | Read aloud shows its bar (Pause, Stop); Stop removes it. |
| 34-make-accessible | Make accessible saves a tagged copy (`/StructTreeRoot`). |
| 35-measure | Measure, a distance between two taps, reports its result and scale. |
| 36-clean-copy | Save clean copy of a document with an attachment: the copy has no `/EmbeddedFile`. |
| 37-embedded-files | Embedded files lists the attachment (a fixture) and saves it with its content. |
| 38-compare | Compare with another PDF (the scan) shows the report; Save as text saves it. |
| 39-print | Print opens Android's print preview (Copies, Paper size); Back returns. |
| 40-new-window | Open in new window with the scan; two tasks of the app are expected afterwards. |
| 41-camera | PDF from pictures → Take photos opens the camera app; Back returns to the start screen. |
| 42-edit-text | Edit text and images: a tap on a paragraph, typed text, Enter (a new paragraph), more text, Done; the List shows both paragraphs; Save writes the edited copy. |

## Fixtures and helpers

`run.sh` makes and pushes to `/sdcard/Documents/pdfviewer-e2e`: the sample, `scan.pdf`, `attached.pdf` (the sample with an
embedded file; needs `pypdf`), `test.pfx` (a throw-away certificate, password `test`; needs `openssl`), `form.xfdf`,
`e2e-picture.png` and `e2e-note.txt`. More header lines for a flow: `# expect-absent: <regex>` (the saved file must not
contain it), `# expect-tasks: <n>` (app tasks in `dumpsys activity` afterwards) and `# known-bug: <text>` (a failing check is
reported as `BUG`, not `FAIL`, and does not fail the run; a flow that passes again says so).

On the emulator Maestro now and then quits before a flow's first step (its log has no `... COMPLETED` or `... FAILED`
line); `run.sh` then restarts Maestro's device server, runs that flow again (up to twice) and prints a note, since that is
Maestro and not the app. A flow that runs longer than `FLOW_TIMEOUT` (default `45m`) is stopped and counts the same
way, so a Maestro that hangs before connecting does not stall the run.

`common/` holds the shared steps: `tool.yaml` (⋮ → Tools… → a tool, swiping the sheet), `save.yaml` (Android's save dialog,
sent to Downloads first, then the result dialog), `save-quiet.yaml` (the same for tools that only show a toast, which is too
brief to wait for: the host checks the file), `pick.yaml` (Android's document picker, to a fixture in Documents >
pdfviewer-e2e; it turns on "Show internal storage" in the picker's ⋮ menu), `ready.yaml` (waits for the document and
discards a "kept edits" prompt a former run left).


Not covered (they need a person or hardware): taking a photo, Read aloud's voice, windows in split screen.

Flow 40 once found a bug: the single-top `MainActivity` received the new-document intent itself (Android hands an intent
to the top instance of a single-top activity even with `NEW_TASK | MULTIPLE_TASK`), so no second window opened. New
windows now start `DocumentWindowActivity`, the same viewer with the standard launch mode.
