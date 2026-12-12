using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;
using PdfEngine.Vector.Document;
using PdfEngine.Vector.Editing;
using PdfEngine.Vector.Objects;

namespace PdfEngine.Vector.Export;

/// <summary>How an export to HTML or EPUB is made.</summary>
public sealed class HtmlExportOptions
{
    /// <summary>Draws groups of drawings (charts, maps, curves) as pictures; without one they are left out.</summary>
    public IPdfVectorRenderer? Renderer { get; init; }

    /// <summary>Resolution of those pictures, in dots per inch (72 to 300).</summary>
    public double GraphicsDpi { get; init; } = 150;

    /// <summary>Keeps the text's fonts, sizes and colours (inline styles); false writes the structure only, for the reader's own style.</summary>
    public bool KeepTextStyle { get; init; } = true;

    /// <summary>EPUB: the book's unique identifier (dc:identifier); a new urn:uuid by default.</summary>
    public string? Identifier { get; init; }

    /// <summary>EPUB: the language (dc:language); the document's /Lang, else "en".</summary>
    public string? Language { get; init; }

    /// <summary>EPUB: the time written as dcterms:modified; now by default.</summary>
    public DateTimeOffset? Modified { get; init; }
}

/// <summary>What an export to HTML or EPUB produced.</summary>
public sealed class HtmlExportResult
{
    public int Pages { get; init; }
    public int Paragraphs { get; init; }
    public int Headings { get; init; }
    public int Tables { get; init; }
    public int Images { get; init; }
    public int Lists { get; init; }
    /// <summary>EPUB: the content documents (chapters) written; 1 for HTML.</summary>
    public int Chapters { get; init; }
    /// <summary>The structure tree (Tagged PDF) was used.</summary>
    public bool UsedTags { get; init; }
    /// <summary>What could not be carried over, without the document's text.</summary>
    public IReadOnlyList<string> Warnings { get; init; } = Array.Empty<string>();
}

/// <summary>
/// Exports a PDF as reflowable HTML or EPUB 3: the same reading as the export to Word
/// (<see cref="DocxExporter"/>) — paragraphs whose text flows, headings, lists, tables, images
/// and links — written as XHTML. Running headers and footers are left out. The HTML is one file
/// with its images inside (data: URLs); the EPUB has a chapter for each top-level heading and a
/// navigation document built from the headings.
/// </summary>
public static class HtmlExporter
{
    /// <summary>Writes one HTML file, with its images inside, to <paramref name="output"/>. Progress reports pages read.</summary>
    public static async Task<HtmlExportResult> ExportHtmlAsync(PdfVectorDocument document, Stream output, HtmlExportOptions? options = null, IProgress<int>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(output);
        options ??= new HtmlExportOptions();
        var (doc, media, stats) = await ReadAsync(document, options, progress, cancellationToken).ConfigureAwait(false);
        var writer = new XhtmlWriter(doc, options.KeepTextStyle, name => media.DataUrl(name));
        var settings = new XmlWriterSettings { Encoding = new UTF8Encoding(false), Indent = false, OmitXmlDeclaration = true, CloseOutput = false };
        using (var x = XmlWriter.Create(output, settings))
        {
            x.WriteDocType("html", null, null, null);
            writer.Document(x, doc.Title ?? "Document", Language(document, options), doc.Sections.SelectMany(s => s.Items), css: Css);
        }
        return stats(1);
    }

    /// <summary>Writes the HTML file to <paramref name="path"/>: complete, or not at all.</summary>
    public static Task<HtmlExportResult> ExportHtmlAsync(PdfVectorDocument document, string path, HtmlExportOptions? options = null, IProgress<int>? progress = null, CancellationToken cancellationToken = default) =>
        ExportSource.ToFileAsync(path, stream => ExportHtmlAsync(document, stream, options, progress, cancellationToken));

