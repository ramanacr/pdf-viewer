using System;
using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using PdfEngine.Rendering;

namespace PdfEngine.Vector.Export;

/// <summary>The file formats a rendered page can be written in.</summary>
public enum PdfPageImageFormat
{
    /// <summary>PNG: lossless, RGB, or RGBA when the page has transparent pixels.</summary>
    Png = 0,
    /// <summary>JPEG (baseline, JFIF): lossy, smaller files; see <see cref="PdfPageImageEncoder.DefaultJpegQuality"/>.</summary>
    Jpeg = 1,
    /// <summary>TIFF: lossless 8-bit RGB with Deflate compression. <see cref="PdfTiffWriter"/> writes several pages to one file.</summary>
    Tiff = 2,
    /// <summary>BMP: an uncompressed 24-bit Windows bitmap.</summary>
    Bmp = 3,
}

/// <summary>
/// Encodes rendered pages (<see cref="RenderedPage"/>: BGRA, premultiplied alpha) as PNG, JPEG,
/// TIFF or BMP files, in managed code with no native codec. JPEG, TIFF and BMP have no alpha: the
/// page is placed on white paper. Each file records the resolution of the render.
/// </summary>
public static class PdfPageImageEncoder
{
    /// <summary>The JPEG quality used when none is given: 90 (1 is the smallest file, 100 the best picture).</summary>
    public const int DefaultJpegQuality = 90;

    /// <summary>
    /// Reads a format name or file extension, with or without a dot and in any case: png, jpg,
    /// jpeg, tif, tiff or bmp.
    /// </summary>
    /// <returns>False when the name is not one of those.</returns>
    public static bool TryParseFormat(string? name, out PdfPageImageFormat format)
    {
        switch ((name ?? string.Empty).Trim().TrimStart('.').ToLowerInvariant())
        {
            case "png": format = PdfPageImageFormat.Png; return true;
            case "jpg" or "jpeg": format = PdfPageImageFormat.Jpeg; return true;
            case "tif" or "tiff": format = PdfPageImageFormat.Tiff; return true;
            case "bmp": format = PdfPageImageFormat.Bmp; return true;
            default: format = PdfPageImageFormat.Png; return false;
        }
    }

    /// <summary>The usual file extension of a format, without the dot: png, jpg, tif or bmp.</summary>
    public static string GetExtension(PdfPageImageFormat format) => format switch
    {
        PdfPageImageFormat.Png => "png",
        PdfPageImageFormat.Jpeg => "jpg",
        PdfPageImageFormat.Tiff => "tif",
        PdfPageImageFormat.Bmp => "bmp",
        _ => throw new ArgumentOutOfRangeException(nameof(format), format, "Unknown image format."),
    };

    /// <summary>Encodes a rendered page as one image file.</summary>
    /// <param name="page">The rendered page.</param>
    /// <param name="format">The file format.</param>
    /// <param name="jpegQuality">For JPEG: the quality, from 1 to 100. Other formats ignore it.</param>
    /// <returns>The bytes of the file.</returns>
    public static byte[] Encode(RenderedPage page, PdfPageImageFormat format, int jpegQuality = DefaultJpegQuality)
    {
        ArgumentNullException.ThrowIfNull(page);
        return Encode(page.Pixels.Span, page.WidthPixels, page.HeightPixels, page.Stride, page.Dpi, format, jpegQuality);
    }

