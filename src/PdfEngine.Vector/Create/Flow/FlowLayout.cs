using System.Globalization;
using System.Text;
using PdfEngine.Vector.Objects;

namespace PdfEngine.Vector.Create;

/// <summary>A page being drawn: its content stream and the resources it names.</summary>
internal sealed class FlowCanvas
{
    private readonly FlowFonts _fonts;
    private readonly Func<PdfCreateImage, int> _image;

    public FlowCanvas(FlowFonts fonts, double pageHeight, Func<PdfCreateImage, int> image)
    {
        _fonts = fonts;
        PageHeight = pageHeight;
        _image = image;
    }

    public StringBuilder Content { get; } = new();
    public double PageHeight { get; }
    public SortedSet<int> Fonts { get; } = [];
    public Dictionary<string, int> Images { get; } = new();

    /// <summary>The PDF y of a distance from the page top.</summary>
    public double Y(double top) => PageHeight - top;

    public string Font(int font)
    {
        Fonts.Add(font);
        _fonts.Use(font);
        return _fonts.ResourceName(font);
    }

    public string Image(PdfCreateImage image)
    {
        int number = _image(image);
        string name = "Im" + number.ToString(CultureInfo.InvariantCulture);
        Images[name] = number;
        return name;
    }

    public FlowCanvas Fill(PdfFlowColor c) { Content.Append(F(c.R)).Append(' ').Append(F(c.G)).Append(' ').Append(F(c.B)).Append(" rg\n"); return this; }
    public FlowCanvas Stroke(PdfFlowColor c) { Content.Append(F(c.R)).Append(' ').Append(F(c.G)).Append(' ').Append(F(c.B)).Append(" RG\n"); return this; }

    /// <summary>A filled rectangle; top and height measured down from the page top.</summary>
    public void FillRect(double x, double top, double width, double height, PdfFlowColor color)
    {
        Content.Append("q\n");
        Fill(color);
        Content.Append(F(x)).Append(' ').Append(F(Y(top + height))).Append(' ').Append(F(width)).Append(' ').Append(F(height)).Append(" re f\nQ\n");
    }

    public void StrokeRect(double x, double top, double width, double height, double lineWidth, PdfFlowColor color)
    {
        Content.Append("q\n");
        Stroke(color);
        Content.Append(F(lineWidth)).Append(" w\n").Append(F(x)).Append(' ').Append(F(Y(top + height))).Append(' ').Append(F(width)).Append(' ').Append(F(height)).Append(" re S\nQ\n");
    }

    public static string F(double v) => PdfObjectWriter.FormatReal(Math.Round(v, 3));
}

/// <summary>
/// A horizontal slice of laid-out content: a line of text, an image, a table row, a gap. Pages are
/// filled with slices from the top; a slice that does not fit goes to the next page.
/// </summary>
internal abstract class FlowSlice
{
    public double Height { get; protected set; }

    /// <summary>The distance from the slice's top to its first baseline (for list markers).</summary>
    public virtual double FirstBaseline => Height;

    /// <summary>Starts a new page.</summary>
    public virtual bool IsPageBreak => false;

    /// <summary>Dropped when it would be the first thing on a page (space between blocks).</summary>
    public bool Discardable { get; init; }

    /// <summary>Kept on the same page as the next slice.</summary>
    public bool KeepWithNext { get; set; }

    /// <summary>The header rows to draw above this slice when it starts a page (a continued table).</summary>
    public IReadOnlyList<FlowSlice>? RepeatHeader { get; set; }

    /// <summary>The heading this slice starts: its outline entry.</summary>
    public (string Title, int Level)? Bookmark { get; set; }

    public abstract void Draw(FlowCanvas canvas, double x, double top);

    /// <summary>The part that fits in <paramref name="height"/> and the rest, or null when it cannot be split.</summary>
    public virtual (FlowSlice First, FlowSlice Remainder)? Split(double height) => null;
}

internal sealed class GapSlice : FlowSlice
{
    public GapSlice(double height) => Height = Math.Max(0, height);
    public override void Draw(FlowCanvas canvas, double x, double top) { }
}

internal sealed class PageBreakSlice : FlowSlice
{
    public override bool IsPageBreak => true;
    public override void Draw(FlowCanvas canvas, double x, double top) { }
}

