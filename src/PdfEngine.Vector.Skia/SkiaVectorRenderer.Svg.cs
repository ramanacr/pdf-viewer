using System.Globalization;
using System.Numerics;
using System.Text;
using PdfEngine.Geometry;
using PdfEngine.Rendering;
using PdfEngine.Vector.Export;
using SkiaSharp;

namespace PdfEngine.Vector.Skia;

/// <summary>What <see cref="SkiaVectorRenderer.WriteSvgAsync"/> wrote.</summary>
public enum SkiaSvgContent
{
    /// <summary>Vector shapes: paths, text as glyph outlines, gradients, and images embedded as PNG.</summary>
    Vector = 0,
    /// <summary>
    /// One embedded PNG picture of the whole page. The page has transparency groups, soft masks,
    /// blend modes or regions this renderer cannot draw; an SVG of them would not look the same.
    /// </summary>
    Raster = 1,
}

public sealed partial class SkiaVectorRenderer
{
    /// <summary>
    /// Writes a page as an SVG document, sized in points (1/72 inch) with the page's crop box and
    /// rotation. Text becomes glyph outlines, so the SVG shows the page's own fonts anywhere, but its
    /// text cannot be selected. A page that an SVG cannot show faithfully (see
    /// <see cref="SkiaSvgContent.Raster"/>) is written as a picture at <paramref name="rasterDpi"/>.
    /// </summary>
    /// <param name="displayList">The page's display list.</param>
    /// <param name="output">The stream for the SVG (UTF-8).</param>
    /// <param name="rotation">A viewer rotation added to the page's own /Rotate.</param>
    /// <param name="rasterDpi">The resolution of the picture for a page written as one.</param>
    /// <param name="cancellationToken">Cancels the export.</param>
    /// <returns>Whether the SVG holds vector shapes or one picture.</returns>
    public async Task<SkiaSvgContent> WriteSvgAsync(IPdfDisplayList displayList, Stream output, PageRotation rotation = PageRotation.Rotate0,
        double rasterDpi = 150, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(displayList);
        ArgumentNullException.ThrowIfNull(output);
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!(rasterDpi > 0) || double.IsInfinity(rasterDpi)) throw new ArgumentOutOfRangeException(nameof(rasterDpi), rasterDpi, "The resolution must be a positive number.");

        var tokens = await AnalyzeAsync(displayList, cancellationToken).ConfigureAwait(false);
        if (tokens.Count > 0 || (displayList.Features & PdfFeatureSet.Transparency) != 0)
        {
            using var page = await RenderDisplayListAsync(displayList,
                new RenderRequest { PageNumber = displayList.PageNumber, Dpi = rasterDpi, Rotation = rotation, HighQuality = true },
                null, cancellationToken).ConfigureAwait(false);
            var points = SkiaPageGeometry.From(displayList, new RenderRequest { PageNumber = displayList.PageNumber, Dpi = 72, Rotation = rotation });
            await WritePictureSvgAsync(output, points.PixelWidth, points.PixelHeight, PdfPageImageEncoder.Encode(page, PdfPageImageFormat.Png), cancellationToken).ConfigureAwait(false);
            return SkiaSvgContent.Raster;
        }

        // At 72 dpi one pixel of the geometry is one point: the SVG's user unit.
        var g = SkiaPageGeometry.From(displayList, new RenderRequest { PageNumber = displayList.PageNumber, Dpi = 72, Rotation = rotation });
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var replay = AcquireReplayer(displayList, cancellationToken);
            var svg = await Task.Run(() =>
            {
                using var buffer = new MemoryStream();
                using (var skStream = new SKManagedWStream(buffer))
                using (var canvas = SKSvgCanvas.Create(SKRect.Create(g.PixelWidth, g.PixelHeight), skStream))
                // The replayer needs a bitmap for the surface it draws on; nothing on a page without
                // transparency groups reads it back.
                using (var target = NewBitmap(g.PixelWidth, g.PixelHeight))
                {
                    using (var paper = new SKPaint { Color = SKColors.White })
                        canvas.DrawRect(SKRect.Create(g.PixelWidth, g.PixelHeight), paper);
                    var pageToSvg = g.PageUserToPixels();
                    Matrix3x2.Invert(pageToSvg, out var svgToPage);
                    var visible = TransformRect(svgToPage, Vector2.Zero, new Vector2(g.PixelWidth, g.PixelHeight));
                    replay.Draw(target, canvas, pageToSvg, visible);
                    canvas.Flush();
                }
                return buffer.ToArray();
            }, cancellationToken).ConfigureAwait(false);
            await output.WriteAsync(WithPointUnits(svg, g.PixelWidth, g.PixelHeight), cancellationToken).ConfigureAwait(false);
            return SkiaSvgContent.Vector;
        }
        finally
        {
            _gate.Release();
        }
    }

    private static async Task WritePictureSvgAsync(Stream output, int width, int height, byte[] png, CancellationToken ct)
    {
        string w = width.ToString(CultureInfo.InvariantCulture), h = height.ToString(CultureInfo.InvariantCulture);
        var svg = new StringBuilder()
            .Append("<?xml version=\"1.0\" encoding=\"utf-8\" ?>\n")
            .Append("<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"").Append(w).Append("pt\" height=\"").Append(h)
            .Append("pt\" viewBox=\"0 0 ").Append(w).Append(' ').Append(h).Append("\">\n")
            .Append("<image width=\"").Append(w).Append("\" height=\"").Append(h)
            .Append("\" preserveAspectRatio=\"none\" href=\"data:image/png;base64,").Append(Convert.ToBase64String(png)).Append("\"/>\n")
            .Append("</svg>\n");
        await output.WriteAsync(Encoding.UTF8.GetBytes(svg.ToString()), ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Skia sizes the root element in pixels; give it the page size in points and a viewBox, so
    /// the SVG prints and imports at the page's real size and still scales.
    /// </summary>
    private static byte[] WithPointUnits(byte[] svg, int width, int height)
    {
        string text = Encoding.UTF8.GetString(svg);
        int start = text.IndexOf("<svg", StringComparison.Ordinal);
        int end = start < 0 ? -1 : text.IndexOf('>', start);
        if (end < 0) return svg;
        string w = width.ToString(CultureInfo.InvariantCulture), h = height.ToString(CultureInfo.InvariantCulture);
        string root = text[start..end];
        root = System.Text.RegularExpressions.Regex.Replace(root, @"\s(width|height|viewBox)=""[^""]*""", "");
        root += $" width=\"{w}pt\" height=\"{h}pt\" viewBox=\"0 0 {w} {h}\"";
        return Encoding.UTF8.GetBytes(text[..start] + root + text[end..]);
    }
}
