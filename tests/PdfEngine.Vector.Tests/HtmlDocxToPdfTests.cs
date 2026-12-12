using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using PdfEngine.Vector.Create;
using PdfEngine.Vector.Document;
using PdfEngine.Vector.Export;
using PdfEngine.Vector.Fonts;
using PdfEngine.Vector.Oracle;
using PdfEngine.Vector.Services;
using PdfEngine.Vector.Text;
using Xunit;

namespace PdfEngine.Vector.Tests;

/// <summary>HTML and Word (DOCX) to PDF through the flow layout.</summary>
public class HtmlDocxToPdfTests
{
    private static readonly SystemFontCatalog NoFonts = SystemFontCatalog.FromFaces([]);
    private static readonly PdfHtmlConversionOptions Html = new() { Fonts = NoFonts };
    private static readonly PdfDocxConversionOptions Docx = new() { Fonts = NoFonts };

    private static string Text(byte[] pdf, int page)
    {
        using var doc = PdfVectorDocument.OpenAsync(pdf).AsTask().GetAwaiter().GetResult();
        return PdfTextExtractor.LoadPage(doc, page).Text;
    }

    private static string AllText(byte[] pdf)
    {
        using var doc = PdfVectorDocument.OpenAsync(pdf).AsTask().GetAwaiter().GetResult();
        return string.Join("\n", Enumerable.Range(1, doc.PageCount).Select(p => PdfTextExtractor.LoadPage(doc, p).Text));
    }

    private static void InOrder(string text, params string[] parts)
    {
        int at = -1;
        foreach (string part in parts)
        {
            int i = text.IndexOf(part, at + 1, StringComparison.Ordinal);
            Assert.True(i > at, $"'{part}' is missing or out of order in: {text}");
            at = i;
        }
    }

    /// <summary>A 4×2 PNG made by the engine's own encoder.</summary>
    private static byte[] Png()
    {
        var bgra = new byte[4 * 2 * 4];
        for (int i = 0; i < bgra.Length; i += 4) (bgra[i], bgra[i + 1], bgra[i + 2], bgra[i + 3]) = ((byte)(i * 8), 80, 200, 255);
        return PngEncoder.Encode(bgra, 4, 2);
    }

    private static IEnumerable<T> All<T>(IEnumerable<PdfFlowBlock> blocks) where T : PdfFlowBlock
    {
        foreach (var b in blocks)
        {
            if (b is T t) yield return t;
            IEnumerable<PdfFlowBlock> inner = b switch
            {
                PdfFlowList l => l.Items.SelectMany(i => i.Content),
                PdfFlowTable tb => tb.Rows.SelectMany(r => r.Cells).SelectMany(c => c.Content),
                _ => [],
            };
            foreach (var x in All<T>(inner)) yield return x;
        }
    }

    private static string RunText(PdfFlowParagraph p) => string.Concat(p.Runs.Select(r => r.Text));

    // ------------------------------------------------------------------ HTML

    [Fact]
    public void Html_TextAndInlineStyles_AreSetInOrder()
    {
        const string html = """
            <!DOCTYPE html>
            <html><head><title> The   Report </title></head>
            <body>
              <h1>Annual report</h1>
              <p>First <b>bold</b>, <i>italic</i>, <u>under</u> and <s>struck</s> words.</p>
              <p>Water is H<sub>2</sub>O and E = mc<sup>2</sup>; call <code>Run()</code>.</p>
              <p style="color: #c00000; font-size: 16px; text-align: right">Red right text</p>
              <div>Line one<br>Line two</div>
              <p>Tom &amp; Jerry &lt;3 &copy; &#x41;&#66;</p>
            </body></html>
            """;
        byte[] pdf = PdfHtmlConverter.ToBytes(html, Html);
        string text = Text(pdf, 1);
        InOrder(text, "Annual report", "First bold, italic, under and struck words.", "Water is H", "2", "O and E = mc", "2", "; call Run()", "Red right text", "Line one", "Line two", "Tom & Jerry <3 © AB");

        string raw = Encoding.Latin1.GetString(pdf);
        Assert.Contains("/BaseFont /Helvetica-Bold", raw);
        Assert.Contains("/BaseFont /Helvetica-Oblique", raw);
        Assert.Contains("/BaseFont /Courier", raw);

        var doc = PdfHtmlConverter.ToFlowDocument(html, Html);
        Assert.Equal("The Report", doc.Info?.Title);
        var red = All<PdfFlowParagraph>(doc.Blocks).Single(p => RunText(p) == "Red right text");
        Assert.Equal(PdfFlowAlignment.Right, red.Alignment);
        Assert.Equal(12, red.Runs[0].Style!.FontSize, 3);
        Assert.Equal(PdfFlowColor.FromHex("c00000"), red.Runs[0].Style!.Color);
        var lines = All<PdfFlowParagraph>(doc.Blocks).Single(p => RunText(p).StartsWith("Line one", StringComparison.Ordinal));
        Assert.Equal("Line one\nLine two", RunText(lines));

        using var oracle = new PdfiumOracle(pdf);
        Assert.Equal(1, oracle.PageCount);
        Assert.Equal("The Report", oracle.MetaText("Title"));
    }