    /// <summary>Encodes BGRA pixels (premultiplied alpha, top row first) as one image file.</summary>
    /// <param name="bgra">The pixels.</param>
    /// <param name="width">The width in pixels.</param>
    /// <param name="height">The height in pixels.</param>
    /// <param name="stride">The bytes per pixel row, at least <paramref name="width"/> × 4.</param>
    /// <param name="dpi">The resolution to record in the file.</param>
    /// <param name="format">The file format.</param>
    /// <param name="jpegQuality">For JPEG: the quality, from 1 to 100. Other formats ignore it.</param>
    /// <returns>The bytes of the file.</returns>
    public static byte[] Encode(ReadOnlySpan<byte> bgra, int width, int height, int stride, double dpi,
        PdfPageImageFormat format, int jpegQuality = DefaultJpegQuality)
    {
        Check(bgra, width, height, stride, dpi);
        switch (format)
        {
            case PdfPageImageFormat.Png:
                return PngEncoder.Encode(Packed(bgra, width, height, stride), width, height);
            case PdfPageImageFormat.Jpeg:
                ArgumentOutOfRangeException.ThrowIfLessThan(jpegQuality, 1);
                ArgumentOutOfRangeException.ThrowIfGreaterThan(jpegQuality, 100);
                return JpegEncoder.Encode(OnPaper(bgra, width, height, stride), width, height, width * 4, jpegQuality, Dots(dpi));
            case PdfPageImageFormat.Tiff:
                using (var stream = new MemoryStream())
                {
                    using (var writer = new PdfTiffWriter(stream, leaveOpen: true)) writer.AddPage(bgra, width, height, stride, dpi);
                    return stream.ToArray();
                }
            case PdfPageImageFormat.Bmp:
                return Bmp(bgra, width, height, stride, dpi);
            default:
                throw new ArgumentOutOfRangeException(nameof(format), format, "Unknown image format.");
        }
    }

    /// <summary>A Windows bitmap: 24-bit, rows bottom-up and padded to four bytes, the resolution in pixels per metre.</summary>
    private static byte[] Bmp(ReadOnlySpan<byte> bgra, int width, int height, int stride, double dpi)
    {
        int rowBytes = (width * 3 + 3) & ~3;
        long size = 54L + (long)rowBytes * height;
        if (size > int.MaxValue) throw new ArgumentOutOfRangeException(nameof(width), "The picture is too large for a BMP file.");
        var bmp = new byte[size];
        var span = bmp.AsSpan();
        span[0] = (byte)'B';
        span[1] = (byte)'M';
        BinaryPrimitives.WriteInt32LittleEndian(span[2..], (int)size);
        BinaryPrimitives.WriteInt32LittleEndian(span[10..], 54);
        BinaryPrimitives.WriteInt32LittleEndian(span[14..], 40);
        BinaryPrimitives.WriteInt32LittleEndian(span[18..], width);
        BinaryPrimitives.WriteInt32LittleEndian(span[22..], height);
        BinaryPrimitives.WriteInt16LittleEndian(span[26..], 1);
        BinaryPrimitives.WriteInt16LittleEndian(span[28..], 24);
        BinaryPrimitives.WriteInt32LittleEndian(span[34..], rowBytes * height);
        int perMetre = (int)Math.Round(Dots(dpi) / 0.0254);
        BinaryPrimitives.WriteInt32LittleEndian(span[38..], perMetre);
        BinaryPrimitives.WriteInt32LittleEndian(span[42..], perMetre);
        for (int y = 0; y < height; y++)
        {
            var source = bgra.Slice(y * stride, width * 4);
            var target = span.Slice(54 + (height - 1 - y) * rowBytes, width * 3);
            for (int x = 0; x < width; x++)
            {
                int paper = 255 - source[4 * x + 3];
                target[3 * x] = (byte)(source[4 * x] + paper);
                target[3 * x + 1] = (byte)(source[4 * x + 1] + paper);
                target[3 * x + 2] = (byte)(source[4 * x + 2] + paper);
            }
        }
        return bmp;
    }

    /// <summary>Rows packed to width × 4 bytes, as they are.</summary>
    private static ReadOnlySpan<byte> Packed(ReadOnlySpan<byte> bgra, int width, int height, int stride)
    {
        int row = width * 4;
        if (stride == row) return bgra[..(row * height)];
        var packed = new byte[row * height];
        for (int y = 0; y < height; y++) bgra.Slice(y * stride, row).CopyTo(packed.AsSpan(y * row));
        return packed;
    }

    /// <summary>
    /// Premultiplied BGRA over white paper, packed and opaque: c + (255 − a) for each colour.
    /// </summary>
    internal static byte[] OnPaper(ReadOnlySpan<byte> bgra, int width, int height, int stride)
    {
        int row = width * 4;
        var result = new byte[row * height];
        for (int y = 0; y < height; y++)
        {
            var source = bgra.Slice(y * stride, row);
            var target = result.AsSpan(y * row, row);
            for (int x = 0; x < row; x += 4)
            {
                int paper = 255 - source[x + 3];
                target[x] = (byte)(source[x] + paper);
                target[x + 1] = (byte)(source[x + 1] + paper);
                target[x + 2] = (byte)(source[x + 2] + paper);
                target[x + 3] = 255;
            }
        }
        return result;
    }

