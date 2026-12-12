using System.Globalization;
using System.Xml.Linq;
using PdfEngine.Vector.Fonts;

namespace PdfEngine.Vector.Create;

/// <summary>Settings of <see cref="PdfDocxConverter"/>.</summary>
public sealed record PdfDocxConversionOptions
{
    /// <summary>The style of text before the document's own defaults are applied.</summary>
    public PdfFlowStyle DefaultStyle { get; init; } = new() { FontSize = 10 };

    /// <summary>The installed fonts that the document's font families are taken from; null for the system's.</summary>
    public SystemFontCatalog? Fonts { get; init; }

    /// <summary>The document information; null to take the title, author and subject from the package's core properties.</summary>
    public PdfCreateInfo? Info { get; init; }

    /// <summary>Whether the default header and footer text of the document is set on each page.</summary>
    public bool IncludeHeaderAndFooter { get; init; } = true;

    /// <summary>The largest expanded size of one part, in bytes.</summary>
    public long MaxPartSize { get; init; } = 64L * 1024 * 1024;

    /// <summary>The largest expanded size of all the parts read, in bytes.</summary>
    public long MaxTotalSize { get; init; } = 512L * 1024 * 1024;

    /// <summary>The most entries the ZIP package may have.</summary>
    public int MaxEntries { get; init; } = 10_000;

    /// <summary>The highest compression ratio accepted for a part larger than 1 MiB; a higher one is refused as a ZIP bomb.</summary>
    public double MaxCompressionRatio { get; init; } = 100;
}

/// <summary>
/// Converts a Word document (.docx, Office Open XML) to PDF through the flow layout
/// (<see cref="PdfFlowDocument"/>). It reads paragraphs and runs (bold, italic, underline,
/// strikethrough, colour, size, font, superscript and subscript set smaller), alignment, spacing,
/// indents and page breaks; styles with their basedOn chains and document defaults, with the
/// Heading 1–6 styles (and outline levels) made outline headings; bulleted and numbered lists from
/// the numbering part, with their levels; tables (grid column widths, column spans, vertically
/// merged cells left empty below their first cell, header rows repeated on each page, cell
/// shading); images in the package; text boxes (as paragraphs after their anchor); the page size
/// and margins of the last section; and the default header and footer text, in which the PAGE and
/// NUMPAGES fields become the page number and the number of pages. Hyperlinks are kept as text.
/// The package is read with size, entry-count and compression-ratio limits, and its XML with DTDs
/// prohibited.
/// </summary>
public static class PdfDocxConverter
{
    /// <summary>Converts a Word document and writes the PDF to <paramref name="output"/>.</summary>
    /// <exception cref="FormatException">The input is not a Word document, is damaged, or breaks a limit.</exception>
    public static PdfFlowResult Convert(Stream docx, Stream output, PdfDocxConversionOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(output);
        return ToFlowDocument(docx, options, cancellationToken).Write(output, cancellationToken);
    }

    /// <summary>Converts a Word document to the bytes of a PDF.</summary>
    /// <exception cref="FormatException">The input is not a Word document, is damaged, or breaks a limit.</exception>
    public static byte[] ToBytes(Stream docx, PdfDocxConversionOptions? options = null) => ToFlowDocument(docx, options).ToBytes();

    /// <summary>Converts a Word document to a flow document, which can be changed before it is written.</summary>
    /// <exception cref="FormatException">The input is not a Word document, is damaged, or breaks a limit.</exception>
    public static PdfFlowDocument ToFlowDocument(Stream docx, PdfDocxConversionOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(docx);
        options ??= new PdfDocxConversionOptions();
        using var package = new DocxPackageReader(docx, options);
        return new DocxConversion(package, options, cancellationToken).Run();
    }
}

/// <summary>One conversion of a Word package to a flow document.</summary>
internal sealed class DocxConversion
{
    private static readonly XNamespace W = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
    private static readonly XNamespace R = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private static readonly XNamespace Mc = "http://schemas.openxmlformats.org/markup-compatibility/2006";
    private static readonly XNamespace Wp = "http://schemas.openxmlformats.org/drawingml/2006/wordprocessingDrawing";
    private static readonly XNamespace Dc = "http://purl.org/dc/elements/1.1/";
    private static readonly XNamespace V = "urn:schemas-microsoft-com:vml";
    private static readonly XNamespace PackageRel = "http://schemas.openxmlformats.org/package/2006/relationships";
    private const int MaxTableDepth = 16;

    private readonly DocxPackageReader _package;
    private readonly PdfDocxConversionOptions _options;
    private readonly CancellationToken _cancellation;
    private readonly Dictionary<string, StyleDef> _styles = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (ParaProps P, RunProps R, int? Heading)> _resolvedParagraph = new(StringComparer.Ordinal);
    private readonly Dictionary<string, RunProps> _resolvedCharacter = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Dictionary<int, (bool Ordered, int Start)>> _abstractNums = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (string Abstract, Dictionary<int, int> Starts)> _nums = new(StringComparer.Ordinal);
    private readonly Dictionary<(string Num, int Level), int> _counters = [];
    private readonly Dictionary<string, PdfCreateImage?> _images = new(StringComparer.OrdinalIgnoreCase);
    private ParaProps _defaultP = new();
    private RunProps _defaultR = new();
    private string? _defaultParagraphStyle;
    private string _mainPart = "word/document.xml";
    private Dictionary<string, (string Type, string Target)> _rels = [];
    private double _bodyWidth;

