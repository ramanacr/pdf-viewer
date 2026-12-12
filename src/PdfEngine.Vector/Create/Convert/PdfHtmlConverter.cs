using System.Globalization;
using System.Text;
using PdfEngine.Vector.Fonts;

namespace PdfEngine.Vector.Create;

/// <summary>Settings of <see cref="PdfHtmlConverter"/>.</summary>
public sealed record PdfHtmlConversionOptions
{
    /// <summary>The page width in points; A4 by default.</summary>
    public double PageWidth { get; init; } = 595.276;

    /// <summary>The page height in points; A4 by default.</summary>
    public double PageHeight { get; init; } = 841.89;

    /// <summary>The page margins.</summary>
    public PdfFlowMargins Margins { get; init; } = PdfFlowMargins.Uniform(56.69);

    /// <summary>The style of text that the HTML does not style.</summary>
    public PdfFlowStyle DefaultStyle { get; init; } = new();

    /// <summary>The installed fonts that font families other than the standard ones are taken from; null for the system's.</summary>
    public SystemFontCatalog? Fonts { get; init; }

    /// <summary>The document information; when it has no title, the HTML's &lt;title&gt; is used.</summary>
    public PdfCreateInfo? Info { get; init; }

    /// <summary>Text at the top of each page, or null; "{page}" and "{pages}" are replaced.</summary>
    public PdfFlowParagraph? Header { get; init; }

    /// <summary>Text at the bottom of each page, or null; "{page}" and "{pages}" are replaced.</summary>
    public PdfFlowParagraph? Footer { get; init; }

    /// <summary>
    /// Gives the bytes (PNG or JPEG) of an image whose src is not a data: URL, or null to leave it
    /// out. The converter itself never reads files or the network: without a resolver only data:
    /// URLs are shown. The resolver is called with the src exactly as written in the HTML.
    /// </summary>
    public Func<string, byte[]?>? ImageResolver { get; init; }

    /// <summary>The longest HTML, in characters, that is converted.</summary>
    public int MaxInputLength { get; init; } = 16 * 1024 * 1024;

    /// <summary>The deepest element nesting kept; deeper elements are dropped and their content kept in their parent.</summary>
    public int MaxDepth { get; init; } = 256;
}

/// <summary>
/// Converts HTML to PDF through the flow layout (<see cref="PdfFlowDocument"/>). It reads headings,
/// paragraphs, line breaks, bold, italic, underline, strikethrough, superscript and subscript (set
/// smaller, on the line), spans, nested lists, tables (column spans, &lt;thead&gt; rows repeated on
/// each page), horizontal rules, preformatted text, block quotes, and images given as data: URLs or
/// through <see cref="PdfHtmlConversionOptions.ImageResolver"/>. Inline styles and &lt;style&gt;
/// rules with type, class and id selectors can set color, font-size, font-weight, font-style,
/// text-decoration, text-align, font-family, background-color (table cells), display: none and page
/// breaks. Links are kept as text (no link annotations). Scripts, frames, objects and form controls
/// are ignored, and nothing is fetched from the network.
/// </summary>
public static class PdfHtmlConverter
{
    /// <summary>Converts HTML and writes the PDF to <paramref name="output"/>.</summary>
    /// <exception cref="FormatException">The HTML is longer than <see cref="PdfHtmlConversionOptions.MaxInputLength"/>.</exception>
    public static PdfFlowResult Convert(string html, Stream output, PdfHtmlConversionOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(output);
        return ToFlowDocument(html, options).Write(output, cancellationToken);
    }

    /// <summary>Converts HTML to the bytes of a PDF.</summary>
    /// <exception cref="FormatException">The HTML is longer than <see cref="PdfHtmlConversionOptions.MaxInputLength"/>.</exception>
    public static byte[] ToBytes(string html, PdfHtmlConversionOptions? options = null) => ToFlowDocument(html, options).ToBytes();

