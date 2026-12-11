# PdfEngine.Vector.Skia

A portable renderer for [PdfEngine.Vector](https://www.nuget.org/packages/PdfEngine.Vector). It
replays a page's display list on a [SkiaSharp](https://github.com/mono/SkiaSharp) CPU raster canvas
and returns BGRA pixels. It needs no GPU and no Windows API.

```csharp
using PdfEngine.Rendering;
using PdfEngine.Vector.Document;
using PdfEngine.Vector.Skia;

using var doc = await PdfVectorDocument.OpenAsync("input.pdf");
using var renderer = new SkiaVectorRenderer();
using RenderedPage page = await renderer.RenderDisplayListAsync(
    await doc.GetPageDisplayListAsync(1), new RenderRequest { PageNumber = 1, Dpi = 144 });
// page.Pixels: BGRA, premultiplied, page.Stride bytes per row.
```

To save pages as image files (PNG, JPEG, TIFF or BMP, or several pages in one TIFF file), pass a
`SkiaPdfRenderer` to `PdfSaveService`:

```csharp
using PdfEngine.Vector.Export;
using PdfEngine.Vector.Services;

using var pages = new SkiaPdfRenderer();
await using var editable = await PdfEditableDocument.OpenAsync("input.pdf");
var save = new PdfSaveService(pages);
await save.ExportPagesToImagesAsync(editable, "out", "input", 1, editable.PageCount,
    PdfPageImageFormat.Jpeg, dpi: 150, jpegQuality: 85);
await save.ExportPagesToTiffAsync(editable, "out/input.tif", 1, editable.PageCount, dpi: 200);
```

`PdfPageImageEncoder` encodes a `RenderedPage` that you rendered yourself.

For SVG, call `pages.ExportPagesToSvgAsync(editable, "out", "input", 1, editable.PageCount)`. Text
becomes glyph outlines. A page with transparency groups, soft masks or blend modes is written as one
embedded picture, so that it looks the same.

SkiaSharp brings the native Skia library for Windows and macOS. On Linux, add
`SkiaSharp.NativeAssets.Linux` (3.116.1); for WebAssembly or Android, the matching
`SkiaSharp.NativeAssets.*` package. Fonts that a PDF does not embed are taken from the installed
fonts; a host without installed fonts passes its own `SkiaFontSource`.

Semantic Versioning: no breaking change to the public API before version 2.0. Licence: MIT.
