using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using PdfEngine.Geometry;

namespace PdfEngine.Vector.Editing;

/// <summary>How the lines of a paragraph are aligned.</summary>
public enum PdfTextAlignment { Left, Center, Right, Justified }

/// <summary>A line of text: glyphs along one baseline, in reading order.</summary>
internal sealed class TextLine
{
    public List<ContentGlyph> Glyphs = new();
    /// <summary>The line's direction (unit vector along the baseline) and up (perpendicular).</summary>
    public PdfPoint U, V;
    /// <summary>Where its baseline starts, and its extent along it (from the block's origin, in user units).</summary>
    public double Start, End, Baseline;
    /// <summary>Em height in user units.</summary>
    public double Size;
    public string Text = string.Empty;
    /// <summary>For every character of <see cref="Text"/>: its glyph (index into Glyphs), or -1 for a space between words.</summary>
    public List<int> CharGlyph = new();
    public bool HardBreakAfter;
    /// <summary>Written top to bottom (U runs down the column, V across it); sideways glyphs in it included.</summary>
    public bool Vertical => Glyphs.Count > 0 && InColumn(Glyphs[0]);

    internal static bool InColumn(ContentGlyph g) => g.Style.Vertical || g.Sideways || g.TateChuYoko != null;
}

/// <summary>A paragraph (or a single line) of text the page shows, as one editable unit.</summary>
internal sealed class TextBlock
{
    public int Id;
    public List<TextLine> Lines = new();
    public PdfPoint Origin, U, V;
    public PdfTextAlignment Alignment;
    public double Left, Right, Pitch, WordGap;
    public string Text = string.Empty;
    /// <summary>For every character of <see cref="Text"/>: (line, glyph in line or -1, is a line separator).</summary>
    public List<(int Line, int Glyph, bool Separator)> Chars = new();
    /// <summary>Start of each line's characters in <see cref="Text"/>.</summary>
    public List<int> LineStarts = new();
    public bool Editable = true;
    /// <summary>Copies of this paragraph drawn a little offset (a shadow or embossing): edited with it.</summary>
    public List<TextBlock> Twins = new();
    /// <summary>A twin of a paragraph drawn later (over it): not offered for editing on its own.</summary>
    public bool IsShadow;
    public PdfRect Bounds;
    public List<PdfRect> LineBounds = new();
    public bool Vertical => Lines.Count > 0 && Lines[0].Vertical;
}

/// <summary>Finds lines and paragraphs among a page's glyphs.</summary>
internal static class TextBlocks
{
    public static List<TextBlock> Build(IReadOnlyList<ContentGlyph> glyphs)
    {
        MarkSideways(glyphs);
        MarkTateChuYoko(glyphs);
        var lines = BuildLines(glyphs);
        var blocks = Group(lines);
        for (int i = 0; i < blocks.Count; i++) blocks[i].Id = i;
        // The same text drawn twice, a hair apart: a drop shadow. Both change together; the copy
        // drawn last (on top) is the one shown for editing.
        foreach (var a in blocks)
            foreach (var b in blocks)
            {
                if (ReferenceEquals(a, b) || a.Text != b.Text || a.Lines.Count != b.Lines.Count) continue;
                double size = a.Lines.Max(l => l.Size);
                var d = new PdfPoint(a.Origin.X - b.Origin.X, a.Origin.Y - b.Origin.Y);
                if (Length(d) > 0.2 * size || Dot(a.U, b.U) < 0.999) continue;
                a.Twins.Add(b);
                int lastA = a.Lines.SelectMany(l => l.Glyphs).Max(g => g.Op), lastB = b.Lines.SelectMany(l => l.Glyphs).Max(g => g.Op);
                if (lastA < lastB) a.IsShadow = true;
            }
        return blocks;
    }

    internal static double Length(PdfPoint p) => Math.Sqrt(p.X * p.X + p.Y * p.Y);
    internal static double Dot(PdfPoint a, PdfPoint b) => a.X * b.X + a.Y * b.Y;
    private static PdfPoint Sub(PdfPoint a, PdfPoint b) => new(a.X - b.X, a.Y - b.Y);

    /// <summary>Unit baseline direction of a glyph, and the unit up direction.</summary>
    internal static (PdfPoint U, PdfPoint V) Frame(PdfMatrix m)
    {
        double len = Math.Sqrt(m.A * m.A + m.B * m.B);
        var u = len > 1e-12 ? new PdfPoint(m.A / len, m.B / len) : new PdfPoint(1, 0);
        var v = m.Determinant >= 0 ? new PdfPoint(-u.Y, u.X) : new PdfPoint(u.Y, -u.X);
        return (u, v);
    }

