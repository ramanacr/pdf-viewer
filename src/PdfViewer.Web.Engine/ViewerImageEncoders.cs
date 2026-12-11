using PdfEngine.Vector.Export;

namespace PdfViewer.Web.Engine;

/// <summary>
/// Page pictures as TIFF and BMP, the two formats Windows' Export to Images offers besides PNG and
/// JPEG, for hosts without an encoder of their own for them (Android's Skia has none). Input is a
/// rendered page: BGRA, premultiplied and opaque (pages are drawn over paper), <c>width × 4</c>
/// bytes per row. Both are written as 24-bit RGB with the resolution in them, by the engine
/// package's <see cref="PdfPageImageEncoder"/>.
/// </summary>
public static class ViewerImageEncoders
{
    /// <summary>
    /// A baseline TIFF: one strip of 8-bit RGB, compressed with Deflate (compression 8, which
    /// libtiff, Windows, macOS and print software read), the resolution in dots per inch.
    /// </summary>
    public static byte[] Tiff(ReadOnlySpan<byte> bgra, int width, int height, int dpi) =>
        PdfPageImageEncoder.Encode(bgra, width, height, width * 4, dpi, PdfPageImageFormat.Tiff);

    /// <summary>A Windows bitmap: 24-bit, rows bottom-up and padded to four bytes, the resolution in pixels per metre.</summary>
    public static byte[] Bmp(ReadOnlySpan<byte> bgra, int width, int height, int dpi) =>
        PdfPageImageEncoder.Encode(bgra, width, height, width * 4, dpi, PdfPageImageFormat.Bmp);
}
