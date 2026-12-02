using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using PdfEngine.Vector;
using PdfViewer.Models;

namespace PdfViewer.Services;

/// <summary>
/// Engine-neutral service contract managing PDF document loading, rendering, text search,
/// bookmark extraction, printing, and annotations.
/// </summary>
public interface IPdfDocumentService : IDisposable
{
    /// <summary>
    /// Gets or sets the active engine processing mode (Auto, Vector, Pdfium).
    /// </summary>
    PdfEngineMode EngineMode { get; set; }

    /// <summary>
    /// Gets the diagnostic report of how the specified page was rendered (Vector vs. PDFium fallback).
    /// </summary>
    PageEngineReport? GetPageEngineReport(int pageNumber);

    /// <summary>
    /// Gets whether a document is currently loaded.
    /// </summary>
    bool IsDocumentLoaded { get; }

    /// <summary>
    /// Gets the full path of the currently loaded document.
    /// </summary>
    string CurrentFilePath { get; }

    /// <summary>
    /// Gets the total number of pages in the currently loaded document.
    /// </summary>
    int PageCount { get; }

    /// <summary>
    /// Opens a PDF document from file path, optionally with password.
    /// </summary>
    Task<DocumentMetadata> OpenDocumentAsync(string filePath, string? password = null, CancellationToken ct = default);

    /// <summary>What the document's security settings allow, for the way it was opened.</summary>
    PdfEngine.Documents.PdfDocumentPermissions Permissions => PdfEngine.Documents.PdfDocumentPermissions.Unencrypted;

    /// <summary>
    /// The engine works on an in-memory decrypted copy (certificate-encrypted originals). Saving
    /// must never overwrite the original, and a saved copy is not encrypted.
    /// </summary>
    bool IsDecryptedCopy => false;

    /// <summary>
    /// Closes the currently active document and frees all engine resources.
    /// </summary>
    void CloseDocument();

    /// <summary>
    /// Extracts document metadata and properties.
    /// </summary>
    DocumentMetadata? GetMetadata();

    /// <summary>
    /// Gets original dimensions (points) for a given page.
    /// </summary>
    (double Width, double Height) GetPageDimensions(int pageNumber);

    /// <summary>
    /// The page's own /Rotate entry in degrees, which is what separates the coordinate space
    /// text and annotations are reported in from the one the page is drawn in.
    /// </summary>
    int GetPageIntrinsicRotation(int pageNumber);

    /// <summary>
    /// Synchronously renders a single PDF page into a frozen WPF BitmapSource.
    /// </summary>
    BitmapSource? RenderPage(int pageNumber, int dpi = 150, int rotationAngle = 0);

    /// <summary>
    /// Asynchronously renders a single PDF page into a frozen WPF BitmapSource with cancellation support.
    /// </summary>
    Task<BitmapSource?> RenderPageAsync(int pageNumber, int dpi = 150, int rotationAngle = 0, CancellationToken ct = default);

    /// <summary>
    /// The page as night mode shows it (colour-inverted). The default inverts the day bitmap on the
    /// CPU; the vector service draws the page inverted on the GPU (a Direct2D Invert effect).
    /// </summary>
    async Task<BitmapSource?> RenderPageInvertedAsync(int pageNumber, int dpi, int rotationAngle, CancellationToken ct = default)
    {
        var day = await RenderPageAsync(pageNumber, dpi, rotationAngle, ct).ConfigureAwait(false);
        return day == null ? null : NightModeImage.Invert(day);
    }

    /// <summary>
    /// A frozen, resolution-independent surface for the page (a vector drawing sized in points
    /// after rotation), or null when the page must be shown as a bitmap from
    /// <see cref="RenderPageAsync"/>. A surface is stretched to any zoom without re-rendering.
    /// <paramref name="nightMode"/> returns the colour-inverted page.
    /// </summary>
    Task<System.Windows.Media.ImageSource?> GetVectorPageSurfaceAsync(int pageNumber, int rotationAngle = 0, CancellationToken ct = default, bool nightMode = false)
        => Task.FromResult<System.Windows.Media.ImageSource?>(null);