    /// <summary>
    /// Direction of writing and the direction lines advance against, for vertical writing: down the
    /// column, and to the right (columns follow each other leftwards, as lines follow each other downwards).
    /// </summary>
    internal static (PdfPoint U, PdfPoint V) VerticalFrame(PdfMatrix m)
    {
        double len = Math.Sqrt(m.C * m.C + m.D * m.D), across = Math.Sqrt(m.A * m.A + m.B * m.B);
        var u = len > 1e-12 ? new PdfPoint(-m.C / len, -m.D / len) : new PdfPoint(0, -1);
        var v = across > 1e-12 ? new PdfPoint(m.A / across, m.B / across) : new PdfPoint(1, 0);
        return (u, v);
    }

    /// <summary>
    /// Where a horizontal glyph turned sideways in a column has its centre line, from its baseline,
    /// in em: half way between its font's ascent and descent (it reads top to bottom, its top to the
    /// column's right, centred across the column).
    /// </summary>
    internal static double SidewaysCentre(double ascent, double descent) =>
        (Math.Clamp(ascent, 0.5, 1.2) + Math.Clamp(descent, -0.5, 0)) / 2;

    internal static double SidewaysCentre(Fonts.PdfFont? font) => font != null ? SidewaysCentre(font.Ascent, font.Descent) : SidewaysCentre(0.8, -0.2);

    /// <summary>
    /// Marks horizontal glyphs drawn turned a quarter clockwise, the way vertical writing sets Latin
    /// text, digits and the like (a rotated text matrix, in the same font's horizontal form or
    /// another font), as candidates for the columns around them: they are in the frame of a column
    /// in the same drawing, and are given where they would sit on its centre line. Lines that turn
    /// out to have no upright glyph of a column are horizontal text after all (BuildLines).
    /// </summary>
    private static void MarkSideways(IReadOnlyList<ContentGlyph> glyphs)
    {
        var frames = new List<(int Context, PdfPoint U, PdfPoint V)>();
        foreach (var g in glyphs)
        {
            g.Sideways = false;
            g.Anchor = default;
            g.TateChuYoko = null;
            g.SlotAdvance = 0;
            if (!g.Style.Vertical) continue;
            var (u, v) = VerticalFrame(g.Matrix);
            if (frames.Count < 64 && !frames.Any(f => f.Context == g.Context && Dot(f.U, u) > 0.999 && Dot(f.V, v) > 0.999)) frames.Add((g.Context, u, v));
        }
        if (frames.Count == 0) return;
        foreach (var g in glyphs)
        {
            if (g.Style.Vertical) continue;
            var (u, v) = Frame(g.Matrix);
            if (!frames.Any(f => f.Context == g.Context && Dot(f.U, u) > 0.999 && Dot(f.V, v) > 0.999)) continue;
            double centre = SidewaysCentre(g.Style.Font) * g.Style.FontSize;
            g.Sideways = true;
            g.Anchor = new PdfPoint(g.Matrix.C * centre, g.Matrix.D * centre);
        }
    }

    /// <summary>
    /// Marks tate-chu-yoko units: a few horizontal glyphs (two digits, "!?") drawn upright side by
    /// side, no wider than about an em, centred on the centre line of a column, in the slot right
    /// after or before one of its upright glyphs. They read as part of the column in their own order,
    /// all of them at the top of the slot, the last advancing one em down the column.
    /// </summary>
    private static void MarkTateChuYoko(IReadOnlyList<ContentGlyph> glyphs)
    {
        List<ContentGlyph>? column = null;
        for (int i = 0; i < glyphs.Count;)
        {
            if (!Unit(glyphs[i]) || (i > 0 && Follows(glyphs[i - 1], glyphs[i])))
            {
                i++;
                continue;
            }
            int e = i + 1;
            while (e < glyphs.Count && e - i <= 4 && Follows(glyphs[e - 1], glyphs[e])) e++;
            if (e - i <= 4)
            {
                column ??= glyphs.Where(g => g.Style.Vertical && g.Style.RenderMode != 3 && g.Style.FontResource.Length > 0).ToList();
                if (column.Count == 0) return;
                TryUnit(glyphs, i, e, column);
            }
            i = e;
        }

        static bool Unit(ContentGlyph g) => !g.Style.Vertical && !g.Sideways && g.Text.Trim().Length > 0 && g.Style.RenderMode != 3;

        // The next glyph on the same baseline, right after the one before.
        static bool Follows(ContentGlyph a, ContentGlyph b)
        {
            if (!Unit(a) || !Unit(b) || a.Context != b.Context) return false;
            var (au, av) = Frame(a.Matrix);
            if (Dot(Frame(b.Matrix).U, au) < 0.999) return false;
            var d = new PdfPoint(b.Matrix.E - a.Matrix.E, b.Matrix.F - a.Matrix.F);
            double size = Math.Max(EmHeight(a), 1e-6);
            return Math.Abs(Dot(d, av)) < 0.05 * size && Math.Abs(Dot(d, au) - UserAdvance(a)) < 0.3 * size;
        }
    }

