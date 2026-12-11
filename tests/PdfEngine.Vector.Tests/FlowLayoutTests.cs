using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Text;
using PdfEngine.Vector.Create;
using PdfEngine.Vector.Document;
using PdfEngine.Vector.Fonts;
using PdfEngine.Vector.Oracle;
using PdfEngine.Vector.Services;
using PdfEngine.Vector.Text;
using Xunit;

namespace PdfEngine.Vector.Tests;

/// <summary>Flow layout: paragraphs, headings, lists, tables and images laid out onto pages.</summary>
public class FlowLayoutTests
{
    private static readonly SystemFontCatalog NoFonts = SystemFontCatalog.FromFaces([]);

    private static PdfTextPage Page(byte[] pdf, int page)
    {
        using var doc = PdfVectorDocument.OpenAsync(pdf).AsTask().GetAwaiter().GetResult();
        return PdfTextExtractor.LoadPage(doc, page);
    }

    private static string Text(byte[] pdf, int page) => Page(pdf, page).Text;

    private static int PageCount(byte[] pdf)
    {
        using var doc = PdfVectorDocument.OpenAsync(pdf).AsTask().GetAwaiter().GetResult();
        return doc.PageCount;
    }

    /// <summary>The x of the start of <paramref name="word"/>'s first occurrence on the page.</summary>
    private static double X(PdfTextPage page, string word)
    {
        int i = page.Text.IndexOf(word, StringComparison.Ordinal);
        Assert.True(i >= 0, $"'{word}' is not on the page: {page.Text}");
        return page.GetOrigin(page.CharIndexFromTextIndex(i)).X;
    }

    private static double Width(string font, string text, double size) =>
        text.Sum(c => Standard14Fonts.TryGetWidthByName(font, GlyphName(c), out double w) ? w : 0) * size / 1000;

    private static string GlyphName(char c) => c switch { ' ' => "space", '.' => "period", _ => c.ToString() };

    [Fact]
    public void Paragraphs_AreSetInOrder_AndExtractable()
    {
        var doc = new PdfFlowDocument
        {
            Fonts = NoFonts,
            Blocks =
            [
                new PdfFlowParagraph("First paragraph of the document."),
                new PdfFlowParagraph([new PdfFlowRun("Second "), new PdfFlowRun("bold", new PdfFlowStyle { Bold = true }), new PdfFlowRun(" and "),
                    new PdfFlowRun("italic", new PdfFlowStyle { Italic = true, Underline = true, Color = PdfFlowColor.FromRgb(200, 0, 0) })]),
                new PdfFlowParagraph("Third, in Times.") { Style = new PdfFlowStyle { FontFamily = "Times", FontSize = 14 } },
                new PdfFlowParagraph("Not in WinAnsi: Ж."),
            ],
            Info = new PdfCreateInfo { Title = "Flow" },
        };
        byte[] pdf = doc.ToBytes();
        string text = Text(pdf, 1);
        int a = text.IndexOf("First paragraph of the document.", StringComparison.Ordinal);
        int b = text.IndexOf("Second bold and italic", StringComparison.Ordinal);
        int c = text.IndexOf("Third, in Times.", StringComparison.Ordinal);
        Assert.True(a >= 0 && b > a && c > b, text);
        Assert.Contains("Not in WinAnsi: ?.", text); // no font has it: a question mark

        string raw = Encoding.Latin1.GetString(pdf);
        Assert.Contains("/BaseFont /Helvetica-Bold", raw);
        Assert.Contains("/BaseFont /Helvetica-Oblique", raw);
        Assert.Contains("/BaseFont /Times-Roman", raw);
        Assert.DoesNotContain("/FontFile", raw);

        using var oracle = new PdfiumOracle(pdf);
        Assert.Equal(1, oracle.PageCount);
    }

    [Fact]
    public void InstalledFont_IsEmbeddedWithToUnicode()
    {
        var catalog = SystemFontCatalog.Installed;
        string? family = new[] { "Arial", "Liberation Sans", "DejaVu Sans" }.FirstOrDefault(f => catalog.FindFamily(f, false, false) != null);
        if (family == null) return; // no installed font on this machine
        byte[] pdf = new PdfFlowDocument
        {
            DefaultStyle = new PdfFlowStyle { FontFamily = family },
            Blocks = [new PdfFlowParagraph("Embedded text: café ünïcödé")],
        }.ToBytes();
        Assert.Contains("Embedded text: café ünïcödé", Text(pdf, 1));
        string raw = Encoding.Latin1.GetString(pdf);
        Assert.Contains("/ToUnicode", raw);
        Assert.Contains("/FontFile", raw);
    }

