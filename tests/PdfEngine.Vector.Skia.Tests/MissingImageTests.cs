using System.IO.Compression;
using PdfEngine.Vector.Tests.Fixtures;
using PdfViewer.Web.Engine;
using Xunit;

namespace PdfEngine.Vector.Skia.Tests;

/// <summary>
/// Images the viewer cannot draw are counted (<see cref="ViewerBitmap.ImagesNotDecoded"/>), whatever
/// the reason: the reader's notice and the host's PAGE_CONTENT_MISSING event come from that count.
/// </summary>
public class MissingImageTests
{
    [Theory]
    [InlineData("/Width 20000 /Height 20000 /Filter /FlateDecode", 1)]                          // over the pixel limit: not in the display list
    [InlineData("/Width 20 /Height 20 /Filter /NoSuchFilter", 1)]                               // nobody decodes it
    [InlineData("/Width 13000 /Height 7000 /BitsPerComponent 16 /Filter /RunLengthDecode", 1)]     // over the decoded-stream limit in the backend
    [InlineData("/Width 20 /Height 20 /Filter /FlateDecode", 0)]
    public async Task MissingImages_AreCounted(string dict, int expected)
    {
        byte[] data = dict.Contains("RunLength") ? LongRuns() : Zlib(new byte[400]);
        string bits = dict.Contains("BitsPerComponent") ? "" : "/BitsPerComponent 8";
        var b = new VectorPdfBuilder();
        int image = b.AddStream($"/Type /XObject /Subtype /Image /ColorSpace /DeviceGray {bits} {dict}", data);
        b.AddPage("q 100 0 0 100 10 10 cm /Im1 Do Q", $"<< /XObject << /Im1 {image} 0 R >> >>");
        await using var doc = await ViewerDocument.OpenAsync(b.Build());
        Assert.Equal(expected, (await doc.RenderPageAsync(1, 1)).ImagesNotDecoded);
        var strips = await doc.RenderPageInStripsAsync(1, 1, night: false, () => Task.FromResult(true), stripPixels: 16 * 1024);
        Assert.Equal(expected, strips!.ImagesNotDecoded);
    }

    /// <summary>Run-length data of more than 128 MB of zeros: each pair of bytes is 128 of them.</summary>
    private static byte[] LongRuns()
    {
        var data = new byte[2 * (130 * 1024 * 1024 / 128)];
        for (int i = 0; i < data.Length; i += 2) data[i] = 257 - 128;
        return data;
    }

    private static byte[] Zlib(byte[] data)
    {
        using var ms = new MemoryStream();
        using (var z = new ZLibStream(ms, CompressionLevel.Optimal, leaveOpen: true)) z.Write(data);
        return ms.ToArray();
    }
}