    private static void TryUnit(IReadOnlyList<ContentGlyph> glyphs, int from, int to, List<ContentGlyph> column)
    {
        var first = glyphs[from];
        var last = glyphs[to - 1];
        var (gu, gv) = Frame(first.Matrix);
        var o = new PdfPoint(first.Matrix.E, first.Matrix.F);
        double width = Dot(new PdfPoint(last.Matrix.E - o.X, last.Matrix.F - o.Y), gu) + UserAdvance(last);
        double size = EmHeight(first);
        // The unit's middle: half way along it, and half way between its font's ascent and descent.
        double centre = SidewaysCentre(first.Style.Font) * size;
        var mid = new PdfPoint(o.X + gu.X * width / 2 + gv.X * centre, o.Y + gu.Y * width / 2 + gv.Y * centre);
        foreach (var col in column)
        {
            if (col.Context != first.Context) continue;
            var (cu, cv) = VerticalFrame(col.Matrix);
            // Upright in the column: its baseline across the column, its up the column's up.
            if (Dot(gu, cv) < 0.999 || Dot(gv, cu) > -0.999) continue;
            double em = EmHeight(col);
            if (size < 0.6 * em || size > 1.3 * em || width > 1.15 * em || width <= 0) continue;
            var d = Sub(mid, col.Origin);
            if (Math.Abs(Dot(d, cv)) > 0.2 * em) continue;
            double along = Dot(d, cu), end = UserAdvance(col), top;
            if (Math.Abs(along - (end + em / 2)) < 0.35 * em) top = end; // the slot after it
            else if (Math.Abs(along + em / 2) < 0.35 * em) top = -em; // the slot before it
            else continue;
            var slot = new PdfPoint(col.Origin.X + cu.X * top, col.Origin.Y + cu.Y * top);
            for (int k = from; k < to; k++)
            {
                var g = glyphs[k];
                g.TateChuYoko = first;
                g.Anchor = new PdfPoint(slot.X - g.Matrix.E, slot.Y - g.Matrix.F);
                g.SlotAdvance = k == to - 1 ? em : 0;
            }
            return;
        }
    }

    internal static (PdfPoint U, PdfPoint V) FrameOf(ContentGlyph g)
    {
        if (g.TateChuYoko != null)
        {
            // Upright in a column: the column runs against its up, its baseline across the column.
            var (u, v) = Frame(g.Matrix);
            return (new PdfPoint(-v.X, -v.Y), u);
        }
        return g.Style.Vertical ? VerticalFrame(g.Matrix) : Frame(g.Matrix);
    }

    /// <summary>A glyph's advance along its line, and its size across it, in user units.</summary>
    internal static double UserAdvance(ContentGlyph g) => g.TateChuYoko != null ? g.SlotAdvance
        : g.Style.Vertical
        ? -g.Advance * Math.Sqrt(g.Matrix.C * g.Matrix.C + g.Matrix.D * g.Matrix.D) // vertical advances run down: negative in text space
        : g.Advance * Math.Sqrt(g.Matrix.A * g.Matrix.A + g.Matrix.B * g.Matrix.B);
    internal static double EmHeight(ContentGlyph g) => Math.Abs(g.Style.FontSize) * (g.Style.Vertical
        ? Math.Sqrt(g.Matrix.A * g.Matrix.A + g.Matrix.B * g.Matrix.B)
        : Math.Sqrt(g.Matrix.C * g.Matrix.C + g.Matrix.D * g.Matrix.D));

    internal static PdfRect GlyphBox(ContentGlyph g)
    {
        var font = g.Style.Font;
        if (g.Style.Vertical)
        {
            // The origin is the top middle of the glyph's em box; it runs down by the advance.
            double em = Math.Abs(g.Style.FontSize), half = Math.Max(g.Width0 / 1000.0 * em, 0.01) / 2;
            return g.Matrix.Transform(new PdfRect(-half, Math.Min(g.Advance, -0.01), 2 * half, Math.Max(-g.Advance, 0.01)));
        }
        double fs = g.Style.FontSize, ascent = font != null ? Math.Max(font.Ascent, 0.7) : 0.9, descent = font != null ? Math.Min(font.Descent, -0.15) : -0.25;
        double w = Math.Max(g.Width0 / 1000.0 * fs * g.Style.Scaling / 100.0, 0.01);
        return g.Matrix.Transform(new PdfRect(0, g.Style.Rise + descent * fs, w, (ascent - descent) * fs));
    }