    [Fact]
    public void Alignment_RightCenterAndJustify()
    {
        var doc = new PdfFlowDocument
        {
            Fonts = NoFonts,
            PageWidth = 300,
            PageHeight = 400,
            Margins = PdfFlowMargins.Uniform(50),
            Blocks =
            [
                new PdfFlowParagraph("Right") { Alignment = PdfFlowAlignment.Right },
                new PdfFlowParagraph("Center") { Alignment = PdfFlowAlignment.Center },
                new PdfFlowParagraph("aaa bbb ccc ddd eee fff ggg hhh iii jjj kkk lll mmm nnn ooo ppp qqq") { Alignment = PdfFlowAlignment.Justify },
            ],
        };
        var page = Page(doc.ToBytes(), 1);
        Assert.Equal(250 - Width("Helvetica", "Right", 11), X(page, "Right"), 1);
        Assert.Equal(50 + (200 - Width("Helvetica", "Center", 11)) / 2, X(page, "Center"), 1);

        // The first justified line starts at the left margin and its last word ends at the right one.
        Assert.Equal(50, X(page, "aaa"), 1);
        string firstLine = "aaa bbb ccc ddd eee fff ggg hhh iii jjj kkk lll mmm nnn ooo ppp qqq";
        string lastWordOnLine = firstLine.Split(' ').Reverse().First(w =>
        {
            double y = page.GetOrigin(page.CharIndexFromTextIndex(page.Text.IndexOf(w, StringComparison.Ordinal))).Y;
            return Math.Abs(y - page.GetOrigin(page.CharIndexFromTextIndex(page.Text.IndexOf("aaa", StringComparison.Ordinal))).Y) < 0.5;
        });
        Assert.NotEqual("qqq", lastWordOnLine); // the paragraph wrapped
        Assert.Equal(250, X(page, lastWordOnLine) + Width("Helvetica", lastWordOnLine, 11), 1);
        // The last line is not spread.
        Assert.Equal(X(page, "qqq") - X(page, firstLine.Split(' ')[^2]), Width("Helvetica", "ppp ", 11), 1);
    }

    [Fact]
    public void LongWord_IsBrokenAcrossLines()
    {
        string word = new string('x', 200);
        byte[] pdf = new PdfFlowDocument
        {
            Fonts = NoFonts,
            PageWidth = 300,
            Margins = PdfFlowMargins.Uniform(50),
            Blocks = [new PdfFlowParagraph("Start " + word + " end")],
        }.ToBytes();
        var page = Page(pdf, 1);
        Assert.Equal(200, page.Text.Count(ch => ch == 'x'));
        int first = page.CharIndexFromTextIndex(page.Text.IndexOf('x'));
        int last = page.CharIndexFromTextIndex(page.Text.LastIndexOf('x'));
        Assert.True(page.GetOrigin(first).Y - page.GetOrigin(last).Y > 20, "the word spans several lines");
        for (int i = 0; i < page.CharCount; i++)
            Assert.True(page.GetOrigin(i).X < 250 + 0.5, "nothing passes the right margin");
    }

    [Fact]
    public void LongTable_SpansPages_WithItsHeaderOnEach()
    {
        var rows = new List<PdfFlowRow> { new PdfFlowRow("Name", "Quantity") { Background = PdfFlowColor.FromRgb(220, 220, 220) } };
        rows.AddRange(Enumerable.Range(1, 120).Select(i => new PdfFlowRow($"Item {i}", (i * 3).ToString())));
        var doc = new PdfFlowDocument
        {
            Fonts = NoFonts,
            Blocks =
            [
                new PdfFlowParagraph("Before the table."),
                new PdfFlowTable(rows) { HeaderRows = 1, Columns = [PdfFlowColumn.Share(2), PdfFlowColumn.Points(100)] },
                new PdfFlowParagraph("After the table."),
            ],
            Footer = new PdfFlowParagraph("Page {page} of {pages}") { Alignment = PdfFlowAlignment.Center },
        };
        using var ms = new MemoryStream();
        var result = doc.Write(ms);
        byte[] pdf = ms.ToArray();
        Assert.True(result.Pages >= 3, $"{result.Pages} pages");
        Assert.Equal(result.Pages, PageCount(pdf));

        int lastSeen = 0;
        for (int p = 1; p <= result.Pages; p++)
        {
            string text = Text(pdf, p);
            Assert.Contains("Name", text);
            Assert.Contains("Quantity", text);
            Assert.Contains($"Page {p} of {result.Pages}", text);
            var items = System.Text.RegularExpressions.Regex.Matches(text, @"Item (\d+)").Select(m => int.Parse(m.Groups[1].Value)).ToList();
            Assert.Equal(lastSeen + 1, items[0]);
            Assert.Equal(items, Enumerable.Range(items[0], items.Count));
            lastSeen = items[^1];
            Assert.True(text.IndexOf("Name", StringComparison.Ordinal) < text.IndexOf("Item", StringComparison.Ordinal), "the header comes first");
        }
        Assert.Equal(120, lastSeen);
        Assert.Contains("After the table.", Text(pdf, result.Pages));

        using var oracle = new PdfiumOracle(pdf);
        Assert.Equal(result.Pages, oracle.PageCount);
    }

