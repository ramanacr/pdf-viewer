using System.Globalization;
using System.Text;
using PdfEngine.Vector.Fonts;
using PdfEngine.Vector.Objects;

namespace PdfEngine.Vector.Create;

/// <summary>
/// A document of flowing content — paragraphs, headings, lists, tables, images, rules — that is laid
/// out onto pages: lines wrap at spaces and after hyphens, a block that does not fit continues on the
/// next page, a heading is never the last thing on a page, the first two and last two lines of a
/// paragraph stay together, and table header rows repeat on each page. Headings become the document
/// outline. Text is set in the standard PDF fonts or in installed fonts embedded as subsets, with a
/// ToUnicode map, so it can be searched and copied.
/// </summary>
/// <example>
/// <code>
/// var doc = new PdfFlowDocument
/// {
///     Blocks =
///     [
///         new PdfFlowHeading(1, "Report"),
///         new PdfFlowParagraph("Some text…") { Alignment = PdfFlowAlignment.Justify },
///         new PdfFlowTable([new PdfFlowRow("Item", "Price"), new PdfFlowRow("Tea", "2.50")]) { HeaderRows = 1 },
///     ],
///     Footer = new PdfFlowParagraph("Page {page} of {pages}") { Alignment = PdfFlowAlignment.Center },
/// };
/// byte[] pdf = doc.ToBytes();
/// </code>
/// </example>
public sealed class PdfFlowDocument
{
    /// <summary>The page width in points; A4 by default.</summary>
    public double PageWidth { get; init; } = 595.276;

    /// <summary>The page height in points; A4 by default.</summary>
    public double PageHeight { get; init; } = 841.89;

    /// <summary>The page margins; the content is laid out between them.</summary>
    public PdfFlowMargins Margins { get; init; } = PdfFlowMargins.Uniform(56.69);

    /// <summary>The style of paragraphs and runs that have none.</summary>
    public PdfFlowStyle DefaultStyle { get; init; } = new();

    /// <summary>The content.</summary>
    public IReadOnlyList<PdfFlowBlock> Blocks { get; init; } = [];

    /// <summary>
    /// Text at the top of each page, in the top margin, or null. "{page}" and "{pages}" in its runs
    /// are replaced with the page number and the number of pages.
    /// </summary>
    public PdfFlowParagraph? Header { get; init; }

    /// <summary>Text at the bottom of each page, in the bottom margin, or null; with the same tokens as <see cref="Header"/>.</summary>
    public PdfFlowParagraph? Footer { get; init; }

    /// <summary>The distance from the top edge to the top of the header, and from the bottom edge to the bottom of the footer, in points.</summary>
    public double HeaderFooterDistance { get; init; } = 28;

    /// <summary>The installed fonts that families other than the standard ones are taken from; null for the system's.</summary>
    public SystemFontCatalog? Fonts { get; init; }

    /// <summary>The document information (title, author, …).</summary>
    public PdfCreateInfo? Info { get; init; }

    /// <summary>The PDF as bytes.</summary>
    public byte[] ToBytes()
    {
        using var ms = new MemoryStream();
        Write(ms);
        return ms.ToArray();
    }