    /// <summary>Converts HTML to a flow document, which can be changed before it is written.</summary>
    /// <exception cref="FormatException">The HTML is longer than <see cref="PdfHtmlConversionOptions.MaxInputLength"/>.</exception>
    public static PdfFlowDocument ToFlowDocument(string html, PdfHtmlConversionOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(html);
        options ??= new PdfHtmlConversionOptions();
        if (html.Length > options.MaxInputLength)
            throw new FormatException($"The HTML is longer than {options.MaxInputLength} characters.");
        var root = HtmlParser.Parse(html, Math.Max(1, options.MaxDepth));
        var builder = new Builder(options);
        builder.CollectStyles(root);
        var blocks = builder.Build(root);
        var info = options.Info;
        if (string.IsNullOrWhiteSpace(info?.Title) && builder.Title is { } title)
            info = (info ?? new PdfCreateInfo()) with { Title = title };
        return new PdfFlowDocument
        {
            PageWidth = options.PageWidth,
            PageHeight = options.PageHeight,
            Margins = options.Margins,
            DefaultStyle = options.DefaultStyle,
            Blocks = blocks,
            Header = options.Header,
            Footer = options.Footer,
            Fonts = options.Fonts,
            Info = info,
        };
    }

    /// <summary>The computed state of an element: the inherited text style and layout, and its own box properties.</summary>
    private sealed record Ctx(PdfFlowStyle Style, PdfFlowAlignment Alignment, double LeftIndent, double RightIndent, bool Pre)
    {
        public bool Hidden { get; init; }
        public PdfFlowColor? Background { get; init; }
        public bool BreakBefore { get; init; }
        public bool BreakAfter { get; init; }
        public double? Width { get; init; }
        public double? Height { get; init; }
    }

    /// <summary>Collects inline text into paragraphs, collapsing white space the way HTML does.</summary>
    private sealed class Sink(List<PdfFlowBlock> target, Func<List<PdfFlowRun>, PdfFlowParagraph> make)
    {
        private readonly List<PdfFlowRun> _runs = [];
        private bool _lastWasSpace = true;

        public bool DropLeadingNewline { get; set; }

        public void Text(string text, Ctx ctx)
        {
            if (ctx.Pre)
            {
                string t = text.Replace("\r\n", "\n").Replace('\r', '\n').Replace("\t", "    ");
                if (DropLeadingNewline && _runs.Count == 0 && t.StartsWith('\n')) t = t[1..];
                DropLeadingNewline = false;
                Add(t, ctx.Style);
                _lastWasSpace = t.Length == 0 ? _lastWasSpace : t[^1] is ' ' or '\n';
                return;
            }
            var sb = new StringBuilder(text.Length);
            foreach (char c in text)
            {
                if (c is ' ' or '\t' or '\n' or '\r' or '\f')
                {
                    if (!_lastWasSpace) sb.Append(' ');
                    _lastWasSpace = true;
                }
                else
                {
                    sb.Append(c);
                    _lastWasSpace = false;
                }
            }
            Add(sb.ToString(), ctx.Style);
        }

        public void Break(Ctx ctx)
        {
            TrimTrailingSpace();
            Add("\n", ctx.Style);
            _lastWasSpace = true;
        }

        private void Add(string text, PdfFlowStyle style)
        {
            if (text.Length == 0) return;
            if (_runs.Count > 0 && _runs[^1].Style == style) _runs[^1] = _runs[^1] with { Text = _runs[^1].Text + text };
            else _runs.Add(new PdfFlowRun(text, style));
        }

        private void TrimTrailingSpace()
        {
            while (_runs.Count > 0)
            {
                string t = _runs[^1].Text.TrimEnd(' ');
                if (t.Length > 0)
                {
                    _runs[^1] = _runs[^1] with { Text = t };
                    return;
                }
                _runs.RemoveAt(_runs.Count - 1);
            }
        }