    internal static int Dots(double dpi) => (int)Math.Clamp(Math.Round(dpi), 1, 65535);

    internal static void Check(ReadOnlySpan<byte> bgra, int width, int height, int stride, double dpi)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        ArgumentOutOfRangeException.ThrowIfLessThan(stride, width * 4);
        if (!(dpi > 0) || double.IsInfinity(dpi)) throw new ArgumentOutOfRangeException(nameof(dpi), dpi, "The resolution must be a positive number.");
        if (bgra.Length < (long)stride * (height - 1) + width * 4L) throw new ArgumentException("The pixels are fewer than the size says.", nameof(bgra));
    }
}

/// <summary>
/// Writes pages to one multipage TIFF file: each page is a baseline 8-bit RGB image with Deflate
/// compression (compression 8, which libtiff, Windows, macOS and fax and print software read),
/// placed on white paper, with its resolution in dots per inch.
/// </summary>
/// <remarks>Add the pages in order, then dispose the writer. The stream must be seekable.</remarks>
public sealed class PdfTiffWriter : IDisposable
{
    private const int Entries = 13;
    private readonly Stream _stream;
    private readonly bool _leaveOpen;
    private readonly long _start;
    private long _nextPointer;
    private bool _disposed;

    /// <summary>Starts a TIFF file at the current position of <paramref name="stream"/>.</summary>
    /// <param name="stream">A writable, seekable stream.</param>
    /// <param name="leaveOpen">True to keep the stream open after the writer is disposed.</param>
    public PdfTiffWriter(Stream stream, bool leaveOpen = false)
    {
        ArgumentNullException.ThrowIfNull(stream);
        if (!stream.CanWrite || !stream.CanSeek) throw new ArgumentException("The stream must be writable and seekable.", nameof(stream));
        _stream = stream;
        _leaveOpen = leaveOpen;
        _start = stream.Position;
        Span<byte> header = stackalloc byte[8];
        header[0] = (byte)'I';
        header[1] = (byte)'I';
        BinaryPrimitives.WriteUInt16LittleEndian(header[2..], 42);
        // header[4..8]: offset of the first IFD, written when the first page is added.
        stream.Write(header);
        _nextPointer = _start + 4;
    }

    /// <summary>The number of pages written.</summary>
    public int PageCount { get; private set; }

    /// <summary>Adds a rendered page.</summary>
    public void AddPage(RenderedPage page)
    {
        ArgumentNullException.ThrowIfNull(page);
        AddPage(page.Pixels.Span, page.WidthPixels, page.HeightPixels, page.Stride, page.Dpi);
    }

    /// <summary>Adds a page from BGRA pixels (premultiplied alpha, top row first).</summary>
    /// <param name="bgra">The pixels.</param>
    /// <param name="width">The width in pixels.</param>
    /// <param name="height">The height in pixels.</param>
    /// <param name="stride">The bytes per pixel row, at least <paramref name="width"/> × 4.</param>
    /// <param name="dpi">The resolution to record.</param>
    public void AddPage(ReadOnlySpan<byte> bgra, int width, int height, int stride, double dpi)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        PdfPageImageEncoder.Check(bgra, width, height, stride, dpi);

        byte[] strip;
        using (var packed = new MemoryStream())
        {
            using (var z = new ZLibStream(packed, CompressionLevel.Optimal, leaveOpen: true))
            {
                var row = new byte[width * 3];
                for (int y = 0; y < height; y++)
                {
                    var source = bgra.Slice(y * stride, width * 4);
                    for (int x = 0, o = 0; x < width; x++, o += 3)
                    {
                        int paper = 255 - source[4 * x + 3];
                        row[o] = (byte)(source[4 * x + 2] + paper);
                        row[o + 1] = (byte)(source[4 * x + 1] + paper);
                        row[o + 2] = (byte)(source[4 * x] + paper);
                    }
                    z.Write(row);
                }
            }
            strip = packed.ToArray();
        }

