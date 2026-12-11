using System.Globalization;
using System.Xml.Linq;
using PdfEngine.Annotations;
using PdfEngine.Documents;
using PdfEngine.Exceptions;
using PdfEngine.Geometry;
using PdfEngine.Pages;
using PdfEngine.Rendering;
using PdfEngine.Safety;
using PdfEngine.Save;
using PdfEngine.Vector.Annotations;
using PdfEngine.Vector.Export;
using PdfEngine.Vector.Objects;

namespace PdfEngine.Vector.Services;

/// <summary>Save as copy: the current revision as it is (incremental), or written whole (FPDF_SaveAsCopy without FPDF_INCREMENTAL).</summary>
public sealed class PdfSaveService : IPdfSaveService
{
    private readonly IPdfRenderer? _renderer;

    public PdfSaveService(IPdfRenderer? renderer = null) => _renderer = renderer;

    public async ValueTask SaveAsync(IPdfDocument document, string targetPath, PdfEngine.Save.SaveOptions? options = null, CancellationToken cancellationToken = default)
    {
        var doc = PdfVectorEngine.Require(document);
        PdfVectorEngine.RefuseOriginal(doc, targetPath, "A copy");
        cancellationToken.ThrowIfCancellationRequested();
        options ??= new PdfEngine.Save.SaveOptions();
        byte[] bytes = options.Mode switch
        {
            SaveMode.Incremental => doc.Bytes,
            SaveMode.Flattened => FlattenedCopy(doc),
            _ => PdfFullWriter.Rewrite(doc.Vector),
        };
        await PdfVectorEngine.WriteAsync(targetPath, bytes, cancellationToken).ConfigureAwait(false);
    }

    private static byte[] FlattenedCopy(PdfEditableDocument doc)
    {
        var update = new PdfUpdate(doc.Vector, doc.Bytes);
        var editor = new PdfAnnotationEditor(update);
        editor.FlattenAll();
        editor.Finish();
        return update.Commit(forceFullRewrite: true);
    }