        /// <summary>Ends the paragraph being collected, if it has text.</summary>
        public void Flush()
        {
            TrimTrailingSpace();
            // A line break at the very end of a paragraph does not make a line.
            if (_runs.Count > 0 && _runs[^1].Text.EndsWith('\n'))
            {
                string t = _runs[^1].Text[..^1];
                if (t.Length > 0) _runs[^1] = _runs[^1] with { Text = t };
                else _runs.RemoveAt(_runs.Count - 1);
                TrimTrailingSpace();
            }
            if (_runs.Count > 0) target.Add(make([.. _runs]));
            _runs.Clear();
            _lastWasSpace = true;
            DropLeadingNewline = false;
        }
    }

    private sealed class Builder(PdfHtmlConversionOptions options)
    {
        private static readonly double[] HeadingSizes = [24, 20, 16, 14, 12, 11];

        private static readonly HashSet<string> Ignored = new(StringComparer.Ordinal)
        {
            "head", "title", "meta", "link", "style", "script", "noscript", "template", "iframe", "object", "embed", "applet", "frame", "frameset",
            "noframes", "noembed", "input", "button", "select", "option", "optgroup", "textarea", "datalist", "output", "progress", "meter",
            "svg", "math", "canvas", "video", "audio", "map", "area", "base", "col", "colgroup", "param", "source", "track", "xmp", "plaintext",
        };

        private static readonly HashSet<string> Inline = new(StringComparer.Ordinal)
        {
            "a", "abbr", "acronym", "b", "bdi", "bdo", "big", "cite", "code", "data", "del", "dfn", "em", "font", "i", "ins", "kbd", "label",
            "mark", "q", "rp", "rt", "ruby", "s", "samp", "small", "span", "strike", "strong", "sub", "sup", "time", "tt", "u", "var", "nobr", "wbr",
        };

        private readonly HtmlCss _css = new();
        private readonly double _rootSize = options.DefaultStyle.FontSize;

        public string? Title { get; private set; }