/// <summary>A slice moved right (a list item, an indented block).</summary>
internal sealed class OffsetSlice : FlowSlice
{
    private readonly FlowSlice _inner;
    private readonly double _dx;
    private readonly Action<FlowCanvas, double, double>? _marker;

    public OffsetSlice(FlowSlice inner, double dx, Action<FlowCanvas, double, double>? marker = null)
    {
        _inner = inner;
        _dx = dx;
        _marker = marker;
        Height = inner.Height;
        KeepWithNext = inner.KeepWithNext;
        Bookmark = inner.Bookmark;
        RepeatHeader = inner.RepeatHeader is { } header ? header.Select(h => (FlowSlice)new OffsetSlice(h, dx)).ToList() : null;
    }

    public override double FirstBaseline => _inner.FirstBaseline;
    public override bool IsPageBreak => _inner.IsPageBreak;

    public override void Draw(FlowCanvas canvas, double x, double top)
    {
        _marker?.Invoke(canvas, x, top + _inner.FirstBaseline);
        _inner.Draw(canvas, x + _dx, top);
    }

    public override (FlowSlice First, FlowSlice Remainder)? Split(double height) =>
        _inner.Split(height) is { } parts ? (new OffsetSlice(parts.First, _dx, _marker), new OffsetSlice(parts.Remainder, _dx)) : null;
}

/// <summary>One line of a paragraph.</summary>
internal sealed class LineSlice : FlowSlice
{
    public readonly record struct Item(FlowGlyph Glyph, PdfFlowStyle Style, bool Space, double X);

    private readonly FlowFonts _fonts;
    private readonly List<Item> _items;
    private readonly double _baseline;

    public LineSlice(FlowFonts fonts, List<Item> items, double height, double baseline)
    {
        _fonts = fonts;
        _items = items;
        Height = height;
        _baseline = baseline;
    }

    public override double FirstBaseline => _baseline;

    public override void Draw(FlowCanvas canvas, double x, double top)
    {
        if (_items.Count == 0) return;
        var c = canvas.Content;
        double y = canvas.Y(top + _baseline);
        c.Append("BT\n");
        int font = -1;
        double size = -1;
        PdfFlowColor? color = null;
        var run = new StringBuilder();
        double runEnd = double.NaN;
        void EndRun()
        {
            if (run.Length > 0) c.Append('<').Append(run).Append("> Tj\n");
            run.Clear();
        }
        foreach (var item in _items)
        {
            bool fontChange = item.Glyph.Font != font || item.Style.FontSize != size;
            bool colorChange = color != item.Style.Color;
            bool moved = double.IsNaN(runEnd) || Math.Abs(item.X - runEnd) > 0.001;
            if (fontChange || colorChange || moved)
            {
                EndRun();
                if (fontChange)
                {
                    c.Append('/').Append(canvas.Font(item.Glyph.Font)).Append(' ').Append(FlowCanvas.F(item.Style.FontSize)).Append(" Tf\n");
                    font = item.Glyph.Font;
                    size = item.Style.FontSize;
                }
                if (colorChange)
                {
                    canvas.Fill(item.Style.Color);
                    color = item.Style.Color;
                }
                if (moved) c.Append("1 0 0 1 ").Append(FlowCanvas.F(x + item.X)).Append(' ').Append(FlowCanvas.F(y)).Append(" Tm\n");
            }
            foreach (byte b in item.Glyph.Code) run.Append(b.ToString("X2", CultureInfo.InvariantCulture));
            runEnd = item.X + item.Glyph.Advance * item.Style.FontSize / 1000;
        }
        EndRun();
        c.Append("ET\n");

        // Underlines and strikethroughs, one segment per run of glyphs that have them.
        foreach (bool strike in new[] { false, true })
        {
            int i = 0;
            while (i < _items.Count)
            {
                var s = _items[i].Style;
                if (!(strike ? s.Strikethrough : s.Underline)) { i++; continue; }
                int j = i;
                double size2 = 0;
                while (j < _items.Count && (strike ? _items[j].Style.Strikethrough : _items[j].Style.Underline) && _items[j].Style.Color == s.Color)
                {
                    size2 = Math.Max(size2, _items[j].Style.FontSize);
                    j++;
                }
                // Trailing spaces are not underlined.
                int last = j - 1;
                while (last > i && _items[last].Space) last--;
                double x0 = x + _items[i].X, x1 = x + _items[last].X + _items[last].Glyph.Advance * _items[last].Style.FontSize / 1000;
                double offset = strike ? size2 * 0.3 : -size2 * 0.12;
                double thickness = Math.Max(0.5, size2 * 0.06);
                c.Append("q\n");
                canvas.Fill(s.Color);
                c.Append(FlowCanvas.F(x0)).Append(' ').Append(FlowCanvas.F(y + offset - thickness / 2)).Append(' ')
                    .Append(FlowCanvas.F(x1 - x0)).Append(' ').Append(FlowCanvas.F(thickness)).Append(" re f\nQ\n");
                i = j;
            }
        }
    }
}