    public DocxConversion(DocxPackageReader package, PdfDocxConversionOptions options, CancellationToken cancellation)
    {
        _package = package;
        _options = options;
        _cancellation = cancellation;
    }

    private sealed record RunProps(bool? Bold = null, bool? Italic = null, bool? Underline = null, bool? Strike = null,
        PdfFlowColor? Color = null, double? Size = null, string? Font = null, string? VertAlign = null, bool? Hidden = null)
    {
        public RunProps Over(RunProps? o) => o == null ? this : new(o.Bold ?? Bold, o.Italic ?? Italic, o.Underline ?? Underline, o.Strike ?? Strike,
            o.Color ?? Color, o.Size ?? Size, o.Font ?? Font, o.VertAlign ?? VertAlign, o.Hidden ?? Hidden);
    }

    private sealed record ParaProps(PdfFlowAlignment? Alignment = null, double? Before = null, double? After = null, double? Line = null, string? LineRule = null,
        double? Left = null, double? Right = null, double? FirstLine = null, bool? KeepNext = null, bool? PageBreakBefore = null,
        string? NumId = null, int? Level = null, int? OutlineLevel = null)
    {
        public ParaProps Over(ParaProps? o) => o == null ? this : new(o.Alignment ?? Alignment, o.Before ?? Before, o.After ?? After, o.Line ?? Line,
            o.Line != null ? o.LineRule : LineRule, o.Left ?? Left, o.Right ?? Right, o.FirstLine ?? FirstLine, o.KeepNext ?? KeepNext,
            o.PageBreakBefore ?? PageBreakBefore, o.NumId ?? NumId, o.Level ?? Level, o.OutlineLevel ?? OutlineLevel);
    }

    private sealed record StyleDef(string Id, string Type, string? BasedOn, string? Name, ParaProps P, RunProps R);

    public PdfFlowDocument Run()
    {
        _mainPart = MainPart();
        var document = _package.Xml(_mainPart)?.Root ?? throw new FormatException("The package has no main document part.");
        var body = document.Element(W + "body") ?? throw new FormatException("The main document part is not a WordprocessingML document.");
        _rels = _package.Relationships(_mainPart);
        ReadStyles();
        ReadNumbering();

        // Page setup from the last section.
        var sect = body.Elements(W + "sectPr").LastOrDefault();
        var pgSz = sect?.Element(W + "pgSz");
        var pgMar = sect?.Element(W + "pgMar");
        double width = Twips(pgSz, "w") is double pw and > 72 and < 14400 ? pw : 595.276;
        double height = Twips(pgSz, "h") is double ph and > 72 and < 14400 ? ph : 841.89;
        var margins = new PdfFlowMargins(
            Math.Abs(Twips(pgMar, "left") ?? 72), Math.Abs(Twips(pgMar, "top") ?? 72),
            Math.Abs(Twips(pgMar, "right") ?? 72), Math.Abs(Twips(pgMar, "bottom") ?? 72));
        if (margins.Left + margins.Right > width - 36 || margins.Top + margins.Bottom > height - 36) margins = PdfFlowMargins.Uniform(36);
        _bodyWidth = width - margins.Left - margins.Right;

        var blocks = new List<PdfFlowBlock>();
        Container(body.Elements(), blocks, 0);
        while (blocks.Count > 0 && blocks[^1] is PdfFlowPageBreak) blocks.RemoveAt(blocks.Count - 1);

        PdfFlowParagraph? header = null, footer = null;
        if (_options.IncludeHeaderAndFooter && sect != null)
        {
            header = HeaderFooter(sect, "headerReference");
            footer = HeaderFooter(sect, "footerReference");
        }
        double distance = Math.Clamp(Math.Min(Twips(pgMar, "header") ?? 36, Twips(pgMar, "footer") ?? 36), 6, 144);

        return new PdfFlowDocument
        {
            PageWidth = width,
            PageHeight = height,
            Margins = margins,
            DefaultStyle = Style(_defaultR),
            Blocks = blocks,
            Header = header,
            Footer = footer,
            HeaderFooterDistance = distance,
            Fonts = _options.Fonts,
            Info = _options.Info ?? CoreInfo(),
        };
    }

    private string MainPart()
    {
        var rels = _package.Xml("_rels/.rels")?.Root;
        if (rels != null)
            foreach (var r in rels.Elements(PackageRel + "Relationship"))
                if (((string?)r.Attribute("Type"))?.EndsWith("/officeDocument", StringComparison.Ordinal) == true && (string?)r.Attribute("Target") is { } t)
                    return DocxPackageReader.Resolve("", t);
        return "word/document.xml";
    }

