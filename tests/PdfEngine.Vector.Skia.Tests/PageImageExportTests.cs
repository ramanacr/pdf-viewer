using System.Buffers.Binary;
using System.IO.Compression;
using PdfEngine.Vector.Export;
using PdfEngine.Vector.Services;
using PdfEngine.Vector.Tests.Fixtures;
using SkiaSharp;
using Xunit;

namespace PdfEngine.Vector.Skia.Tests;

/// <summary>
/// Page images from the engine packages: JPEG that Skia's own decoder reads back with the right
/// colours, multipage TIFF with linked IFDs, transparent pixels placed on white paper, and the save
/// service exporting a document's pages through <see cref="SkiaPdfRenderer"/>.
/// </summary>
public class PageImageExportTests
{
    /// <summary>Four 16 × 16 squares (red, green, blue, dark grey) in a 32 × 32 opaque picture.</summary>
    private static byte[] Squares(int width, int height)
    {
        var bgra = new byte[width * height * 4];
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                (byte r, byte g, byte b) = ((x / 16) % 2, (y / 16) % 2) switch
                {
                    (0, 0) => ((byte)230, (byte)20, (byte)20),
                    (1, 0) => ((byte)20, (byte)200, (byte)40),
                    (0, 1) => ((byte)30, (byte)40, (byte)220),
                    _ => ((byte)60, (byte)60, (byte)60),
                };
                int o = (y * width + x) * 4;
                bgra[o] = b;
                bgra[o + 1] = g;
                bgra[o + 2] = r;
                bgra[o + 3] = 255;
            }
        return bgra;
    }

    [Theory]
    [InlineData(95)] // full-resolution chroma
    [InlineData(60)] // chroma subsampled 2 × 2
    public void Jpeg_DecodesToTheSameColours(int quality)
    {
        var bgra = Squares(32, 32);
        var jpeg = PdfPageImageEncoder.Encode(bgra, 32, 32, 32 * 4, 150, PdfPageImageFormat.Jpeg, quality);
        Assert.Equal(0xFF, jpeg[0]);
        Assert.Equal(0xD8, jpeg[1]);
        using var bitmap = SKBitmap.Decode(jpeg);
        Assert.NotNull(bitmap);
        Assert.Equal((32, 32), (bitmap.Width, bitmap.Height));
        foreach (var (x, y) in new[] { (8, 8), (24, 8), (8, 24), (24, 24) })
        {
            var expected = bgra.AsSpan((y * 32 + x) * 4, 4);
            var actual = bitmap.GetPixel(x, y);
            Assert.InRange(Math.Abs(actual.Red - expected[2]), 0, 12);
            Assert.InRange(Math.Abs(actual.Green - expected[1]), 0, 12);
            Assert.InRange(Math.Abs(actual.Blue - expected[0]), 0, 12);
        }
    }

    [Theory]
    [InlineData(37, 23, 90)]
    [InlineData(37, 23, 50)]
    [InlineData(1, 1, 75)]
    public void Jpeg_OddSizes_DecodeAtTheirSize(int width, int height, int quality)
    {
        var bgra = Squares(width, height);
        // A stride wider than the row, as renderers may return.
        int stride = width * 4 + 8;
        var padded = new byte[stride * height];
        for (int y = 0; y < height; y++) bgra.AsSpan(y * width * 4, width * 4).CopyTo(padded.AsSpan(y * stride));
        var jpeg = PdfPageImageEncoder.Encode(padded, width, height, stride, 72, PdfPageImageFormat.Jpeg, quality);
        using var bitmap = SKBitmap.Decode(jpeg);
        Assert.NotNull(bitmap);
        Assert.Equal((width, height), (bitmap.Width, bitmap.Height));
    }

    [Fact]
    public void Jpeg_LowerQuality_IsSmaller()
    {
        var bgra = Squares(64, 64);
        for (int i = 0; i < bgra.Length; i += 4) bgra[i] = (byte)(i * 7); // noise in blue, so quality matters
        var low = PdfPageImageEncoder.Encode(bgra, 64, 64, 256, 72, PdfPageImageFormat.Jpeg, 10);
        var high = PdfPageImageEncoder.Encode(bgra, 64, 64, 256, 72, PdfPageImageFormat.Jpeg, 100);
        Assert.True(low.Length < high.Length, $"quality 10: {low.Length} bytes, quality 100: {high.Length} bytes");
    }

    [Fact]
    public void Transparent_Pixels_AreWhitePaper()
    {
        var bgra = new byte[8]; // two pixels: fully transparent, and half-transparent black (premultiplied 0, 0, 0, 128)
        bgra[7] = 128;
        var bmp = PdfPageImageEncoder.Encode(bgra, 2, 1, 8, 72, PdfPageImageFormat.Bmp);
        Assert.Equal((255, 255, 255), (bmp[54], bmp[55], bmp[56]));
        Assert.Equal((127, 127, 127), (bmp[57], bmp[58], bmp[59]));
    }

    [Fact]
    public void Tiff_SeveralPages_AreLinkedInOrder()
    {
        using var stream = new MemoryStream();
        using (var writer = new PdfTiffWriter(stream, leaveOpen: true))
        {
            writer.AddPage(Squares(32, 32), 32, 32, 128, 300);
            writer.AddPage(Squares(17, 9), 17, 9, 68, 150);
            writer.AddPage(Squares(3, 5), 3, 5, 12, 72);
            Assert.Equal(3, writer.PageCount);
        }
        var tiff = stream.ToArray();
        Assert.Equal("II", System.Text.Encoding.ASCII.GetString(tiff, 0, 2));

        var pages = new List<Dictionary<int, uint>>();
        uint ifd = BinaryPrimitives.ReadUInt32LittleEndian(tiff.AsSpan(4));
        while (ifd != 0)
        {
            Assert.Equal(0u, ifd % 2);
            int count = BinaryPrimitives.ReadUInt16LittleEndian(tiff.AsSpan((int)ifd));
            var tags = new Dictionary<int, uint>();
            int previous = 0;
            for (int i = 0; i < count; i++)
            {
                var e = tiff.AsSpan((int)ifd + 2 + 12 * i, 12);
                int tag = BinaryPrimitives.ReadUInt16LittleEndian(e);
                Assert.True(tag > previous);
                previous = tag;
                int type = BinaryPrimitives.ReadUInt16LittleEndian(e[2..]);
                tags[tag] = type == 3 && BinaryPrimitives.ReadUInt32LittleEndian(e[4..]) == 1
                    ? BinaryPrimitives.ReadUInt16LittleEndian(e[8..])
                    : BinaryPrimitives.ReadUInt32LittleEndian(e[8..]);
            }
            pages.Add(tags);
            ifd = BinaryPrimitives.ReadUInt32LittleEndian(tiff.AsSpan((int)ifd + 2 + 12 * count));
        }

        Assert.Equal(3, pages.Count);
        Assert.Equal(new uint[] { 32, 17, 3 }, pages.Select(p => p[256]));
        Assert.Equal(new uint[] { 32, 9, 5 }, pages.Select(p => p[257]));
        Assert.Equal(new uint[] { 300, 150, 72 }, pages.Select(p => BinaryPrimitives.ReadUInt32LittleEndian(tiff.AsSpan((int)p[282]))));

        // The second page's strip inflates to its RGB pixels.
        var second = pages[1];
        using var z = new ZLibStream(new MemoryStream(tiff, (int)second[273], (int)second[279]), CompressionMode.Decompress);
        var rgb = new byte[17 * 9 * 3];
        z.ReadExactly(rgb);
        Assert.Equal((230, 20, 20), (rgb[0], rgb[1], rgb[2]));
        Assert.Equal((20, 200, 40), (rgb[16 * 3], rgb[16 * 3 + 1], rgb[16 * 3 + 2]));
    }

    [Theory]
    [InlineData("png", true)]
    [InlineData("JPEG", true)]
    [InlineData(".tif", true)]
    [InlineData("bmp", true)]
    [InlineData("gif", false)]
    [InlineData(null, false)]
    public void Format_Names(string? name, bool known) =>
        Assert.Equal(known, PdfPageImageEncoder.TryParseFormat(name, out _));

    private static byte[] TwoPages()
    {
        var b = new VectorPdfBuilder();
        b.AddPage("1 0 0 rg 0 0 100 200 re f 0 0 1 rg 100 0 100 200 re f");
        b.AddPage("0 1 0 rg 0 0 200 200 re f");
        return b.Build();
    }

    [Fact]
    public async Task SaveService_ExportsEachFormat_ThroughTheSkiaRenderer()
    {
        string dir = Path.Combine(Path.GetTempPath(), "pageimages_" + Guid.NewGuid().ToString("N"));
        try
        {
            await using var doc = await PdfEditableDocument.OpenAsync(TwoPages(), Path.Combine(dir, "source.pdf"));
            using var renderer = new SkiaPdfRenderer();
            var save = new PdfSaveService(renderer);

            foreach (var (format, ext) in new[] { ("png", "png"), ("jpg", "jpg"), ("tiff", "tif"), ("bmp", "bmp") })
            {
                await save.ExportPagesToImagesAsync(doc, dir, format, 1, 2, format, dpi: 72);
                for (int p = 1; p <= 2; p++)
                    Assert.True(File.Exists(Path.Combine(dir, $"{format}_page_{p:D4}.{ext}")), $"{format} page {p}");
            }

            using (var page1 = SKBitmap.Decode(Path.Combine(dir, "jpg_page_0001.jpg")))
            {
                Assert.NotNull(page1);
                var left = page1.GetPixel(page1.Width / 4, page1.Height / 2);
                var right = page1.GetPixel(page1.Width * 3 / 4, page1.Height / 2);
                Assert.True(left.Red > 200 && left.Blue < 60, $"left half {left}");
                Assert.True(right.Blue > 200 && right.Red < 60, $"right half {right}");
            }

            await save.ExportPagesToImagesAsync(doc, dir, "q", 2, 2, PdfPageImageFormat.Jpeg, dpi: 72, jpegQuality: 40);
            Assert.True(File.Exists(Path.Combine(dir, "q_page_0002.jpg")));

            string tif = Path.Combine(dir, "all.tif");
            var reports = new List<double>();
            await save.ExportPagesToTiffAsync(doc, tif, 1, 2, dpi: 72, progress: new SyncProgress(reports.Add));
            Assert.Equal(new[] { 0.5, 1.0 }, reports);
            var bytes = await File.ReadAllBytesAsync(tif);
            uint first = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(4));
            int entries = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan((int)first));
            uint second = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan((int)first + 2 + 12 * entries));
            Assert.NotEqual(0u, second);
            Assert.False(File.Exists(tif + ".tmp"));

            await Assert.ThrowsAsync<NotSupportedException>(async () => await save.ExportPagesToImagesAsync(doc, dir, "x", 1, 1, "gif", dpi: 72));
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
    }

    private sealed class SyncProgress(Action<double> report) : IProgress<double>
    {
        public void Report(double value) => report(value);
    }
}