    /// <summary>
    /// A pixel window (x, y, width, height) of the page as it appears at <paramref name="pixelsPerPoint"/>
    /// after rotation — the visible part of a zoomed page at exact device resolution. Null when the
    /// service cannot render regions.
    /// </summary>
    Task<BitmapSource?> RenderPageRegionAsync(int pageNumber, int rotationAngle, double pixelsPerPoint,
        int x, int y, int width, int height, bool nightMode, CancellationToken ct = default)
        => Task.FromResult<BitmapSource?>(null);

    /// <summary>
    /// A pixel window of a page of another document (an edit not yet made, shown while it is
    /// typed), drawn as <see cref="RenderPageRegionAsync"/> draws the open document's pages. Null
    /// when the service cannot render it.
    /// </summary>
    Task<BitmapSource?> RenderDocumentRegionAsync(PdfEngine.Vector.Document.PdfVectorDocument document, int pageNumber, int rotationAngle,
        double pixelsPerPoint, int x, int y, int width, int height, bool nightMode, CancellationToken ct = default)
        => Task.FromResult<BitmapSource?>(null);

    /// <summary>
    /// The same region rendered into a GPU texture another device can open (no readback), for a
    /// presenter that shows it directly. Null when the page is not drawn by Direct2D or the
    /// device cannot share; the caller then uses <see cref="RenderPageRegionAsync"/>.
    /// </summary>
    Task<PdfEngine.Vector.Direct2D.SharedTexture?> RenderPageRegionToGpuAsync(int pageNumber, int rotationAngle, double pixelsPerPoint,
        int x, int y, int width, int height, bool nightMode, CancellationToken ct = default)
        => Task.FromResult<PdfEngine.Vector.Direct2D.SharedTexture?>(null);

    /// <summary>
    /// Builds in the background what a later render of the region reuses (Direct2D: the
    /// tessellations at that scale), so a new zoom's tile only has to draw. Cancel it when the
    /// zoom changes again. Does nothing where regions are not rendered by Direct2D.
    /// </summary>
    Task PreparePageRegionAsync(int pageNumber, int rotationAngle, double pixelsPerPoint,
        int x, int y, int width, int height, bool nightMode, CancellationToken ct = default)
        => Task.CompletedTask;

    /// <summary>
    /// Extracts the hierarchical bookmarks / outline tree.
    /// </summary>
    ObservableCollection<BookmarkItem> ExtractBookmarks();

    /// <summary>
    /// The page's link annotations (/Link) with where they go, in /Annots order. Engines that
    /// cannot read them return none.
    /// </summary>
    IReadOnlyList<PageLink> GetPageLinks(int pageNumber) => Array.Empty<PageLink>();

    /// <summary>
    /// Searches the document for text query with match coordinates and snippet text.
    /// </summary>
    Task<List<SearchMatch>> SearchTextAsync(string query, bool matchCase = false, CancellationToken ct = default);

    /// <summary>
    /// Extracts all selectable text segments and their normalized bounding boxes from a given page.
    /// </summary>
    List<PageTextSegment> ExtractPageTextSegments(int pageNumber);

    /// <summary>
    /// Asynchronously extracts all selectable text segments from a given page.
    /// </summary>
    Task<List<PageTextSegment>> ExtractPageTextSegmentsAsync(int pageNumber, CancellationToken ct = default);

    /// <summary>The bytes of the open document as the service holds them (the latest in-memory revision).</summary>
    byte[]? CurrentBytes => null;

    /// <summary>
    /// Replaces the open document with a new revision of it (a form fill appended as an
    /// incremental update), keeping its file path: every engine re-reads it.
    /// </summary>
    Task ReloadFromBytesAsync(byte[] bytes, CancellationToken ct = default) =>
        throw new NotSupportedException("This document service cannot reload from memory.");