    private static List<TextLine> BuildLines(IReadOnlyList<ContentGlyph> glyphs)
    {
        var lines = CollectLines(glyphs);
        var (reverted, units) = SettleSideways(lines);
        // A tate-chu-yoko unit that did not join its column's line is horizontal text after all:
        // the lines are found again without it.
        if (units)
        {
            lines = CollectLines(glyphs);
            reverted = SettleSideways(lines).Reverted;
        }
        if (reverted) MergePieces(lines);
        JoinSpans(glyphs, lines);
        return lines;
    }

    private static List<TextLine> CollectLines(IReadOnlyList<ContentGlyph> glyphs)
    {
        var lines = new List<TextLine>();
        TextLine? current = null;
        PdfPoint origin = default;
        foreach (var g in glyphs)
        {
            // Invisible text (a scan's recognized layer) is not edited here.
            if (g.Style.RenderMode == 3 || g.Style.FontResource.Length == 0) continue;
            double size = EmHeight(g);
            if (size < 0.5) continue;
            // A tate-chu-yoko unit's other glyphs go with its first, in the slot it starts.
            if (g.TateChuYoko is { } head && !ReferenceEquals(head, g) && current != null && current.Glyphs[^1].TateChuYoko == head)
            {
                current.Glyphs.Add(g);
                continue;
            }
            var (u, v) = FrameOf(g);
            if (current != null)
            {
                var d = Sub(g.Origin, origin);
                double s = Dot(d, current.U), t = Dot(d, current.V);
                bool sameDirection = Dot(u, current.U) > 0.999;
                double tol = Math.Max(size, current.Size);
                if (sameDirection && g.Context == current.Glyphs[0].Context && TextLine.InColumn(g) == TextLine.InColumn(current.Glyphs[0]) && Math.Abs(t - current.Baseline) < 0.25 * tol && s >= current.End - 0.5 * tol && s <= current.End + 1.5 * tol)
                {
                    current.Glyphs.Add(g);
                    current.End = Math.Max(current.End, s + UserAdvance(g));
                    current.Size = Math.Max(current.Size, size);
                    continue;
                }
            }
            origin = g.Origin;
            current = new TextLine { U = u, V = v, Start = 0, End = UserAdvance(g), Baseline = 0, Size = size };
            current.Glyphs.Add(g);
            lines.Add(current);
        }

        // Every line measured in its own frame, starting at its first glyph.
        foreach (var line in lines) Measure(line);

        MergePieces(lines);
        return lines;
    }

    /// <summary>
    /// Sideways glyphs in a column line sit exactly on its centre line (where its upright glyphs
    /// are), whatever their font's metrics, so the column is laid out again from one line. A line
    /// of sideways glyphs alone is horizontal text turned, not part of a column: it is that again.
    /// Returns whether any line was, and whether any of them had tate-chu-yoko glyphs.
    /// </summary>
    private static (bool Reverted, bool Units) SettleSideways(List<TextLine> lines)
    {
        bool reverted = false, units = false;
        foreach (var line in lines)
        {
            if (!line.Glyphs.Any(g => g.Sideways || g.TateChuYoko != null)) continue;
            var upright = line.Glyphs.FirstOrDefault(g => g.Style.Vertical);
            if (upright == null)
            {
                units |= line.Glyphs.Any(g => g.TateChuYoko != null);
                foreach (var g in line.Glyphs) { g.Sideways = false; g.Anchor = default; g.TateChuYoko = null; g.SlotAdvance = 0; }
                reverted = true;
            }
            else
            {
                double centre = Dot(upright.Origin, line.V);
                foreach (var g in line.Glyphs.Where(g => g.Sideways))
                {
                    double off = centre - Dot(g.Origin, line.V);
                    g.Anchor = new PdfPoint(g.Anchor.X + off * line.V.X, g.Anchor.Y + off * line.V.Y);
                }
            }
            Measure(line);
        }
        return (reverted, units);
    }