    [Fact]
    public async Task Html_Headings_FormTheOutline()
    {
        byte[] pdf = PdfHtmlConverter.ToBytes("<h1>Chapter One</h1><p>Intro.</p><h2>Section <em>A</em></h2><p>Text.</p><h1>Chapter Two</h1><p>End.</p>", Html);
        using var vector = await PdfVectorDocument.OpenAsync(pdf);
        var outline = PdfDocumentInfo.ReadOutline(vector);
        Assert.Equal(new[] { "Chapter One", "Chapter Two" }, outline.Select(o => o.Title));
        Assert.Equal("Section A", Assert.Single(outline[0].Children).Title);
        using var oracle = new PdfiumOracle(pdf);
        Assert.Equal(new[] { 0, 1, 0 }, oracle.Outline().Select(b => b.Depth));
    }

    [Fact]
    public void Html_ListsTablesPreAndQuotes()
    {
        var rows = string.Concat(Enumerable.Range(1, 60).Select(i => $"<tr><td>Item {i}</td><td>{i * 10}</td></tr>"));
        string html = $"""
            <ul><li>Apples<ul><li>Green</li><li>Red</li></ul></li><li>Pears</li></ul>
            <ol start="3"><li>Third<li>Fourth</ol>
            <pre>
            keep   these    spaces
              and lines
            </pre>
            <blockquote>Quoted words.</blockquote>
            <hr>
            <table border="1">
              <thead><tr><th>Name</th><th>Value</th></tr></thead>
              <tbody><tr><td colspan="2">Spanning cell</td></tr>{rows}</tbody>
            </table>
            """;
        var doc = PdfHtmlConverter.ToFlowDocument(html, Html);
        var lists = doc.Blocks.OfType<PdfFlowList>().ToList();
        Assert.Equal(2, lists.Count);
        Assert.False(lists[0].Ordered);
        Assert.Equal(2, lists[0].Items.Count);
        var nested = Assert.IsType<PdfFlowList>(lists[0].Items[0].Content[1]);
        Assert.Equal(new[] { "Green", "Red" }, nested.Items.Select(i => RunText((PdfFlowParagraph)i.Content[0])));
        Assert.True(lists[1].Ordered);
        Assert.Equal(3, lists[1].Start);
        var pre = All<PdfFlowParagraph>(doc.Blocks).Single(p => RunText(p).Contains("keep", StringComparison.Ordinal));
        Assert.Equal("keep   these    spaces\n  and lines", RunText(pre));
        Assert.Equal("Courier", pre.Runs[0].Style!.FontFamily);
        Assert.Equal(30, All<PdfFlowParagraph>(doc.Blocks).Single(p => RunText(p) == "Quoted words.").LeftIndent);
        Assert.Single(doc.Blocks.OfType<PdfFlowRule>());
        var table = Assert.Single(doc.Blocks.OfType<PdfFlowTable>());
        Assert.Equal(1, table.HeaderRows);
        Assert.Equal(2, table.Rows[1].Cells[0].ColumnSpan);
        Assert.True(table.Rows[0].Cells[0].Content[0] is PdfFlowParagraph { Alignment: PdfFlowAlignment.Center } th && th.Runs[0].Style!.Bold);

        byte[] pdf = doc.ToBytes();
        string text = AllText(pdf);
        InOrder(text, "Apples", "Green", "Red", "Pears", "3.", "Third", "4.", "Fourth", "keep", "and lines", "Quoted words.", "Name", "Spanning cell", "Item 1", "Item 60");
        using var vector = PdfVectorDocument.OpenAsync(pdf).AsTask().GetAwaiter().GetResult();
        Assert.True(vector.PageCount >= 2);
        // The header row is repeated on the page the table continues on.
        Assert.StartsWith("Name", Text(pdf, vector.PageCount).TrimStart());
        using var oracle = new PdfiumOracle(pdf);
        Assert.Equal(vector.PageCount, oracle.PageCount);
    }