internal sealed class ImageSlice : FlowSlice
{
    private readonly PdfCreateImage _image;
    private readonly double _x, _width;

    public ImageSlice(PdfCreateImage image, double x, double width, double height)
    {
        _image = image;
        _x = x;
        _width = width;
        Height = height;
    }

    public override void Draw(FlowCanvas canvas, double x, double top)
    {
        string name = canvas.Image(_image);
        canvas.Content.Append("q\n").Append(FlowCanvas.F(_width)).Append(" 0 0 ").Append(FlowCanvas.F(Height)).Append(' ')
            .Append(FlowCanvas.F(x + _x)).Append(' ').Append(FlowCanvas.F(canvas.Y(top + Height))).Append(" cm\n/").Append(name).Append(" Do\nQ\n");
    }
}

internal sealed class RuleSlice : FlowSlice
{
    private readonly double _width, _thickness, _space;
    private readonly PdfFlowColor _color;

    public RuleSlice(double width, PdfFlowRule rule)
    {
        _width = width;
        _thickness = Math.Max(0, rule.Thickness);
        _space = Math.Max(0, rule.Space);
        _color = rule.Color;
        Height = _thickness + 2 * _space;
    }

    public override void Draw(FlowCanvas canvas, double x, double top)
    {
        if (_thickness > 0) canvas.FillRect(x, top + _space, _width, _thickness, _color);
    }
}

/// <summary>A table row: its cells laid out side by side, split between lines when it is taller than a page.</summary>
internal sealed class RowSlice : FlowSlice
{
    public sealed record Cell(double X, double Width, PdfFlowColor? Background, List<FlowSlice> Content);

    private readonly List<Cell> _cells;
    private readonly double _padding, _border;
    private readonly PdfFlowColor _borderColor;

    public RowSlice(List<Cell> cells, double padding, double border, PdfFlowColor borderColor, double? height = null)
    {
        _cells = cells;
        _padding = padding;
        _border = border;
        _borderColor = borderColor;
        Height = height ?? (cells.Count == 0 ? 0 : cells.Max(c => c.Content.Sum(s => s.Height))) + 2 * padding;
    }

    public override double FirstBaseline =>
        _padding + (_cells.Select(c => c.Content.FirstOrDefault()).FirstOrDefault(s => s != null)?.FirstBaseline ?? 0);

    public override void Draw(FlowCanvas canvas, double x, double top)
    {
        foreach (var cell in _cells)
            if (cell.Background is { } bg) canvas.FillRect(x + cell.X, top, cell.Width, Height, bg);
        foreach (var cell in _cells)
        {
            double y = top + _padding;
            foreach (var slice in cell.Content)
            {
                slice.Draw(canvas, x + cell.X + _padding, y);
                y += slice.Height;
            }
        }
        if (_border > 0)
            foreach (var cell in _cells)
                canvas.StrokeRect(x + cell.X, top, cell.Width, Height, _border, _borderColor);
    }

    public override (FlowSlice First, FlowSlice Remainder)? Split(double height)
    {
        double room = height - 2 * _padding;
        if (room <= 0) return null;
        var first = new List<Cell>();
        var rest = new List<Cell>();
        bool any = false;
        foreach (var cell in _cells)
        {
            var taken = new List<FlowSlice>();
            var queue = new List<FlowSlice>(cell.Content);
            double used = 0;
            while (queue.Count > 0)
            {
                var s = queue[0];
                if (used + s.Height <= room + 0.001) { taken.Add(s); used += s.Height; queue.RemoveAt(0); continue; }
                if (s.Split(room - used) is { } parts) { taken.Add(parts.First); used += parts.First.Height; queue[0] = parts.Remainder; }
                break;
            }
            while (queue.Count > 0 && queue[0].Discardable) queue.RemoveAt(0);
            any |= taken.Count > 0;
            first.Add(cell with { Content = taken });
            rest.Add(cell with { Content = queue });
        }
        if (!any || rest.All(c => c.Content.Count == 0)) return null;
        return (new RowSlice(first, _padding, _border, _borderColor, height) { RepeatHeader = RepeatHeader },
                new RowSlice(rest, _padding, _border, _borderColor) { RepeatHeader = RepeatHeader });
    }
}

