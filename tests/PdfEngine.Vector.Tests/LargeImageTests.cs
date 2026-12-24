using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading.Tasks;
using PdfEngine.Vector.Document;
using PdfEngine.Vector.Images;
using PdfEngine.Vector.Limits;
using PdfEngine.Vector.Objects;
using PdfEngine.Vector.Streams;
using PdfEngine.Vector.Tests.Fixtures;
using Xunit;

namespace PdfEngine.Vector.Tests;

/// <summary>
/// Images with more sample bytes than <see cref="PdfSecurityLimits.MaxDecodedStreamBytes"/>: read in
/// bands and drawn at half the size. The expected pixels are the average of the same image
/// decoded whole under a higher limit.
/// </summary>
public class LargeImageTests
{
    private static readonly PdfSecurityLimits Low = new() { MaxDecodedStreamBytes = 4096 };

    [Theory]
    [InlineData("/DeviceRGB", 3, 8, 1, "")]
    [InlineData("/DeviceRGB", 3, 8, 2, "")]
    [InlineData("/DeviceRGB", 3, 8, 15, "")]
    [InlineData("/DeviceRGB", 3, 16, 1, "")]
    [InlineData("/DeviceRGB", 3, 16, 2, "")]
    [InlineData("/DeviceRGB", 3, 4, 15, "")]
    [InlineData("/DeviceCMYK", 4, 8, 15, "")]
    [InlineData("/DeviceGray", 1, 8, 1, "")]
    [InlineData("/DeviceGray", 1, 8, 12, "/Decode [1 0]")]
    [InlineData("/DeviceRGB", 3, 8, 1, "/Mask [0 90 0 255 0 255]")]
    public async Task DecodedInBands_IsTheAverageOfTheWholeImage(string space, int components, int bits, int predictor, string extra)
    {
        // Odd sizes: the last column and row are averaged on their own.
        const int w = 151, h = 77;
        int rowBytes = (w * components * bits + 7) / 8;
        var samples = Samples(rowBytes * h);
        string parms = predictor > 1 ? $"/DecodeParms << /Predictor {predictor} /Columns {w} /Colors {components} /BitsPerComponent {bits} >>" : "";
        var data = Zlib(predictor >= 10 ? PngRows(samples, rowBytes, Math.Max(1, components * bits / 8)) : samples);
        using var doc = await Open($"/Width {w} /Height {h} /ColorSpace {space} /BitsPerComponent {bits} {parms} {extra}", data);

        var whole = Decode(doc, PdfSecurityLimits.Default);
        Assert.Equal((w, h), (whole.Width, whole.Height));
        var half = Decode(doc, Low);
        Assert.Equal(((w + 1) / 2, (h + 1) / 2), (half.Width, half.Height));
        AssertHalved(whole, half);
    }

    [Fact]
    public async Task SoftMask_IsHalvedWithTheImage()
    {
        const int w = 90, h = 61;
        var b = new VectorPdfBuilder();
        // The mask is under the limit (one component) and the image over it.
        int mask = b.AddStream($"/Type /XObject /Subtype /Image /Width {w} /Height {h} /ColorSpace /DeviceGray /BitsPerComponent 8 /Filter /FlateDecode", Zlib(Samples(w * h)));
        using var doc = await Open($"/Width {w} /Height {h} /ColorSpace /DeviceRGB /BitsPerComponent 8 /SMask {mask} 0 R", Zlib(Samples(w * h * 3)), b);
        var limits = new PdfSecurityLimits { MaxDecodedStreamBytes = w * h + 1 };
        var half = Decode(doc, limits);
        var whole = Decode(doc, PdfSecurityLimits.Default);
        Assert.Equal((45, 31), (half.Width, half.Height));
        for (int y = 0; y < h / 2; y++)
            for (int x = 0; x < w / 2; x++)
            {
                int sum = Alpha(whole, 2 * x, 2 * y) + Alpha(whole, 2 * x + 1, 2 * y) + Alpha(whole, 2 * x, 2 * y + 1) + Alpha(whole, 2 * x + 1, 2 * y + 1);
                Assert.InRange(Alpha(half, x, y), sum / 4 - 1, sum / 4 + 1);
            }

        static int Alpha(PdfDecodedImage image, int x, int y) => image.Data.Span[(y * image.Width + x) * 4 + 3];
    }