    /// <summary>Writes an EPUB 3 book to <paramref name="output"/>. Progress reports pages read.</summary>
    public static async Task<HtmlExportResult> ExportEpubAsync(PdfVectorDocument document, Stream output, HtmlExportOptions? options = null, IProgress<int>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(output);
        options ??= new HtmlExportOptions();
        var (doc, media, stats) = await ReadAsync(document, options, progress, cancellationToken).ConfigureAwait(false);
        string title = doc.Title ?? "Document";
        string language = Language(document, options);
        var items = doc.Sections.SelectMany(s => s.Items).ToList();
        var chapters = Chapters(items);
        var writer = new XhtmlWriter(doc, options.KeepTextStyle, name => name);

        using (var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
        {
            // The mimetype comes first and is stored (EPUB OCF 4.2).
            Entry(zip, "mimetype", "application/epub+zip"u8.ToArray(), CompressionLevel.NoCompression);
            Entry(zip, "META-INF/container.xml", Xml(x =>
            {
                x.WriteStartElement("container", "urn:oasis:names:tc:opendocument:xmlns:container");
                x.WriteAttributeString("version", "1.0");
                x.WriteStartElement("rootfiles", "urn:oasis:names:tc:opendocument:xmlns:container");
                x.WriteStartElement("rootfile", "urn:oasis:names:tc:opendocument:xmlns:container");
                x.WriteAttributeString("full-path", "OEBPS/content.opf");
                x.WriteAttributeString("media-type", "application/oebps-package+xml");
                x.WriteEndElement();
                x.WriteEndElement();
                x.WriteEndElement();
            }));
            Entry(zip, "OEBPS/style.css", Encoding.UTF8.GetBytes(Css));
            for (int i = 0; i < chapters.Count; i++)
            {
                int index = i;
                Entry(zip, $"OEBPS/chapter{i + 1}.xhtml", Xml(x =>
                    writer.Document(x, title, language, chapters[index], cssLink: "style.css", file: $"chapter{index + 1}.xhtml")));
            }
            foreach (var image in media.Images)
                Entry(zip, "OEBPS/" + image.Name, image.Data, CompressionLevel.NoCompression);
            Entry(zip, "OEBPS/nav.xhtml", Xml(x => writer.Navigation(x, title, language)));
            Entry(zip, "OEBPS/content.opf", Xml(x => Package(x, options, title, language, chapters.Count, media)));
        }
        return stats(chapters.Count);
    }

    /// <summary>Writes the EPUB to <paramref name="path"/>: complete, or not at all.</summary>
    public static Task<HtmlExportResult> ExportEpubAsync(PdfVectorDocument document, string path, HtmlExportOptions? options = null, IProgress<int>? progress = null, CancellationToken cancellationToken = default) =>
        ExportSource.ToFileAsync(path, stream => ExportEpubAsync(document, stream, options, progress, cancellationToken));

    // ------------------------------------------------------------------ reading

    private static async Task<(DocDocument Doc, HtmlMedia Media, Func<int, HtmlExportResult> Stats)> ReadAsync(PdfVectorDocument document, HtmlExportOptions options,
        IProgress<int>? progress, CancellationToken cancellationToken)
    {
        var hyperlinks = new List<string>();
        var warnings = new List<string>();
        var media = new HtmlMedia();
        var reader = ExportSource.Reader(document, media, hyperlinks, options.Renderer, Math.Clamp(options.GraphicsDpi, 72, 300), warnings, out bool usedTags);
        var pages = new List<DocPage>(document.PageCount);
        for (int n = 1; n <= document.PageCount; n++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            pages.Add(await reader.ReadAsync(n, cancellationToken).ConfigureAwait(false));
            progress?.Report(n);
        }
        warnings.AddRange(reader.Warnings);
        var doc = DocumentLayout.Build(pages, hyperlinks, document.Metadata?.Title, reader.FontKinds);
        if (doc.Headers.Count + doc.Footers.Count > 0) warnings.Add("Running headers and footers were left out.");
        var paragraphs = doc.Sections.SelectMany(s => s.Items).OfType<DocParagraph>().Where(p => !p.IsEmpty).ToList();
        return (doc, media, chapters => new HtmlExportResult
        {
            Pages = pages.Count,
            Paragraphs = paragraphs.Count,
            Headings = paragraphs.Count(p => p.Heading > 0),
            Tables = doc.Sections.Sum(s => s.Items.Count(i => i is DocTable)),
            Images = media.Images.Count,
            Lists = doc.Lists.Count,
            Chapters = chapters,
            UsedTags = usedTags,
            Warnings = warnings.Distinct().Take(50).ToList(),
        });
    }

    private static string Language(PdfVectorDocument document, HtmlExportOptions options)
    {
        if (!string.IsNullOrWhiteSpace(options.Language)) return options.Language!;
        return document.Resolver.Resolve(document.Catalog["Lang"]) is PdfString lang && lang.AsDecodedString().Trim() is { Length: > 0 } text
            && text.All(c => char.IsAsciiLetterOrDigit(c) || c == '-') ? text : "en";
    }

    /// <summary>The items split before each heading of the highest level the document uses; one chapter when it has none.</summary>
    private static List<List<DocItem>> Chapters(List<DocItem> items)
    {
        var headings = items.OfType<DocParagraph>().Where(p => p.Heading > 0).ToList();
        var chapters = new List<List<DocItem>> { new() };
        if (headings.Count > 0)
        {
            int top = headings.Min(p => p.Heading);
            foreach (var item in items)
            {
                if (item is DocParagraph { Heading: > 0 } p && p.Heading == top && chapters[^1].Count > 0) chapters.Add(new List<DocItem>());
                chapters[^1].Add(item);
            }
        }
        else chapters[0].AddRange(items);
        return chapters;
    }

    // ------------------------------------------------------------------ EPUB package

    private static void Package(XmlWriter x, HtmlExportOptions options, string title, string language, int chapters, HtmlMedia media)
    {
        const string Opf = "http://www.idpf.org/2007/opf";
        const string Dc = "http://purl.org/dc/elements/1.1/";
        x.WriteStartElement("package", Opf);
        x.WriteAttributeString("version", "3.0");
        x.WriteAttributeString("unique-identifier", "book-id");
        x.WriteAttributeString("xml", "lang", null, language);
        x.WriteStartElement("metadata", Opf);
        x.WriteAttributeString("xmlns", "dc", null, Dc);
        x.WriteStartElement("dc", "identifier", Dc);
        x.WriteAttributeString("id", "book-id");
        x.WriteString(options.Identifier ?? "urn:uuid:" + Guid.NewGuid().ToString("D"));
        x.WriteEndElement();
        x.WriteElementString("dc", "title", Dc, title);
        x.WriteElementString("dc", "language", Dc, language);
        x.WriteStartElement("meta", Opf);
        x.WriteAttributeString("property", "dcterms:modified");
        x.WriteString((options.Modified ?? DateTimeOffset.UtcNow).UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture));
        x.WriteEndElement();
        x.WriteEndElement();

        x.WriteStartElement("manifest", Opf);
        void Item(string id, string href, string type, string? properties = null)
        {
            x.WriteStartElement("item", Opf);
            x.WriteAttributeString("id", id);
            x.WriteAttributeString("href", href);
            x.WriteAttributeString("media-type", type);
            if (properties != null) x.WriteAttributeString("properties", properties);
            x.WriteEndElement();
        }
        Item("nav", "nav.xhtml", "application/xhtml+xml", "nav");
        Item("css", "style.css", "text/css");
        for (int i = 1; i <= chapters; i++) Item($"chapter{i}", $"chapter{i}.xhtml", "application/xhtml+xml");
        for (int i = 0; i < media.Images.Count; i++)
            Item($"image{i + 1}", media.Images[i].Name, media.Images[i].Type);
        x.WriteEndElement();

        x.WriteStartElement("spine", Opf);
        for (int i = 1; i <= chapters; i++)
        {
            x.WriteStartElement("itemref", Opf);
            x.WriteAttributeString("idref", $"chapter{i}");
            x.WriteEndElement();
        }
        x.WriteEndElement();
        x.WriteEndElement();
    }

