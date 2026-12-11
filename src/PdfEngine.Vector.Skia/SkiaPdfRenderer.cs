using System;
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
/// <c>new PdfSaveService(renderer)</c> to export pages as PNG, JPEG, TIFF or BMP.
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
        IPdfVectorDocument vector = document switch
        {
            IPdfVectorDocument v => v,
            PdfEditableDocument e => e.Vector,
            _ => throw new NotSupportedException($"{nameof(SkiaPdfRenderer)} draws vector documents and editable documents of this engine, not {document.GetType().Name}."),
        };
        var list = await vector.GetPageDisplayListAsync(request.PageNumber, cancellationToken).ConfigureAwait(false);
        return await _renderer.RenderDisplayListAsync(list, request, null, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Disposes the Skia renderer when this object owns it.</summary>
    public void Dispose()
    {
        if (_ownsRenderer) _renderer.Dispose();
    }
}
