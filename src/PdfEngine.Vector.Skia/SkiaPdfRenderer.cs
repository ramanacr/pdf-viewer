using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using PdfEngine.Documents;
using PdfEngine.Rendering;
using PdfEngine.Vector.Services;

namespace PdfEngine.Vector.Skia;

/// <summary>
/// <see cref="IPdfRenderer"/> over <see cref="SkiaVectorRenderer"/>: draws a page of a vector
/// document (<see cref="IPdfVectorDocument"/>, such as <c>PdfVectorDocument</c>) or of a
/// <see cref="PdfEditableDocument"/>. Pass it to the services that take a renderer, for example
/// <c>new PdfSaveService(renderer)</c> to export pages as PNG, JPEG, TIFF or BMP. It also writes
/// pages as SVG (<see cref="ExportPagesToSvgAsync"/>).
/// </summary>
/// <example>
/// <code>
/// using var renderer = new SkiaPdfRenderer();
/// await using var doc = await PdfEditableDocument.OpenAsync("input.pdf");
/// await new PdfSaveService(renderer).ExportPagesToTiffAsync(doc, "pages.tif", 1, doc.PageCount, dpi: 200);
/// </code>
/// </example>
public sealed class SkiaPdfRenderer : IPdfRenderer, IDisposable
{
    private readonly SkiaVectorRenderer _renderer;
    private readonly bool _ownsRenderer;

    /// <summary>Creates a renderer with a <see cref="SkiaVectorRenderer"/> of its own and the installed fonts.</summary>
    public SkiaPdfRenderer() : this(new SkiaVectorRenderer(), ownsRenderer: true)
    {
    }

    /// <summary>Uses an existing Skia renderer, for example one with its own fonts or image cache.</summary>
    /// <param name="renderer">The Skia renderer.</param>
    /// <param name="ownsRenderer">True to dispose <paramref name="renderer"/> with this object.</param>
    public SkiaPdfRenderer(SkiaVectorRenderer renderer, bool ownsRenderer = false)
    {
        _renderer = renderer ?? throw new ArgumentNullException(nameof(renderer));
        _ownsRenderer = ownsRenderer;
    }

    /// <inheritdoc />
    /// <exception cref="NotSupportedException">The document is not a vector document or a <see cref="PdfEditableDocument"/>.</exception>
    public async ValueTask<RenderedPage> RenderPageAsync(IPdfDocument document, RenderRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(request);
        var list = await Vector(document).GetPageDisplayListAsync(request.PageNumber, cancellationToken).ConfigureAwait(false);
        return await _renderer.RenderDisplayListAsync(list, request, null, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Writes one page as an SVG document (see <see cref="SkiaVectorRenderer.WriteSvgAsync"/>).</summary>
    /// <param name="document">A vector document or a <see cref="PdfEditableDocument"/>.</param>
    /// <param name="pageNumber">The page, starting at 1.</param>
    /// <param name="output">The stream for the SVG.</param>
    /// <param name="rasterDpi">The resolution for a page that is written as one picture.</param>
    /// <param name="cancellationToken">Cancels the export.</param>
    /// <returns>Whether the SVG holds vector shapes or one picture.</returns>
    public async Task<SkiaSvgContent> WriteSvgAsync(IPdfDocument document, int pageNumber, Stream output, double rasterDpi = 150,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(document);
        var list = await Vector(document).GetPageDisplayListAsync(pageNumber, cancellationToken).ConfigureAwait(false);
        return await _renderer.WriteSvgAsync(list, output, PageRotation.Rotate0, rasterDpi, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Writes pages as SVG files named <c>{filePrefix}_page_0001.svg</c> and so on, as
    /// <c>PdfSaveService.ExportPagesToImagesAsync</c> names its images.
    /// </summary>
    /// <param name="document">A vector document or a <see cref="PdfEditableDocument"/>.</param>
    /// <param name="outputDirectory">The folder for the files. It is created when it does not exist.</param>
    /// <param name="filePrefix">The start of each file name.</param>
    /// <param name="startPage">The first page, starting at 1.</param>
    /// <param name="endPage">The last page (included).</param>
    /// <param name="rasterDpi">The resolution for pages that are written as one picture.</param>
    /// <param name="progress">Receives the fraction done, from 0 to 1.</param>
    /// <param name="cancellationToken">Cancels the export.</param>
    /// <returns>For each page written, in order: vector shapes or one picture.</returns>
    public async Task<IReadOnlyList<SkiaSvgContent>> ExportPagesToSvgAsync(IPdfDocument document, string outputDirectory, string filePrefix,
        int startPage, int endPage, double rasterDpi = 150, IProgress<double>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentException.ThrowIfNullOrEmpty(outputDirectory);
        var vector = Vector(document);
        int count = vector.PageCount;
        if (count < 1) return [];
        int start = Math.Clamp(startPage, 1, count), end = Math.Clamp(endPage, start, count);
        Directory.CreateDirectory(outputDirectory);
        var written = new List<SkiaSvgContent>(end - start + 1);
        for (int p = start; p <= end; p++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var list = await vector.GetPageDisplayListAsync(p, cancellationToken).ConfigureAwait(false);
            string path = Path.Combine(outputDirectory, $"{filePrefix}_page_{p:D4}.svg");
            await using (var file = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16, useAsync: true))
                written.Add(await _renderer.WriteSvgAsync(list, file, PageRotation.Rotate0, rasterDpi, cancellationToken).ConfigureAwait(false));
            progress?.Report((p - start + 1.0) / (end - start + 1));
        }
        return written;
    }

    private static IPdfVectorDocument Vector(IPdfDocument document) => document switch
    {
        IPdfVectorDocument v => v,
        PdfEditableDocument e => e.Vector,
        _ => throw new NotSupportedException($"{nameof(SkiaPdfRenderer)} draws vector documents and editable documents of this engine, not {document.GetType().Name}."),
    };

    /// <summary>Disposes the Skia renderer when this object owns it.</summary>
    public void Dispose()
    {
        if (_ownsRenderer) _renderer.Dispose();
    }
}