    /// <summary>Pieces of one line shown separately (a word at a time, or out of order) become one line.</summary>
    private static void MergePieces(List<TextLine> lines)
    {
        // Candidates are near each other in (direction, baseline) order, so only neighbours are compared.
        bool merged = true;
        while (merged)
        {
            merged = false;
            var order = lines.OrderBy(Angle).ThenBy(l => Dot(l.Glyphs[0].Origin, l.V)).ToList();
            for (int i = 0; i < order.Count; i++)
                for (int j = i + 1; j < order.Count; j++)
                {
                    var a = order[i];
                    var b = order[j];
                    if (Angle(a) != Angle(b)) break;
                    double tol = Math.Max(a.Size, b.Size);
                    if (Dot(b.Glyphs[0].Origin, a.V) - Dot(a.Glyphs[0].Origin, a.V) > 0.25 * tol) break;
                    if (Dot(a.U, b.U) < 0.999 || Math.Min(a.Size, b.Size) < 0.7 * tol || a.Glyphs[0].Context != b.Glyphs[0].Context || a.Vertical != b.Vertical) continue;
                    double bStart = Dot(Sub(b.Glyphs[0].Origin, a.Glyphs[0].Origin), a.U), bEnd = bStart + (b.End - b.Start);
                    double gapAfter = bStart - a.End, gapBefore = -bEnd;
                    bool adjacent = (gapAfter >= -0.3 * tol && gapAfter <= 1.0 * tol) || (gapBefore >= -0.3 * tol && gapBefore <= 1.0 * tol);
                    if (!adjacent) continue;
                    a.Glyphs.AddRange(b.Glyphs);
                    lines.Remove(b);
                    order.RemoveAt(j--);
                    Measure(a);
                    merged = true;
                }
        }
    }

    /// <summary>
    /// Glyphs drawn in a marked-content span with /ActualText (an Indic syllable whose matra or reph
    /// is drawn out of reading order, a ligature) read as that text: the span's first glyph in content
    /// order carries all of it and the others none, and they move together when the line is laid out
    /// again. Only short spans that lie within one line are joined; others keep each glyph's own text.
    /// </summary>
    private static void JoinSpans(IReadOnlyList<ContentGlyph> glyphs, List<TextLine> lines)
    {
        var total = new Dictionary<ContentSpan, int>(ReferenceEqualityComparer.Instance);
        foreach (var g in glyphs) if (g.Span != null) total[g.Span] = total.GetValueOrDefault(g.Span) + 1;
        if (total.Count == 0) return;
        foreach (var line in lines)
        {
            bool changed = false;
            foreach (var group in line.Glyphs.Where(g => g.Span != null).GroupBy(g => g.Span!, ReferenceEqualityComparer.Instance))
            {
                var members = group.OrderBy(g => g.Op).ThenBy(g => g.Index).ToList();
                var span = (ContentSpan)group.Key!;
                if (members.Count != total[span]) continue; // it reaches beyond this line
                // Syllables and ligatures only: some producers mark whole words or lines with an
                // /ActualText that leaves out the spaces the glyphs' positions show.
                if (members.Count > 8 || span.Text.Length > 8 || span.Text.Any(char.IsWhiteSpace) || members.Any(g => g.IsWordSpace || g.Text == " ")) continue;
                var head = members[0];
                head.Text = span.Text;
                head.Joined = members.Skip(1).ToList();
                foreach (var m in head.Joined) m.Text = string.Empty;
                changed = true;
            }
            if (changed) Measure(line);
        }
    }

    private static double Angle(TextLine l) => Math.Round(Math.Atan2(l.U.Y, l.U.X), 2);

