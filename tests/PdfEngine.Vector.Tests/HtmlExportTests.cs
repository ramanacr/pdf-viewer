using System.IO;
using System.IO.Compression;
using System.Text;
using System.Xml.Linq;
using PdfEngine.Vector.Document;
using PdfEngine.Vector.Export;
using PdfEngine.Vector.Tests.Fixtures;
using Xunit;

namespace PdfEngine.Vector.Tests;

/// <summary>Export to HTML and EPUB: reflowable XHTML with headings, lists, tables, images and links, and a valid EPUB 3 container.</summary>
public class HtmlExportTests
{
    private static readonly XNamespace X = "http://www.w3.org/1999/xhtml";
    private const string Letter = "[0 0 612 792]";

    private static (VectorPdfBuilder B, string Res) Fonts()
    {
        var b = new VectorPdfBuilder();
        int f1 = b.Add("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>");
        int f2 = b.Add("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica-Bold /Encoding /WinAnsiEncoding >>");
        return (b, $"/Font << /F1 {f1} 0 R /F2 {f2} 0 R >>");
    }

    private static string Lines(double x, double y, double size, double leading, IEnumerable<string> lines, string font = "F1") =>
        $"BT /{font} {size} Tf {leading} TL {x} {y} Td " + string.Join(" T* ", lines.Select(l => $"({l}) Tj")) + " ET\n";

    private static readonly string[] Prose =
    {
        "The committee met on Tuesday to review", "the budget for the coming year and agreed", "to fund the new library building, which",
        "will open to the public next spring after", "two years of planning and construction.",
    };

    /// <summary>Two pages: a heading, prose, a list, a ruled table, a picture and a link; then a second chapter.</summary>
    private static byte[] Sample()
    {
        var (b, res) = Fonts();
        var grid = new StringBuilder("0.5 w 0 G\n");
        double[] xs = { 72, 200, 330, 460 }, ys = { 400, 380, 360, 340 };
        foreach (double y in ys) grid.Append($"72 {y} m 460 {y} l S\n");
        foreach (double x in xs) grid.Append($"{x} 400 m {x} 340 l S\n");
        string[,] cells = { { "Name", "Age", "City" }, { "Alice", "30", "Paris" }, { "Bob", "25", "Rome" } };
        for (int r = 0; r < 3; r++)
            for (int c = 0; c < 3; c++)
                grid.Append($"BT /F1 10 Tf {xs[c] + 4} {ys[r + 1] + 6} Td ({cells[r, c]}) Tj ET\n");
        var pixels = new byte[] { 255, 0, 0, 0, 255, 0, 0, 0, 255, 255, 255, 0 };
        int img = b.AddStream("/Type /XObject /Subtype /Image /Width 2 /Height 2 /ColorSpace /DeviceRGB /BitsPerComponent 8", pixels);
        int link = b.Add("<< /Type /Annot /Subtype /Link /Rect [70 195 200 212] /A << /S /URI /URI (https://example.com/docs) >> >>");
        int script = b.Add("<< /Type /Annot /Subtype /Link /Rect [70 165 200 182] /A << /S /URI /URI (javascript:alert(1)) >> >>");
        b.AddPage(
            Lines(72, 720, 20, 24, new[] { "Introduction" }, "F2") + Lines(72, 690, 11, 13, Prose) +
            Lines(72, 600, 11, 14, new[] { "\\225 Apples", "\\225 Pears", "\\225 Plums" }) +
            Lines(72, 520, 11, 13, new[] { "The table below lists the members." }) + grid +
            "q 144 0 0 96 72 220 cm /Im1 Do Q\n" +
            "BT /F1 11 Tf 72 200 Td (Visit the site) Tj ( for more.) Tj ET\n" +
            "BT /F1 11 Tf 72 170 Td (A <bad> & link) Tj ET\n",
            $"<< {res} /XObject << /Im1 {img} 0 R >> >>", Letter, $"/Annots [{link} 0 R {script} 0 R]");
        b.AddPage(Lines(72, 720, 20, 24, new[] { "Results" }, "F2") + Lines(72, 690, 11, 13, Prose), $"<< {res} >>", Letter);
        b.WithCatalog("/Lang (de-DE)");
        return b.Build();
    }

    [Fact]
    public async Task Html_IsOneFileWithStructureImagesAndSafeLinks()
    {
        using var doc = await PdfVectorDocument.OpenAsync(Sample());
        var output = new MemoryStream();
        var result = await HtmlExporter.ExportHtmlAsync(doc, output);
        string html = Encoding.UTF8.GetString(output.ToArray());
        Assert.StartsWith("<!DOCTYPE html", html);
        var xml = XDocument.Parse(html);
        var body = xml.Root!.Element(X + "body")!;
        Assert.Equal("de-DE", xml.Root.Attribute("lang")?.Value);

        Assert.Equal(new[] { "Introduction", "Results" }, body.Elements(X + "h1").Select(h => h.Value));
        // The prose comes over in reading order (how it is split into paragraphs is the layout's choice, as for Word).
        string text = string.Join(" ", body.Elements(X + "p").Select(p => p.Value));
        Assert.Contains("The committee met on Tuesday to review the budget", text);
        Assert.True(text.IndexOf("review", StringComparison.Ordinal) < text.IndexOf("construction.", StringComparison.Ordinal));
        var list = Assert.Single(body.Elements(X + "ul"));
        Assert.Equal(new[] { "Apples", "Pears", "Plums" }, list.Elements(X + "li").Select(li => li.Value.Trim()));

        var table = Assert.Single(body.Elements(X + "table"));
        var rows = table.Elements(X + "tr").ToList();
        Assert.Equal(3, rows.Count);
        Assert.Equal(new[] { "Alice", "30", "Paris" }, rows[1].Elements().Select(c => c.Value.Trim()));

        var image = Assert.Single(body.Descendants(X + "img"));
        Assert.StartsWith("data:image/", image.Attribute("src")!.Value);
        var anchor = Assert.Single(body.Descendants(X + "a"));
        Assert.Equal("https://example.com/docs", anchor.Attribute("href")!.Value);
        Assert.Contains(body.Elements(X + "p"), p => p.Value.Contains("A <bad> & link", StringComparison.Ordinal)); // escaped, and the script link left out

        Assert.Equal(2, result.Pages);
        Assert.Equal(2, result.Headings);
        Assert.Equal(1, result.Tables);
        Assert.Equal(1, result.Images);
        Assert.Equal(1, result.Chapters);
    }

