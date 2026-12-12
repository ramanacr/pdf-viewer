---
title: Use the engine as a library
permalink: /developers/
---

# Use the engine as a library

The PDF engine of PDF Viewer is also a set of NuGet packages for .NET 8, .NET 9 and .NET 10 (`net8.0`, `net9.0` and `net10.0`). It is pure C#.
It opens, reads, searches, edits and saves PDF files, and the Skia package draws pages on any
platform that SkiaSharp supports.

Version 1.0 is the first stable release. The packages follow [Semantic Versioning](https://semver.org/):
until 2.0, a new version does not remove or change public API, and package validation checks every
release against the last one (see [Versions and releases](#versions-and-releases)).

## Packages

| Package | Contents | Dependencies |
| --- | --- | --- |
| [`PdfEngine.Abstractions`](https://www.nuget.org/packages/PdfEngine.Abstractions) | Contracts and models: documents, pages, geometry, render requests, text and search, annotations, forms, save options | none |
| [`PdfEngine.Vector`](https://www.nuget.org/packages/PdfEngine.Vector) | The engine: parser and repair, display lists, text extraction and search, annotations, forms, digital signatures, redaction, page organisation, saving | `PdfEngine.Abstractions`, CoreJ2K, System.Security.Cryptography.Pkcs |
| [`PdfEngine.Vector.Skia`](https://www.nuget.org/packages/PdfEngine.Vector.Skia) | A portable CPU renderer of the display list | `PdfEngine.Vector`, SkiaSharp 3.116.1 |

Install the renderer. It brings the other two packages:

```shell
dotnet add package PdfEngine.Vector.Skia
```

To read text only, without drawing, install `PdfEngine.Vector`.

## Minimal example

Open a PDF, print the text of page 1, search it, and save page 1 as a PNG:

```csharp
using PdfEngine.Rendering;
using PdfEngine.Text;
using PdfEngine.Vector.Document;
using PdfEngine.Vector.Skia;
using PdfEngine.Vector.Text;
using SkiaSharp;

using var doc = await PdfVectorDocument.OpenAsync("input.pdf");
Console.WriteLine($"{doc.PageCount} pages");

var text = new PdfVectorTextService();
Console.WriteLine(await text.ExtractPageTextAsync(doc, 1));

foreach (SearchMatch match in await text.SearchTextAsync(doc, "invoice", new SearchOptions { MatchCase = false }))
    Console.WriteLine($"page {match.PageNumber}: {match.ContextSnippet}");

using var renderer = new SkiaVectorRenderer();
using RenderedPage page = await renderer.RenderDisplayListAsync(
    await doc.GetPageDisplayListAsync(1), new RenderRequest { PageNumber = 1, Dpi = 144 });
var info = new SKImageInfo(page.WidthPixels, page.HeightPixels, SKColorType.Bgra8888, SKAlphaType.Premul);
using var image = SKImage.FromPixelCopy(info, page.Pixels.Span, page.Stride);
using var png = File.Create("page1.png");
image.Encode(SKEncodedImageFormat.Png, 100).SaveTo(png);
```

`PdfVectorDocument.OpenAsync` also takes a `byte[]`, a password, and resource limits
(`PdfSecurityLimits`) for untrusted input.

## Platforms

- **Windows and macOS:** SkiaSharp brings its native library.
- **Linux:** also add `SkiaSharp.NativeAssets.Linux` (3.116.1).
- **WebAssembly and Android:** add the matching `SkiaSharp.NativeAssets.*` package. The
  [web demo](https://github.com/ramanacr/pdf-viewer/tree/main/src/PdfViewer.Web) and the
  [Android app](https://github.com/ramanacr/pdf-viewer/tree/main/src/PdfViewer.Android) in the
  repository show how.
- **Fonts.** Text in fonts that a PDF does not embed is drawn with installed fonts. A host
  without installed fonts (for example a browser) passes its own `SkiaFontSource`.

## In a web page

To show PDF files in a web page without writing .NET code, use the [web embed SDK](sdk/index.md): one
script, an API like the Adobe PDF Embed API, and the engine running in the reader's browser.
It is also on npm as [`pdfviewer-embed`](https://www.npmjs.com/package/pdfviewer-embed).

## Safety

- The engine has no JavaScript interpreter. Document scripts and launch actions are reported,
  never run.
- Parsing is bounded: object counts, recursion, decompression size and execution time have limits.
- The engine opens no network connection itself. A signature timestamp comes through a client
  that your code supplies (`IPdfTimestampClient`).

## API reference

The generated API reference is at
[ramanacr.github.io/pdf-viewer/api/](https://ramanacr.github.io/pdf-viewer/api/), with short
guides. The XML documentation comments in the packages also show in your IDE.

More detail:

- [PdfEngine.Vector.Skia README](https://github.com/ramanacr/pdf-viewer/blob/main/src/PdfEngine.Vector.Skia/README.md):
  design, feature coverage, parity with Direct2D and known gaps.
- [Architecture](architecture.md) and the
  [engine design record](pdf-viewer-vector-migration/00_README.md).

## Versions and releases

Package releases have their own git tags: `engine-v0.1.0` gives version `0.1.0`. The
`packages.yml` workflow publishes them to nuget.org through Trusted Publishing. A local
`dotnet pack` gives version `0.0.0-dev` (see [Build from source](building.md#pack-the-engine-libraries)).

The package build uses the .NET 10 SDK, so each package has `net8.0`, `net9.0` and `net10.0`
assemblies. A build with an older SDK makes only the targets that SDK knows. Each pack also runs
package validation: the `net9.0` and `net10.0` assemblies must have all the API of the `net8.0` ones. From version 1.0, the pack also
compares the API with the last released package and fails on a breaking change.

## Changes in 1.1

Minor versions only add API. See the [roadmap](../ROADMAP.md#engine-packages-1x) for what comes next.

- **.NET 8.** The packages also target `net8.0` (LTS). The engine tests run against those assemblies
  in the package build.
- **Page images.** `PdfSaveService.ExportPagesToImagesAsync` writes PNG, JPEG, TIFF and BMP (before:
  PNG only); an overload takes a `PdfPageImageFormat` and a JPEG quality. `ExportPagesToTiffAsync`
  writes several pages to one TIFF file. `PdfPageImageEncoder` and `PdfTiffWriter`
  (`PdfEngine.Vector.Export`) encode pages you render yourself. `SkiaPdfRenderer`
  (`PdfEngine.Vector.Skia`) is the `IPdfRenderer` that these services take.
- **SVG.** `SkiaPdfRenderer.ExportPagesToSvgAsync` and `SkiaVectorRenderer.WriteSvgAsync` write pages
  as SVG sized in points: paths, text as glyph outlines, gradients, and images as embedded PNG. A
  page with transparency groups, soft masks, blend modes or regions the renderer cannot draw is
  written as one embedded picture instead (`SkiaSvgContent.Raster`), so it looks the same.
- **Properties and bookmarks.** `PdfDocumentInfo.WriteProperties` writes title, author, subject,
  keywords, creator, producer, dates and custom entries to `/Info` and to the XMP metadata (created
  when missing); `PdfDocumentInfo.WriteOutline` replaces the bookmarks, and takes back what
  `ReadOutline` returns. Both work on a `PdfUpdate`, for example in `PdfEditableDocument.Apply`.
- **Form fields.** `PdfFormDesigner.AddFields` creates text fields, check boxes, radio groups, combo
  boxes, list boxes and signature fields, with appearance streams for each state, and creates the
  form when the document has none. Fill them afterwards with `PdfFormFiller`.
- **Comparison.** `PdfComparisonService` and `TextComparer` (`PdfEngine.Comparison`, in
  PdfEngine.Abstractions) compare two documents word by word, with each changed word's page and box,
  by page text and pixels, and as a picture that marks the pixels that differ. Give the service any
  engine's renderer and text service, for example `SkiaPdfRenderer` and `PdfVectorTextService`.
- **PDF/A level A.** `PdfAFlavor.A1a`, `A2a` and `A3a`. `PdfAValidator` checks the tagged-structure
  rules (marked content, a structure tree, standard or mapped structure types, language tags), and
  `PdfAConverter` tags an untagged document first (`PdfAConversionOptions.Tagging`). Converting to a
  U level now claims U in the metadata (before: B). The Unicode rule of PDF/A-2 and -3 is reported as
  `6.2.11.7.2-1`, veraPDF's number (before: `6.2.11.7-1`).
- **Layers.** `PdfLayers` (`PdfEngine.Vector.Services`) reads the layers (optional content groups)
  with their default visibility, lock and the layer panel's order, and in a `PdfUpdate` adds a layer,
  renames it, sets whether it shows by default, and draws new content in it. On screen,
  `PdfVectorDocument.SetLayerVisible` and `ResetLayerVisibility` show or hide a layer without changing
  the file.
- **XFA forms.** `PdfXfa.Read` (`PdfEngine.Vector.Forms`) returns a document's XFA packets, the
  template's fields and the data's values, and tells static forms from dynamic ones.
  `PdfXfa.ConvertToAcroForm` fills a static form's AcroForm fields from the XFA data (with
  appearances) and removes `/XFA` and `/NeedsRendering`, so every reader shows the same form.
  Dynamic forms are refused.
- **Factur-X and ZUGFeRD invoices.** `PdfFacturX.Create` (`PdfEngine.Vector.Invoices`) embeds a
  Cross Industry Invoice XML (factur-x.xml, or xrechnung.xml for XRECHNUNG) with its relationship,
  converts the document to PDF/A-3b and adds the Factur-X metadata with its PDF/A extension schema.
  `PdfFacturX.Read` returns the invoice XML, its profile and metadata. The profile is read from the
  XML's guideline ID; the XML is not validated against the schema or the EN 16931 rules.
- **Export to HTML and EPUB.** `HtmlExporter.ExportHtmlAsync` and `ExportEpubAsync`
  (`PdfEngine.Vector.Export`) write reflowable XHTML from the same reading as the export to Word:
  headings, paragraphs, lists, tables, images and web links. The HTML is one file with its images
  inside; the EPUB 3 book has a chapter for each top-level heading and a navigation document.
- **Flow layout and tables.** `PdfFlowDocument` (`PdfEngine.Vector.Create`) lays out paragraphs
  (styled runs; left, centre, right or justified; indents and spacing), headings (written to the
  outline), bulleted and numbered lists, tables (fixed and shared column widths, column spans, fills,
  borders, header rows repeated on each page), images, rules and page breaks onto pages, with a header
  and footer that can show `{page}` and `{pages}`. Text is set in the standard PDF fonts or in
  installed fonts embedded as subsets with a ToUnicode map.
- **PDF/A-4.** `PdfAValidator` and `PdfAConverter` take `PdfAFlavor.A4` and `PdfAFlavor.A4f`
  (ISO 19005-4:2020, new `PdfAConformance.F`). Issues use the PDF/A-4 clause numbers. The converter
  writes a PDF 2.0 file without document information, identified with `pdfaid:part` 4 and
  `pdfaid:rev` 2020. PDF/A-4f keeps embedded files and associates them with the document.
- **PDF/A rule numbers.** `PdfAIssue.RuleId` now uses the clause and test number of the veraPDF
  validation profiles for every part, so a report compares rule by rule with veraPDF. Some IDs
  changed. For example, PDF/A-2 blend modes are `6.2.10-1` and page transparency `6.2.10-2`;
  annotation appearances are `6.3.3-2` to `6.3.3-4` (PDF/A-1: `6.5.3-4` to `6.5.3-6`); TrueType
  encodings are `6.2.11.6-2` and the cmap `6.2.11.6-1`; image and form XObject rules are `6.2.8-n`
  and `6.2.9-n`. Several combined issues are now split, one for each veraPDF test. PDF/A-2 and -3
  no longer report `/C` or `/IC` annotation colours, which only PDF/A-1 restricts.
- **PDF/X-4.** `PdfXConverter.Convert` (`PdfEngine.Vector.PrintProduction`) writes PDF/X-4
  (ISO 15930-7) for a CMYK printing condition whose ICC profile the caller gives
  (`PdfXConversionOptions.OutputProfile`): a PDF 1.6 file with a GTS_PDFX output intent, a TrimBox
  (and optional BleedBox) on every page, embedded fonts, RGB colour managed through sRGB, printable
  annotations drawn into the page, and the `pdfxid` identification in the XMP metadata.
  `PdfXValidator.Validate` checks the main PDF/X-4 requirements; it is not a complete validator.
- **HTML and Word to PDF.** `PdfHtmlConverter` and `PdfDocxConverter` (`PdfEngine.Vector.Create`)
  convert HTML and .docx files to PDF through the flow layout; `ToFlowDocument` returns the
  `PdfFlowDocument` to change before it is written. HTML: headings, paragraphs, inline formatting,
  nested lists, tables with column spans and repeated `<thead>` rows, preformatted text, quotes,
  images from `data:` URLs or a resolver you give, inline styles and simple `<style>` rules. Nothing
  is fetched from the network, scripts and form controls are ignored, and links stay text. Word:
  styles with their `basedOn` chains, Heading 1–6 as outline headings, numbered and bulleted lists,
  tables (grid widths, spans, merged cells, header rows), images, page size and margins, and the
  default header and footer with `PAGE` and `NUMPAGES`. The package is read with size and ZIP-bomb
  limits and its XML with DTDs prohibited; bad input throws `FormatException`. Superscript and
  subscript are set smaller but on the line.

## Changes in 1.0

Version 1.0 changes the API of `0.2.0-preview.1`. Update your code as follows. Code built against
`1.0.0-rc.1` needs no change: 1.0.0 has all of its API.

### Renamed types

| Before | After |
| --- | --- |
| `PdfEngine.Vector.Forms.PdfFieldBehaviour` | `PdfEngine.Vector.Forms.PdfFieldBehavior` |
| `PdfEngine.Vector.PdfA.PdfAFlavour` | `PdfEngine.Vector.PdfA.PdfAFlavor` |
| `PdfEngine.Vector.Forms.PdfFormFiller.Appearance` (nested) | `PdfEngine.Vector.Forms.PdfDefaultAppearance` (top-level) |
| `PdfEngine.Vector.Text.TextRect` | `PdfEngine.Vector.Text.PdfTextRect` |
| `PdfEngine.Vector.Parsing.MemoryByteSource` | `PdfEngine.Vector.Parsing.PdfMemoryByteSource` |
| `PdfEngine.Vector.Parsing.FileByteSource` | `PdfEngine.Vector.Parsing.PdfFileByteSource` |
| `PdfEngine.Vector.Parsing.MemoryRangeReader` | `PdfEngine.Vector.Parsing.PdfMemoryRangeReader` |
| `PdfEngine.Vector.Services.PdfNativeEngine` | `PdfEngine.Vector.Services.PdfVectorEngine` |
| `PdfEngine.Vector.Services.PdfNativeDocument` | `PdfEngine.Vector.Services.PdfEditableDocument` |
| `PdfEngine.Vector.Services.PdfNativeAnnotationService` | `PdfEngine.Vector.Services.PdfAnnotationService` |
| `PdfEngine.Vector.Services.PdfNativeAttachmentService` | `PdfEngine.Vector.Services.PdfAttachmentService` |
| `PdfEngine.Vector.Services.PdfNativeFormService` | `PdfEngine.Vector.Services.PdfFormService` |
| `PdfEngine.Vector.Services.PdfNativePageOrganizerService` | `PdfEngine.Vector.Services.PdfPageOrganizerService` |
| `PdfEngine.Vector.Services.PdfNativeRedactionService` | `PdfEngine.Vector.Services.PdfRedactionService` |
| `PdfEngine.Vector.Services.PdfNativeSaveService` | `PdfEngine.Vector.Services.PdfSaveService` |
| `PdfEngine.Vector.Services.PdfNativeSignatureService` | `PdfEngine.Vector.Services.PdfSignatureService` |
| `PdfEngine.Vector.Services.PdfNativeSafetyInspector` | `PdfEngine.Vector.Services.PdfSafetyInspector` |
| `PdfEngine.Vector.Services.PdfNativeSanitizer` | `PdfEngine.Vector.Services.PdfSanitizer` |

### Renamed members

| Before | After |
| --- | --- |
| `PdfFormFiller.ParseDA` | `PdfFormFiller.ParseDefaultAppearance` |
| `PdfFormFiller.Appearance.ColourOps` | `PdfDefaultAppearance.ColorOps` |
| `PdfAConversionOptions.Flavour` | `PdfAConversionOptions.Flavor` |
| `PdfAReport.Flavour` | `PdfAReport.Flavor` |
| `PdfAValidator.ClaimedFlavour` | `PdfAValidator.ClaimedFlavor` |
| `PdfAValidator.Validate` parameter `flavour` | parameter `flavor` |
| `PdfPreflightProfile.DeviceIndependentColour` | `PdfPreflightProfile.DeviceIndependentColor` |
| `PdfPreflightProfile.ListSpotColours` | `PdfPreflightProfile.ListSpotColors` |
| `PdfStamps.RotatedBounds` parameter `centre` | parameter `center` |

### Moved to a different namespace

| Type | Before | After |
| --- | --- | --- |
| `SystemFontCatalog`, `SystemFontFace` | `PdfEngine.Vector.Editing` | `PdfEngine.Vector.Fonts` |
| `PdfAnnotation`, `PdfAnnotationReader` | `PdfEngine.Vector.Services` | `PdfEngine.Vector.Annotations` |
| `PdfTextStrings` | `PdfEngine.Vector.Services` | `PdfEngine.Vector.Objects` |

### Other changes

- `PdfFieldValidationException`, `PdfDataNotLoadedException` and `PdfAConversionRefusedException`
  now derive from `PdfVectorException`. Their `Kind` is one of the new `PdfVectorErrorKind` values
  `FieldValidation`, `DataNotLoaded` and `ConversionRefused`. If you `switch` on `Kind` and the
  switch must cover every value (for example a switch expression without a default case), add these
  three values or a default case.
- `PdfAConversionRefusedException` no longer derives from `InvalidOperationException`. If you catch
  `InvalidOperationException` around `PdfAConverter.Convert`, also catch `PdfAConversionRefusedException`.
- If you catch `PdfVectorException` while you read a document that loads by HTTP ranges
  (`PdfRangedDocument`), let `PdfDataNotLoadedException` through. `PdfRangedDocument` catches it,
  loads the missing bytes and tries again.
- `PdfSignatureValidator.RevisionEnds` returns `IReadOnlyList<long>`. Before, it returned `List<long>`.
- New: `PdfObjectResolver.DecodeStream(PdfStream)` returns the decoded data of a stream. Use it
  instead of the stream decoder, which is now internal.

### Types and members that are now internal

These were implementation details. They are not part of the 1.0 API:

- Parsing: the lexer, the parser and their tokens, the byte-range loading internals and the
  cross-reference entries. The constructors and loaders of `PdfXrefTable`, `PdfObjectResolver`,
  `PdfPageTree` and `PdfPageNode` are internal. Their read members stay public, for example
  `PdfObjectResolver.Resolve` and `PdfXrefTable.Trailer`.
- Streams: `PdfStreamDecoder`, `PdfDecodedStream` and `PredictorDecoder`.
  Use `PdfObjectResolver.DecodeStream`.
- PDF functions, colour spaces (`PdfColorSpace` and its nested types), the graphics state and the
  content interpreter.
- Fonts: `PdfFont`, the font resolver, font program preparation, the standard 14 fonts tables and
  `TrueTypeFontFile`. `SystemFontCatalog.Load` is internal.
- PDF/A and XMP internals, the incremental writer, the page tree editor and other writing helpers.
- The paint observer (`IPdfPaintObserver`, `PdfPaintEvent`, `PdfPaintKind`) and `PdfVectorPage`
  (use `IPdfPage`).
- Security handlers: `Create`, `DecryptObject` and `EncryptObject`. You cannot derive your own
  security handler.
- `SkiaJpeg` in `PdfEngine.Vector.Skia` and `IPdfVectorPageVisual` in `PdfEngine.Abstractions`.

## Licence and support

MIT. Report problems and ask questions in the
[issue tracker](https://github.com/ramanacr/pdf-viewer/issues). Report security problems
privately, as [SECURITY.md](https://github.com/ramanacr/pdf-viewer/blob/main/SECURITY.md) says.