    /// <summary>Orders a line's glyphs along the baseline and works out its extent and text.</summary>
    private static void Measure(TextLine line)
    {
        var o = line.Glyphs[0].Origin;
        double S(ContentGlyph g) => Dot(Sub(g.Origin, o), line.U);
        var ordered = line.Glyphs.Select((g, i) => (g, i)).OrderBy(x => S(x.g)).ThenBy(x => x.i).Select(x => x.g).ToList();
        line.Glyphs = ordered;
        var first = ordered[0].Origin;
        double shift = Dot(Sub(first, o), line.U);
        line.Start = 0;
        line.End = ordered.Max(g => S(g) + UserAdvance(g)) - shift;
        line.Size = ordered.Max(EmHeight);

        // A gap between glyphs is a word break when it is clearly wider than the line's usual gap
        // between letters: a tenth of an em over it (so letter-spaced text keeps its words), and
        // never more than a fifth of an em (the narrow word gaps tightly set text has).
        var letterGaps = new List<double>();
        for (int i = 1; i < ordered.Count; i++)
        {
            var a = ordered[i - 1];
            if (a.Text.Trim().Length == 0 || ordered[i].Text.Trim().Length == 0) continue;
            letterGaps.Add((S(ordered[i]) - (S(a) + UserAdvance(a))) / Math.Max(EmHeight(a), 1e-6));
        }
        letterGaps.Sort();
        double usual = letterGaps.Count > 0 ? Math.Max(letterGaps[letterGaps.Count / 2], 0) : 0;
        double breakEm = Math.Min(usual + 0.1, 0.2);

        var text = new StringBuilder();
        line.CharGlyph.Clear();
        double prevEnd = double.NaN;
        for (int i = 0; i < ordered.Count; i++)
        {
            var g = ordered[i];
            double s = S(g) - shift;
            bool prevSpace = text.Length > 0 && text[^1] == ' ';
            bool isSpace = g.Text == " " || g.Text.Trim().Length == 0 && g.Text.Length > 0;
            if (!double.IsNaN(prevEnd) && !prevSpace && !isSpace && s - prevEnd > breakEm * EmHeight(g))
            {
                text.Append(' ');
                line.CharGlyph.Add(-1);
            }
            string t = isSpace ? " " : g.Text;
            if (isSpace && prevSpace) t = string.Empty; // runs of spaces read as one
            foreach (char ch in t)
            {
                text.Append(ch);
                line.CharGlyph.Add(i);
            }
            prevEnd = Math.Max(double.IsNaN(prevEnd) ? s : prevEnd, s + UserAdvance(g));
        }
        // No spaces at the ends: they are not part of the line's words.
        while (text.Length > 0 && text[^1] == ' ') { text.Length--; line.CharGlyph.RemoveAt(line.CharGlyph.Count - 1); }
        while (text.Length > 0 && text[0] == ' ') { text.Remove(0, 1); line.CharGlyph.RemoveAt(0); }
        line.Text = text.ToString();
        ToReadingOrder(line);
    }

    /// <summary>
    /// A line with right-to-left text is read from the page in drawing order: puts its text in
    /// reading order (the bidirectional reordering undone), glyph by glyph, so ligatures keep
    /// their characters' order and mirrored brackets read as typed.
    /// </summary>
    private static void ToReadingOrder(TextLine line)
    {
        string visual = line.Text;
        if (!visual.Any(c => c is >= '\u0590' and <= '\u08FF' or >= '\uFB1D' and <= '\uFDFF' or >= '\uFE70' and <= '\uFEFF')) return;
        // Mostly right-to-left letters: a right-to-left line.
        int rtl = visual.Count(c => c is >= '\u0590' and <= '\u08FF' or >= '\uFB1D' and <= '\uFDFF' or >= '\uFE70' and <= '\uFEFF');
        int ltr = visual.Count(c => char.IsLetter(c) && c < '\u0590');
        var levels = Bidi.Levels(visual, rtl >= ltr ? 1 : 0);
        // Units: the characters of one glyph stay together, in their own order.
        var units = new List<(int Start, int Length, int Level)>();
        for (int i = 0; i < visual.Length;)
        {
            int e = i + 1;
            while (e < visual.Length && line.CharGlyph[e] >= 0 && line.CharGlyph[e] == line.CharGlyph[i]) e++;
            units.Add((i, e - i, levels[i]));
            i = e;
        }
        var text = new StringBuilder(visual.Length);
        var map = new List<int>(visual.Length);
        foreach (var (start, length, level) in Bidi.Reorder(units, u => u.Level))
            for (int k = start; k < start + length; k++)
            {
                char c = visual[k];
                if ((level & 1) != 0 && Bidi.Mirror(c) is int m) c = (char)m;
                text.Append(c);
                map.Add(line.CharGlyph[k]);
            }
        line.Text = text.ToString();
        line.CharGlyph = map;
    }