    [Fact]
    public void RowTallerThanAPage_IsSplitBetweenLines()
    {
        string cell = string.Join("\n", Enumerable.Range(1, 80).Select(i => $"Line {i}"));
        byte[] pdf = new PdfFlowDocument
        {
            Fonts = NoFonts,
            PageHeight = 400,
            Blocks = [new PdfFlowTable([new PdfFlowRow("Left", cell)])],
        }.ToBytes();
        int pages = PageCount(pdf);
        Assert.True(pages >= 3, $"{pages} pages");
        string all = string.Concat(Enumerable.Range(1, pages).Select(p => Text(pdf, p)));
        for (int i = 1; i <= 80; i++) Assert.Contains($"Line {i}", all);
        Assert.Contains("Line 1", Text(pdf, 1));
        Assert.Contains("Line 80", Text(pdf, pages));
    }

    [Fact]
    public async Task Headings_FormTheOutline_AndAreKeptWithTheirText()
    {
        var blocks = new List<PdfFlowBlock>
        {
            new PdfFlowHeading(1, "Chapter One"),
            new PdfFlowParagraph("Intro."),
            new PdfFlowHeading(2, "Section A"),
            new PdfFlowParagraph("Text of A."),
        };
        // Fill page 1 so that the next heading would be its last line.
        for (int i = 0; i < 9; i++) blocks.Add(new PdfFlowParagraph($"Filler {i}") { SpaceAfter = 0 });
        blocks.Add(new PdfFlowHeading(1, "Chapter Two") { SpaceBefore = 0 });
        blocks.Add(new PdfFlowParagraph("Body of chapter two, which is long enough to take two lines on this page."));
        byte[] pdf = new PdfFlowDocument { Fonts = NoFonts, PageHeight = 300, Margins = PdfFlowMargins.Uniform(20), Blocks = blocks }.ToBytes();

        using var vector = await PdfVectorDocument.OpenAsync(pdf);
        var outline = PdfDocumentInfo.ReadOutline(vector);
        Assert.Equal(new[] { "Chapter One", "Chapter Two" }, outline.Select(o => o.Title));
        Assert.Equal("Section A", Assert.Single(outline[0].Children).Title);

        // Wherever "Chapter Two" lands, its first body line is on the same page.
        int headingPage = Enumerable.Range(1, vector.PageCount).First(p => Text(pdf, p).Contains("Chapter Two"));
        Assert.Contains("Body of chapter two", Text(pdf, headingPage));
        Assert.Equal(headingPage - 1, outline[1].PageIndex);

        using var oracle = new PdfiumOracle(pdf);
        Assert.Equal(new[] { 0, 1, 0 }, oracle.Outline().Select(b => b.Depth));
    }

    [Fact]
    public void ListsImagesRulesAndBreaks()
    {
        var image = new PdfCreateImage
        {
            Width = 2,
            Height = 2,
            Color = PdfImageColor.Rgb,
            Kind = PdfImageData.Samples,
            Data = new byte[] { 255, 0, 0, 0, 255, 0, 0, 0, 255, 255, 255, 255 },
        };
        var doc = new PdfFlowDocument
        {
            Fonts = NoFonts,
            Blocks =
            [
                new PdfFlowList([
                    new PdfFlowListItem("Apples"),
                    new PdfFlowListItem([new PdfFlowParagraph("Pears"), new PdfFlowList([new PdfFlowListItem("Nested")]) { Bullet = "-" }]),
                ]) { Ordered = true },
                new PdfFlowRule(),
                new PdfFlowImage(image) { Width = 100, Alignment = PdfFlowAlignment.Center },
                new PdfFlowPageBreak(),
                new PdfFlowParagraph("Second page."),
            ],
            Header = new PdfFlowParagraph("Header {page}/{pages}") { Alignment = PdfFlowAlignment.Right },
        };
        byte[] pdf = doc.ToBytes();
        Assert.Equal(2, PageCount(pdf));
        var page = Page(pdf, 1);
        Assert.Contains("1.", page.Text);
        Assert.Contains("2.", page.Text);
        Assert.Contains("Header 1/2", page.Text);
        Assert.True(X(page, "Apples") > X(page, "1.") + 5, "the item text is indented past its number");
        Assert.True(X(page, "Nested") > X(page, "Pears") + 10, "a nested list is indented more");
        Assert.Contains("Second page.", Text(pdf, 2));
        Assert.Contains("/Subtype /Image", Encoding.Latin1.GetString(pdf));

        using var oracle = new PdfiumOracle(pdf);
        var (w, h, bgra) = oracle.Render(0);
        Assert.Contains(Enumerable.Range(0, w * h), i => bgra[i * 4 + 2] > 200 && bgra[i * 4 + 1] < 50 && bgra[i * 4] < 50); // the image's red pixel
    }
}