    [Fact]
    public void Html_StyleSheetRules_ApplyByTypeClassAndId()
    {
        const string html = """
            <style>
              /* a comment */
              p { color: blue; }
              .big { font-size: 20pt; font-weight: 700 }
              p.serif, #mono { font-family: "Times New Roman", serif; }
              #mono { font-family: monospace; text-decoration: underline }
              @media print { p { color: red } }
              div > p { color: green }
            </style>
            <p>Blue</p><p class="big">Big</p><p class="serif big">Serif</p><p id="mono" style="color: rgb(0, 128, 0)">Mono</p>
            <p style="display:none">Hidden</p><p hidden>Also hidden</p>
            """;
        var doc = PdfHtmlConverter.ToFlowDocument(html, Html);
        var ps = All<PdfFlowParagraph>(doc.Blocks).ToDictionary(RunText, p => p.Runs[0].Style!);
        Assert.Equal(new[] { "Blue", "Big", "Serif", "Mono" }, ps.Keys);
        Assert.Equal(PdfFlowColor.FromHex("0000ff"), ps["Blue"].Color);
        Assert.Equal(20, ps["Big"].FontSize);
        Assert.True(ps["Big"].Bold);
        Assert.Equal("Times", ps["Serif"].FontFamily);
        Assert.Equal("Courier", ps["Mono"].FontFamily);
        Assert.True(ps["Mono"].Underline);
        Assert.Equal(PdfFlowColor.FromHex("008000"), ps["Mono"].Color);
    }

    [Fact]
    public void Html_ScriptsFormsAndRemoteContent_AreIgnored_AndLinksAreText()
    {
        var asked = new List<string>();
        string html = """
            <p>Before</p>
            <script>document.write("SCRIPTED")</script>
            <iframe src="https://example.invalid/frame">FRAME</iframe>
            <object data="x.swf">OBJECT</object>
            <form><input value="INPUT"><select><option>OPTION</option></select><textarea>TEXTAREA</textarea><button>BUTTON</button>Form text</form>
            <p>See <a href="https://example.invalid/">the site</a> now.</p>
            <img src="https://example.invalid/remote.png" alt="Remote picture">
            <img src="local/pic.png" alt="Resolved">
            """;
        byte[] png = Png();
        byte[] pdf = PdfHtmlConverter.ToBytes(html, Html with { ImageResolver = src => { asked.Add(src); return src == "local/pic.png" ? png : null; } });
        string text = Text(pdf, 1);
        InOrder(text, "Before", "Form text", "See the site now.", "Remote picture");
        foreach (string hidden in new[] { "SCRIPTED", "FRAME", "OBJECT", "INPUT", "OPTION", "TEXTAREA", "BUTTON", "Resolved" })
            Assert.DoesNotContain(hidden, text);
        Assert.Equal(new[] { "https://example.invalid/remote.png", "local/pic.png" }, asked);
        Assert.Contains("/Subtype /Image", Encoding.Latin1.GetString(pdf));
        using var oracle = new PdfiumOracle(pdf);
        Assert.Empty(oracle.Links(0));

        // Without a resolver nothing but data: URLs is read.
        var doc = PdfHtmlConverter.ToFlowDocument(html, Html);
        Assert.Empty(All<PdfFlowImage>(doc.Blocks));
    }

    [Fact]
    public void Html_DataUrlImages_AreDecoded()
    {
        string src = "data:image/png;base64," + Convert.ToBase64String(Png());
        var doc = PdfHtmlConverter.ToFlowDocument($"<p>Above</p><img src=\"{src}\" width=\"120\"><p>Below</p><img src=\"data:image/png;base64,!!!\" alt=\"Broken\">", Html);
        var image = Assert.Single(All<PdfFlowImage>(doc.Blocks));
        Assert.Equal(4, image.Image.Width);
        Assert.Equal(2, image.Image.Height);
        Assert.Equal(90, image.Width);
        byte[] pdf = doc.ToBytes();
        InOrder(Text(pdf, 1), "Above", "Below", "Broken");
        using var oracle = new PdfiumOracle(pdf);
        Assert.Equal(1, oracle.PageCount);
    }

    [Fact]
    public void Html_MalformedAndHostileInput_IsTolerated_OrRefused()
    {
        string text = Text(PdfHtmlConverter.ToBytes("<p>One<p>Two <b>bold <i>both</b> after</i><li>Item</ul></div></span><table><tr><td>Cell<td>Next</table><p>Tail <", Html), 1);
        InOrder(text, "One", "Two bold both after", "Item", "Cell", "Next", "Tail <");

        // Deep nesting does not overflow the stack.
        string deep = string.Concat(Enumerable.Repeat("<div><span>", 20_000)) + "Deep text";
        Assert.Contains("Deep text", Text(PdfHtmlConverter.ToBytes(deep, Html), 1));

        Assert.Throws<FormatException>(() => PdfHtmlConverter.ToBytes(new string('x', 2000), Html with { MaxInputLength = 1000 }));
    }