    private static byte[] Xml(Action<XmlWriter> write)
    {
        using var ms = new MemoryStream();
        using (var x = XmlWriter.Create(ms, new XmlWriterSettings { Encoding = new UTF8Encoding(false), Indent = false }))
        {
            x.WriteStartDocument();
            write(x);
            x.WriteEndDocument();
        }
        return ms.ToArray();
    }

    private static void Entry(ZipArchive zip, string name, byte[] data, CompressionLevel level = CompressionLevel.Optimal)
    {
        var entry = zip.CreateEntry(name, level);
        using var s = entry.Open();
        s.Write(data);
    }

    private const string Css = "body{font-family:serif;line-height:1.4;max-width:48em;margin:0 auto;padding:1em}"
        + "img{max-width:100%;height:auto}table{border-collapse:collapse;margin:1em 0}td,th{border:1px solid #888;padding:.2em .4em;vertical-align:top}"
        + ".page-break{break-before:page}";
}

/// <summary>Keeps the pictures the page reader finds, under names a page links to.</summary>
internal sealed class HtmlMedia : IExportMedia
{
    public List<(string Name, string Type, byte[] Data)> Images { get; } = new();

    public bool WantsImages => true;

    public string AddImage(byte[] data, string extension)
    {
        string type = extension is "jpg" or "jpeg" ? "image/jpeg" : "image/" + extension;
        string name = $"images/image{Images.Count + 1}.{extension}";
        Images.Add((name, type, data));
        return name;
    }