    /// <summary>Lays out the content and writes the PDF to <paramref name="output"/>.</summary>
    /// <exception cref="ArgumentException">The page is too small for its margins.</exception>
    public PdfFlowResult Write(Stream output, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(output);
        double bodyWidth = PageWidth - Margins.Left - Margins.Right;
        double bodyHeight = PageHeight - Margins.Top - Margins.Bottom;
        if (bodyWidth < 1 || bodyHeight < 1) throw new ArgumentException("The margins leave no room on the page.");

        using var writer = new PdfDocumentWriter(new NonClosingStream(output));
        var fonts = new FlowFonts(writer, Fonts ?? SystemFontCatalog.Installed);
        var layouter = new FlowLayouter(fonts, DefaultStyle);
        var slices = layouter.Blocks(Blocks, bodyWidth);

        // Fill pages with slices.
        var pages = new List<List<(FlowSlice Slice, double Top)>>();
        var bookmarks = new List<(string Title, int Level, int Page, double Top)>();
        var page = new List<(FlowSlice, double)>();
        double y = 0;
        bool hasContent = false;
        void NewPage()
        {
            pages.Add(page);
            page = [];
            y = 0;
            hasContent = false;
        }
        var queue = new LinkedList<FlowSlice>(slices);
        while (queue.First is { } node)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var s = node.Value;
            if (s.IsPageBreak)
            {
                queue.RemoveFirst();
                if (hasContent || page.Count > 0) NewPage();
                continue;
            }
            if (s.Discardable && !hasContent)
            {
                queue.RemoveFirst();
                continue;
            }
            // A continued table: its header rows first.
            if (!hasContent && page.Count == 0 && s.RepeatHeader is { } header && pages.Count > 0)
            {
                foreach (var h in header)
                {
                    page.Add((h, y));
                    y += h.Height;
                }
            }
            // A slice kept with the next goes to a new page when the group does not fit here but fits on a page.
            if (s.KeepWithNext && hasContent)
            {
                double group = 0;
                for (var n = node; n != null; n = n.Next)
                {
                    group += n.Value.Height;
                    if (!n.Value.KeepWithNext && !n.Value.Discardable) break;
                }
                if (y + group > bodyHeight + 0.001 && group <= bodyHeight)
                {
                    NewPage();
                    continue;
                }
            }
            if (y + s.Height <= bodyHeight + 0.001)
            {
                Place(s);
                queue.RemoveFirst();
                continue;
            }
            if (hasContent)
            {
                NewPage();
                continue;
            }
            // Taller than the room on an empty page: split it, or draw it cut off at the page bottom.
            queue.RemoveFirst();
            if (s.Split(bodyHeight - y) is { } parts)
            {
                Place(parts.First);
                queue.AddFirst(parts.Remainder);
            }
            else Place(s);
            NewPage();

            void Place(FlowSlice slice)
            {
                if (slice.Bookmark is { } b) bookmarks.Add((b.Title, b.Level, pages.Count, y));
                page.Add((slice, y));
                y += slice.Height;
                hasContent = true;
            }
        }
        if (page.Count > 0 || pages.Count == 0) pages.Add(page);
        // No empty page at the end.
        while (pages.Count > 1 && pages[^1].Count == 0) pages.RemoveAt(pages.Count - 1);

        // Draw them.
        var images = new Dictionary<PdfCreateImage, int>(ReferenceEqualityComparer.Instance);
        int Image(PdfCreateImage image)
        {
            if (!images.TryGetValue(image, out int number)) images[image] = number = writer.AddImage(image);
            return number;
        }
        var pageNumbers = new List<int>();
        for (int i = 0; i < pages.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var canvas = new FlowCanvas(fonts, PageHeight, Image);
            if (Header != null)
            {
                double top = HeaderFooterDistance;
                foreach (var line in layouter.Lines(Expand(Header, i + 1, pages.Count), bodyWidth))
                {
                    line.Draw(canvas, Margins.Left, top);
                    top += line.Height;
                }
            }
            foreach (var (slice, top) in pages[i])
                slice.Draw(canvas, Margins.Left, Margins.Top + top);
            if (Footer != null)
            {
                var lines = layouter.Lines(Expand(Footer, i + 1, pages.Count), bodyWidth);
                double top = PageHeight - HeaderFooterDistance - lines.Sum(l => l.Height);
                foreach (var line in lines)
                {
                    line.Draw(canvas, Margins.Left, top);
                    top += line.Height;
                }
            }
            var resources = new Dictionary<string, PdfObject>
            {
                ["Font"] = new PdfDictionary(canvas.Fonts.ToDictionary(f => fonts.ResourceName(f), f => (PdfObject)new PdfIndirectRef(fonts.Number(f)))),
            };
            if (canvas.Images.Count > 0)
                resources["XObject"] = new PdfDictionary(canvas.Images.ToDictionary(kv => kv.Key, kv => (PdfObject)new PdfIndirectRef(kv.Value)));
            pageNumbers.Add(writer.AddPage(PageWidth, PageHeight, Encoding.ASCII.GetBytes(canvas.Content.ToString()), new PdfDictionary(resources)));
        }
        fonts.WriteAll();

