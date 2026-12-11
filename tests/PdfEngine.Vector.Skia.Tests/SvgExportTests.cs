using System.Xml.Linq;
using PdfEngine.Vector.Document;
using PdfEngine.Vector.Services;
using PdfEngine.Vector.Tests.Fixtures;
using Xunit;

namespace PdfEngine.Vector.Skia.Tests;

/// <summary>
/// Pages as SVG: vector shapes sized in points for a plain page, one embedded picture for a page
/// with blend modes, the page's /Rotate applied, and the file export through <see cref="SkiaPdfRenderer"/>.
/// </summary>
public class SvgExportTests
{
    private static readonly XNamespace Svg = "http://www.w3.org/2000/svg";

    private static async Task<(SkiaSvgContent Content, XDocument Svg)> WriteAsync(byte[] pdf, int page = 1)
    {
        using var doc = await PdfVectorDocument.OpenAsync(pdf);
        using var renderer = new SkiaVectorRenderer();
        using var stream = new MemoryStream();
        var content = await renderer.WriteSvgAsync(await doc.GetPageDisplayListAsync(page), stream);
        stream.Position = 0;
        return (content, XDocument.Load(stream));
    }

    [Fact]
    public async Task PlainPage_IsVector_SizedInPoints()
    {
        var b = new VectorPdfBuilder();
        b.AddPage("1 0 0 rg 10 10 80 80 re f 0 0 1 RG 4 w 0 0 m 200 200 l S");
        var (content, svg) = await WriteAsync(b.Build());

        Assert.Equal(SkiaSvgContent.Vector, content);
        var root = svg.Root!;
        Assert.Equal(Svg + "svg", root.Name);
        Assert.Equal("200pt", (string?)root.Attribute("width"));
        Assert.Equal("200pt", (string?)root.Attribute("height"));
        Assert.Equal("0 0 200 200", (string?)root.Attribute("viewBox"));
        Assert.Empty(root.Descendants(Svg + "image"));
        // The red square, as a vector fill.
        Assert.Contains(root.Descendants(), e => ((string?)e.Attribute("fill"))?.Equals("rgb(255,0,0)", StringComparison.OrdinalIgnoreCase) == true
            || ((string?)e.Attribute("fill"))?.Equals("#FF0000", StringComparison.OrdinalIgnoreCase) == true
            || ((string?)e.Attribute("fill"))?.Equals("red", StringComparison.OrdinalIgnoreCase) == true);
    }

    [Fact]
    public async Task Text_IsGlyphOutlines()
    {
        var b = new VectorPdfBuilder();
        b.AddPage("BT /F1 24 Tf 20 100 Td (Hello) Tj ET", "<< /Font << /F1 << /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >> >> >>");
        var (content, svg) = await WriteAsync(b.Build());
        Assert.Equal(SkiaSvgContent.Vector, content);
        Assert.Empty(svg.Root!.Descendants(Svg + "text"));
        var glyphs = svg.Root.Descendants(Svg + "path").Select(e => (string?)e.Attribute("d") ?? "").ToList();
        Assert.True(glyphs.Sum(d => d.Length) > 200, $"expected glyph outlines as paths, got {glyphs.Count} paths");
    }

    [Fact]
    public async Task BlendModes_AreOnePicture()
    {
        var b = new VectorPdfBuilder();
        b.AddPage("1 0 0 rg 0 0 100 200 re f /G1 gs 0 0 1 rg 50 50 100 100 re f",
            "<< /ExtGState << /G1 << /BM /Multiply /ca 0.8 >> >> >>");
        var (content, svg) = await WriteAsync(b.Build());
        Assert.Equal(SkiaSvgContent.Raster, content);
        var image = Assert.Single(svg.Root!.Descendants(Svg + "image"));
        Assert.StartsWith("data:image/png;base64,", (string?)image.Attribute("href"));
        Assert.Equal("200pt", (string?)svg.Root.Attribute("width"));
    }

    [Fact]
    public async Task Rotate_SwapsTheSize()
    {
        var b = new VectorPdfBuilder();
        b.AddPage("0 1 0 rg 0 0 300 100 re f", mediaBox: "[0 0 300 100]", extra: "/Rotate 90");
        var (_, svg) = await WriteAsync(b.Build());
        Assert.Equal("100pt", (string?)svg.Root!.Attribute("width"));
        Assert.Equal("300pt", (string?)svg.Root.Attribute("height"));
    }

    [Fact]
    public async Task ExportPagesToSvg_WritesOneFilePerPage()
    {
        var b = new VectorPdfBuilder();
        b.AddPage("1 0 0 rg 0 0 100 100 re f");
        b.AddPage("0 0 1 rg 0 0 100 100 re f");
        string dir = Path.Combine(Path.GetTempPath(), "svgexport_" + Guid.NewGuid().ToString("N"));
        try
        {
            await using var doc = await PdfEditableDocument.OpenAsync(b.Build(), Path.Combine(dir, "source.pdf"));
            using var renderer = new SkiaPdfRenderer();
            var written = await renderer.ExportPagesToSvgAsync(doc, dir, "doc", 1, 9);
            Assert.Equal(new[] { SkiaSvgContent.Vector, SkiaSvgContent.Vector }, written);
            foreach (int p in new[] { 1, 2 })
            {
                var svg = XDocument.Load(Path.Combine(dir, $"doc_page_{p:D4}.svg"));
                Assert.Equal(Svg + "svg", svg.Root!.Name);
            }
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
    }
}