    public string DataUrl(string name)
    {
        var image = Images.FirstOrDefault(i => i.Name == name);
        return image.Data == null ? name : $"data:{image.Type};base64,{Convert.ToBase64String(image.Data)}";
    }
}

/// <summary>Writes the layout's items as XHTML.</summary>
internal sealed class XhtmlWriter
{
    private const string Ns = "http://www.w3.org/1999/xhtml";
    private readonly DocDocument _doc;
    private readonly bool _style;
    private readonly Func<string, string> _src;
    private readonly List<(int Level, string Text, string File, string Id)> _toc = new();
    private int _ids;

    public XhtmlWriter(DocDocument doc, bool style, Func<string, string> src)
    {
        _doc = doc;
        _style = style;
        _src = src;
    }

    public void Document(XmlWriter x, string title, string language, IEnumerable<DocItem> items, string? css = null, string? cssLink = null, string file = "")
    {
        x.WriteStartElement("html", Ns);
        x.WriteAttributeString("lang", language);
        x.WriteAttributeString("xml", "lang", null, language);
        x.WriteStartElement("head", Ns);
        x.WriteStartElement("meta", Ns);
        x.WriteAttributeString("charset", "utf-8");
        x.WriteEndElement();
        x.WriteElementString("title", Ns, TextKinds.Clean(title));
        if (css != null) x.WriteElementString("style", Ns, css);
        if (cssLink != null)
        {
            x.WriteStartElement("link", Ns);
            x.WriteAttributeString("rel", "stylesheet");
            x.WriteAttributeString("href", cssLink);
            x.WriteEndElement();
        }
        x.WriteFullEndElement();
        x.WriteStartElement("body", Ns);
        Items(x, items.ToList(), file);
        x.WriteFullEndElement();
        x.WriteFullEndElement();
    }

    /// <summary>The EPUB navigation document: the headings as a nested list.</summary>
    public void Navigation(XmlWriter x, string title, string language)
    {
        const string Ops = "http://www.idpf.org/2007/ops";
        x.WriteStartElement("html", Ns);
        x.WriteAttributeString("xmlns", "epub", null, Ops);
        x.WriteAttributeString("lang", language);
        x.WriteAttributeString("xml", "lang", null, language);
        x.WriteStartElement("head", Ns);
        x.WriteElementString("title", Ns, TextKinds.Clean(title));
        x.WriteFullEndElement();
        x.WriteStartElement("body", Ns);
        x.WriteStartElement("nav", Ns);
        x.WriteAttributeString("epub", "type", Ops, "toc");
        x.WriteAttributeString("id", "toc");
        x.WriteElementString("h1", Ns, "Contents");
        var entries = _toc.Count > 0 ? _toc : [(1, TextKinds.Clean(title), "chapter1.xhtml", "")];
        int top = entries.Min(e => e.Level);
        int depth = 0;
        foreach (var (level, text, file, id) in entries)
        {
            int target = Math.Max(1, Math.Min(level - top + 1, depth + 1));
            if (target > depth)
            {
                while (depth < target) { x.WriteStartElement("ol", Ns); x.WriteStartElement("li", Ns); depth++; }
            }
            else
            {
                x.WriteFullEndElement(); // li
                while (depth > target) { x.WriteFullEndElement(); x.WriteFullEndElement(); depth--; }
                x.WriteStartElement("li", Ns);
            }
            x.WriteStartElement("a", Ns);
            x.WriteAttributeString("href", id.Length > 0 ? $"{file}#{id}" : file);
            x.WriteString(text.Length > 0 ? text : "Untitled");
            x.WriteFullEndElement();
        }
        while (depth > 0) { x.WriteFullEndElement(); x.WriteFullEndElement(); depth--; }
        x.WriteFullEndElement(); // nav
        x.WriteFullEndElement();
        x.WriteFullEndElement();
    }