    private PdfCreateInfo? CoreInfo()
    {
        var core = _package.Xml("docProps/core.xml")?.Root;
        if (core == null) return null;
        string? title = Trimmed(core.Element(Dc + "title")?.Value), author = Trimmed(core.Element(Dc + "creator")?.Value), subject = Trimmed(core.Element(Dc + "subject")?.Value);
        return title == null && author == null && subject == null ? null : new PdfCreateInfo { Title = title, Author = author, Subject = subject };
        static string? Trimmed(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
    }

    // ---------------------------------------------------------------- styles and numbering

    private void ReadStyles()
    {
        string path = _rels.Values.FirstOrDefault(r => r.Type.EndsWith("/styles", StringComparison.Ordinal)).Target ?? "word/styles.xml";
        var root = _package.Xml(path)?.Root;
        if (root == null) return;
        var defaults = root.Element(W + "docDefaults");
        _defaultR = RunPr(defaults?.Element(W + "rPrDefault")?.Element(W + "rPr"));
        _defaultP = ParaPr(defaults?.Element(W + "pPrDefault")?.Element(W + "pPr"));
        foreach (var s in root.Elements(W + "style"))
        {
            string? id = Val(s, "styleId");
            if (id == null) continue;
            string type = Val(s, "type") ?? "paragraph";
            _styles.TryAdd(id, new StyleDef(id, type, Val(s.Element(W + "basedOn")), Val(s.Element(W + "name")), ParaPr(s.Element(W + "pPr")), RunPr(s.Element(W + "rPr"))));
            if (type == "paragraph" && OnOff(s.Attribute(W + "default")?.Value) == true) _defaultParagraphStyle ??= id;
        }
    }

    private (ParaProps P, RunProps R, int? Heading) ParagraphStyle(string? id)
    {
        id ??= _defaultParagraphStyle;
        if (id == null) return (new ParaProps(), new RunProps(), null);
        if (_resolvedParagraph.TryGetValue(id, out var cached)) return cached;
        var chain = Chain(id);
        var p = new ParaProps();
        var r = new RunProps();
        int? heading = null;
        foreach (var s in chain)
        {
            p = p.Over(s.P);
            r = r.Over(s.R);
            heading = HeadingLevel(s) ?? heading;
        }
        if (heading == null && p.OutlineLevel is >= 0 and <= 5) heading = p.OutlineLevel + 1;
        return _resolvedParagraph[id] = (p, r, heading);
    }

    private RunProps CharacterStyle(string? id)
    {
        if (id == null) return new RunProps();
        if (_resolvedCharacter.TryGetValue(id, out var cached)) return cached;
        var r = new RunProps();
        foreach (var s in Chain(id)) r = r.Over(s.R);
        return _resolvedCharacter[id] = r;
    }

    /// <summary>The style and the styles it is based on, the base first.</summary>
    private List<StyleDef> Chain(string id)
    {
        var chain = new List<StyleDef>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        string? cur = id;
        while (cur != null && seen.Add(cur) && chain.Count < 32 && _styles.TryGetValue(cur, out var s))
        {
            chain.Add(s);
            cur = s.BasedOn;
        }
        chain.Reverse();
        return chain;
    }

    private static int? HeadingLevel(StyleDef s)
    {
        foreach (string? name in new[] { s.Name, s.Id })
        {
            if (name == null) continue;
            string n = name.Replace(" ", "", StringComparison.Ordinal);
            if (n.Length == 8 && n.StartsWith("heading", StringComparison.OrdinalIgnoreCase) && n[7] is >= '1' and <= '6') return n[7] - '0';
        }
        return null;
    }

    private void ReadNumbering()
    {
        string? path = _rels.Values.FirstOrDefault(r => r.Type.EndsWith("/numbering", StringComparison.Ordinal)).Target;
        var root = path == null ? null : _package.Xml(path)?.Root;
        if (root == null) return;
        foreach (var a in root.Elements(W + "abstractNum"))
        {
            string? id = Val(a, "abstractNumId");
            if (id == null) continue;
            var levels = new Dictionary<int, (bool, int)>();
            foreach (var lvl in a.Elements(W + "lvl"))
            {
                if (!int.TryParse(Val(lvl, "ilvl"), NumberStyles.Integer, CultureInfo.InvariantCulture, out int ilvl)) continue;
                string fmt = Val(lvl.Element(W + "numFmt")) ?? "decimal";
                int start = Int(lvl.Element(W + "start")) ?? 1;
                levels[ilvl] = (fmt is not ("bullet" or "none"), start);
            }
            _abstractNums.TryAdd(id, levels);
        }
        foreach (var n in root.Elements(W + "num"))
        {
            string? id = Val(n, "numId"), abs = Val(n.Element(W + "abstractNumId"));
            if (id == null || abs == null) continue;
            var starts = new Dictionary<int, int>();
            foreach (var o in n.Elements(W + "lvlOverride"))
                if (int.TryParse(Val(o, "ilvl"), NumberStyles.Integer, CultureInfo.InvariantCulture, out int l) && Int(o.Element(W + "startOverride")) is { } st)
                    starts[l] = st;
            _nums.TryAdd(id, (abs, starts));
        }
    }

    private (bool Ordered, int Start)? NumberingLevel(string numId, int level)
    {
        if (!_nums.TryGetValue(numId, out var num) || !_abstractNums.TryGetValue(num.Abstract, out var levels)) return null;
        var (ordered, start) = levels.TryGetValue(level, out var l) ? l : (true, 1);
        if (num.Starts.TryGetValue(level, out int s)) start = s;
        return (ordered, start);
    }

    // ---------------------------------------------------------------- body

    /// <summary>A list being built from numbered paragraphs.</summary>
    private sealed class ListNode(bool ordered, int start, int level)
    {
        public bool Ordered { get; } = ordered;
        public int Start { get; } = start;
        public int Level { get; } = level;
        public List<List<object>> Items { get; } = [];

        public PdfFlowList ToFlow(bool nested) => new(Items.Select(item =>
        {
            var content = item.Select(o => o is ListNode n ? n.ToFlow(true) : (PdfFlowBlock)o).ToList();
            if (content.Count == 0 || content[0] is not PdfFlowParagraph) content.Insert(0, new PdfFlowParagraph { SpaceAfter = 0 });
            return new PdfFlowListItem(content);
        }).ToList())
        {
            Ordered = Ordered,
            Start = Start,
            SpaceAfter = nested ? 0 : 6,
        };
    }

    private sealed class Lists(List<PdfFlowBlock> output)
    {
        private readonly List<ListNode> _stack = [];
        private string? _numId;

        public bool Open => _stack.Count > 0;

        public void Close()
        {
            if (_stack.Count > 0) output.Add(_stack[0].ToFlow(false));
            _stack.Clear();
            _numId = null;
        }

        public void Add(string numId, int level, Func<int, (bool Ordered, int Start)> levelInfo, List<object> content)
        {
            if (_stack.Count == 0 || numId != _numId)
            {
                Close();
                _numId = numId;
                var (o, s) = levelInfo(level);
                _stack.Add(new ListNode(o, s, level));
            }
            while (_stack.Count > 1 && _stack[^1].Level > level) _stack.RemoveAt(_stack.Count - 1);
            if (level > _stack[^1].Level)
            {
                var parent = _stack[^1];
                if (parent.Items.Count == 0) parent.Items.Add([]);
                var (o, s) = levelInfo(level);
                var node = new ListNode(o, s, level);
                parent.Items[^1].Add(node);
                _stack.Add(node);
            }
            _stack[^1].Items.Add(content);
        }
    }

    /// <summary>Converts body-level content (paragraphs, tables, content controls) into blocks.</summary>
    private void Container(IEnumerable<XElement> elements, List<PdfFlowBlock> output, int tableDepth)
    {
        var lists = new Lists(output);
        foreach (var e in Flatten(elements))
        {
            _cancellation.ThrowIfCancellationRequested();
            if (e.Name == W + "p")
            {
                var (blocks, numbering, sectionBreak) = Paragraph(e, tableDepth);
                if (numbering is { } n && blocks.Count > 0)
                {
                    var info = NumberingLevel(n.NumId, n.Level);
                    if (info != null)
                    {
                        int number = Counter(n.NumId, n.Level, info.Value.Start);
                        lists.Add(n.NumId, n.Level, level => level == n.Level
                            ? (info.Value.Ordered, number)
                            : NumberingLevel(n.NumId, level) is { } li ? (li.Ordered, li.Start) : (true, 1),
                            blocks.Where(b => b is not PdfFlowPageBreak).Cast<object>().ToList());
                        if (sectionBreak)
                        {
                            lists.Close();
                            output.Add(new PdfFlowPageBreak());
                        }
                        continue;
                    }
                }
                lists.Close();
                output.AddRange(blocks);
                if (sectionBreak) output.Add(new PdfFlowPageBreak());
            }
            else if (e.Name == W + "tbl")
            {
                lists.Close();
                if (tableDepth >= MaxTableDepth)
                {
                    // Too deep: the cells' content is kept, one after the other.
                    foreach (var tc in e.Descendants(W + "tc")) Container(tc.Elements(), output, tableDepth);
                    continue;
                }
                if (Table(e, tableDepth) is { } table) output.Add(table);
            }
        }
        lists.Close();
    }

    /// <summary>The number the next item at the level gets, counting on from earlier items of the same list.</summary>
    private int Counter(string numId, int level, int start)
    {
        int number = _counters.TryGetValue((numId, level), out int next) ? next : start;
        _counters[(numId, level)] = number + 1;
        foreach (var key in _counters.Keys.Where(k => k.Num == numId && k.Level > level).ToList()) _counters.Remove(key);
        return number;
    }

    /// <summary>The elements, with content controls, custom XML and markup-compatibility wrappers opened.</summary>
    private static IEnumerable<XElement> Flatten(IEnumerable<XElement> elements)
    {
        foreach (var e in elements)
        {
            if (e.Name == W + "sdt")
            {
                foreach (var x in Flatten(e.Element(W + "sdtContent")?.Elements() ?? [])) yield return x;
            }
            else if (e.Name == W + "customXml" || e.Name == W + "smartTag")
            {
                foreach (var x in Flatten(e.Elements())) yield return x;
            }
            else if (e.Name == Mc + "AlternateContent")
            {
                var chosen = e.Element(Mc + "Choice") ?? e.Element(Mc + "Fallback");
                if (chosen != null)
                    foreach (var x in Flatten(chosen.Elements())) yield return x;
            }
            else yield return e;
        }
    }

    /// <summary>Collects a paragraph's runs, splitting it where an image, a text box or a page break comes.</summary>
    private sealed class Emitter(Func<List<PdfFlowRun>, PdfFlowParagraph> make)
    {
        private readonly List<PdfFlowRun> _runs = [];
        public List<PdfFlowBlock> Blocks { get; } = [];
        public bool HadText { get; private set; }

        public void Text(string text, PdfFlowStyle style)
        {
            if (text.Length == 0) return;
            HadText = true;
            if (_runs.Count > 0 && _runs[^1].Style == style) _runs[^1] = _runs[^1] with { Text = _runs[^1].Text + text };
            else _runs.Add(new PdfFlowRun(text, style));
        }

        public void Block(PdfFlowBlock block)
        {
            Flush();
            Blocks.Add(block);
        }

        public void Flush()
        {
            if (_runs.Count > 0) Blocks.Add(make([.. _runs]));
            _runs.Clear();
        }

        public List<PdfFlowRun> Runs => _runs;
    }

    private (List<PdfFlowBlock> Blocks, (string NumId, int Level)? Numbering, bool SectionBreak) Paragraph(XElement p, int tableDepth)
    {
        var pPr = p.Element(W + "pPr");
        var (styleP, styleR, heading) = ParagraphStyle(Val(pPr?.Element(W + "pStyle")));
        var props = _defaultP.Over(styleP).Over(ParaPr(pPr));
        var runBase = _defaultR.Over(styleR);
        var markStyle = Style(runBase.Over(RunPr(pPr?.Element(W + "rPr"))));
        if (heading == null && ParaPr(pPr).OutlineLevel is >= 0 and <= 5 and var ol) heading = ol + 1;

        (string, int)? numbering = null;
        if (props.NumId is { } numId && numId != "0") numbering = (numId, Math.Clamp(props.Level ?? 0, 0, 8));

        double before = props.Before ?? 0, after = props.After ?? 0;
        double left = numbering != null ? 0 : Math.Max(0, props.Left ?? 0), right = Math.Max(0, props.Right ?? 0);
        double first = numbering != null ? 0 : Math.Max(-left, props.FirstLine ?? 0);
        double lineSpacing = props.LineRule switch
        {
            "exact" or "atLeast" when props.Line is { } pts => Math.Clamp(pts / 20 / Math.Max(1, markStyle.FontSize), 0.5, 10),
            _ when props.Line is { } l => Math.Clamp(1.2 * l / 240, 0.5, 10),
            _ => 1.2,
        };
        var alignment = props.Alignment ?? PdfFlowAlignment.Left;
        bool keepNext = props.KeepNext == true;
        PdfFlowParagraph Make(List<PdfFlowRun> runs)
        {
            PdfFlowParagraph paragraph = heading is { } level
                ? new PdfFlowHeading(level, runs) { Style = markStyle }
                : new PdfFlowParagraph(runs) { Style = markStyle };
            return paragraph with
            {
                Alignment = alignment,
                SpaceBefore = before,
                SpaceAfter = after,
                LeftIndent = left,
                RightIndent = right,
                FirstLineIndent = first,
                LineSpacing = lineSpacing,
                KeepWithNext = keepNext || paragraph is PdfFlowHeading,
            };
        }

        var emitter = new Emitter(Make);
        var fields = new Stack<Field>();
        Inline(p.Elements().Where(e => e.Name != W + "pPr"), runBase, emitter, fields, false, tableDepth);
        emitter.Flush();

        var blocks = emitter.Blocks;
        if (blocks.Count == 0 || (!emitter.HadText && blocks.All(b => b is PdfFlowPageBreak)))
        {
            // An empty paragraph keeps its height, as a blank line.
            int breaks = blocks.Count;
            blocks.Clear();
            for (int k = 0; k < breaks; k++) blocks.Add(new PdfFlowPageBreak());
            if (breaks == 0 || numbering != null)
            {
                if (numbering != null) blocks.Insert(0, Make([new PdfFlowRun(" ", markStyle)]));
                else blocks.Add(new PdfFlowSpacer(markStyle.FontSize * lineSpacing + before + after));
            }
        }
        if (props.PageBreakBefore == true) blocks.Insert(0, new PdfFlowPageBreak());

        var sectPr = pPr?.Element(W + "sectPr");
        bool sectionBreak = sectPr != null && Val(sectPr.Element(W + "type")) is not "continuous";
        return (blocks, numbering, sectionBreak);
    }

    private sealed class Field
    {
        public string Instruction = "";
        public bool Separated;
        public bool Replaced;
    }

    /// <summary>Walks inline content: runs, hyperlinks, insertions, simple and complex fields.</summary>
    private void Inline(IEnumerable<XElement> elements, RunProps runBase, Emitter emit, Stack<Field> fields, bool headerFooter, int tableDepth)
    {
        foreach (var e in elements)
        {
            if (e.Name.Namespace == Mc && e.Name.LocalName == "AlternateContent")
            {
                var chosen = e.Element(Mc + "Choice") ?? e.Element(Mc + "Fallback");
                if (chosen != null) Inline(chosen.Elements(), runBase, emit, fields, headerFooter, tableDepth);
                continue;
            }
            if (e.Name.Namespace != W) continue;
            switch (e.Name.LocalName)
            {
                case "r":
                    RunContent(e, runBase, emit, fields, headerFooter, tableDepth);
                    break;
                case "hyperlink" or "smartTag" or "customXml" or "ins" or "moveTo" or "bdo" or "dir":
                    Inline(e.Elements(), runBase, emit, fields, headerFooter, tableDepth);
                    break;
                case "sdt":
                    Inline(e.Element(W + "sdtContent")?.Elements() ?? [], runBase, emit, fields, headerFooter, tableDepth);
                    break;
                case "fldSimple":
                {
                    string instr = Val(e, "instr") ?? "";
                    if (headerFooter && PageToken(instr) is { } token)
                    {
                        var firstRun = e.Element(W + "r");
                        emit.Text(token, Style(runBase.Over(CharacterStyle(Val(firstRun?.Element(W + "rPr")?.Element(W + "rStyle")))).Over(RunPr(firstRun?.Element(W + "rPr")))));
                    }
                    else Inline(e.Elements(), runBase, emit, fields, headerFooter, tableDepth);
                    break;
                }
            }
        }
    }

    private static string? PageToken(string instruction)
    {
        string word = instruction.Trim().Split((char[]?)null, 2, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.ToUpperInvariant() ?? "";
        return word switch
        {
            "PAGE" => "{page}",
            "NUMPAGES" or "SECTIONPAGES" => "{pages}",
            _ => null,
        };
    }

    private void RunContent(XElement r, RunProps runBase, Emitter emit, Stack<Field> fields, bool headerFooter, int tableDepth)
    {
        var rPr = r.Element(W + "rPr");
        var props = runBase.Over(CharacterStyle(Val(rPr?.Element(W + "rStyle")))).Over(RunPr(rPr));
        if (props.Hidden == true) return;
        var style = Style(props);
        bool Suppressed() => fields.Any(f => !f.Separated || f.Replaced);
        foreach (var c in r.Elements())
        {
            if (c.Name.Namespace == Mc && c.Name.LocalName == "AlternateContent")
            {
                var chosen = c.Element(Mc + "Choice") ?? c.Element(Mc + "Fallback");
                if (chosen != null) RunContent(new XElement(W + "r", rPr, chosen.Elements()), runBase, emit, fields, headerFooter, tableDepth);
                continue;
            }
            if (c.Name.Namespace != W) continue;
            switch (c.Name.LocalName)
            {
                case "t":
                    if (!Suppressed()) emit.Text(c.Value, style);
                    break;
                case "tab" or "ptab":
                    if (!Suppressed()) emit.Text("\t", style);
                    break;
                case "br":
                    if (Suppressed()) break;
                    if (Val(c, "type") == "page" && !headerFooter) emit.Block(new PdfFlowPageBreak());
                    else emit.Text("\n", style);
                    break;
                case "cr":
                    if (!Suppressed()) emit.Text("\n", style);
                    break;
                case "noBreakHyphen":
                    if (!Suppressed()) emit.Text("-", style);
                    break;
                case "sym":
                    if (!Suppressed() && int.TryParse(Val(c, "char"), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int code) && code is > 0x1F and < 0xF000 and not (>= 0xD800 and <= 0xDFFF))
                        emit.Text(char.ConvertFromUtf32(code), style);
                    break;
                case "fldChar":
                    switch (Val(c, "fldCharType"))
                    {
                        case "begin":
                            fields.Push(new Field());
                            break;
                        case "separate" when fields.Count > 0:
                        {
                            var f = fields.Peek();
                            f.Separated = true;
                            if (headerFooter && PageToken(f.Instruction) is { } token)
                            {
                                emit.Text(token, style);
                                f.Replaced = true;
                            }
                            break;
                        }
                        case "end" when fields.Count > 0:
                        {
                            var f = fields.Pop();
                            if (headerFooter && !f.Separated && PageToken(f.Instruction) is { } token) emit.Text(token, style);
                            break;
                        }
                    }
                    break;
                case "instrText":
                    if (fields.Count > 0) fields.Peek().Instruction += c.Value;
                    break;
                case "drawing":
                    if (!headerFooter && !Suppressed()) Drawing(c, emit, tableDepth);
                    break;
                case "pict" or "object":
                    if (!headerFooter && !Suppressed()) Vml(c, emit, tableDepth);
                    break;
            }
        }
    }

    private void Drawing(XElement drawing, Emitter emit, int tableDepth)
    {
        foreach (var frame in drawing.Elements().Where(x => x.Name == Wp + "inline" || x.Name == Wp + "anchor"))
        {
            var extent = frame.Element(Wp + "extent");
            double? width = long.TryParse((string?)extent?.Attribute("cx"), NumberStyles.Integer, CultureInfo.InvariantCulture, out long cx) && cx > 0 ? cx / 12700.0 : null;
            var blip = frame.Descendants().FirstOrDefault(x => x.Name.LocalName == "blip");
            if (blip != null && (string?)blip.Attribute(R + "embed") is { } id && ImageFor(id) is { } image)
            {
                bool anchored = frame.Name == Wp + "anchor";
                emit.Block(new PdfFlowImage(image) { Width = width, SpaceAfter = anchored ? 6 : 0 });
            }
            foreach (var box in frame.Descendants(W + "txbxContent"))
            {
                var inner = new List<PdfFlowBlock>();
                Container(box.Elements(), inner, tableDepth + 1);
                foreach (var b in inner) emit.Block(b);
            }
        }
    }

    private void Vml(XElement pict, Emitter emit, int tableDepth)
    {
        foreach (var data in pict.Descendants(V + "imagedata"))
            if ((string?)data.Attribute(R + "id") is { } id && ImageFor(id) is { } image)
                emit.Block(new PdfFlowImage(image));
        foreach (var box in pict.Descendants(W + "txbxContent"))
        {
            var inner = new List<PdfFlowBlock>();
            Container(box.Elements(), inner, tableDepth + 1);
            foreach (var b in inner) emit.Block(b);
        }
    }

    private PdfCreateImage? ImageFor(string relationshipId)
    {
        if (!_rels.TryGetValue(relationshipId, out var rel)) return null;
        if (_images.TryGetValue(rel.Target, out var cached)) return cached;
        var bytes = _package.Read(rel.Target);
        return _images[rel.Target] = bytes == null ? null : FlowImageDecoder.Decode(bytes);
    }

    // ---------------------------------------------------------------- tables

    private PdfFlowTable? Table(XElement tbl, int tableDepth)
    {
        var tblPr = tbl.Element(W + "tblPr");
        var grid = tbl.Element(W + "tblGrid")?.Elements(W + "gridCol").Select(g => Twips(g, "w") ?? 0).ToList() ?? [];
        var rows = new List<PdfFlowRow>();
        int headerRows = 0;
        bool headerRun = true;
        foreach (var tr in Flatten(tbl.Elements()).Where(x => x.Name == W + "tr"))
        {
            var trPr = tr.Element(W + "trPr");
            var cells = new List<PdfFlowCell>();
            if (Int(trPr?.Element(W + "gridBefore")) is int before and > 0 and < 1000)
                cells.Add(new PdfFlowCell([new PdfFlowParagraph { SpaceAfter = 0 }]) { ColumnSpan = before });
            foreach (var tc in Flatten(tr.Elements()).Where(x => x.Name == W + "tc"))
            {
                var tcPr = tc.Element(W + "tcPr");
                int span = Math.Clamp(Int(tcPr?.Element(W + "gridSpan")) ?? 1, 1, 1000);
                var vMerge = tcPr?.Element(W + "vMerge");
                bool continuation = vMerge != null && Val(vMerge) is null or "continue";
                var content = new List<PdfFlowBlock>();
                if (!continuation) Container(tc.Elements().Where(x => x.Name != W + "tcPr"), content, tableDepth + 1);
                while (content.Count > 0 && content[^1] is PdfFlowPageBreak) content.RemoveAt(content.Count - 1);
                content.RemoveAll(b => b is PdfFlowPageBreak);
                if (content.Count == 0) content.Add(new PdfFlowParagraph { SpaceAfter = 0 });
                var shade = tcPr?.Element(W + "shd");
                string? fill = (string?)shade?.Attribute(W + "fill");
                cells.Add(new PdfFlowCell(content)
                {
                    ColumnSpan = span,
                    Background = fill is null or "auto" ? null : PdfFlowColor.FromHex(fill),
                });
            }
            if (Int(trPr?.Element(W + "gridAfter")) is int after and > 0 and < 1000)
                cells.Add(new PdfFlowCell([new PdfFlowParagraph { SpaceAfter = 0 }]) { ColumnSpan = after });
            if (cells.Count == 0) continue;
            rows.Add(new PdfFlowRow(cells));
            bool isHeader = OnOff(trPr?.Element(W + "tblHeader")) == true;
            if (headerRun && isHeader) headerRows++;
            else headerRun = false;
        }
        if (rows.Count == 0) return null;
        int columns = rows.Max(r => r.Cells.Sum(c => c.ColumnSpan));
        for (int i = 0; i < rows.Count; i++)
        {
            int have = rows[i].Cells.Sum(c => c.ColumnSpan);
            if (have < columns)
                rows[i] = rows[i] with { Cells = [.. rows[i].Cells, new PdfFlowCell([new PdfFlowParagraph { SpaceAfter = 0 }]) { ColumnSpan = columns - have }] };
        }
        IReadOnlyList<PdfFlowColumn> widths = [];
        if (grid.Count == columns && grid.All(g => g > 0))
        {
            double total = grid.Sum();
            widths = tableDepth == 0 && total <= _bodyWidth + 1
                ? grid.Select(PdfFlowColumn.Points).ToList()
                : grid.Select(g => PdfFlowColumn.Share(g)).ToList();
        }
        var borders = tblPr?.Element(W + "tblBorders");
        bool noBorders = borders != null && borders.Elements().Any() && borders.Elements().All(b => Val(b) is "nil" or "none");
        return new PdfFlowTable(rows)
        {
            Columns = widths,
            HeaderRows = Math.Min(headerRows, rows.Count),
            BorderWidth = noBorders ? 0 : 0.5,
            SpaceAfter = 6,
        };
    }

    // ---------------------------------------------------------------- header and footer

    private PdfFlowParagraph? HeaderFooter(XElement sectPr, string reference)
    {
        var refs = sectPr.Elements(W + reference).ToList();
        var chosen = refs.FirstOrDefault(r => Val(r, "type") is null or "default");
        if (chosen == null || (string?)chosen.Attribute(R + "id") is not { } id || !_rels.TryGetValue(id, out var rel)) return null;
        var root = _package.Xml(rel.Target)?.Root;
        if (root == null) return null;
        var runs = new List<PdfFlowRun>();
        PdfFlowAlignment? alignment = null;
        PdfFlowStyle? firstStyle = null;
        foreach (var p in root.Descendants(W + "p"))
        {
            if (p.Ancestors(W + "txbxContent").Any()) continue;
            var pPr = p.Element(W + "pPr");
            var (styleP, styleR, _) = ParagraphStyle(Val(pPr?.Element(W + "pStyle")));
            var props = _defaultP.Over(styleP).Over(ParaPr(pPr));
            var emitter = new Emitter(r => new PdfFlowParagraph(r));
            Inline(p.Elements().Where(e => e.Name != W + "pPr"), _defaultR.Over(styleR), emitter, new Stack<Field>(), true, 0);
            var paragraphRuns = emitter.Runs.ToList();
            if (paragraphRuns.All(r => string.IsNullOrWhiteSpace(r.Text))) continue;
            if (runs.Count > 0) runs.Add(new PdfFlowRun("\n", paragraphRuns[0].Style));
            runs.AddRange(paragraphRuns);
            alignment ??= props.Alignment;
            firstStyle ??= paragraphRuns[0].Style;
        }
        if (runs.Count == 0) return null;
        return new PdfFlowParagraph(runs) { Alignment = alignment ?? PdfFlowAlignment.Left, SpaceAfter = 0, Style = firstStyle };
    }

    // ---------------------------------------------------------------- properties

    private PdfFlowStyle Style(RunProps p)
    {
        var d = _options.DefaultStyle;
        double size = Math.Clamp(p.Size ?? d.FontSize, 1, 1638);
        if (p.VertAlign is "superscript" or "subscript") size = Math.Max(1, size * 0.65);
        return new PdfFlowStyle
        {
            FontFamily = p.Font != null ? HtmlCss.FontFamily(p.Font) ?? d.FontFamily : d.FontFamily,
            FontSize = size,
            Bold = p.Bold ?? d.Bold,
            Italic = p.Italic ?? d.Italic,
            Underline = p.Underline ?? d.Underline,
            Strikethrough = p.Strike ?? d.Strikethrough,
            Color = p.Color ?? d.Color,
        };
    }

    private static RunProps RunPr(XElement? rPr)
    {
        if (rPr == null) return new RunProps();
        string? underline = Val(rPr.Element(W + "u"));
        var u = rPr.Element(W + "u");
        bool? strike = OnOff(rPr.Element(W + "strike"));
        if (OnOff(rPr.Element(W + "dstrike")) == true) strike = true;
        string? color = Val(rPr.Element(W + "color"));
        var fonts = rPr.Element(W + "rFonts");
        string? font = (string?)fonts?.Attribute(W + "ascii") ?? (string?)fonts?.Attribute(W + "hAnsi") ?? (string?)fonts?.Attribute(W + "cs");
        return new RunProps(
            Bold: OnOff(rPr.Element(W + "b")),
            Italic: OnOff(rPr.Element(W + "i")),
            Underline: u == null ? null : underline is not ("none" or "0" or "false"),
            Strike: strike,
            Color: color == null ? null : color == "auto" ? PdfFlowColor.Black : PdfFlowColor.FromHex(color),
            Size: double.TryParse(Val(rPr.Element(W + "sz")), NumberStyles.Float, CultureInfo.InvariantCulture, out double hp) && hp > 0 ? hp / 2 : null,
            Font: font,
            VertAlign: Val(rPr.Element(W + "vertAlign")),
            Hidden: OnOff(rPr.Element(W + "vanish")));
    }

    private static ParaProps ParaPr(XElement? pPr)
    {
        if (pPr == null) return new ParaProps();
        var spacing = pPr.Element(W + "spacing");
        var ind = pPr.Element(W + "ind");
        double? firstLine = Twips(ind, "firstLine");
        if (Twips(ind, "hanging") is { } hanging) firstLine = -hanging;
        var numPr = pPr.Element(W + "numPr");
        return new ParaProps(
            Alignment: Val(pPr.Element(W + "jc")) switch
            {
                "left" or "start" => PdfFlowAlignment.Left,
                "center" => PdfFlowAlignment.Center,
                "right" or "end" => PdfFlowAlignment.Right,
                "both" or "distribute" or "justify" or "mediumKashida" or "highKashida" or "lowKashida" or "thaiDistribute" => PdfFlowAlignment.Justify,
                _ => null,
            },
            Before: Twips(spacing, "before"),
            After: Twips(spacing, "after"),
            Line: double.TryParse((string?)spacing?.Attribute(W + "line"), NumberStyles.Float, CultureInfo.InvariantCulture, out double line) && line > 0 ? line : null,
            LineRule: (string?)spacing?.Attribute(W + "lineRule"),
            Left: Twips(ind, "left") ?? Twips(ind, "start"),
            Right: Twips(ind, "right") ?? Twips(ind, "end"),
            FirstLine: firstLine,
            KeepNext: OnOff(pPr.Element(W + "keepNext")),
            PageBreakBefore: OnOff(pPr.Element(W + "pageBreakBefore")),
            NumId: Val(numPr?.Element(W + "numId")),
            Level: Int(numPr?.Element(W + "ilvl")),
            OutlineLevel: Int(pPr.Element(W + "outlineLvl")));
    }

    private static string? Val(XElement? e, string name = "val") => (string?)e?.Attribute(W + name);

    private static int? Int(XElement? e) =>
        int.TryParse(Val(e), NumberStyles.Integer, CultureInfo.InvariantCulture, out int v) ? v : null;

    /// <summary>A twips (1/20 point) attribute in points.</summary>
    private static double? Twips(XElement? e, string name) =>
        double.TryParse((string?)e?.Attribute(W + name), NumberStyles.Float, CultureInfo.InvariantCulture, out double v) && double.IsFinite(v) ? v / 20 : null;

    private static bool? OnOff(XElement? e) => e == null ? null : OnOff(Val(e) ?? "true");

    private static bool? OnOff(string? value) => value switch
    {
        null => null,
        "0" or "false" or "off" or "none" => false,
        _ => true,
    };
}