    [Fact]
    public async Task Html_WithoutStyle_HasNoInlineStyles()
    {
        using var doc = await PdfVectorDocument.OpenAsync(Sample());
        var output = new MemoryStream();
        await HtmlExporter.ExportHtmlAsync(doc, output, new HtmlExportOptions { KeepTextStyle = false });
        var body = XDocument.Parse(Encoding.UTF8.GetString(output.ToArray())).Root!.Element(X + "body")!;
        Assert.DoesNotContain(body.Descendants(), e => e.Attribute("style") != null);
    }

    [Fact]
    public async Task Epub_HasTheContainerPackageNavigationAndChapters()
    {
        using var doc = await PdfVectorDocument.OpenAsync(Sample());
        var output = new MemoryStream();
        var modified = new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);
        var result = await HtmlExporter.ExportEpubAsync(doc, output, new HtmlExportOptions { Identifier = "urn:uuid:00000000-0000-0000-0000-000000000001", Modified = modified });
        Assert.Equal(2, result.Chapters);

        byte[] bytes = output.ToArray();
        // The mimetype is the first entry, stored, at offset 38 (OCF 4.2).
        Assert.Equal("mimetypeapplication/epub+zip", Encoding.ASCII.GetString(bytes, 30, 28));
        using var zip = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read);
        Assert.Equal("mimetype", zip.Entries[0].FullName);
        XDocument Read(string name)
        {
            using var s = zip.GetEntry(name)!.Open();
            return XDocument.Load(s);
        }

        XNamespace c = "urn:oasis:names:tc:opendocument:xmlns:container";
        Assert.Equal("OEBPS/content.opf", Read("META-INF/container.xml").Descendants(c + "rootfile").Single().Attribute("full-path")!.Value);

        XNamespace opf = "http://www.idpf.org/2007/opf";
        XNamespace dc = "http://purl.org/dc/elements/1.1/";
        var package = Read("OEBPS/content.opf");
        Assert.Equal("urn:uuid:00000000-0000-0000-0000-000000000001", package.Descendants(dc + "identifier").Single().Value);
        Assert.Equal("de-DE", package.Descendants(dc + "language").Single().Value);
        Assert.Equal("2026-12-01T10:00:00Z", package.Descendants(opf + "meta").Single(m => m.Attribute("property")?.Value == "dcterms:modified").Value);
        var manifest = package.Descendants(opf + "item").ToDictionary(i => i.Attribute("href")!.Value, i => i.Attribute("media-type")!.Value);
        foreach (var href in manifest.Keys) Assert.NotNull(zip.GetEntry("OEBPS/" + href));
        Assert.Equal("nav", package.Descendants(opf + "item").Single(i => i.Attribute("href")!.Value == "nav.xhtml").Attribute("properties")!.Value);
        Assert.Contains(manifest, m => m.Key.StartsWith("images/", StringComparison.Ordinal) && m.Value.StartsWith("image/", StringComparison.Ordinal));
        Assert.Equal(new[] { "chapter1", "chapter2" }, package.Descendants(opf + "itemref").Select(i => i.Attribute("idref")!.Value));

        var nav = Read("OEBPS/nav.xhtml");
        var links = nav.Descendants(X + "a").Select(a => (a.Value, a.Attribute("href")!.Value)).ToList();
        Assert.Equal(2, links.Count);
        Assert.Equal("Introduction", links[0].Item1);
        Assert.StartsWith("chapter1.xhtml#", links[0].Item2);
        Assert.Equal("Results", links[1].Item1);
        Assert.StartsWith("chapter2.xhtml#", links[1].Item2);

        var chapter1 = Read("OEBPS/chapter1.xhtml");
        Assert.StartsWith("images/", chapter1.Descendants(X + "img").Single().Attribute("src")!.Value);
        Assert.Equal("Results", Read("OEBPS/chapter2.xhtml").Descendants(X + "h1").Single().Value);
    }

    [Fact]
    public async Task ExportToFile_WritesCompleteFiles()
    {
        using var doc = await PdfVectorDocument.OpenAsync(Sample());
        string dir = Path.Combine(Path.GetTempPath(), "html-export-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            await HtmlExporter.ExportHtmlAsync(doc, Path.Combine(dir, "out.html"));
            await HtmlExporter.ExportEpubAsync(doc, Path.Combine(dir, "out.epub"));
            Assert.True(new FileInfo(Path.Combine(dir, "out.html")).Length > 0);
            using var zip = ZipFile.OpenRead(Path.Combine(dir, "out.epub"));
            Assert.NotNull(zip.GetEntry("OEBPS/content.opf"));
            Assert.Empty(Directory.GetFiles(dir, "*.partial"));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }
}