    private void Items(XmlWriter x, List<DocItem> items, string file)
    {
        var lists = new Stack<(int Level, bool Ordered)>();
        void CloseLists(int toLevel)
        {
            while (lists.Count > 0 && lists.Peek().Level >= toLevel)
            {
                lists.Pop();
                x.WriteFullEndElement(); // li
                x.WriteFullEndElement(); // ul/ol
            }
        }
        foreach (var item in items)
        {
            if (item is DocParagraph { List: { NumId: > 0 } mark } listed && listed.Heading == 0)
            {
                bool ordered = Format(mark) != "bullet";
                if (lists.Count > 0 && lists.Peek().Level > mark.Level) CloseLists(mark.Level + 1);
                if (lists.Count > 0 && lists.Peek().Level == mark.Level && lists.Peek().Ordered != ordered) CloseLists(mark.Level);
                if (lists.Count > 0 && lists.Peek().Level == mark.Level)
                {
                    x.WriteFullEndElement(); // the previous li
                    x.WriteStartElement("li", Ns);
                }
                else
                {
                    x.WriteStartElement(ordered ? "ol" : "ul", Ns);
                    if (ordered && mark.Value > 1) x.WriteAttributeString("start", mark.Value.ToString(CultureInfo.InvariantCulture));
                    x.WriteStartElement("li", Ns);
                    lists.Push((mark.Level, ordered));
                }
                Paragraph(x, listed, file, inList: true);
                continue;
            }
            CloseLists(0);
            switch (item)
            {
                case DocParagraph p: Paragraph(x, p, file, inList: false); break;
                case DocTable t: Table(x, t, file); break;
            }
        }
        CloseLists(0);
    }

    private string Format(ListMark mark) =>
        _doc.Lists.FirstOrDefault(l => l.NumId == mark.NumId)?.Levels.GetValueOrDefault(mark.Level)?.Format ?? mark.Format;

    private void Paragraph(XmlWriter x, DocParagraph p, string file, bool inList)
    {
        if (p.PageBreakBefore && !inList)
        {
            x.WriteStartElement("div", Ns);
            x.WriteAttributeString("class", "page-break");
            x.WriteFullEndElement();
        }
        foreach (var image in p.Anchors) Image(x, image);
        foreach (var box in p.TextBoxes)
        {
            x.WriteStartElement("div", Ns);
            Items(x, box.Paragraphs.Cast<DocItem>().ToList(), file);
            x.WriteFullEndElement();
        }
        if (p.Image != null) Image(x, p.Image);
        if (p.Runs.All(r => r.Text.Trim().Length == 0)) return;

        int level = Math.Clamp(p.Heading, 0, 6);
        string tag = level > 0 ? "h" + level.ToString(CultureInfo.InvariantCulture) : inList ? "span" : "p";
        x.WriteStartElement(tag, Ns);
        if (level > 0)
        {
            string id = "h" + (++_ids).ToString(CultureInfo.InvariantCulture);
            x.WriteAttributeString("id", id);
            _toc.Add((level, TextKinds.Clean(p.Text).Trim(), file, id));
        }
        if (p.Rtl) x.WriteAttributeString("dir", "rtl");
        if (_style && level == 0)
        {
            string? align = p.AlignKnown ? p.Align switch
            {
                PdfTextAlignment.Center => "center",
                PdfTextAlignment.Right => "right",
                PdfTextAlignment.Justified => "justify",
                _ => null,
            } : null;
            var css = new StringBuilder();
            if (align != null) css.Append("text-align:").Append(align).Append(';');
            if (p.Shading != null) css.Append("background-color:#").Append(p.Shading).Append(';');
            if (css.Length > 0) x.WriteAttributeString("style", css.ToString());
        }
        int i = 0;
        var runs = p.Runs;
        while (i < runs.Count)
        {
            int link = runs[i].Link;
            if (link >= 0 && link < _doc.Hyperlinks.Count && SafeLink(_doc.Hyperlinks[link]) is { } href)
            {
                x.WriteStartElement("a", Ns);
                x.WriteAttributeString("href", href);
                while (i < runs.Count && runs[i].Link == link) Run(x, runs[i++], level > 0);
                x.WriteFullEndElement();
            }
            else Run(x, runs[i++], level > 0);
        }
        x.WriteFullEndElement();
    }