    // ------------------------------------------------------------------ DOCX

    private const string WNs = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
    private const string RNs = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private const string RelType = "http://schemas.openxmlformats.org/officeDocument/2006/relationships/";

    /// <summary>A minimal Word package: the given parts, with content types and package relationships.</summary>
    private static byte[] Package(string body, string? styles = null, string? numbering = null, IEnumerable<(string Id, string Type, string Target)>? rels = null,
        IEnumerable<(string Path, byte[] Data)>? extra = null)
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            void Add(string path, string content) => Add2(path, Encoding.UTF8.GetBytes(content));
            void Add2(string path, byte[] data)
            {
                using var s = zip.CreateEntry(path).Open();
                s.Write(data);
            }
            Add("[Content_Types].xml", """
                <?xml version="1.0" encoding="UTF-8"?>
                <Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">
                  <Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/>
                  <Default Extension="xml" ContentType="application/xml"/>
                  <Default Extension="png" ContentType="image/png"/>
                  <Override PartName="/word/document.xml" ContentType="application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml"/>
                </Types>
                """);
            Add("_rels/.rels", $"""
                <?xml version="1.0" encoding="UTF-8"?>
                <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
                  <Relationship Id="rId1" Type="{RelType}officeDocument" Target="word/document.xml"/>
                </Relationships>
                """);
            Add("word/document.xml", $"""<?xml version="1.0" encoding="UTF-8"?><w:document xmlns:w="{WNs}" xmlns:r="{RNs}" xmlns:wp="http://schemas.openxmlformats.org/drawingml/2006/wordprocessingDrawing" xmlns:a="http://schemas.openxmlformats.org/drawingml/2006/main" xmlns:pic="http://schemas.openxmlformats.org/drawingml/2006/picture"><w:body>{body}</w:body></w:document>""");
            var allRels = (rels ?? []).ToList();
            if (styles != null)
            {
                Add("word/styles.xml", $"""<?xml version="1.0" encoding="UTF-8"?><w:styles xmlns:w="{WNs}">{styles}</w:styles>""");
                allRels.Add(("rStyles", RelType + "styles", "styles.xml"));
            }
            if (numbering != null)
            {
                Add("word/numbering.xml", $"""<?xml version="1.0" encoding="UTF-8"?><w:numbering xmlns:w="{WNs}">{numbering}</w:numbering>""");
                allRels.Add(("rNumbering", RelType + "numbering", "numbering.xml"));
            }
            Add("word/_rels/document.xml.rels", """<?xml version="1.0" encoding="UTF-8"?><Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">"""
                + string.Concat(allRels.Select(r => $"""<Relationship Id="{r.Id}" Type="{r.Type}" Target="{r.Target}"/>""")) + "</Relationships>");
            foreach (var (path, data) in extra ?? []) Add2(path, data);
        }
        return ms.ToArray();
    }

    private static string P(string text, string pPr = "", string rPr = "") =>
        $"<w:p><w:pPr>{pPr}</w:pPr><w:r><w:rPr>{rPr}</w:rPr><w:t xml:space=\"preserve\">{text}</w:t></w:r></w:p>";

    private const string Styles = """
        <w:docDefaults><w:rPrDefault><w:rPr><w:rFonts w:ascii="Times New Roman" w:hAnsi="Times New Roman"/><w:sz w:val="22"/></w:rPr></w:rPrDefault>
          <w:pPrDefault><w:pPr><w:spacing w:after="160" w:line="259" w:lineRule="auto"/></w:pPr></w:pPrDefault></w:docDefaults>
        <w:style w:type="paragraph" w:default="1" w:styleId="Normal"><w:name w:val="Normal"/></w:style>
        <w:style w:type="paragraph" w:styleId="Heading1"><w:name w:val="heading 1"/><w:basedOn w:val="Normal"/><w:pPr><w:keepNext/><w:spacing w:before="240"/></w:pPr><w:rPr><w:b/><w:sz w:val="32"/><w:color w:val="2F5496"/></w:rPr></w:style>
        <w:style w:type="paragraph" w:styleId="Sub"><w:name w:val="heading 2"/><w:basedOn w:val="Heading1"/><w:rPr><w:sz w:val="26"/></w:rPr></w:style>
        <w:style w:type="paragraph" w:styleId="Quote"><w:name w:val="Quote"/><w:basedOn w:val="Normal"/><w:pPr><w:ind w:left="720"/><w:jc w:val="center"/></w:pPr><w:rPr><w:i/></w:rPr></w:style>
        <w:style w:type="character" w:styleId="Strong"><w:name w:val="Strong"/><w:rPr><w:b/></w:rPr></w:style>
        <w:style w:type="paragraph" w:styleId="Loop1"><w:basedOn w:val="Loop2"/></w:style>
        <w:style w:type="paragraph" w:styleId="Loop2"><w:basedOn w:val="Loop1"/></w:style>
        """;

    [Fact]
    public async Task Docx_ParagraphsRunsStylesAndHeadings()
    {
        string body =
            P("Introduction", "<w:pStyle w:val=\"Heading1\"/>")
            + "<w:p><w:r><w:t xml:space=\"preserve\">Plain </w:t></w:r><w:r><w:rPr><w:b/></w:rPr><w:t>bold</w:t></w:r><w:r><w:t xml:space=\"preserve\"> and </w:t></w:r>"
            + "<w:r><w:rPr><w:i/><w:u w:val=\"single\"/><w:color w:val=\"FF0000\"/><w:sz w:val=\"28\"/></w:rPr><w:t>red</w:t></w:r>"
            + "<w:r><w:rPr><w:rStyle w:val=\"Strong\"/><w:strike/></w:rPr><w:t xml:space=\"preserve\"> strong</w:t></w:r>"
            + "<w:r><w:rPr><w:vertAlign w:val=\"superscript\"/></w:rPr><w:t>2</w:t></w:r>"
            + "<w:r><w:rPr><w:vanish/></w:rPr><w:t>INVISIBLE</w:t></w:r>"
            + "<w:del><w:r><w:delText>DELETED</w:delText></w:r></w:del><w:ins><w:r><w:t xml:space=\"preserve\"> inserted</w:t></w:r></w:ins>"
            + "<w:hyperlink r:id=\"rLink\"><w:r><w:t xml:space=\"preserve\"> link text</w:t></w:r></w:hyperlink></w:p>"
            + P("Centred quote", "<w:pStyle w:val=\"Quote\"/>")
            + P("Details", "<w:pStyle w:val=\"Sub\"/>")
            + P("Courier words", "<w:jc w:val=\"right\"/><w:spacing w:before=\"240\" w:after=\"0\"/><w:ind w:left=\"360\" w:hanging=\"360\"/>", "<w:rFonts w:ascii=\"Courier New\"/>")
            + "<w:p/>"
            + P("Loop style", "<w:pStyle w:val=\"Loop1\"/>")
            + "<w:p><w:r><w:t>Before break</w:t><w:br w:type=\"page\"/><w:t>After break</w:t></w:r></w:p>"
            + P("Second section", "<w:pageBreakBefore/><w:outlineLvl w:val=\"0\"/>");
        byte[] docx = Package(body, Styles, rels: [("rLink", RelType + "hyperlink", "https://example.invalid/")]);
        var doc = PdfDocxConverter.ToFlowDocument(new MemoryStream(docx), Docx);

        Assert.Equal("Times", doc.DefaultStyle.FontFamily);
        Assert.Equal(11, doc.DefaultStyle.FontSize);
        var headings = All<PdfFlowHeading>(doc.Blocks).ToList();
        Assert.Equal(new[] { "Introduction", "Details", "Second section" }, headings.Select(RunText));
        Assert.Equal(new[] { 1, 2, 1 }, headings.Select(h => h.Level));
        Assert.True(headings[0].Runs[0].Style!.Bold);
        Assert.Equal(16, headings[0].Runs[0].Style!.FontSize);
        Assert.Equal(13, headings[1].Runs[0].Style!.FontSize);
        Assert.Equal(PdfFlowColor.FromHex("2F5496"), headings[1].Runs[0].Style!.Color);

        var paragraphs = All<PdfFlowParagraph>(doc.Blocks).ToList();
        var mixed = paragraphs.Single(p => RunText(p).StartsWith("Plain", StringComparison.Ordinal));
        Assert.Equal("Plain bold and red strong2 inserted link text", RunText(mixed));
        var red = mixed.Runs.Single(r => r.Text == "red").Style!;
        Assert.True(red.Italic && red.Underline);
        Assert.Equal(14, red.FontSize);
        Assert.Equal(PdfFlowColor.FromHex("FF0000"), red.Color);
        var strong = mixed.Runs.Single(r => r.Text == " strong").Style!;
        Assert.True(strong.Bold && strong.Strikethrough);
        Assert.True(mixed.Runs.Single(r => r.Text == "2").Style!.FontSize < 11);
        Assert.Equal(8, mixed.SpaceAfter);

        var quote = paragraphs.Single(p => RunText(p) == "Centred quote");
        Assert.Equal(PdfFlowAlignment.Center, quote.Alignment);
        Assert.Equal(36, quote.LeftIndent);
        Assert.True(quote.Runs[0].Style!.Italic);

        var courier = paragraphs.Single(p => RunText(p) == "Courier words");
        Assert.Equal("Courier", courier.Runs[0].Style!.FontFamily);
        Assert.Equal(PdfFlowAlignment.Right, courier.Alignment);
        Assert.Equal((12.0, 0.0, 18.0, -18.0), (courier.SpaceBefore, courier.SpaceAfter, courier.LeftIndent, courier.FirstLineIndent));
        Assert.Contains(doc.Blocks, b => b is PdfFlowSpacer);
        Assert.Equal(2, doc.Blocks.Count(b => b is PdfFlowPageBreak));

        byte[] pdf = doc.ToBytes();
        string text = AllText(pdf);
        InOrder(text, "Introduction", "Plain bold and red strong2 inserted link text", "Centred quote", "Details", "Courier words", "Loop style", "Before break", "After break", "Second section");
        Assert.DoesNotContain("INVISIBLE", text);
        Assert.DoesNotContain("DELETED", text);
        Assert.DoesNotContain("After break", Text(pdf, 1));

        using var vector = await PdfVectorDocument.OpenAsync(pdf);
        Assert.Equal(3, vector.PageCount);
        var outline = PdfDocumentInfo.ReadOutline(vector);
        Assert.Equal(new[] { "Introduction", "Second section" }, outline.Select(o => o.Title));
        Assert.Equal("Details", Assert.Single(outline[0].Children).Title);
        using var oracle = new PdfiumOracle(pdf);
        Assert.Equal(3, oracle.PageCount);
        Assert.Empty(oracle.Links(0));
    }

    [Fact]
    public void Docx_ListsTablesImagesPageSetupHeaderAndFooter()
    {
        const string numbering = """
            <w:abstractNum w:abstractNumId="0"><w:lvl w:ilvl="0"><w:start w:val="1"/><w:numFmt w:val="bullet"/><w:lvlText w:val=""/></w:lvl>
              <w:lvl w:ilvl="1"><w:start w:val="1"/><w:numFmt w:val="decimal"/><w:lvlText w:val="%2."/></w:lvl></w:abstractNum>
            <w:abstractNum w:abstractNumId="1"><w:lvl w:ilvl="0"><w:start w:val="1"/><w:numFmt w:val="decimal"/></w:lvl></w:abstractNum>
            <w:num w:numId="1"><w:abstractNumId w:val="0"/></w:num>
            <w:num w:numId="2"><w:abstractNumId w:val="1"/><w:lvlOverride w:ilvl="0"><w:startOverride w:val="5"/></w:lvlOverride></w:num>
            """;
        static string Item(string text, int num, int level) => P(text, $"<w:numPr><w:ilvl w:val=\"{level}\"/><w:numId w:val=\"{num}\"/></w:numPr>");
        static string Cell(string text, string tcPr = "") => $"<w:tc><w:tcPr>{tcPr}</w:tcPr>{P(text)}</w:tc>";
        var rows = string.Concat(Enumerable.Range(1, 50).Select(i => $"<w:tr>{Cell($"Row {i}")}{Cell($"{i}")}{Cell("x")}</w:tr>"));
        const string drawing = """
            <w:p><w:r><w:drawing><wp:inline><wp:extent cx="1270000" cy="635000"/><wp:docPr id="1" name="Picture 1"/>
              <a:graphic><a:graphicData uri="http://schemas.openxmlformats.org/drawingml/2006/picture"><pic:pic><pic:blipFill>
              <a:blip r:embed="rImage"/></pic:blipFill></pic:pic></a:graphicData></a:graphic></wp:inline></w:drawing></w:r></w:p>
            """;
        string body =
            Item("Fruit", 1, 0) + Item("Apples", 1, 1) + Item("Pears", 1, 1) + Item("Vegetables", 1, 0)
            + P("Between lists")
            + Item("Fifth", 2, 0) + Item("Sixth", 2, 0)
            + drawing
            + "<w:tbl><w:tblPr><w:tblW w:w=\"0\" w:type=\"auto\"/></w:tblPr><w:tblGrid><w:gridCol w:w=\"2880\"/><w:gridCol w:w=\"1440\"/><w:gridCol w:w=\"1440\"/></w:tblGrid>"
            + $"<w:tr><w:trPr><w:tblHeader/></w:trPr>{Cell("Name", "<w:shd w:val=\"clear\" w:fill=\"D9D9D9\"/>")}{Cell("Merged", "<w:gridSpan w:val=\"2\"/>")}</w:tr>"
            + $"<w:tr>{Cell("Tall", "<w:vMerge w:val=\"restart\"/>")}{Cell("a")}{Cell("b")}</w:tr>"
            + $"<w:tr>{Cell("HIDDEN", "<w:vMerge/>")}{Cell("c")}{Cell("d")}</w:tr>"
            + rows + "</w:tbl>"
            + "<w:sectPr><w:headerReference w:type=\"default\" r:id=\"rHeader\"/><w:footerReference w:type=\"default\" r:id=\"rFooter\"/>"
            + "<w:pgSz w:w=\"12240\" w:h=\"15840\"/><w:pgMar w:top=\"1440\" w:right=\"1080\" w:bottom=\"1440\" w:left=\"1080\" w:header=\"720\" w:footer=\"720\"/></w:sectPr>";
        string header = $"""<w:hdr xmlns:w="{WNs}">{P("Quarterly report", "<w:jc w:val=\"right\"/>")}</w:hdr>""";
        string footer = $"""
            <w:ftr xmlns:w="{WNs}"><w:p><w:pPr><w:jc w:val="center"/></w:pPr><w:r><w:t xml:space="preserve">Page </w:t></w:r>
              <w:r><w:fldChar w:fldCharType="begin"/></w:r><w:r><w:instrText xml:space="preserve"> PAGE </w:instrText></w:r><w:r><w:fldChar w:fldCharType="separate"/></w:r>
              <w:r><w:t>9</w:t></w:r><w:r><w:fldChar w:fldCharType="end"/></w:r>
              <w:r><w:t xml:space="preserve"> of </w:t></w:r><w:fldSimple w:instr=" NUMPAGES \* MERGEFORMAT "><w:r><w:t>99</w:t></w:r></w:fldSimple></w:p></w:ftr>
            """;
        byte[] docx = Package(body, Styles, numbering,
            rels: [("rImage", RelType + "image", "media/image1.png"), ("rHeader", RelType + "header", "header1.xml"), ("rFooter", RelType + "footer", "footer1.xml")],
            extra: [("word/media/image1.png", Png()), ("word/header1.xml", Encoding.UTF8.GetBytes(header)), ("word/footer1.xml", Encoding.UTF8.GetBytes(footer))]);
        var doc = PdfDocxConverter.ToFlowDocument(new MemoryStream(docx), Docx);

        Assert.Equal((612.0, 792.0), (doc.PageWidth, doc.PageHeight));
        Assert.Equal(new PdfFlowMargins(54, 72, 54, 72), doc.Margins);
        Assert.Equal("Quarterly report", RunText(doc.Header!));
        Assert.Equal(PdfFlowAlignment.Right, doc.Header!.Alignment);
        Assert.Equal("Page {page} of {pages}", RunText(doc.Footer!));

        var lists = doc.Blocks.OfType<PdfFlowList>().ToList();
        Assert.Equal(2, lists.Count);
        Assert.False(lists[0].Ordered);
        Assert.Equal(new[] { "Fruit", "Vegetables" }, lists[0].Items.Select(i => RunText((PdfFlowParagraph)i.Content[0])));
        var nested = Assert.IsType<PdfFlowList>(lists[0].Items[0].Content[1]);
        Assert.True(nested.Ordered);
        Assert.Equal(new[] { "Apples", "Pears" }, nested.Items.Select(i => RunText((PdfFlowParagraph)i.Content[0])));
        Assert.True(lists[1].Ordered);
        Assert.Equal(5, lists[1].Start);

        var image = Assert.Single(doc.Blocks.OfType<PdfFlowImage>());
        Assert.Equal(100, image.Width!.Value, 3);

        var table = Assert.Single(doc.Blocks.OfType<PdfFlowTable>());
        Assert.Equal(1, table.HeaderRows);
        Assert.Equal(new[] { 144.0, 72, 72 }, table.Columns.Select(c => c.Value));
        Assert.Equal(2, table.Rows[0].Cells[1].ColumnSpan);
        Assert.Equal(PdfFlowColor.FromHex("D9D9D9"), table.Rows[0].Cells[0].Background);
        Assert.Empty(((PdfFlowParagraph)table.Rows[2].Cells[0].Content[0]).Runs);

        byte[] pdf = doc.ToBytes();
        string all = AllText(pdf);
        InOrder(all, "Fruit", "1.", "Apples", "2.", "Pears", "Vegetables", "Between lists", "5.", "Fifth", "6.", "Sixth", "Name", "Merged", "Tall", "Row 50");
        Assert.DoesNotContain("HIDDEN", all);
        Assert.Contains("/Subtype /Image", Encoding.Latin1.GetString(pdf));
        using var oracle = new PdfiumOracle(pdf);
        int pages = oracle.PageCount;
        Assert.True(pages >= 2);
        Assert.Equal((612.0, 792.0), oracle.PageSize(0));
        Assert.Contains($"Page 1 of {pages}", Text(pdf, 1));
        string last = Text(pdf, pages);
        Assert.Contains($"Page {pages} of {pages}", last);
        Assert.Contains("Quarterly report", last);
        Assert.Contains("Name", last); // the header row repeats
    }

    [Fact]
    public async Task Docx_RoundTrip_FromTheEnginesOwnExport()
    {
        byte[] source = new PdfFlowDocument
        {
            Fonts = NoFonts,
            Blocks =
            [
                new PdfFlowHeading(1, "Round trip title"),
                new PdfFlowParagraph("The first paragraph of the round trip."),
                new PdfFlowParagraph([new PdfFlowRun("Second paragraph with "), new PdfFlowRun("bold words", new PdfFlowStyle { Bold = true }), new PdfFlowRun(".")]),
                new PdfFlowTable([new PdfFlowRow("Alpha", "Beta"), new PdfFlowRow("Gamma", "Delta")]),
            ],
        }.ToBytes();
        using var vector = await PdfVectorDocument.OpenAsync(source);
        using var docx = new MemoryStream();
        await DocxExporter.ExportAsync(vector, docx);
        docx.Position = 0;

        using var output = new MemoryStream();
        var result = PdfDocxConverter.Convert(docx, output, Docx);
        byte[] pdf = output.ToArray();
        Assert.True(result.Pages >= 1);
        string text = AllText(pdf);
        InOrder(text, "Round trip title", "The first paragraph of the round trip.", "Second paragraph with", "bold words", "Alpha", "Beta", "Gamma", "Delta");
        using var oracle = new PdfiumOracle(pdf);
        Assert.Equal(result.Pages, oracle.PageCount);
    }

    [Fact]
    public void Docx_MalformedAndHostileInput_ThrowsFormatException()
    {
        Assert.Throws<FormatException>(() => PdfDocxConverter.ToBytes(new MemoryStream(Encoding.ASCII.GetBytes("not a zip file at all")), Docx));

        // A ZIP without a document part.
        using (var ms = new MemoryStream())
        {
            using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true)) zip.CreateEntry("hello.txt");
            ms.Position = 0;
            Assert.Throws<FormatException>(() => PdfDocxConverter.ToBytes(ms, Docx));
        }

        // Broken XML, and XML with a DTD (entity expansion is refused).
        Assert.Throws<FormatException>(() => PdfDocxConverter.ToBytes(new MemoryStream(Package("<w:p><w:r><w:t>open")), Docx));
        byte[] dtd = Package(P("x"));
        using (var ms = new MemoryStream())
        {
            ms.Write(dtd);
            using (var zip = new ZipArchive(ms, ZipArchiveMode.Update, leaveOpen: true))
            {
                zip.GetEntry("word/document.xml")!.Delete();
                using var s = zip.CreateEntry("word/document.xml").Open();
                s.Write(Encoding.UTF8.GetBytes($"""<?xml version="1.0"?><!DOCTYPE d [<!ENTITY a "aaaaaaaaaa"><!ENTITY b "&a;&a;&a;&a;">]><w:document xmlns:w="{WNs}"><w:body><w:p><w:r><w:t>&b;</w:t></w:r></w:p></w:body></w:document>"""));
            }
            ms.Position = 0;
            Assert.Throws<FormatException>(() => PdfDocxConverter.ToBytes(ms, Docx));
        }

        // A ZIP bomb: a small entry that expands far beyond its size.
        string padding = new(' ', 24 * 1024 * 1024);
        byte[] bomb = Package(P("x") + "<!--" + padding + "-->");
        Assert.True(bomb.Length < 1024 * 1024);
        Assert.Throws<FormatException>(() => PdfDocxConverter.ToBytes(new MemoryStream(bomb), Docx));
        // With the ratio check relaxed, the part-size limit still refuses it.
        Assert.Throws<FormatException>(() => PdfDocxConverter.ToBytes(new MemoryStream(bomb), Docx with { MaxCompressionRatio = 1e9, MaxPartSize = 4 * 1024 * 1024 }));
        // Within the limits it converts.
        Assert.Contains("x", Text(PdfDocxConverter.ToBytes(new MemoryStream(bomb), Docx with { MaxCompressionRatio = 1e9 }), 1));
    }
}