        public void CollectStyles(HtmlNode node)
        {
            foreach (var child in node.Children)
            {
                if (child.Name == "style" && child.Text != null) _css.AddSheet(child.Text);
                else if (child.Name == "title" && Title == null && !string.IsNullOrWhiteSpace(child.Text))
                    Title = string.Join(' ', child.Text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
                else if (!child.IsText) CollectStyles(child);
            }
        }

        public List<PdfFlowBlock> Build(HtmlNode root)
        {
            var blocks = new List<PdfFlowBlock>();
            var ctx = new Ctx(options.DefaultStyle, PdfFlowAlignment.Left, 0, 0, false);
            var sink = ParagraphSink(blocks, ctx, 6);
            Content(root, ctx, sink, blocks);
            sink.Flush();
            return blocks;
        }

        private static Sink ParagraphSink(List<PdfFlowBlock> blocks, Ctx ctx, double spaceAfter) =>
            new(blocks, runs => new PdfFlowParagraph(runs)
            {
                Alignment = ctx.Alignment,
                LeftIndent = ctx.LeftIndent,
                RightIndent = ctx.RightIndent,
                SpaceAfter = spaceAfter,
            });

        private void Content(HtmlNode parent, Ctx ctx, Sink sink, List<PdfFlowBlock> blocks)
        {
            foreach (var child in parent.Children)
            {
                if (child.IsText)
                {
                    sink.Text(child.Text ?? "", ctx);
                    continue;
                }
                if (Ignored.Contains(child.Name)) continue;
                var c = Compute(child, ctx);
                if (c.Hidden) continue;
                switch (child.Name)
                {
                    case "br":
                        sink.Break(c);
                        continue;
                    case "img":
                        Image(child, c, sink, blocks);
                        continue;
                }
                if (Inline.Contains(child.Name) || child.Name.Contains(':') || child.Name.StartsWith('#'))
                {
                    Content(child, c, sink, blocks);
                    continue;
                }
                sink.Flush();
                if (c.BreakBefore && blocks.Count > 0) blocks.Add(new PdfFlowPageBreak());
                Block(child, c, blocks);
                if (c.BreakAfter) blocks.Add(new PdfFlowPageBreak());
            }
        }

        private void Block(HtmlNode node, Ctx c, List<PdfFlowBlock> blocks)
        {
            switch (node.Name)
            {
                case "h1" or "h2" or "h3" or "h4" or "h5" or "h6":
                {
                    int level = node.Name[1] - '0';
                    var s = new Sink(blocks, runs => new PdfFlowHeading(level, runs)
                    {
                        Style = c.Style,
                        Alignment = c.Alignment,
                        LeftIndent = c.LeftIndent,
                        RightIndent = c.RightIndent,
                    });
                    Content(node, c, s, blocks);
                    s.Flush();
                    return;
                }
                case "ul" or "ol" or "dir" or "menu":
                    if (List(node, c) is { } list) blocks.Add(list);
                    return;
                case "table":
                    Table(node, c, blocks);
                    return;
                case "hr":
                    blocks.Add(new PdfFlowRule { Color = c.Background ?? new PdfFlowColor(0.6, 0.6, 0.6), Thickness = Math.Clamp(c.Height ?? 0.75, 0.25, 20) });
                    return;
                case "pre" or "listing":
                {
                    var s = ParagraphSink(blocks, c, 6);
                    s.DropLeadingNewline = true;
                    Content(node, c, s, blocks);
                    s.Flush();
                    return;
                }
                case "p":
                {
                    var s = ParagraphSink(blocks, c, 6);
                    Content(node, c, s, blocks);
                    s.Flush();
                    return;
                }
                default:
                {
                    var s = ParagraphSink(blocks, c, node.Name is "blockquote" or "dd" or "dl" or "figure" or "address" or "caption" ? 6 : 0);
                    Content(node, c, s, blocks);
                    s.Flush();
                    return;
                }
            }
        }

        private PdfFlowList? List(HtmlNode node, Ctx c)
        {
            var items = new List<PdfFlowListItem>();
            List<PdfFlowBlock>? last = null;
            foreach (var child in node.Children)
            {
                if (child.IsText)
                {
                    if (string.IsNullOrWhiteSpace(child.Text)) continue;
                }
                else if (Ignored.Contains(child.Name)) continue;
                var ci = child.IsText ? c : Compute(child, c);
                if (ci.Hidden) continue;
                // A list put straight in a list (not in an item) nests under the item before it.
                if (child.Name is "ul" or "ol" && last != null)
                {
                    if (List(child, ci) is { } nested) last.Add(nested);
                    continue;
                }
                var content = new List<PdfFlowBlock>();
                var s = ParagraphSink(content, ci, 2);
                if (child.IsText) s.Text(child.Text!, ci);
                else if (child.Name == "li") Content(child, ci, s, content);
                else Content(new HtmlNode("#wrap") { Children = { child } }, ci, s, content);
                s.Flush();
                if (content.Count == 0 || content[0] is not PdfFlowParagraph)
                    content.Insert(0, new PdfFlowParagraph() { SpaceAfter = 2 });
                items.Add(new PdfFlowListItem(content));
                last = content;
            }
            if (items.Count == 0) return null;
            int start = int.TryParse(node.Attribute("start"), NumberStyles.Integer, CultureInfo.InvariantCulture, out int st) ? Math.Clamp(st, -1_000_000, 1_000_000) : 1;
            bool inItem = node.Parent?.Name == "li";
            return new PdfFlowList(items)
            {
                Ordered = node.Name == "ol",
                Start = start,
                MarkerStyle = c.Style,
                SpaceAfter = inItem ? 2 : 6,
            };
        }

        private void Table(HtmlNode table, Ctx c, List<PdfFlowBlock> blocks)
        {
            var head = new List<PdfFlowRow>();
            var body = new List<PdfFlowRow>();
            var foot = new List<PdfFlowRow>();
            var firstRowWidths = new List<(double? Width, bool Percent, int Span)>();
            bool firstRowSeen = false;
            void Rows(HtmlNode section, List<PdfFlowRow> into, Ctx sc)
            {
                foreach (var tr in section.Children)
                {
                    if (tr.IsText || Ignored.Contains(tr.Name)) continue;
                    var rc = Compute(tr, sc);
                    if (rc.Hidden) continue;
                    if (tr.Name is "thead" or "tbody" or "tfoot")
                    {
                        Rows(tr, tr.Name == "thead" && body.Count == 0 ? head : tr.Name == "tfoot" ? foot : body, rc);
                        continue;
                    }
                    if (tr.Name == "caption")
                    {
                        var s = ParagraphSink(blocks, rc with { Alignment = PdfFlowAlignment.Center }, 4);
                        Content(tr, rc with { Alignment = PdfFlowAlignment.Center }, s, blocks);
                        s.Flush();
                        continue;
                    }
                    if (tr.Name != "tr") continue;
                    var cells = new List<PdfFlowCell>();
                    foreach (var td in tr.Children)
                    {
                        if (td.IsText || td.Name is not ("td" or "th")) continue;
                        var cc = Compute(td, rc);
                        if (cc.Hidden) continue;
                        var content = new List<PdfFlowBlock>();
                        var s = ParagraphSink(content, cc, 0);
                        Content(td, cc, s, content);
                        s.Flush();
                        if (content.Count == 0) content.Add(new PdfFlowParagraph() { SpaceAfter = 0 });
                        else if (content[^1] is PdfFlowParagraph { SpaceAfter: > 0 } lastParagraph && lastParagraph is not PdfFlowHeading)
                            content[^1] = lastParagraph with { SpaceAfter = 0 };
                        int span = int.TryParse(td.Attribute("colspan"), NumberStyles.Integer, CultureInfo.InvariantCulture, out int sp) ? Math.Clamp(sp, 1, 1000) : 1;
                        cells.Add(new PdfFlowCell(content) { ColumnSpan = span, Background = cc.Background });
                        if (!firstRowSeen)
                        {
                            string? w = td.Attribute("width");
                            double? width = cc.Width;
                            bool percent = false;
                            if (width == null && w != null)
                            {
                                percent = w.Trim().EndsWith('%');
                                width = percent
                                    ? double.TryParse(w.Trim().TrimEnd('%'), NumberStyles.Float, CultureInfo.InvariantCulture, out double pw) ? pw : null
                                    : HtmlCss.Length(w, 0, _rootSize);
                            }
                            firstRowWidths.Add((width, percent, span));
                        }
                    }
                    if (cells.Count == 0) continue;
                    firstRowSeen = true;
                    into.Add(new PdfFlowRow(cells) { Background = rc.Background });
                }
            }
            Rows(table, body, c);
            var rows = head.Concat(body).Concat(foot).ToList();
            if (rows.Count == 0) return;
            int columns = rows.Max(r => r.Cells.Sum(x => x.ColumnSpan));
            for (int r = 0; r < rows.Count; r++)
            {
                int have = rows[r].Cells.Sum(x => x.ColumnSpan);
                if (have < columns)
                    rows[r] = rows[r] with { Cells = [.. rows[r].Cells, new PdfFlowCell([new PdfFlowParagraph() { SpaceAfter = 0 }]) { ColumnSpan = columns - have }] };
            }
            IReadOnlyList<PdfFlowColumn> widths = [];
            if (firstRowWidths.Count > 0 && firstRowWidths.All(w => w.Width is > 0 && w.Span == 1) && firstRowWidths.Count == columns)
                widths = firstRowWidths.Select(w => w.Percent ? PdfFlowColumn.Share(w.Width!.Value) : PdfFlowColumn.Points(w.Width!.Value)).ToList();
            string? border = table.Attribute("border");
            double cellPadding = HtmlCss.Length(table.Attribute("cellpadding") ?? "", 0, _rootSize) is { } cp ? Math.Clamp(cp, 0, 72) : 4;
            blocks.Add(new PdfFlowTable(rows)
            {
                HeaderRows = head.Count,
                Columns = widths,
                BorderWidth = border != null && border.Trim() == "0" ? 0 : 0.5,
                CellPadding = cellPadding,
                SpaceAfter = 6,
            });
        }

        private void Image(HtmlNode node, Ctx c, Sink sink, List<PdfFlowBlock> blocks)
        {
            string src = node.Attribute("src")?.Trim() ?? "";
            byte[]? bytes = null;
            if (src.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
            {
                int comma = src.IndexOf(',');
                if (comma > 0 && src[..comma].EndsWith(";base64", StringComparison.OrdinalIgnoreCase))
                {
                    try { bytes = System.Convert.FromBase64String(new string(src[(comma + 1)..].Where(ch => !char.IsWhiteSpace(ch)).ToArray())); }
                    catch (FormatException) { bytes = null; }
                }
            }
            else if (src.Length > 0 && options.ImageResolver is { } resolve)
            {
                bytes = resolve(src);
            }
            var image = bytes is { Length: > 0 } ? FlowImageDecoder.Decode(bytes) : null;
            if (image == null)
            {
                if (node.Attribute("alt") is { Length: > 0 } alt) sink.Text(alt, c);
                return;
            }
            double? width = c.Width ?? (node.Attribute("width") is { } w ? HtmlCss.Length(w, 0, _rootSize) : null);
            double? height = c.Height ?? (node.Attribute("height") is { } h ? HtmlCss.Length(h, 0, _rootSize) : null);
            var natural = image.NaturalSize;
            if (width == null && height is > 0 && natural.Height > 0) width = height * natural.Width / natural.Height;
            sink.Flush();
            blocks.Add(new PdfFlowImage(image) { Width = width is > 0 ? width : null, Alignment = c.Alignment, SpaceAfter = 6 });
        }

        /// <summary>The state of <paramref name="node"/>: tag defaults, then presentational attributes, then style rules, then its style attribute.</summary>
        private Ctx Compute(HtmlNode node, Ctx parent)
        {
            var c = parent with { Hidden = false, Background = null, BreakBefore = false, BreakAfter = false, Width = null, Height = null };
            var s = c.Style;
            switch (node.Name)
            {
                case "b" or "strong" or "th" or "dt": s = s with { Bold = true }; break;
                case "i" or "em" or "cite" or "var" or "dfn" or "address": s = s with { Italic = true }; break;
                case "u" or "ins": s = s with { Underline = true }; break;
                case "s" or "strike" or "del": s = s with { Strikethrough = true }; break;
                case "code" or "kbd" or "samp" or "tt": s = s with { FontFamily = "Courier" }; break;
                case "pre" or "listing": s = s with { FontFamily = "Courier" }; c = c with { Pre = true, Alignment = PdfFlowAlignment.Left }; break;
                case "sup" or "sub": s = s with { FontSize = Math.Max(1, s.FontSize * 0.7) }; break;
                case "small": s = s with { FontSize = Math.Max(1, s.FontSize / 1.2) }; break;
                case "big": s = s with { FontSize = s.FontSize * 1.2 }; break;
                case "h1" or "h2" or "h3" or "h4" or "h5" or "h6": s = s with { Bold = true, FontSize = HeadingSizes[node.Name[1] - '1'] }; break;
                case "center": c = c with { Alignment = PdfFlowAlignment.Center }; break;
                case "blockquote": c = c with { LeftIndent = c.LeftIndent + 30, RightIndent = c.RightIndent + 30 }; break;
                case "dd": c = c with { LeftIndent = c.LeftIndent + 30 }; break;
            }
            if (node.Name == "th") c = c with { Alignment = PdfFlowAlignment.Center };

            // Presentational attributes.
            if (node.Attribute("align") is { } align && Alignment(align) is { } a && node.Name is not ("img" or "table")) c = c with { Alignment = a };
            if (node.Attribute("bgcolor") is { } bg) c = c with { Background = HtmlCss.Color(bg) };
            if (node.Name == "font")
            {
                if (node.Attribute("color") is { } fc && HtmlCss.Color(fc) is { } fcol) s = s with { Color = fcol };
                if (node.Attribute("face") is { } face && HtmlCss.FontFamily(face) is { } fam) s = s with { FontFamily = fam };
                if (int.TryParse(node.Attribute("size"), NumberStyles.Integer, CultureInfo.InvariantCulture, out int fs))
                    s = s with { FontSize = Math.Clamp(fs, 1, 7) switch { 1 => 7.5, 2 => 10, 3 => 12, 4 => 13.5, 5 => 18, 6 => 24, _ => 36 } };
            }
            if (node.Attributes.ContainsKey("hidden")) c = c with { Hidden = true };

            c = c with { Style = s };
            foreach (var (name, value) in _css.Matching(node)) c = Apply(c, name, value, parent.Style.FontSize);
            if (node.Attribute("style") is { } style)
                foreach (var (name, value) in HtmlCss.Declarations(style)) c = Apply(c, name, value, parent.Style.FontSize);
            return c;
        }

        private static PdfFlowAlignment? Alignment(string value) => value.Trim().ToLowerInvariant() switch
        {
            "left" or "start" => PdfFlowAlignment.Left,
            "center" or "middle" => PdfFlowAlignment.Center,
            "right" or "end" => PdfFlowAlignment.Right,
            "justify" => PdfFlowAlignment.Justify,
            _ => null,
        };

        private Ctx Apply(Ctx c, string name, string value, double parentSize)
        {
            var s = c.Style;
            string v = value.Trim().ToLowerInvariant();
            switch (name)
            {
                case "color":
                    if (HtmlCss.Color(value) is { } color) s = s with { Color = color };
                    break;
                case "font-size":
                    if (HtmlCss.FontSize(value, parentSize, _rootSize) is { } size) s = s with { FontSize = size };
                    break;
                case "font-weight":
                    if (v is "bold" or "bolder") s = s with { Bold = true };
                    else if (v is "normal" or "lighter") s = s with { Bold = false };
                    else if (int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out int weight)) s = s with { Bold = weight >= 600 };
                    break;
                case "font-style":
                    s = s with { Italic = v is "italic" or "oblique" || v.StartsWith("oblique", StringComparison.Ordinal) };
                    break;
                case "text-decoration" or "text-decoration-line":
                    if (v.Contains("none", StringComparison.Ordinal)) s = s with { Underline = false, Strikethrough = false };
                    else s = s with { Underline = v.Contains("underline", StringComparison.Ordinal), Strikethrough = v.Contains("line-through", StringComparison.Ordinal) };
                    break;
                case "font-family":
                    if (HtmlCss.FontFamily(value) is { } family) s = s with { FontFamily = family };
                    break;
                case "text-align":
                    if (Alignment(v) is { } a) c = c with { Alignment = a };
                    break;
                case "display":
                    if (v == "none") c = c with { Hidden = true };
                    break;
                case "visibility":
                    if (v is "hidden" or "collapse") c = c with { Hidden = true };
                    break;
                case "background-color" or "background":
                    foreach (string part in v.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                        if (HtmlCss.Color(part) is { } bg)
                        {
                            c = c with { Background = bg };
                            break;
                        }
                    break;
                case "page-break-before" or "break-before":
                    if (v is "always" or "page" or "left" or "right") c = c with { BreakBefore = true };
                    break;
                case "page-break-after" or "break-after":
                    if (v is "always" or "page" or "left" or "right") c = c with { BreakAfter = true };
                    break;
                case "white-space":
                    c = c with { Pre = v is "pre" or "pre-wrap" or "break-spaces" };
                    break;
                case "width":
                    if (!v.EndsWith('%')) c = c with { Width = HtmlCss.Length(v, parentSize, _rootSize) };
                    break;
                case "height":
                    if (!v.EndsWith('%')) c = c with { Height = HtmlCss.Length(v, parentSize, _rootSize) };
                    break;
            }
            return c with { Style = s };
        }
    }
}