    [Fact]
    public async Task DamagedData_IsReadAsFarAsItGoes()
    {
        const int w = 200, h = 100;
        const string dict = "/Width 200 /Height 100 /ColorSpace /DeviceRGB /BitsPerComponent 8";
        var samples = Enumerable.Repeat((byte)200, w * h * 3).ToArray();

        // Ends early: the rest reads as zero samples (black), as for an image decoded whole.
        using (var doc = await Open(dict, Zlib(samples[..(w * 3 * 50)])))
        {
            var half = Decode(doc, Low).Data;
            Assert.Equal(new byte[] { 200, 200, 200, 255 }, half.Slice((24 * 100 + 99) * 4, 4).ToArray());
            Assert.Equal(new byte[] { 0, 0, 0, 255 }, half.Slice(25 * 100 * 4, 4).ToArray());
        }
        // No zlib header: raw deflate.
        using (var doc = await Open(dict, Zlib(samples)[2..]))
            Assert.Equal(200, Decode(doc, Low).Data.Span[0]);
        // No data that inflates at all: a typed failure, which a renderer reports.
        using (var doc = await Open(dict, Enumerable.Repeat((byte)0xFF, 64).ToArray()))
            Assert.Throws<PdfEngine.Vector.Diagnostics.PdfSyntaxException>(() => Decode(doc, Low));
    }

    [Fact]
    public async Task OtherStreams_KeepTheLimit()
    {
        // Not Flate: refused as before.
        var hex = System.Text.Encoding.ASCII.GetBytes(Convert.ToHexString(Samples(60 * 60 * 3)) + ">");
        var b = new VectorPdfBuilder();
        int image = b.AddStream("/Type /XObject /Subtype /Image /Width 60 /Height 60 /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /ASCIIHexDecode", hex);
        b.AddPage("q 100 0 0 100 10 10 cm /Im1 Do Q", $"<< /XObject << /Im1 {image} 0 R >> >>");
        using var doc = await PdfVectorDocument.OpenAsync(b.Build());
        var ex = Assert.Throws<PdfEngine.Vector.Diagnostics.PdfResourceLimitException>(() => Decode(doc, Low));
        Assert.Equal(nameof(PdfSecurityLimits.MaxDecodedStreamBytes), ex.LimitName);
    }

    [Theory]
    [InlineData(2, int.MaxValue, 32, 16)]
    [InlineData(15, int.MaxValue, int.MaxValue, 16)]
    public void HostilePredictorRow_IsNotAllocated(int predictor, int columns, int colors, int bits) =>
        Assert.Null(FlateSampleReader.TryCreate([], predictor, columns, colors, bits));

    /// <summary>The image of the report: 16,897 x 3,242 RGB, 164 MB of samples, under the default limits.</summary>
    [Fact]
    public async Task ReportedImage_IsDecodedUnderTheDefaultLimits()
    {
        const int w = 16897, h = 3242;
        var row = new byte[w * 3];
        for (int i = 0; i < row.Length; i += 3) (row[i], row[i + 1], row[i + 2]) = (40, 90, 160);
        using var ms = new MemoryStream();
        using (var z = new ZLibStream(ms, CompressionLevel.Fastest, leaveOpen: true))
            for (int y = 0; y < h; y++) z.Write(row);
        using var doc = await Open($"/Width {w} /Height {h} /ColorSpace /DeviceRGB /BitsPerComponent 8", ms.ToArray());

        var list = await doc.GetPageDisplayListAsync(1);
        Assert.False(list.Features.HasFlag(PdfFeatureSet.ImagesLeftOut));
        var image = Assert.Single(list.Commands.OfType<DrawImage>()).Image.Source!.Decode();
        Assert.Equal((8449, 1621), (image.Width, image.Height));
        var pixels = image.Data.Span;
        Assert.Equal(new byte[] { 160, 90, 40, 255 }, pixels[..4].ToArray());
        Assert.Equal(new byte[] { 160, 90, 40, 255 }, pixels[^4..].ToArray());
    }

    [Fact]
    public async Task ImageOverThePixelLimit_IsMarkedAsLeftOut()
    {
        const string big = "/Type /XObject /Subtype /Image /Width 20000 /Height 20000 /ColorSpace /DeviceGray /BitsPerComponent 8 /Filter /FlateDecode";
        var b = new VectorPdfBuilder();
        int image = b.AddStream(big, Zlib(new byte[16]));
        b.AddPage("q 100 0 0 100 10 10 cm /Im1 Do Q", $"<< /XObject << /Im1 {image} 0 R >> >>");
        b.AddPage("0 0 10 10 re f");
        using var doc = await PdfVectorDocument.OpenAsync(b.Build());
        Assert.True((await doc.GetPageDisplayListAsync(1)).Features.HasFlag(PdfFeatureSet.ImagesLeftOut));
        Assert.False((await doc.GetPageDisplayListAsync(2)).Features.HasFlag(PdfFeatureSet.ImagesLeftOut));
    }