        // The strip, then the IFD and its values outside the entries (word aligned).
        long stripOffset = Align(_stream.Position - _start);
        long ifdOffset = Align(stripOffset + strip.Length);
        long bitsOffset = ifdOffset + 2 + Entries * 12 + 4;
        long xResOffset = bitsOffset + 8, yResOffset = xResOffset + 8, end = yResOffset + 8;
        if (end > uint.MaxValue) throw new IOException("A TIFF file is at most 4 GB.");

        Pad(stripOffset);
        _stream.Write(strip);
        Pad(ifdOffset);

        var ifd = new byte[end - ifdOffset];
        var span = ifd.AsSpan();
        BinaryPrimitives.WriteUInt16LittleEndian(span, Entries);
        int p = 2;
        void Entry(ushort tag, ushort type, uint count, uint value)
        {
            var e = ifd.AsSpan(p, 12);
            BinaryPrimitives.WriteUInt16LittleEndian(e, tag);
            BinaryPrimitives.WriteUInt16LittleEndian(e[2..], type);
            BinaryPrimitives.WriteUInt32LittleEndian(e[4..], count);
            if (type == 3 && count == 1) BinaryPrimitives.WriteUInt16LittleEndian(e[8..], (ushort)value);
            else BinaryPrimitives.WriteUInt32LittleEndian(e[8..], value);
            p += 12;
        }
        const ushort Short = 3, Long = 4, Rational = 5;
        int dots = PdfPageImageEncoder.Dots(dpi);
        // Tags in ascending order, as TIFF 6.0 asks.
        Entry(254, Long, 1, PageCount == 0 ? 0u : 2u);  // NewSubfileType: a page of a multipage file
        Entry(256, Long, 1, (uint)width);               // ImageWidth
        Entry(257, Long, 1, (uint)height);              // ImageLength
        Entry(258, Short, 3, (uint)bitsOffset);         // BitsPerSample 8, 8, 8
        Entry(259, Short, 1, 8);                        // Compression: Deflate
        Entry(262, Short, 1, 2);                        // PhotometricInterpretation: RGB
        Entry(273, Long, 1, (uint)stripOffset);         // StripOffsets
        Entry(277, Short, 1, 3);                        // SamplesPerPixel
        Entry(278, Long, 1, (uint)height);              // RowsPerStrip
        Entry(279, Long, 1, (uint)strip.Length);        // StripByteCounts
        Entry(282, Rational, 1, (uint)xResOffset);      // XResolution
        Entry(283, Rational, 1, (uint)yResOffset);      // YResolution
        Entry(296, Short, 1, 2);                        // ResolutionUnit: inch
        BinaryPrimitives.WriteUInt32LittleEndian(span[p..], 0); // next IFD: none until another page comes
        long nextPointer = _start + ifdOffset + p;

        int b = (int)(bitsOffset - ifdOffset);
        for (int i = 0; i < 3; i++) BinaryPrimitives.WriteUInt16LittleEndian(span[(b + 2 * i)..], 8);
        foreach (long offset in new[] { xResOffset, yResOffset })
        {
            int o = (int)(offset - ifdOffset);
            BinaryPrimitives.WriteUInt32LittleEndian(span[o..], (uint)dots);
            BinaryPrimitives.WriteUInt32LittleEndian(span[(o + 4)..], 1);
        }
        _stream.Write(ifd);
        long after = _stream.Position;

        // Link the previous IFD (or the header) to this one.
        Span<byte> pointer = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(pointer, (uint)ifdOffset);
        _stream.Position = _nextPointer;
        _stream.Write(pointer);
        _stream.Position = after;
        _nextPointer = nextPointer;
        PageCount++;
    }

    /// <summary>Ends the file. A file with no page is not valid TIFF.</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _stream.Flush();
        if (!_leaveOpen) _stream.Dispose();
    }

    private static long Align(long offset) => (offset + 1) & ~1L;

    private void Pad(long offset)
    {
        while (_stream.Position - _start < offset) _stream.WriteByte(0);
    }
}