    /// <summary>
    /// The page's content as headings, paragraphs, list items and figures in reading order, for
    /// screen readers and read mode: from the document's tags when it is tagged, else inferred
    /// from the text layout.
    /// </summary>
    async Task<PdfViewer.Text.PageAccessibleContent> ExtractAccessibleContentAsync(int pageNumber, CancellationToken ct = default)
    {
        var layout = await ExtractPageTextLayoutAsync(pageNumber, ct).ConfigureAwait(false);
        return PdfViewer.Text.PageAccessibleContent.FromLayout(pageNumber, layout);
    }

    /// <summary>
    /// The page's text character by character, in reading order, for word-processor selection.
    /// The default builds it from the word segments (a space between words, a break between lines).
    /// </summary>
    async Task<PdfViewer.Text.PageTextLayout> ExtractPageTextLayoutAsync(int pageNumber, CancellationToken ct = default)
    {
        var words = await ExtractPageTextSegmentsAsync(pageNumber, ct).ConfigureAwait(false);
        return PdfViewer.Text.PageTextLayout.FromWords(words.OrderBy(w => w.SegmentIndex).Select(w => (w.Text, w.NormalizedBounds)));
    }

    /// <summary>
    /// Exports pages to image files named <c>prefix_page_0001.ext</c> at custom DPI. The format is
    /// PNG (the default), JPEG (at <paramref name="jpegQuality"/>, 1 to 100), TIFF or BMP
    /// (<see cref="PageImageFormats"/>); another format throws <see cref="NotSupportedException"/>.
    /// </summary>
    Task ExportPagesToImagesAsync(
        string outputDirectory,
        string fileNamePrefix,
        int startPage,
        int endPage,
        string format = "PNG",
        int dpi = 300,
        int jpegQuality = PageImageFormats.DefaultJpegQuality,
        IProgress<double>? progress = null,
        CancellationToken ct = default);

    /// <summary>
    /// Prints the document pages using standard WPF PrintDialog.
    /// </summary>
    void PrintDocument(PrintDialog printDialog, int fromPage = 1, int toPage = -1, int rotationAngle = 0);

    /// <summary>
    /// Loads existing annotations from the current document.
    /// </summary>
    List<AnnotationModel> LoadExistingAnnotations();

    /// <summary>
    /// Leaves the loaded annotations that <paramref name="annotations"/> no longer has as they were
    /// (changed or deleted) off the drawn pages, so the viewer's own drawing of them is the only
    /// one; returns the pages to draw again. Engines that cannot do it return none.
    /// </summary>
    IReadOnlyList<int> HideChangedAnnotations(IEnumerable<AnnotationModel> annotations) => Array.Empty<int>();

    /// <summary>
    /// A one-page PDF with a loaded annotation drawn from its own appearance, turned by
    /// <paramref name="turn"/> degrees counter-clockwise, on white or black; null when there is none.
    /// </summary>
    byte[]? KeptAppearancePreview(AnnotationModel annotation, double turn, bool black) => null;

    /// <summary>The page still draws this annotation from the file (it is loaded and unchanged).</summary>
    bool IsDrawnAsLoaded(AnnotationModel annotation) => annotation.HasOwnAppearance;

    /// <summary>
    /// Saving in <paramref name="mode"/> would break the document's signatures: it is signed and
    /// the save cannot be an incremental update (a repaired file, or a flattened save).
    /// </summary>
    bool SaveWouldInvalidateSignatures(AnnotationSaveMode mode) => false;

    /// <summary>
    /// Saves the document with annotations applied. A save that would break the document's
    /// signatures throws <see cref="SignedSaveException"/> unless
    /// <paramref name="allowInvalidatingSignatures"/> says the user agreed to it.
    /// </summary>
    Task SaveAnnotatedDocumentAsync(
        string targetPath,
        AnnotationSaveMode mode,
        IEnumerable<AnnotationModel> annotations,
        string? originalPath = null,
        CancellationToken ct = default,
        bool allowInvalidatingSignatures = false);
}