/// <summary>Lays out blocks at a width into slices.</summary>
internal sealed class FlowLayouter
{
    private static readonly double[] HeadingSizes = [24, 20, 16, 14, 12, 11];
    private const int MaxNesting = 32;

    private readonly FlowFonts _fonts;
    private readonly PdfFlowStyle _default;

    public FlowLayouter(FlowFonts fonts, PdfFlowStyle defaultStyle)
    {
        _fonts = fonts;
        _default = defaultStyle;
    }

    public List<FlowSlice> Blocks(IEnumerable<PdfFlowBlock> blocks, double width, int depth = 0)
    {
        if (depth > MaxNesting) throw new InvalidOperationException($"Blocks are nested more than {MaxNesting} deep.");
        var slices = new List<FlowSlice>();
        foreach (var block in blocks)
        {
            switch (block)
            {
                case PdfFlowParagraph p: Paragraph(p, width, slices); break;
                case PdfFlowImage i: Image(i, width, slices); break;
                case PdfFlowList l: List(l, width, slices, depth); break;
                case PdfFlowTable t: Table(t, width, slices, depth); break;
                case PdfFlowRule r: slices.Add(new RuleSlice(width, r)); break;
                case PdfFlowSpacer s: slices.Add(new GapSlice(s.Height) { Discardable = true }); break;
                case PdfFlowPageBreak: slices.Add(new PageBreakSlice()); break;
                case null: break;
                default: throw new NotSupportedException($"Blocks of type {block.GetType().Name} are not laid out.");
            }
        }
        return slices;
    }

    private PdfFlowStyle StyleOf(PdfFlowParagraph p) =>
        p.Style ?? (p is PdfFlowHeading h ? _default with { Bold = true, FontSize = HeadingSizes[Math.Clamp(h.Level, 1, 6) - 1] } : _default);

    public void Paragraph(PdfFlowParagraph p, double width, List<FlowSlice> slices)
    {
        if (p.SpaceBefore > 0) slices.Add(new GapSlice(p.SpaceBefore) { Discardable = true });
        var lines = Lines(p, Math.Max(1, width - p.LeftIndent - p.RightIndent));
        bool heading = p is PdfFlowHeading;
        for (int i = 0; i < lines.Count; i++)
        {
            FlowSlice line = p.LeftIndent != 0 ? new OffsetSlice(lines[i], p.LeftIndent) : lines[i];
            // Orphans and widows: the first two and the last two lines stay together.
            line.KeepWithNext = heading || p.KeepWithNext && i == lines.Count - 1 || i < lines.Count - 1 && (i == 0 || i == lines.Count - 2);
            slices.Add(line);
        }
        if (p is PdfFlowHeading { InOutline: true } hd && slices.Count > 0)
        {
            string title = string.Concat(p.Runs.Select(r => r.Text)).Replace('\n', ' ').Trim();
            if (title.Length > 0) slices[^lines.Count].Bookmark = (title, Math.Clamp(hd.Level, 1, 6));
        }
        if (p.SpaceAfter > 0) slices.Add(new GapSlice(p.SpaceAfter) { Discardable = true, KeepWithNext = heading || p.KeepWithNext });
    }