        var catalog = new Dictionary<string, PdfObject>();
        if (bookmarks.Count > 0)
        {
            catalog["Outlines"] = new PdfIndirectRef(WriteOutline(writer, bookmarks
                .Select(b => (b.Title, b.Level, pageNumbers[b.Page], PageHeight - Margins.Top - b.Top)).ToList()));
            catalog["PageMode"] = new PdfName("UseOutlines");
        }
        writer.Finish(Info, catalog);
        return new PdfFlowResult(pages.Count, bookmarks.Count);
    }

    /// <summary>The paragraph with {page} and {pages} replaced.</summary>
    private static PdfFlowParagraph Expand(PdfFlowParagraph p, int page, int pages) => p with
    {
        Runs = p.Runs.Select(r => r with
        {
            Text = (r.Text ?? "").Replace("{page}", page.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)
                .Replace("{pages}", pages.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal),
        }).ToList(),
    };

    /// <summary>Writes the outline tree of the headings (each level under the last heading of a higher level) and returns its root.</summary>
    private static int WriteOutline(PdfDocumentWriter writer, List<(string Title, int Level, int Page, double Y)> entries)
    {
        var root = new Node(null, 0, 0, 0) { Number = writer.Reserve() };
        var stack = new Stack<Node>();
        stack.Push(root);
        foreach (var (title, level, page, y) in entries)
        {
            while (stack.Peek() != root && stack.Peek().Level >= level) stack.Pop();
            var node = new Node(title, level, page, y) { Number = writer.Reserve(), Parent = stack.Peek() };
            stack.Peek().Children.Add(node);
            stack.Push(node);
        }
        Write(root);
        return root.Number;

        void Write(Node n)
        {
            var d = new Dictionary<string, PdfObject>();
            if (n.Parent == null) d["Type"] = new PdfName("Outlines");
            else
            {
                d["Title"] = PdfObjectWriter.TextString(n.Title!);
                d["Parent"] = new PdfIndirectRef(n.Parent.Number);
                int index = n.Parent.Children.IndexOf(n);
                if (index > 0) d["Prev"] = new PdfIndirectRef(n.Parent.Children[index - 1].Number);
                if (index < n.Parent.Children.Count - 1) d["Next"] = new PdfIndirectRef(n.Parent.Children[index + 1].Number);
                d["Dest"] = new PdfArray([new PdfIndirectRef(n.Page), new PdfName("XYZ"), PdfNull.Instance, new PdfReal(Math.Round(n.Y, 2)), PdfNull.Instance]);
            }
            if (n.Children.Count > 0)
            {
                d["First"] = new PdfIndirectRef(n.Children[0].Number);
                d["Last"] = new PdfIndirectRef(n.Children[^1].Number);
                d["Count"] = new PdfInteger(n.Descendants);
            }
            writer.Write(n.Number, new PdfDictionary(d));
            foreach (var c in n.Children) Write(c);
        }
    }

    private sealed class Node(string? title, int level, int page, double y)
    {
        public string? Title => title;
        public int Level => level;
        public int Page => page;
        public double Y => y;
        public int Number;
        public Node? Parent;
        public List<Node> Children { get; } = [];
        public int Descendants => Children.Count + Children.Sum(c => c.Descendants);
    }

    /// <summary>The caller's stream, left open when the writer is disposed.</summary>
    private sealed class NonClosingStream(Stream inner) : Stream
    {
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => inner.Length;
        public override long Position { get => inner.Position; set => throw new NotSupportedException(); }
        public override void Flush() => inner.Flush();
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => inner.Write(buffer, offset, count);
        public override void Write(ReadOnlySpan<byte> buffer) => inner.Write(buffer);
    }
}