    /// <summary>
    /// Renders pages and writes each one as an image file named <c>{filePrefix}_page_0001.png</c>
    /// and so on. <paramref name="format"/> is png (also when empty), jpg or jpeg, tif or tiff, or bmp; JPEG uses
    /// <see cref="PdfPageImageEncoder.DefaultJpegQuality"/>.
    /// </summary>
    public ValueTask ExportPagesToImagesAsync(IPdfDocument document, string outputDirectory, string filePrefix, int startPage, int endPage,
        string format = "png", int dpi = 300, IProgress<double>? progress = null, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(format)) format = "png";
        if (!PdfPageImageEncoder.TryParseFormat(format, out var parsed))
            throw new NotSupportedException($"Image export format '{format}' is not supported by the native save service. Supported formats: png, jpg, tif, bmp.");
        return ExportPagesToImagesAsync(document, outputDirectory, filePrefix, startPage, endPage, parsed, dpi,
            PdfPageImageEncoder.DefaultJpegQuality, progress, cancellationToken);
    }

    /// <summary>
    /// Renders pages and writes each one as an image file named <c>{filePrefix}_page_0001.jpg</c>
    /// and so on (the extension from <see cref="PdfPageImageEncoder.GetExtension"/>).
    /// </summary>
    /// <param name="document">An open document of this engine.</param>
    /// <param name="outputDirectory">The folder for the files. It is created when it does not exist.</param>
    /// <param name="filePrefix">The start of each file name.</param>
    /// <param name="startPage">The first page, starting at 1.</param>
    /// <param name="endPage">The last page (included).</param>
    /// <param name="format">The file format.</param>
    /// <param name="dpi">The resolution of the images.</param>
    /// <param name="jpegQuality">For JPEG: the quality, from 1 to 100.</param>
    /// <param name="progress">Receives the fraction done, from 0 to 1.</param>
    /// <param name="cancellationToken">Cancels the export.</param>
    public async ValueTask ExportPagesToImagesAsync(IPdfDocument document, string outputDirectory, string filePrefix, int startPage, int endPage,
        PdfPageImageFormat format, int dpi = 300, int jpegQuality = PdfPageImageEncoder.DefaultJpegQuality,
        IProgress<double>? progress = null, CancellationToken cancellationToken = default)
    {
        var renderer = RequireRenderer();
        var doc = PdfVectorEngine.Require(document);
        string ext = PdfPageImageEncoder.GetExtension(format);
        ArgumentOutOfRangeException.ThrowIfLessThan(jpegQuality, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(jpegQuality, 100);
        Directory.CreateDirectory(outputDirectory);
        (startPage, endPage) = Range(doc, startPage, endPage);
        for (int p = startPage; p <= endPage; p++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var rendered = await renderer.RenderPageAsync(doc, new RenderRequest { PageNumber = p, Dpi = dpi, HighQuality = true }, cancellationToken).ConfigureAwait(false);
            string path = Path.Combine(outputDirectory, $"{filePrefix}_page_{p:D4}.{ext}");
            await File.WriteAllBytesAsync(path, PdfPageImageEncoder.Encode(rendered, format, jpegQuality), cancellationToken).ConfigureAwait(false);
            progress?.Report((p - startPage + 1.0) / (endPage - startPage + 1));
        }
    }

    /// <summary>Renders pages and writes them all to one multipage TIFF file (<see cref="PdfTiffWriter"/>).</summary>
    /// <param name="document">An open document of this engine.</param>
    /// <param name="targetPath">The TIFF file to write. It must not be the document's own file.</param>
    /// <param name="startPage">The first page, starting at 1.</param>
    /// <param name="endPage">The last page (included).</param>
    /// <param name="dpi">The resolution of the images.</param>
    /// <param name="progress">Receives the fraction done, from 0 to 1.</param>
    /// <param name="cancellationToken">Cancels the export; the partly written file is deleted.</param>
    public async ValueTask ExportPagesToTiffAsync(IPdfDocument document, string targetPath, int startPage, int endPage, int dpi = 300,
        IProgress<double>? progress = null, CancellationToken cancellationToken = default)
    {
        var renderer = RequireRenderer();
        var doc = PdfVectorEngine.Require(document);
        PdfVectorEngine.RefuseOriginal(doc, targetPath, "A TIFF export");
        (startPage, endPage) = Range(doc, startPage, endPage);
        string? folder = Path.GetDirectoryName(Path.GetFullPath(targetPath));
        if (!string.IsNullOrEmpty(folder)) Directory.CreateDirectory(folder);
        string temp = targetPath + ".tmp";
        try
        {
            await using (var stream = new FileStream(temp, FileMode.Create, FileAccess.ReadWrite, FileShare.None, 1 << 16, useAsync: true))
            using (var writer = new PdfTiffWriter(stream, leaveOpen: true))
            {
                for (int p = startPage; p <= endPage; p++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    using var rendered = await renderer.RenderPageAsync(doc, new RenderRequest { PageNumber = p, Dpi = dpi, HighQuality = true }, cancellationToken).ConfigureAwait(false);
                    writer.AddPage(rendered);
                    progress?.Report((p - startPage + 1.0) / (endPage - startPage + 1));
                }
            }
            File.Move(temp, targetPath, overwrite: true);
        }
        catch
        {
            try { File.Delete(temp); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            throw;
        }
    }

    private IPdfRenderer RequireRenderer() =>
        _renderer ?? throw new NotSupportedException("Image export needs a renderer; the native save service was created without one.");

    private static (int Start, int End) Range(PdfEditableDocument doc, int startPage, int endPage)
    {
        int start = Math.Clamp(startPage, 1, doc.PageCount);
        return (start, Math.Clamp(endPage, start, doc.PageCount));
    }
}