    /// <summary>The paragraph's lines: greedy breaking at spaces and after hyphens; a word wider than the line is broken.</summary>
    internal List<LineSlice> Lines(PdfFlowParagraph p, double width)
    {
        var style = StyleOf(p);
        var glyphs = new List<(FlowGlyph Glyph, PdfFlowStyle Style, char Kind)>(); // Kind: ' ' space, '-' hyphen, '\n' break, 'x' other
        foreach (var run in p.Runs)
        {
            var s = run.Style ?? style;
            foreach (var rune in (run.Text ?? "").Replace("\r\n", "\n").EnumerateRunes())
            {
                int cp = rune.Value;
                if (cp == '\n') { glyphs.Add((default, s, '\n')); continue; }
                if (cp == '\t') cp = ' ';
                if (cp < 0x20 || cp is >= 0x7F and < 0xA0 || cp is 0xAD or 0x200B or 0xFEFF) continue;
                char kind = cp == ' ' ? ' ' : cp is '-' or 0x2010 or 0x2013 or 0x2014 ? '-' : 'x';
                glyphs.Add((_fonts.Glyph(s, cp), s, kind));
            }
        }

        var lines = new List<LineSlice>();
        int start = 0;
        bool first = true;
        while (true)
        {
            double indent = first ? p.FirstLineIndent : 0;
            double room = width - indent;
            double x = 0;
            int end = start, lastBreak = -1;
            bool forced = false;
            while (end < glyphs.Count)
            {
                var g = glyphs[end];
                if (g.Kind == '\n') { forced = true; break; }
                double advance = g.Glyph.Advance * g.Style.FontSize / 1000;
                if (x + advance > room + 0.001 && g.Kind != ' ' && end > start) break;
                x += advance;
                end++;
                if (g.Kind is ' ' or '-') lastBreak = end;
            }
            int cut;
            bool last;
            if (forced || end >= glyphs.Count) { cut = end; last = !forced; }
            else
            {
                cut = lastBreak > start ? lastBreak : end;
                last = false;
            }
            lines.Add(Line(glyphs, start, cut, indent, room, style, p, justify: !last && !forced));
            first = false;
            start = forced ? cut + 1 : cut;
            if (forced) continue;
            if (start >= glyphs.Count) break;
        }
        return lines;
    }

    private LineSlice Line(List<(FlowGlyph Glyph, PdfFlowStyle Style, char Kind)> glyphs, int start, int end, double indent, double room,
        PdfFlowStyle paragraphStyle, PdfFlowParagraph p, bool justify)
    {
        // Line metrics from the glyphs (or the paragraph style when the line is empty).
        double size = 0, ascent = 0, descent = 0;
        for (int i = start; i < end; i++)
        {
            var g = glyphs[i];
            size = Math.Max(size, g.Style.FontSize);
            ascent = Math.Max(ascent, _fonts.Ascent(g.Glyph.Font) * g.Style.FontSize / 1000);
            descent = Math.Max(descent, -_fonts.Descent(g.Glyph.Font) * g.Style.FontSize / 1000);
        }
        if (size == 0)
        {
            int font = _fonts.PrimaryFont(paragraphStyle);
            size = paragraphStyle.FontSize;
            ascent = _fonts.Ascent(font) * size / 1000;
            descent = -_fonts.Descent(font) * size / 1000;
        }
        double height = Math.Max(size * p.LineSpacing, ascent + descent);
        double baseline = (height - (ascent + descent)) / 2 + ascent;

        // Trailing spaces take no room.
        int visibleEnd = end;
        while (visibleEnd > start && glyphs[visibleEnd - 1].Kind == ' ') visibleEnd--;
        double natural = 0;
        int spaces = 0;
        for (int i = start; i < visibleEnd; i++)
        {
            natural += glyphs[i].Glyph.Advance * glyphs[i].Style.FontSize / 1000;
            if (glyphs[i].Kind == ' ') spaces++;
        }
        double free = Math.Max(0, room - natural);
        double x = indent + p.Alignment switch
        {
            PdfFlowAlignment.Center => free / 2,
            PdfFlowAlignment.Right => free,
            _ => 0,
        };
        double extra = p.Alignment == PdfFlowAlignment.Justify && justify && spaces > 0 ? free / spaces : 0;

        var items = new List<LineSlice.Item>(end - start);
        for (int i = start; i < end; i++)
        {
            var g = glyphs[i];
            items.Add(new LineSlice.Item(g.Glyph, g.Style, g.Kind == ' ', x));
            x += g.Glyph.Advance * g.Style.FontSize / 1000;
            if (g.Kind == ' ' && i < visibleEnd) x += extra;
        }
        return new LineSlice(_fonts, items, height, baseline);
    }

    private static void Image(PdfFlowImage i, double width, List<FlowSlice> slices)
    {
        double w = i.Width ?? i.Image.Width * 72.0 / 96;
        w = Math.Min(Math.Max(1, w), width);
        double h = w * i.Image.Height / i.Image.Width;
        double x = i.Alignment switch
        {
            PdfFlowAlignment.Center => (width - w) / 2,
            PdfFlowAlignment.Right => width - w,
            _ => 0,
        };
        if (i.SpaceBefore > 0) slices.Add(new GapSlice(i.SpaceBefore) { Discardable = true });
        slices.Add(new ImageSlice(i.Image, x, w, h));
        if (i.SpaceAfter > 0) slices.Add(new GapSlice(i.SpaceAfter) { Discardable = true });
    }