    private static List<TextBlock> Group(List<TextLine> lines)
    {
        var blocks = new List<TextBlock>();
        var open = new List<(TextBlock Block, TextLine Last)>();
        // Top to bottom in each line's own orientation (the reading order of paragraphs).
        var ordered = lines.Where(l => l.Text.Length > 0)
            .OrderBy(l => Math.Round(Math.Atan2(l.U.Y, l.U.X), 2))
            .ThenByDescending(l => Dot(l.Glyphs[0].Origin, l.V))
            .ThenBy(l => Dot(l.Glyphs[0].Origin, l.U))
            .ToList();
        foreach (var line in ordered)
        {
            (TextBlock Block, TextLine Last)? best = null;
            double bestDelta = double.MaxValue;
            foreach (var candidate in open)
            {
                var (block, last) = candidate;
                if (Dot(block.U, line.U) < 0.999 || block.Lines[0].Glyphs[0].Context != line.Glyphs[0].Context || block.Vertical != line.Vertical) continue;
                double ratio = line.Size / last.Size;
                if (ratio < 0.8 || ratio > 1.25) continue;
                var lo = line.Glyphs[0].Origin;
                double delta = Dot(Sub(last.Glyphs[0].Origin, lo), block.V);
                double size = Math.Max(line.Size, last.Size);
                if (delta < 0.8 * size || delta > 1.8 * size) continue;
                if (block.Lines.Count >= 2 && Math.Abs(delta - block.Pitch) > 0.2 * size) continue;
                // Along the baseline, relative to the block's origin.
                double start = Dot(Sub(lo, block.Origin), block.U), end = start + (line.End - line.Start);
                double lastStart = Dot(Sub(last.Glyphs[0].Origin, block.Origin), block.U), lastEnd = lastStart + (last.End - last.Start);
                if (end < lastStart || start > lastEnd) continue;
                bool left = Math.Abs(start - block.Left) < (block.Lines.Count == 1 ? 3 : 1.5) * size;
                bool right = Math.Abs(end - lastEnd) < 1.0 * size;
                bool centre = Math.Abs((start + end) / 2 - (lastStart + lastEnd) / 2) < 1.0 * size;
                if (!left && !right && !centre) continue;
                if (delta < bestDelta) { bestDelta = delta; best = candidate; }
            }
            if (best is { } chosen)
            {
                var block = chosen.Block;
                if (block.Lines.Count == 1) block.Pitch = bestDelta;
                block.Lines.Add(line);
                open.Remove(chosen);
                open.Add((block, line));
                double start = Dot(Sub(line.Glyphs[0].Origin, block.Origin), block.U);
                block.Left = Math.Min(block.Left, start);
                block.Right = Math.Max(block.Right, start + line.End - line.Start);
            }
            else
            {
                var block = new TextBlock { Origin = line.Glyphs[0].Origin, U = line.U, V = line.V, Left = 0, Right = line.End - line.Start };
                block.Lines.Add(line);
                blocks.Add(block);
                open.Add((block, line));
            }
        }
        foreach (var block in blocks) Finish(block);
        return blocks;
    }

    /// <summary>Works out a block's alignment, where its lines break for good, its text and its bounds.</summary>
    private static void Finish(TextBlock block)
    {
        double StartOf(TextLine l) => Dot(Sub(l.Glyphs[0].Origin, block.Origin), block.U);
        double EndOf(TextLine l) => StartOf(l) + l.End - l.Start;
        var lines = block.Lines;
        double size = lines.Max(l => l.Size);
        if (lines.Count == 1) block.Pitch = 1.2 * size;

        if (lines.Count >= 2)
        {
            bool lefts = lines.Skip(1).All(l => Math.Abs(StartOf(l) - block.Left) < 0.5 * size);
            bool rights = lines.Take(lines.Count - 1).All(l => Math.Abs(EndOf(l) - block.Right) < 0.5 * size);
            double centre = (block.Left + block.Right) / 2;
            bool centres = lines.All(l => Math.Abs((StartOf(l) + EndOf(l)) / 2 - centre) < 0.5 * size);
            bool allRights = lines.All(l => Math.Abs(EndOf(l) - block.Right) < 0.5 * size);
            block.Alignment = lefts && rights && lines.Count >= 3 ? PdfTextAlignment.Justified
                : lefts ? PdfTextAlignment.Left
                : allRights ? PdfTextAlignment.Right
                : centres ? PdfTextAlignment.Center
                : PdfTextAlignment.Left;
        }

        // A line breaks for good when the next line's first word would have fitted on it.
        double width = block.Right - block.Left;
        var gaps = new List<double>();
        foreach (var line in lines)
            for (int i = 1; i < line.Glyphs.Count; i++)
            {
                double gap = Dot(Sub(line.Glyphs[i].Origin, line.Glyphs[i - 1].Origin), line.U) - UserAdvance(line.Glyphs[i - 1]);
                if (gap > 0.15 * line.Size && gap < 1.0 * line.Size) gaps.Add(gap);
            }
        block.WordGap = gaps.Count > 0 ? gaps.OrderBy(g => g).ElementAt(gaps.Count / 2) : 0.25 * size;
        for (int i = 0; i < lines.Count - 1; i++)
        {
            var next = lines[i + 1];
            int firstWordEnd = next.Text.IndexOf(' ');
            string word = firstWordEnd < 0 ? next.Text : next.Text[..firstWordEnd];
            double wordWidth = WidthOf(next, word.Length);
            bool fromLeft = block.Alignment is PdfTextAlignment.Left or PdfTextAlignment.Justified;
            double used = fromLeft ? EndOf(lines[i]) - block.Left : lines[i].End - lines[i].Start;
            lines[i].HardBreakAfter = used + block.WordGap + wordWidth < width - 0.05 * size;
        }
        // The widest line always looks full, so its own break says nothing: in a block whose other
        // lines mostly end for good (an address, a list), it ends for good too.
        if (lines.Count >= 3)
        {
            int widest = Enumerable.Range(0, lines.Count - 1).OrderByDescending(i => lines[i].End - lines[i].Start).First();
            var others = Enumerable.Range(0, lines.Count - 1).Where(i => i != widest).ToList();
            if (!lines[widest].HardBreakAfter && others.Count(i => lines[i].HardBreakAfter) > others.Count(i => !lines[i].HardBreakAfter))
                lines[widest].HardBreakAfter = true;
        }

        var text = new StringBuilder();
        for (int li = 0; li < lines.Count; li++)
        {
            var line = lines[li];
            block.LineStarts.Add(text.Length);
            for (int c = 0; c < line.Text.Length; c++)
            {
                text.Append(line.Text[c]);
                block.Chars.Add((li, line.CharGlyph[c], false));
            }
            if (li < lines.Count - 1)
            {
                if (line.HardBreakAfter) { text.Append('\n'); block.Chars.Add((li, -1, true)); }
                else if (!line.Text.EndsWith('-')) { text.Append(' '); block.Chars.Add((li, -1, true)); }
            }
        }
        block.Text = text.ToString();

        var boxes = new List<PdfRect>();
        foreach (var line in lines)
        {
            var lb = line.Glyphs.Select(GlyphBox).Aggregate(Union);
            block.LineBounds.Add(lb);
            boxes.Add(lb);
        }
        block.Bounds = boxes.Aggregate(Union);
    }