    // ---------------------------------------------------------------- helpers

    private static async Task<PdfVectorDocument> Open(string dict, byte[] data, VectorPdfBuilder? builder = null)
    {
        var b = builder ?? new VectorPdfBuilder();
        int image = b.AddStream($"/Type /XObject /Subtype /Image /Filter /FlateDecode {dict}", data);
        b.AddPage("q 100 0 0 100 10 10 cm /Im1 Do Q", $"<< /XObject << /Im1 {image} 0 R >> >>");
        return await PdfVectorDocument.OpenAsync(b.Build());
    }

    /// <summary>The page's image through a decoder with <paramref name="limits"/>.</summary>
    private static PdfDecodedImage Decode(PdfVectorDocument doc, PdfSecurityLimits limits)
    {
        var r = doc.Resolver;
        var pages = (PdfDictionary)r.Resolve(doc.Catalog["Pages"])!;
        var page = (PdfDictionary)r.Resolve(((PdfArray)r.Resolve(pages["Kids"])!)[0])!;
        var resources = (PdfDictionary)r.Resolve(page["Resources"])!;
        var image = (PdfStream)r.Resolve(((PdfDictionary)r.Resolve(resources["XObject"])!)["Im1"])!;
        var space = PdfEngine.Vector.Color.PdfColorSpace.Resolve(image.Dictionary["ColorSpace"], r, resources);
        return new PdfImageSource("test", image, space, PdfColor.Black, r, new PdfStreamDecoder(limits, r.Resolve), limits).Decode();
    }

    private static void AssertHalved(PdfDecodedImage whole, PdfDecodedImage half)
    {
        var full = whole.Data.ToArray();
        var actual = half.Data.ToArray();
        for (int y = 0; y < half.Height; y++)
            for (int x = 0; x < half.Width; x++)
            {
                var at = new[] { (0, 0), (1, 0), (0, 1), (1, 1) }
                    .Select(d => (Math.Min(2 * x + d.Item1, whole.Width - 1), Math.Min(2 * y + d.Item2, whole.Height - 1)))
                    .Select(p => (p.Item2 * whole.Width + p.Item1) * 4).ToArray();
                double alpha = at.Sum(p => full[p + 3]);
                int q = (y * half.Width + x) * 4;
                Assert.True(Math.Abs(actual[q + 3] - alpha / 4) <= 1, $"alpha at {x},{y}");
                if (alpha == 0) continue;
                for (int c = 0; c < 3; c++)
                {
                    double expected = at.Sum(p => full[p + c] * (double)full[p + 3]) / alpha;
                    Assert.True(Math.Abs(actual[q + c] - expected) <= 1, $"channel {c} at {x},{y}: {actual[q + c]}, expected {expected:F1}");
                }
            }
    }

    /// <summary>Samples that change everywhere, the same on every run.</summary>
    private static byte[] Samples(int count)
    {
        var data = new byte[count];
        new Random(244).NextBytes(data);
        return data;
    }

    /// <summary>PNG rows that use each filter type in turn.</summary>
    private static byte[] PngRows(byte[] samples, int rowBytes, int bytesPerPixel)
    {
        int rows = samples.Length / rowBytes;
        var result = new byte[rows * (rowBytes + 1)];
        for (int y = 0; y < rows; y++)
        {
            int type = y % 5, o = y * (rowBytes + 1);
            result[o] = (byte)type;
            for (int i = 0; i < rowBytes; i++)
            {
                int At(int row, int k) => row >= 0 && k >= 0 ? samples[row * rowBytes + k] : 0;
                int a = At(y, i - bytesPerPixel), up = At(y - 1, i), c = At(y - 1, i - bytesPerPixel);
                int p = a + up - c, pa = Math.Abs(p - a), pb = Math.Abs(p - up), pc = Math.Abs(p - c);
                int predicted = type switch { 0 => 0, 1 => a, 2 => up, 3 => (a + up) / 2, _ => pa <= pb && pa <= pc ? a : pb <= pc ? up : c };
                result[o + 1 + i] = (byte)(samples[y * rowBytes + i] - predicted);
            }
        }
        return result;
    }

    private static byte[] Zlib(byte[] data)
    {
        using var ms = new MemoryStream();
        using (var z = new ZLibStream(ms, CompressionLevel.Optimal, leaveOpen: true))
            z.Write(data);
        return ms.ToArray();
    }
}