    private void List(PdfFlowList list, double width, List<FlowSlice> slices, int depth)
    {
        var markerStyle = list.MarkerStyle ?? _default;
        double indent = Math.Clamp(list.Indent, 0, width / 2);
        int number = list.Start;
        foreach (var item in list.Items)
        {
            string marker = list.Ordered ? number.ToString(CultureInfo.InvariantCulture) + "." : list.Bullet;
            number++;
            var content = Blocks(item.Content, width - indent, depth + 1);
            var markerLine = Lines(new PdfFlowParagraph([new PdfFlowRun(marker, markerStyle)]) { Style = markerStyle, Alignment = PdfFlowAlignment.Right }, Math.Max(1, indent - 4))[0];
            bool drawn = false;
            foreach (var slice in content)
            {
                Action<FlowCanvas, double, double>? draw = null;
                if (!drawn && slice is not GapSlice)
                {
                    drawn = true;
                    draw = (canvas, x, baseline) => markerLine.Draw(canvas, x, baseline - markerLine.FirstBaseline);
                }
                slices.Add(new OffsetSlice(slice, indent, draw) { Discardable = slice.Discardable });
            }
        }
        if (list.SpaceAfter > 0) slices.Add(new GapSlice(list.SpaceAfter) { Discardable = true });
    }

    private void Table(PdfFlowTable table, double width, List<FlowSlice> slices, int depth)
    {
        int columns = Math.Max(table.Columns.Count, table.Rows.Count == 0 ? 0 : table.Rows.Max(r => r.Cells.Sum(c => Math.Max(1, c.ColumnSpan))));
        if (columns == 0) return;
        var specs = Enumerable.Range(0, columns).Select(i => i < table.Columns.Count ? table.Columns[i] : PdfFlowColumn.Share()).ToList();
        double fixedWidth = specs.Where(s => !s.Relative).Sum(s => Math.Max(0, s.Value));
        double shares = specs.Where(s => s.Relative).Sum(s => Math.Max(0, s.Value));
        double left = Math.Max(0, width - fixedWidth);
        var widths = specs.Select(s => s.Relative ? (shares > 0 ? left * Math.Max(0, s.Value) / shares : 0) : Math.Max(0, s.Value)).ToList();
        double total = widths.Sum();
        if (total > width && total > 0) widths = widths.Select(w => w * width / total).ToList(); // fixed columns wider than the space shrink
        var xs = new double[columns + 1];
        for (int i = 0; i < columns; i++) xs[i + 1] = xs[i] + widths[i];

        double padding = Math.Max(0, table.CellPadding);
        if (table.SpaceBefore > 0) slices.Add(new GapSlice(table.SpaceBefore) { Discardable = true });
        var header = new List<FlowSlice>();
        int headerRows = Math.Clamp(table.HeaderRows, 0, table.Rows.Count);
        for (int r = 0; r < table.Rows.Count; r++)
        {
            var row = table.Rows[r];
            var cells = new List<RowSlice.Cell>();
            int col = 0;
            foreach (var cell in row.Cells)
            {
                if (col >= columns) break;
                int span = Math.Clamp(cell.ColumnSpan, 1, columns - col);
                double cellWidth = xs[col + span] - xs[col];
                var content = Blocks(cell.Content, Math.Max(1, cellWidth - 2 * padding), depth + 1);
                while (content.Count > 0 && content[^1] is GapSlice) content.RemoveAt(content.Count - 1);
                cells.Add(new RowSlice.Cell(xs[col], cellWidth, cell.Background ?? row.Background, content));
                col += span;
            }
            // Missing cells are drawn empty, so the borders close.
            for (; col < columns; col++) cells.Add(new RowSlice.Cell(xs[col], widths[col], row.Background, []));
            var slice = new RowSlice(cells, padding, Math.Max(0, table.BorderWidth), table.BorderColor);
            if (r < headerRows)
            {
                slice.KeepWithNext = true;
                header.Add(slice);
            }
            else if (headerRows > 0) slice.RepeatHeader = header;
            slices.Add(slice);
        }
        if (table.SpaceAfter > 0) slices.Add(new GapSlice(table.SpaceAfter) { Discardable = true });
    }
}