    /// <summary>
    /// A paragraph with the ones after it joined onto it: their lines follow its own, their texts follow
    /// its text with a paragraph separator between each, and the frame (origin, direction, width,
    /// alignment, line spacing) is the first paragraph's.
    /// </summary>
    internal static TextBlock Join(TextBlock first, IReadOnlyList<TextBlock> rest)
    {
        var joined = new TextBlock
        {
            Id = first.Id, Origin = first.Origin, U = first.U, V = first.V, Alignment = first.Alignment,
            Left = first.Left, Right = first.Right, Pitch = first.Pitch, WordGap = first.WordGap,
            Editable = first.Editable, IsShadow = first.IsShadow, Bounds = first.Bounds,
        };
        var text = new StringBuilder();
        foreach (var block in rest.Prepend(first))
        {
            if (text.Length > 0)
            {
                text.Append(PdfContentEditor.ParagraphSeparator);
                joined.Chars.Add((joined.Lines.Count - 1, -1, true));
            }
            int lines = joined.Lines.Count, chars = text.Length;
            joined.Lines.AddRange(block.Lines);
            joined.LineStarts.AddRange(block.LineStarts.Select(s => s + chars));
            joined.Chars.AddRange(block.Chars.Select(c => (c.Line + lines, c.Glyph, c.Separator)));
            joined.LineBounds.AddRange(block.LineBounds);
            joined.Bounds = Union(joined.Bounds, block.Bounds);
            text.Append(block.Text);
        }
        joined.Text = text.ToString();
        return joined;
    }

    /// <summary>The width of a line's first <paramref name="chars"/> characters (in reading order, so right to left too).</summary>
    private static double WidthOf(TextLine line, int chars)
    {
        if (chars <= 0 || line.CharGlyph.Count == 0) return 0;
        var glyphs = line.CharGlyph.Take(chars).Where(g => g >= 0).Distinct().ToList();
        if (glyphs.Count == 0) return 0;
        var o = line.Glyphs[0].Origin;
        double start = glyphs.Min(i => Dot(Sub(line.Glyphs[i].Origin, o), line.U));
        double end = glyphs.Max(i => Dot(Sub(line.Glyphs[i].Origin, o), line.U) + UserAdvance(line.Glyphs[i]));
        return end - start;
    }

    internal static PdfRect Union(PdfRect a, PdfRect b)
    {
        if (a.Width <= 0 && a.Height <= 0) return b;
        double x0 = Math.Min(a.X, b.X), y0 = Math.Min(a.Y, b.Y);
        double x1 = Math.Max(a.X + a.Width, b.X + b.Width), y1 = Math.Max(a.Y + a.Height, b.Y + b.Height);
        return new PdfRect(x0, y0, x1 - x0, y1 - y0);
    }
}