    /// <summary>Links to the web and mail only: no scripts, no local files.</summary>
    private static string? SafeLink(string target) =>
        Uri.TryCreate(target, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" or "mailto" ? uri.AbsoluteUri : null;

    private void Run(XmlWriter x, DocRun r, bool heading)
    {
        string text = TextKinds.Clean(r.Text);
        if (text.Length == 0) return;
        var wrappers = new List<string>();
        if (r.Bold && !heading) wrappers.Add("b");
        if (r.Italic) wrappers.Add("i");
        if (r.Underline) wrappers.Add("u");
        if (r.Strike) wrappers.Add("s");
        if (r.VertAlign > 0) wrappers.Add("sup");
        if (r.VertAlign < 0) wrappers.Add("sub");
        string? style = null;
        if (_style && !heading)
        {
            var css = new StringBuilder();
            if (r.Font.Length > 0 && r.Font != _doc.BodyFont) css.Append("font-family:'").Append(r.Font.Replace("'", "", StringComparison.Ordinal)).Append("';");
            if (Math.Abs(r.Size - _doc.BodySize) >= 0.5) css.Append("font-size:").Append(r.Size.ToString("0.#", CultureInfo.InvariantCulture)).Append("pt;");
            if (r.Color != "000000" && r.Color.Length == 6) css.Append("color:#").Append(r.Color).Append(';');
            if (css.Length > 0) style = css.ToString();
        }
        if (style != null)
        {
            x.WriteStartElement("span", Ns);
            x.WriteAttributeString("style", style);
        }
        foreach (var w in wrappers) x.WriteStartElement(w, Ns);
        var parts = text.Split('\n');
        for (int k = 0; k < parts.Length; k++)
        {
            if (k > 0) { x.WriteStartElement("br", Ns); x.WriteEndElement(); }
            x.WriteString(parts[k].Replace('\t', ' '));
        }
        foreach (var _ in wrappers) x.WriteFullEndElement();
        if (style != null) x.WriteFullEndElement();
    }

    private void Image(XmlWriter x, DocImage image)
    {
        if (image.RelId.Length == 0) return;
        x.WriteStartElement("img", Ns);
        x.WriteAttributeString("src", _src(image.RelId));
        x.WriteAttributeString("alt", "");
        if (image.Width > 0) x.WriteAttributeString("width", Math.Round(image.Width * 96 / 72).ToString(CultureInfo.InvariantCulture));
        x.WriteEndElement();
    }

    private void Table(XmlWriter x, DocTable t, string file)
    {
        if (t.PageBreakBefore)
        {
            x.WriteStartElement("div", Ns);
            x.WriteAttributeString("class", "page-break");
            x.WriteFullEndElement();
        }
        x.WriteStartElement("table", Ns);
        foreach (var row in t.Cells.GroupBy(c => c.Row).OrderBy(g => g.Key))
        {
            x.WriteStartElement("tr", Ns);
            foreach (var cell in row.OrderBy(c => c.Col))
            {
                x.WriteStartElement(cell.Header || (t.HeaderRow && cell.Row == 0) ? "th" : "td", Ns);
                if (cell.ColSpan > 1) x.WriteAttributeString("colspan", cell.ColSpan.ToString(CultureInfo.InvariantCulture));
                if (cell.RowSpan > 1) x.WriteAttributeString("rowspan", cell.RowSpan.ToString(CultureInfo.InvariantCulture));
                if (_style && cell.Shading != null) x.WriteAttributeString("style", "background-color:#" + cell.Shading);
                if (cell.Items != null) Items(x, cell.Items, file);
                else Items(x, cell.Paragraphs.Cast<DocItem>().ToList(), file);
                x.WriteFullEndElement();
            }
            x.WriteFullEndElement();
        }
        x.WriteFullEndElement();
    }
}
