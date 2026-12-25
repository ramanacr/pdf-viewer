# Roadmap

What is planned next for PDF Viewer Native. Plans change; dates are not promised. Items marked
**help wanted** have an issue you can pick up. Read [CONTRIBUTING.md](CONTRIBUTING.md) first.

## Next

### Android
- Version 0.6: fixes for the problems that testers and users report, released to Google Play in
  stages.

### Engine packages (1.x)
New public API in minor versions; nothing that already works changes. All ten items below are in
version 1.1:
1. Export pages as JPEG, multipage TIFF and SVG (today: PNG only).
2. Write APIs: create form fields, and write bookmarks, links and document metadata (Info and
   XMP).
3. Support .NET 8 (LTS) as well as .NET 9 and 10.
4. Document comparison in the packages (today it is in the app only).
5. PDF/A-1a, PDF/A-2a and PDF/A-4; conversion to PDF/X.
6. Optional content (layers): list, show or hide, and flatten.
7. XFA forms: read them, and convert them to AcroForm.
8. Tables and flowing layout when you create a document.
9. HTML and DOCX to PDF.
10. PDF to HTML and EPUB; ZUGFeRD and Factur-X invoices.

### Web embed SDK (`pdfviewer-embed`)
Toward 1.0: the whole Adobe PDF Embed API (without analytics), plus the web viewer's tools, then a
stable API. One npm release per step; details in the
[SDK roadmap](https://ramanacr.github.io/pdf-viewer/sdk/#roadmap-to-10).
1. 0.5 (released): TypeScript types for the whole API, tests in a real browser, a changelog.
2. 0.6 (released): the rest of the Adobe API: bookmarks, file attachments, page
   zoom, the missing events, the user profile and status callbacks, annotation mode.
3. 0.7 (released): form field values and form data (XFDF, FDF, JSON) from your page.
4. 0.8 (released): text editing, undo and redo, print and download, passwords, viewer state from
   your page; a fuller headless engine.
5. 0.9: Firefox and Safari tested, accessibility review, more languages.
6. 1.0: a stable API.

## Something missing?

Open an [issue](https://github.com/ramanacr/pdf-viewer/issues) to suggest a feature or to offer
to build one.

## Done recently

- **Web embed SDK 0.8.1** (December 2026): [`pdfviewer-embed`](https://www.npmjs.com/package/pdfviewer-embed)
  tells your page when a page is drawn without some of its images or text, and how far a file came
  when it does not open; the web viewer draws very large images, and Enter works in its find box and
  password dialog when it is embedded ([changelog](packages/pdfviewer-embed/CHANGELOG.md)).
- **Web embed SDK 0.8.0** (December 2026): [`pdfviewer-embed`](https://www.npmjs.com/package/pdfviewer-embed)
  adds undo and redo, print and download, theme, night pages and side panel from your page,
  passwords given by your page, text editing and a choice of annotation tools in the config; the
  headless engine gains text with its positions, search, and large files read by ranges
  ([changelog](packages/pdfviewer-embed/CHANGELOG.md)).
- **Web embed SDK 0.7.0** (December 2026): [`pdfviewer-embed`](https://www.npmjs.com/package/pdfviewer-embed)
  reads and sets form fields from your page, resets the form, and moves form data in and out as
  XFDF, FDF and JSON, with an event when the reader changes a field
  ([changelog](packages/pdfviewer-embed/CHANGELOG.md)).
- **Web embed SDK 0.6.0** (December 2026): [`pdfviewer-embed`](https://www.npmjs.com/package/pdfviewer-embed)
  covers the rest of the Adobe PDF Embed API: bookmarks, file attachments, page zoom, Adobe's
  events, the user profile and file status callbacks, and annotation mode from your page
  ([changelog](packages/pdfviewer-embed/CHANGELOG.md)).
- **Web embed SDK 0.5.0** (December 2026): [`pdfviewer-embed`](https://www.npmjs.com/package/pdfviewer-embed)
  on npm with TypeScript types for the whole API, tests in a real browser, a
  [changelog](packages/pdfviewer-embed/CHANGELOG.md) and a rule for
  [which SDK works with which viewer](https://ramanacr.github.io/pdf-viewer/sdk/#versions-and-compatibility).
- **PdfEngine 1.0.0** (December 2026): the first stable release of the engine packages
  ([`PdfEngine.Vector.Skia`](https://www.nuget.org/packages/PdfEngine.Vector.Skia) and the two
  packages it brings). From 1.0.0 on, package validation blocks breaking changes until 2.0. See
  [Changes in 1.0](docs/developers.md#changes-in-10).
- **Android app on Google Play** (December 2026): version 0.5.1, after a closed test on 21 phone
  models (Android 9 to 17). It reads, fills in forms, annotates and edits text on the page, with no
  permissions. [Get it on Google Play](https://play.google.com/store/apps/details?id=io.github.ramanacr.pdfviewer).

For everything else, see the [releases](https://github.com/ramanacr/pdf-viewer/releases) and
[docs/features.md](docs/features.md).
