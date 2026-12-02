using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using PdfEngine.Geometry;
using static PdfEngine.Vector.Editing.TextBlocks;

namespace PdfEngine.Vector.Editing;

/// <summary>
/// Lays out a paragraph's new text. Every character keeps the look of the old character it
/// stands for (new characters that of the one before them); unchanged glyphs are drawn with
/// their own codes. Lines break within the paragraph's width and keep its alignment (a single
/// line grows along its baseline instead). Lines before the first change are left alone, and
/// once the text is the same again from the start of an old line, the rest keeps its exact
/// glyphs, only moved if the paragraph grew or shrank.
/// </summary>
internal sealed class BlockLayout
{
    private readonly TextBlock _b;
    private readonly PageSession _session;
    // Characters of the new text a style gives a new look: never drawn with their old glyphs.
    private bool[] _styled = Array.Empty<bool>();
    // Templates in a new look (by the template and the style), and what each was made from.
    private readonly Dictionary<(ContentGlyph, PdfTextStyle), ContentGlyph> _restyled = new();
    private readonly Dictionary<ContentGlyph, (ContentGlyph From, PdfTextStyle Style)> _restyledFrom = new(ReferenceEqualityComparer.Instance);
    // Restyled templates whose document font is not the face asked for: the installed face they are written in.
    private readonly Dictionary<ContentGlyph, (string? Family, bool Bold, bool Italic)> _faces = new(ReferenceEqualityComparer.Instance);

    // Lines of the paragraph laid out in its own frame; the lines after them are those of paragraphs
    // joined onto it (laid out again in its frame, below its lines).
    private readonly int _frameLines;
    // The space between paragraphs a paragraph break leaves, over the line spacing.
    private readonly double _paragraphGap;

    /// <param name="frameLines">How many of <paramref name="block"/>'s lines are the paragraph's own (the rest are of paragraphs joined onto it); all by default.</param>
    /// <param name="paragraphGap">The space a paragraph break (<see cref="PdfContentEditor.ParagraphSeparator"/>) leaves over the line spacing.</param>
    public BlockLayout(TextBlock block, PageSession session, int frameLines = -1, double paragraphGap = 0)
    {
        _b = block;
        _session = session;
        _frameLines = frameLines > 0 ? Math.Min(frameLines, block.Lines.Count) : block.Lines.Count;
        _paragraphGap = paragraphGap;
    }

    private static bool IsBreak(char c) => c is '\n' or PdfContentEditor.ParagraphSeparator;

    private sealed class Item
    {
        public OutGlyph? Glyph;
        public ContentGlyph Template = null!;
        public double Width; // user units along the baseline
        public double UserScale = 1; // text space to user space along the baseline
        public bool Space, BreakAfter;
        public int Start, End; // indexes in the new text of this item's first character and of the one after it
        public int OldLine = -1, OldIndex = -1; // an old glyph drawn again: where it was
        /// <summary>A shaped word (right-to-left or cursive): its glyphs in drawing order, each at its offset along the baseline.</summary>
        public List<(OutGlyph Glyph, double Offset, double Rise)>? Cluster;
        public int Level; // bidirectional embedding level (odd: right to left)
        public PdfPoint Offset; // where the glyph's origin is from the pen, in the template's text space
        public PdfPoint UserShift; // and from there, in user space (an old sideways glyph: its baseline from the column's centre line)
        /// <summary>Turned a quarter clockwise in a column (Latin text, digits): drawn with the template's column frame turned.</summary>
        public bool Sideways;
    }

    /// <summary>
    /// Lays out <paramref name="newText"/>, its <paramref name="styles"/> ranges (offsets in it) in
    /// their new looks: what to take out of the page and draw instead, and where every character goes.
    /// An <paramref name="alignment"/> other than the paragraph's lays every line out again in it,
    /// from the paragraph's left edge (first-line indents are not kept).
    /// </summary>
    public LayoutResult Layout(string newText, IReadOnlyList<PdfStyledRange>? styles = null, PdfTextAlignment? alignment = null)
    {
        var result = new LayoutResult { Text = LayoutResult.Normalize(newText, out int[] map) };
        var gone = result.Gone;
        var output = result.Output;
        var slots = result.Slots;
        string oldText = _b.Text;
        string text = result.Text;
        // The paragraph's own lines set where lines go; all lines (joined paragraphs' too) are taken out.
        int n = _frameLines, all = _b.Lines.Count;
        double size = _b.Lines.Take(n).Max(l => l.Size);
        double pitch = n >= 2 ? _b.Pitch : 1.2 * size;
        double Base(int i) => i < n ? Dot(Sub(_b.Lines[i].Glyphs[0].Origin, _b.Origin), _b.V) : Base(n - 1) - pitch * (i - n + 1);
        double StartOf(int i) => Dot(Sub(_b.Lines[i].Glyphs[0].Origin, _b.Origin), _b.U);
        bool pointText = n == 1;

        var (o2n, n2o) = CharDiff.Map(oldText, text);
        var changed = new bool[oldText.Length + 1];
        for (int k = 0; k < oldText.Length; k++) if (o2n[k] < 0) changed[k] = true;
        int nextOld = oldText.Length;
        for (int j = text.Length - 1; j >= 0; j--)
        {
            if (n2o[j] >= 0) nextOld = n2o[j];
            else changed[nextOld] = true;
        }
        int LineOf(int k)
        {
            int line = 0;
            for (int i = 0; i < all; i++) if (_b.LineStarts[i] <= k) line = i;
            return line;
        }

        // The look of each new character.
        var template = new ContentGlyph?[text.Length];
        for (int j = 0; j < text.Length; j++)
            template[j] = n2o[j] >= 0 ? TemplateOfOld(n2o[j]) : j > 0 ? template[j - 1] : null;
        int firstEdited = Array.IndexOf(changed, true);
        var firstTemplate = template.FirstOrDefault(t => t != null) ?? _b.Lines[firstEdited >= 0 ? LineOf(firstEdited) : 0].Glyphs[0];
        for (int j = 0; j < text.Length && template[j] == null; j++) template[j] = firstTemplate;
        // Characters typed after a tate-chu-yoko unit, other than more of it, look like the column.
        for (int j = 0; j < text.Length; j++)
            if (n2o[j] < 0 && template[j]!.TateChuYoko != null && !IsUnitChar(text[j])) template[j] = ColumnTemplate(template[j]!);
        // Styled ranges: their characters take the new look over it, and are drawn again in it.
        _styled = new bool[text.Length];
        foreach (var range in styles ?? Array.Empty<PdfStyledRange>())
        {
            int from = map[Math.Clamp(range.Start, 0, newText.Length)], to = map[Math.Clamp(range.Start + Math.Max(range.Length, 0), 0, newText.Length)];
            for (int j = from; j < to; j++)
            {
                var restyled = Restyle(template[j]!, range.Style);
                if (ReferenceEquals(restyled, template[j])) continue;
                template[j] = restyled;
                _styled[j] = true;
                if (n2o[j] >= 0) changed[n2o[j]] = true;
            }
        }

        // A new alignment moves every line: none keeps its old glyphs where they were.
        var align = alignment ?? _b.Alignment;
        bool realigned = align != _b.Alignment;
        if (realigned)
        {
            changed[0] = true;
            changed[oldText.Length] = true;
        }

        int firstChanged = Array.IndexOf(changed, true), lastChanged = Array.LastIndexOf(changed, true);
        if (firstChanged < 0)
        {
            for (int i = 0; i < all; i++) OldSlots(slots, i, i, 0, 0);
            return result;
        }
        // Joined paragraphs are laid out again in this one's frame, all of them, from its last line on:
        // none keeps its place (an edit only inside them included).
        if (all > n)
        {
            firstChanged = Math.Min(firstChanged, _b.LineStarts[n] - 1);
            lastChanged = oldText.Length;
        }
        int f = LineOf(firstChanged);
        for (int i = 0; i < f; i++) OldSlots(slots, i, i, 0, 0);

        int p = _b.LineStarts[f], li = f, sync = -1, syncAt = -1;
        // How far below their places lines go for the paragraph breaks above them.
        double drop = 0;
        // A text ending with a break has an empty line after it (a new paragraph, before anything is typed in it).
        while ((p < text.Length || (p == text.Length && p > 0 && IsBreak(text[p - 1]))) && sync < 0)
        {
            int segEnd = text.IndexOfAny(new[] { '\n', PdfContentEditor.ParagraphSeparator }, p);
            if (segEnd < 0) segEnd = text.Length;
            var items = Items(text, p, segEnd, n2o, template!);
            int ii = 0;
            bool firstOfSegment = true;
            while (true)
            {
                int pos = ii < items.Count ? (ii == 0 ? p : items[ii - 1].End) : segEnd;
                // The rest is the old text from the start of an old line: those lines keep their glyphs.
                if (li > f && pos < text.Length && n2o[pos] >= 0 && n2o[pos] > lastChanged)
                {
                    int j = _b.LineStarts.IndexOf(n2o[pos]);
                    if (j > 0) { sync = j; syncAt = pos; break; }
                }
                if (ii >= items.Count && !(firstOfSegment && items.Count == 0)) break;

                double start = (align is PdfTextAlignment.Left or PdfTextAlignment.Justified) && !(realigned && !pointText)
                    ? (li == f || (firstOfSegment && li < n) ? StartOf(Math.Min(li, n - 1)) : _b.Left)
                    : _b.Left;
                double available = pointText ? double.PositiveInfinity
                    : align is PdfTextAlignment.Left or PdfTextAlignment.Justified ? _b.Right - start : _b.Right - _b.Left;

                // Greedy: as many words as fit, breaking after a space or a hyphen. A word longer
                // than the line is never cut: it overflows, as it would in a word processor.
                int end = ii, lastBreak = -1;
                double width = 0;
                while (end < items.Count)
                {
                    var item = items[end];
                    if (!item.Space && width + item.Width > available + 0.01 && end > ii && lastBreak > ii)
                    {
                        end = lastBreak;
                        break;
                    }
                    width += item.Width;
                    end++;
                    if (item.Space || item.BreakAfter) lastBreak = end;
                }
                int take = end;
                while (take > ii && items[take - 1].Space) take--;
                var line = items.GetRange(ii, take - ii);
                double used = line.Sum(x => x.Width);
                bool lastOfSegment = end >= items.Count;
                if (align == PdfTextAlignment.Justified && !lastOfSegment && !pointText)
                {
                    var spaces = line.Where((x, i) => x.Space && i > 0).ToList();
                    double extra = available - used;
                    if (spaces.Count > 0 && extra > 0 && extra / spaces.Count < 3 * size)
                    {
                        foreach (var s in spaces) s.Width += extra / spaces.Count;
                        used = available;
                    }
                }
                double s0 = align switch
                {
                    PdfTextAlignment.Center => (pointText ? (StartOf(0) + StartOf(0) + _b.Lines[0].End - _b.Lines[0].Start) / 2 : (_b.Left + _b.Right) / 2) - used / 2,
                    PdfTextAlignment.Right => (pointText ? StartOf(0) + _b.Lines[0].End - _b.Lines[0].Start : _b.Right) - used,
                    _ => start,
                };
                double t = Base(li) - drop, x0 = s0;
                // Where the line starts in the text, for a caret on it when it is empty.
                var (ascent, descent) = LayoutResult.Extent(pos < text.Length ? template[pos]! : template.LastOrDefault() ?? _b.Lines[Math.Min(li, n - 1)].Glyphs[0], _b.Vertical);
                slots.Add(new LayoutSlot(pos, pos, li, s0, s0, t, ascent, descent));
                // Right-to-left words typed into left-to-right text are drawn in reading order's reverse.
                if (line.Any(x => x.Level > 0)) line = Bidi.Reorder(line, x => x.Level);
                foreach (var item in line)
                {
                    var tm = item.Template.Matrix;
                    int after = li < n ? _b.Lines[li].Glyphs.Max(g => g.Op) : -1;
                    var shift = new PdfPoint(item.Offset.X * tm.A + item.Offset.Y * tm.C + item.UserShift.X, item.Offset.X * tm.B + item.Offset.Y * tm.D + item.UserShift.Y);
                    // A sideways glyph's text space: x down the column (the column's -y), y across it (its x).
                    var (la, lb, lc, ld) = item.Sideways ? (-tm.C, -tm.D, tm.A, tm.B) : (tm.A, tm.B, tm.C, tm.D);
                    void Place(OutGlyph glyph, double at, double rise = 0)
                    {
                        var o = new PdfPoint(_b.Origin.X + at * _b.U.X + (t + rise) * _b.V.X + shift.X, _b.Origin.Y + at * _b.U.Y + (t + rise) * _b.V.Y + shift.Y);
                        glyph.Matrix = new PdfMatrix(la, lb, lc, ld, o.X, o.Y);
                        glyph.Line = li;
                        glyph.After = after;
                        output.Add(glyph);
                    }
                    if (item.Glyph != null) Place(item.Glyph, x0);
                    if (item.Cluster != null) foreach (var (glyph, offset, rise) in item.Cluster) Place(glyph, x0 + offset, rise);
                    (ascent, descent) = LayoutResult.Extent(item.Template, _b.Vertical);
                    bool rtl = (item.Level & 1) != 0;
                    slots.Add(new LayoutSlot(item.Start, item.End, li, rtl ? x0 + item.Width : x0, rtl ? x0 : x0 + item.Width, t, ascent, descent));
                    x0 += item.Width;
                }
                li++;
                ii = end;
                firstOfSegment = false;
                if (ii >= items.Count) break;
            }
            if (sync >= 0) break;
            if (segEnd < text.Length && text[segEnd] == PdfContentEditor.ParagraphSeparator) drop += _paragraphGap;
            p = segEnd + 1; // past the line break
        }

        int stop = sync >= 0 ? sync : all;
        for (int i = f; i < stop; i++) gone.UnionWith(_b.Lines[i].Glyphs);
        if (sync >= 0)
        {
            double shift = Base(li) - drop - Base(sync);
            for (int i = sync; i < all; i++) OldSlots(slots, i, li + i - sync, syncAt - _b.LineStarts[sync], shift);
            if (li != sync || Math.Abs(shift) > 1e-6)
            {
                for (int i = sync; i < all; i++)
                    foreach (var g in _b.Lines[i].Glyphs)
                    {
                        gone.Add(g);
                        var o = OutGlyph.From(g);
                        o.Matrix = new PdfMatrix(o.Matrix.A, o.Matrix.B, o.Matrix.C, o.Matrix.D, o.Matrix.E + shift * _b.V.X, o.Matrix.F + shift * _b.V.Y);
                        output.Add(o);
                    }
            }
        }
        return result;
    }

    /// <summary>
    /// Where the characters of old line <paramref name="i"/>, kept as they are, are drawn: as line
    /// <paramref name="line"/> of the new layout, their indexes in the new text <paramref name="offset"/>
    /// on from the old ones, moved <paramref name="shift"/> across the lines. The characters of a glyph
    /// share its advance (a ligature); a gap between words runs from the glyph before it to the one after.
    /// </summary>
    private void OldSlots(List<LayoutSlot> slots, int i, int line, int offset, double shift)
    {
        var glyphs = _b.Lines[i].Glyphs;
        int from = _b.LineStarts[i], to = i + 1 < _b.Lines.Count ? _b.LineStarts[i + 1] : _b.Chars.Count;
        while (to > from && _b.Chars[to - 1].Separator) to--;
        double t = Dot(Sub(glyphs[0].Origin, _b.Origin), _b.V) + shift;
        var levels = _b.Vertical ? null : Bidi.Levels(_b.Text[from..to], Bidi.ParagraphLevel(_b.Text));
        var edges = new (double Lead, double Trail)?[to - from];
        for (int k = from; k < to;)
        {
            int glyph = _b.Chars[k].Glyph, e = k + 1;
            if (glyph < 0) { k++; continue; }
            while (e < to && _b.Chars[e].Glyph == glyph) e++;
            var g = glyphs[glyph];
            double s = Dot(Sub(g.Origin, _b.Origin), _b.U), w = UserAdvance(g);
            bool rtl = levels != null && (levels[k - from] & 1) != 0;
            double lead = rtl ? s + w : s, step = (rtl ? -w : w) / (e - k);
            for (int c = k; c < e; c++) edges[c - from] = (lead + step * (c - k), lead + step * (c - k + 1));
            k = e;
        }
        for (int k = from; k < to; k++)
        {
            var g = _b.Chars[k].Glyph >= 0 ? glyphs[_b.Chars[k].Glyph] : glyphs[0];
            if (edges[k - from] is not { } edge)
            {
                double before = k > from && edges[k - from - 1] is { } b ? b.Trail : edges.FirstOrDefault(x => x != null)?.Lead ?? 0;
                double next = k + 1 < to && edges[k + 1 - from] is { } a ? a.Lead : before;
                edge = (before, next);
                if (k > from && _b.Chars[k - 1].Glyph >= 0) g = glyphs[_b.Chars[k - 1].Glyph];
            }
            var (ascent, descent) = LayoutResult.Extent(g, _b.Vertical);
            slots.Add(new LayoutSlot(k + offset, k + 1 + offset, line, edge.Lead, edge.Trail, t, ascent, descent));
        }
    }

    private static PdfPoint Sub(PdfPoint a, PdfPoint b) => new(a.X - b.X, a.Y - b.Y);

    /// <summary>The glyph whose look an old character has (a space: the glyph before it on its line).</summary>
    private ContentGlyph TemplateOfOld(int k)
    {
        var (line, glyph, _) = _b.Chars[k];
        if (glyph >= 0) return _b.Lines[line].Glyphs[glyph];
        for (int i = k - 1; i >= 0 && _b.Chars[i].Line == line; i--)
            if (_b.Chars[i].Glyph >= 0) return _b.Lines[line].Glyphs[_b.Chars[i].Glyph];
        for (int i = k + 1; i < _b.Chars.Count && _b.Chars[i].Line == line; i++)
            if (_b.Chars[i].Glyph >= 0) return _b.Lines[line].Glyphs[_b.Chars[i].Glyph];
        return _b.Lines[line].Glyphs[0];
    }

    private bool Styled(int from, int to)
    {
        for (int j = from; j < to; j++) if (_styled[j]) return true;
        return false;
    }

    /// <summary>
    /// A template in a new look: <paramref name="style"/> over the template's own. A new size scales
    /// the font size (the text matrix stays: the glyphs grow on the same baseline); a new colour is set
    /// after the template's own colours. A weight, slant or family that is not the face of the
    /// template's document font is noted for <see cref="Want"/>: its characters are then written in the
    /// installed face of that family (by default the installed one that looks like the document's
    /// font) with that weight and slant. The template itself when nothing changes.
    /// </summary>
    private ContentGlyph Restyle(ContentGlyph template, PdfTextStyle style)
    {
        if (_restyled.TryGetValue((template, style), out var done)) return done;
        var st = template.Style;
        var look = st;
        double em = EmHeight(template);
        if (style.Size is > 0 and double size && em > 1e-9 && Math.Abs(size - em) > 1e-6 * size)
            look = look with { FontSize = st.FontSize * size / em };
        if (style.Color is { Count: >= 3 } color)
        {
            var rgb = color.Take(3).Select(c => Math.Clamp(c, 0, 1)).ToArray();
            if (!rgb.SequenceEqual(st.FillRgb))
            {
                string fill = $"{PageContentWalker.F(rgb[0])} {PageContentWalker.F(rgb[1])} {PageContentWalker.F(rgb[2])} rg ";
                look = look with { FillRgb = rgb, StateOps = st.StateOps + fill, ColorOps = st.ColorOps + fill };
            }
        }
        // The face it has: the one asked for before, or its document font's.
        bool asked = _faces.TryGetValue(template, out var had);
        var (name, ownBold, ownItalic) = asked ? (had.Family ?? string.Empty, had.Bold, had.Italic) : PdfContentEditor.FaceOf(st);
        bool bold = style.Bold ?? ownBold, italic = style.Italic ?? ownItalic;
        bool sameFamily = style.FontFamily is not { Length: > 0 } family || (asked ? string.Equals(family, had.Family, StringComparison.OrdinalIgnoreCase) : IsFamilyOf(st, family));
        bool face = asked || !sameFamily || bold != ownBold || italic != ownItalic;
        if (ReferenceEquals(look, st) && !face) return _restyled[(template, style)] = template;

        var result = template.WithStyle(look);
        if (face)
            _faces[result] = (!sameFamily ? style.FontFamily : asked ? had.Family : PdfContentEditor.InstalledFamily(st, _session.Catalog), bold, italic);
        _restyledFrom[result] = (template, style);
        return _restyled[(template, style)] = result;
    }

    // A family the document's font is: by its name ("Helvetica-Bold" is Helvetica) or the installed family that stands in for it.
    private bool IsFamilyOf(GlyphStyle style, string family)
    {
        static string Key(string s) => new(s.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());
        return Key(PdfContentEditor.FaceOf(style).Name).StartsWith(Key(family), StringComparison.Ordinal)
            || string.Equals(PdfContentEditor.InstalledFamily(style, _session.Catalog), family, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The face characters in a template's look are written in when its document font cannot: the one a format edit asked for, or the font's own weight and slant.</summary>
    private (string? Family, bool Bold, bool Italic) Want(ContentGlyph template) =>
        _faces.TryGetValue(template, out var face) ? face : (null, template.Style.Font?.IsBold ?? false, template.Style.Font?.IsItalic ?? false);

    /// <summary>The glyphs (and word gaps) for text[from..to).</summary>
    private List<Item> Items(string text, int from, int to, int[] n2o, ContentGlyph[] template)
    {
        var items = new List<Item>();
        // A word the document's font cannot write in full is written entirely in the installed
        // font: one design per word, never letters of two fonts side by side. So is a word with
        // letters a format edit gives a face the document's font is not.
        var installedWords = new bool[to - from];
        for (int ws = from; ws < to;)
        {
            if (text[ws] == ' ') { ws++; continue; }
            int we = ws;
            while (we < to && text[we] != ' ') we++;
            bool whole = true;
            for (int k = ws; k < we && whole;)
            {
                int len = StringInfo.GetNextTextElementLength(text, k);
                if (_faces.ContainsKey(template[k]) || _session.Encoder(template[k].Style.Font) is not { } enc || !enc.TryEncode(text.Substring(k, len), out _, out _)) whole = false;
                k += len;
            }
            // A cursive or Indic word that changed is shaped again as a whole, in an installed font:
            // the document's glyphs for its letters are in the forms (and order) their old neighbours needed.
            if (whole && text[ws..we].Any(c => ArabicJoining.Joins(c) || IsIndic(c)))
                for (int k = ws; k < we && whole; k++)
                    if (n2o[k] < 0 || (k > ws && n2o[k] != n2o[k - 1] + 1)) whole = false;
            if (!whole) for (int k = ws; k < we; k++) installedWords[k - from] = true;
            ws = we;
        }
        // The text is in reading order (a right-to-left paragraph's too): each line is drawn in the
        // bidirectional algorithm's order, the paragraph's direction being that of the old text.
        var levels = Bidi.Levels(text[from..to], Bidi.ParagraphLevel(_b.Text));
        bool reorder = true;
        // In a column: short digit runs to set as tate-chu-yoko (start to end), and how far an old
        // unit drawn again as it was reaches (its glyphs are drawn again only as a whole).
        var units = _b.Vertical ? TateChuYokoRuns(text, from, to) : null;
        int intactUntil = from;
        int j = from;
        while (j < to)
        {
            bool installedWord = installedWords[j - from];
            if (_b.Vertical)
            {
                if (j >= intactUntil && IntactUnit(text, j, from, to, n2o) is int unitEnd && !Styled(j, unitEnd)) intactUntil = unitEnd;
                if (j >= intactUntil && units!.TryGetValue(j, out int runEnd) && TateChuYokoItem(text[j..runEnd], template[j], installedWord, runEnd) is { } unit)
                {
                    unit.Level = levels[j - from];
                    items.Add(unit);
                    j = runEnd;
                    continue;
                }
            }
            if (installedWord && reorder && text[j] != ' ' && ShapedWord(text, j, to, template[j], levels[j - from]) is { } shaped)
            {
                items.Add(shaped);
                j = shaped.End;
                continue;
            }
            // An old glyph, all of whose characters are still there in order: drawn as it was.
            if (!installedWord && n2o[j] >= 0 && Reusable(n2o[j], j, to, n2o) is { } reuse && !Styled(j, j + reuse.Length) && (reuse.Glyph.TateChuYoko == null || j < intactUntil))
            {
                var m = reuse.Glyph.Matrix;
                var reused = new Item
                {
                    Glyph = OutGlyph.From(reuse.Glyph), Template = reuse.Glyph, Width = UserAdvance(reuse.Glyph), UserScale = Math.Sqrt(m.A * m.A + m.B * m.B),
                    Space = reuse.Glyph.Text.Trim().Length == 0, BreakAfter = reuse.Glyph.Text.EndsWith('-'), End = j + reuse.Length,
                    OldLine = _b.Chars[n2o[j]].Line, OldIndex = _b.Chars[n2o[j]].Glyph, Level = levels[j - from],
                    UserShift = new PdfPoint(-reuse.Glyph.Anchor.X, -reuse.Glyph.Anchor.Y),
                };
                if (reuse.Glyph.Joined is { Count: > 0 } joined) JoinedCluster(reused, reuse.Glyph, joined);
                items.Add(reused);
                j += reuse.Length;
                continue;
            }
            var tmpl = template[j];
            int length = text[j] == ' ' ? 1 : StringInfo.GetNextTextElementLength(text, j);
            string element = text.Substring(j, length);
            // Right to left, a bracket is drawn (and reads) as its mirror image.
            if ((levels[j - from] & 1) != 0 && length == 1 && Bidi.Mirror(element[0]) is int mirrored) element = ((char)mirrored).ToString();
            bool space = element == " ";
            if (_b.Vertical)
            {
                // In a column, each character is upright or turned sideways as UAX #50 has it.
                if (tmpl.TateChuYoko != null) tmpl = ColumnTemplate(tmpl);
                bool sideways = SetSideways(element, tmpl);
                if (!sideways && tmpl.Sideways) tmpl = ColumnTemplate(tmpl);
                else if (sideways && !tmpl.Sideways && SidewaysItem(element, tmpl, installedWord, j + length) is { } turned)
                {
                    turned.Level = levels[j - from];
                    items.Add(turned);
                    j += length;
                    continue;
                }
            }
            var style = tmpl.Style;
            bool vertical = style.Vertical;
            // Text space to user space along the line: the x axis, or down the column.
            double userScale = vertical ? Math.Sqrt(tmpl.Matrix.C * tmpl.Matrix.C + tmpl.Matrix.D * tmpl.Matrix.D) : Math.Sqrt(tmpl.Matrix.A * tmpl.Matrix.A + tmpl.Matrix.B * tmpl.Matrix.B);
            var (family, bold, italic) = Want(tmpl);
            var item = new Item
            {
                Template = tmpl, Space = space, BreakAfter = element is "-" or "‐" or "–", End = j + length, UserScale = userScale,
                // Next to an old sideways glyph, on its baseline.
                UserShift = new PdfPoint(-tmpl.Anchor.X, -tmpl.Anchor.Y),
            };
            var wordInstalled = installedWord && !space ? _session.EncodeWithInstalled(element, style, bold, italic, vertical, family) : null;
            if (wordInstalled is { } inWord)
            {
                if (vertical) Upright(item, inWord, style, userScale, element);
                else
                {
                    double advance = (inWord.Width0 / 1000.0 * style.FontSize + style.CharSpacing) * style.Scaling / 100.0;
                    item.Glyph = new OutGlyph { Code = inWord.Code, Style = inWord.Style, Advance = advance, Text = element };
                    item.Width = advance * userScale;
                }
            }
            else if (_session.Encoder(style.Font) is { } encoder && encoder.TryEncode(element, out var code, out double w0))
            {
                bool wordSpace = code.Length == 1 && code[0] == 32;
                double advance;
                if (vertical && style.Font is { } vfont)
                {
                    // Down the column by the font's vertical advance (negative in text space).
                    vfont.ReadCode(code, 0, out _, out int cid);
                    advance = vfont.GetVerticalMetrics(cid).W1y / 1000.0 * style.FontSize + style.CharSpacing + (wordSpace ? style.WordSpacing : 0);
                    item.Width = -advance * userScale;
                }
                else
                {
                    advance = (w0 / 1000.0 * style.FontSize + style.CharSpacing + (wordSpace ? style.WordSpacing : 0)) * style.Scaling / 100.0;
                    item.Width = advance * userScale;
                }
                item.Glyph = new OutGlyph { Code = code, Style = style, Advance = advance, Text = element };
            }
            else if (space)
            {
                item.Width = _b.WordGap; // the font has no space: the gap alone separates the words
            }
            else if (_session.EncodeWithInstalled(element, style, bold, italic, vertical, family) is { } installed)
            {
                if (vertical) Upright(item, installed, style, userScale, element);
                else
                {
                    double advance = (installed.Width0 / 1000.0 * style.FontSize + style.CharSpacing) * style.Scaling / 100.0;
                    item.Glyph = new OutGlyph { Code = installed.Code, Style = installed.Style, Advance = advance, Text = element };
                    item.Width = advance * userScale;
                }
            }
            else
            {
                _session.Warnings.Add($"No font has the character \"{element}\"; it was left out.");
                j += length;
                continue;
            }
            item.Level = levels[j - from];
            items.Add(item);
            j += length;
        }
        for (int k = 0; k < items.Count; k++) items[k].Start = k == 0 ? from : items[k - 1].End;
        Kern(items);
        return items;
    }

    // A glyph of an installed font, embedded for vertical writing (Identity-V with the default
    // vertical metrics), upright in a column: centred across it, its em box hanging from the pen,
    // advancing one em down.
    private static void Upright(Item item, (byte[] Code, double Width0, GlyphStyle Style) encoded, GlyphStyle column, double userScale, string element)
    {
        double advance = -column.FontSize + column.CharSpacing;
        item.Glyph = new OutGlyph { Code = encoded.Code, Style = encoded.Style, Advance = advance, Text = element };
        item.Width = -advance * userScale;
    }

    /// <summary>
    /// Whether a character is set turned sideways in a column: R characters (Latin, digits, Greek,
    /// Cyrillic, spaces) are, and Tr ones the fonts have no vertical form for (UAX #50). A letter
    /// or digit that replaces one the document set upright (Latin letters in a vertical font) stays
    /// upright like it.
    /// </summary>
    private bool SetSideways(string element, ContentGlyph template)
    {
        var orientation = VerticalOrientation.Of(element);
        if (orientation is VerticalOrientationClass.U or VerticalOrientationClass.Tu) return false;
        if (template.Style.Vertical && template.Text.Length > 0 && char.IsLetterOrDigit(template.Text, 0) && VerticalOrientation.Of(template.Text) == VerticalOrientationClass.R) return false;
        if (orientation == VerticalOrientationClass.Tr)
        {
            var column = template.Sideways ? ColumnTemplate(template) : template;
            var style = column.Style;
            var (family, bold, italic) = Want(column);
            bool encodes = !_faces.ContainsKey(column) && _session.Encoder(style.Font) is { } enc && enc.TryEncode(element, out _, out _);
            return !encodes && !_session.HasVerticalForm(element, style, bold, italic, family);
        }
        return true;
    }

    private static bool IsUnitChar(char c) => char.IsAsciiDigit(c) || c is '!' or '?';

    /// <summary>
    /// The runs of new text to set as tate-chu-yoko under the editing options, by start: runs of
    /// half-width digits short enough (one or two, or up to three), and "!!", "!?", "?!", "??", with
    /// no Latin letter, digit or space next to them (at least one neighbour, an ideograph or kana).
    /// </summary>
    private Dictionary<int, int> TateChuYokoRuns(string text, int from, int to)
    {
        var runs = new Dictionary<int, int>();
        int max = _session.TateChuYoko switch { PdfTateChuYoko.TwoDigits => 2, PdfTateChuYoko.UpToThree => 3, _ => 0 };
        if (max == 0) return runs;
        for (int i = from; i < to;)
        {
            if (!IsUnitChar(text[i])) { i++; continue; }
            int e = i;
            while (e < to && IsUnitChar(text[e])) e++;
            string run = text[i..e];
            bool digits = run.All(char.IsAsciiDigit), marks = run.Length == 2 && run.All(c => c is '!' or '?');
            bool before = i > from, after = e < to;
            if ((digits && run.Length <= max || marks) && (before || after) && (!before || Upright(text, i - 1, true)) && (!after || Upright(text, e, false)))
                runs[i] = e;
            i = e;
        }
        return runs;

        static bool Upright(string text, int k, bool backwards)
        {
            int cp = backwards && char.IsLowSurrogate(text[k]) && k > 0 && char.IsHighSurrogate(text[k - 1]) ? char.ConvertToUtf32(text[k - 1], text[k])
                : !backwards && char.IsHighSurrogate(text[k]) && k + 1 < text.Length && char.IsLowSurrogate(text[k + 1]) ? char.ConvertToUtf32(text[k], text[k + 1]) : text[k];
            return VerticalOrientation.Of(cp) != VerticalOrientationClass.R;
        }
    }

    /// <summary>
    /// Where an old tate-chu-yoko unit that starts at new position <paramref name="j"/> ends, when
    /// all its characters are still there in order with nothing added to its run: it is drawn again
    /// as it was. Null otherwise (its characters are then set again like typed ones).
    /// </summary>
    private int? IntactUnit(string text, int j, int from, int to, int[] n2o)
    {
        if (n2o[j] < 0) return null;
        var (line, glyph, _) = _b.Chars[n2o[j]];
        if (glyph < 0 || _b.Lines[line].Glyphs[glyph] is not { TateChuYoko: { } head }) return null;
        int k0 = n2o[j];
        if (k0 > 0 && OldUnitOf(k0 - 1) == head) return null; // not its first character
        int length = 0;
        while (k0 + length < _b.Chars.Count && OldUnitOf(k0 + length) == head) length++;
        if (j + length > to) return null;
        for (int i = 0; i < length; i++)
            if (n2o[j + i] != k0 + i) return null;
        bool Extends(int i) => i >= from && i < to && (IsUnitChar(text[i]) || char.IsAsciiLetter(text[i]));
        return Extends(j - 1) || Extends(j + length) ? null : j + length;
    }

    private ContentGlyph? OldUnitOf(int k)
    {
        var (line, glyph, sep) = _b.Chars[k];
        return sep || glyph < 0 ? null : _b.Lines[line].Glyphs[glyph].TateChuYoko;
    }

    /// <summary>
    /// A run of digits set as tate-chu-yoko in a column: its glyphs upright and side by side,
    /// horizontally (the horizontal form of the column's font, the font of the old unit it replaces,
    /// or an installed font), centred across the column on one baseline that centres them in an em,
    /// compressed with Tz to an em wide when they are wider, and taking one em down the column.
    /// A single digit takes the column font's full-width digit instead when it has one (reading as
    /// the digit typed). Null when no font has the run.
    /// </summary>
    private Item? TateChuYokoItem(string run, ContentGlyph template, bool installedWord, int end)
    {
        var column = template.Style.Vertical ? template : ColumnTemplate(template);
        if (!column.Style.Vertical) return null;
        var cs = column.Style;
        double fs = cs.FontSize;
        var m = column.Matrix;
        double userScale = Math.Sqrt(m.C * m.C + m.D * m.D), across = Math.Sqrt(m.A * m.A + m.B * m.B);
        var (family, bold, italic) = Want(column);
        if (run.Length == 1 && char.IsAsciiDigit(run[0]) && !installedWord && cs.Font is { } vfont && _session.Encoder(vfont) is { } own
            && own.TryEncode(((char)(run[0] - '0' + 0xFF10)).ToString(), out var full, out _))
        {
            vfont.ReadCode(full, 0, out _, out int cid);
            double advance = vfont.GetVerticalMetrics(cid).W1y / 1000.0 * fs + cs.CharSpacing;
            return new Item
            {
                Template = column, UserScale = userScale, End = end, Width = -advance * userScale,
                Glyph = new OutGlyph { Code = full, Style = cs, Advance = advance, Text = run, Actual = new ActualTextSpan(run) },
            };
        }

        List<(byte[] Code, double Width0)>? Encode(Fonts.PdfFont? font)
        {
            if (_session.Encoder(font) is not { } encoder) return null;
            var codes = new List<(byte[], double)>();
            foreach (char c in run)
            {
                if (!encoder.TryEncode(c.ToString(), out var code, out double w0)) return null;
                codes.Add((code, w0));
            }
            return codes;
        }
        List<(byte[] Code, double Width0)> glyphs;
        GlyphStyle style;
        double centre;
        if (!installedWord && template.TateChuYoko != null && Encode(template.Style.Font) is { } again)
            (glyphs, style, centre) = (again, template.Style with { Scaling = cs.Scaling }, SidewaysCentre(template.Style.Font));
        else if (!installedWord && Encode(cs.Font) is { } own2 && _session.HorizontalForm(cs) is { } horizontal)
            (glyphs, style, centre) = (own2, horizontal, SidewaysCentre(cs.Font));
        else if (_session.EncodeUnitWithInstalled(run, cs, bold, italic, family) is { } installed)
            (glyphs, style, centre) = (installed.Glyphs, installed.Style, _session.SidewaysCentre(installed.Style.FontResource));
        else return null;

        double size = style.FontSize, width = glyphs.Sum(g => (g.Width0 / 1000.0 * size + style.CharSpacing) * style.Scaling / 100.0);
        if (width <= 0) return null;
        if (width > fs) style = style with { Scaling = style.Scaling * fs / width };
        var cluster = new List<(OutGlyph, double, double)>();
        double x = -Math.Min(width, fs) / 2;
        for (int i = 0; i < glyphs.Count; i++)
        {
            double advance = (glyphs[i].Width0 / 1000.0 * size + style.CharSpacing) * style.Scaling / 100.0;
            // Along the column at the pen; across it (the item's rise) from the centre line.
            cluster.Add((new OutGlyph { Code = glyphs[i].Code, Style = style, Advance = advance, Text = run[i].ToString() }, 0, x * across));
            x += advance;
        }
        return new Item
        {
            Template = column, Cluster = cluster, UserScale = userScale, End = end, Width = (fs - cs.CharSpacing) * userScale,
            // The baseline from the pen (the slot's top), in the column's text space: the glyphs' middle at the slot's.
            Offset = new PdfPoint(0, -fs / 2 - centre * size),
        };
    }

    /// <summary>The upright glyph of the column a sideways glyph is in, nearest to it: the look of upright characters typed next to it.</summary>
    private ContentGlyph ColumnTemplate(ContentGlyph sideways)
    {
        // A restyled glyph's column, in the same new look.
        if (_restyledFrom.TryGetValue(sideways, out var restyled)) return Restyle(ColumnTemplate(restyled.From), restyled.Style);
        foreach (var line in _b.Lines.OrderBy(l => l.Glyphs.Contains(sideways) ? 0 : 1))
        {
            int at = line.Glyphs.IndexOf(sideways);
            var best = line.Glyphs.Select((g, i) => (g, i)).Where(x => x.g.Style.Vertical).OrderBy(x => at < 0 ? x.i : Math.Abs(x.i - at)).Select(x => x.g).FirstOrDefault();
            if (best != null) return best;
        }
        return sideways;
    }

    /// <summary>
    /// A character turned sideways in the column of <paramref name="column"/>: in the horizontal form
    /// of the column's own font (its horizontal advances), else an installed font, drawn with the
    /// column's frame turned a quarter clockwise, its baseline set so it is centred across the column,
    /// and advancing down the column by its horizontal advance.
    /// </summary>
    private Item? SidewaysItem(string element, ContentGlyph column, bool installedWord, int end)
    {
        var style = column.Style;
        double fs = style.FontSize, centre;
        byte[] code;
        double w0;
        GlyphStyle turned;
        if (!installedWord && _session.Encoder(style.Font) is { } encoder && encoder.TryEncode(element, out var own, out double ownWidth) && _session.HorizontalForm(style) is { } horizontal)
        {
            (code, w0, turned, centre) = (own, ownWidth, horizontal, SidewaysCentre(style.Font));
        }
        else if (element != " " && Want(column) is var (family, bold, italic) && _session.EncodeWithInstalled(element, style, bold, italic, family: family) is { } installed)
        {
            (code, w0, turned, centre) = (installed.Code, installed.Width0, installed.Style, _session.SidewaysCentre(installed.Style.FontResource));
        }
        else return null;
        var m = column.Matrix;
        double userScale = Math.Sqrt(m.C * m.C + m.D * m.D);
        double advance = (w0 / 1000.0 * fs + style.CharSpacing) * style.Scaling / 100.0;
        return new Item
        {
            Template = column, Sideways = true, Space = element == " ", BreakAfter = element is "-" or "‐" or "–", End = end,
            Glyph = new OutGlyph { Code = code, Style = turned, Advance = advance, Text = element },
            Width = advance * userScale, UserScale = userScale,
            Offset = new PdfPoint(-centre * fs, 0), // across the column, from its centre line to the baseline
        };
    }

    // The glyphs of an /ActualText span (an Indic syllable) move as one, keeping where each sits in it.
    private void JoinedCluster(Item item, ContentGlyph head, List<ContentGlyph> joined)
    {
        var all = joined.Prepend(head).ToList();
        double S(ContentGlyph g) => Dot(Sub(g.Origin, _b.Origin), _b.U);
        double T(ContentGlyph g) => Dot(Sub(g.Origin, _b.Origin), _b.V);
        double left = all.Min(S), right = all.Max(g => S(g) + UserAdvance(g)), baseline = T(head);
        item.Cluster = all.Select(g => (OutGlyph.From(g), S(g) - left, T(g) - baseline)).ToList();
        item.Glyph = null;
        item.Width = Math.Max(right - left, 0);
    }

    private static bool IsIndic(char c) => c is >= 'ऀ' and <= '෿'; // Devanagari to Sinhala

    private static bool IsRightToLeft(char c) => c is >= '\u0590' and <= '\u08FF' or >= '\uFB1D' and <= '\uFDFF' or >= '\uFE70' and <= '\uFEFF';

    /// <summary>
    /// A word in a right-to-left, cursive or Indic script, shaped in the first installed font that has
    /// all of it (joining forms, ligatures, syllable order), as one item; null for other words.
    /// </summary>
    private Item? ShapedWord(string text, int start, int to, ContentGlyph template, int level)
    {
        int end = start;
        while (end < to && text[end] != ' ') end++;
        string word = text[start..end];
        bool rtl = word.Any(IsRightToLeft);
        if (!rtl && !word.Any(IsIndic)) return null;
        var style = template.Style;
        var (family, bold, italic) = Want(template);
        // Only faces whose character maps have the word's characters are loaded.
        int[] needed = word.Where(c => !char.IsSurrogate(c) && char.GetUnicodeCategory(c) != UnicodeCategory.Format).Select(c => (int)c).Distinct().ToArray();
        var builder = _session.Chain(style.Font, bold, italic, characters: needed, family: family).FirstOrDefault(b => word.All(c => char.IsSurrogate(c) || char.GetUnicodeCategory(c) == UnicodeCategory.Format || b.Font.GlyphFor(c) > 0));
        if (builder == null) return null;
        double userScale = Math.Sqrt(template.Matrix.A * template.Matrix.A + template.Matrix.B * template.Matrix.B);
        var shapedStyle = style with { FontResource = builder.ResourceName, Font = null, WordSpacing = 0 };
        var cluster = new List<(OutGlyph, double, double)>();
        double x = 0, rise = Math.Sqrt(template.Matrix.C * template.Matrix.C + template.Matrix.D * template.Matrix.D);
        foreach (var (g, _) in TextShaper.ShapeLine(word, _ => builder, b => b.Font))
        {
            if (g.Gid <= 0) continue;
            bool mark = g.Advance == 0;
            double advance = ((g.Advance ?? builder.Font.Advance(g.Gid)) / 1000.0 * style.FontSize + (mark ? 0 : style.CharSpacing)) * style.Scaling / 100.0;
            double dx = g.Dx / 1000.0 * style.FontSize * style.Scaling / 100.0 * userScale, dy = g.Dy / 1000.0 * style.FontSize * rise;
            cluster.Add((new OutGlyph { Code = builder.Encode(g.Gid, g.Text), Style = shapedStyle, Advance = advance, Text = g.Text, Actual = g.Actual }, x + dx, dy));
            x += advance * userScale;
        }
        if (cluster.Count == 0) return null;
        return new Item { Template = template, Cluster = cluster, Width = x, UserScale = userScale, End = end, Level = rtl ? Math.Max(level, 1) : level };
    }

    // Glyphs that were side by side stay as far apart as they were (the document's own kerning and
    // tracking); a new glyph next to another is kerned the way its font kerns that pair.
    private void Kern(List<Item> items)
    {
        for (int i = 1; i < items.Count; i++)
        {
            var a = items[i - 1];
            var b = items[i];
            if (a.Glyph == null || b.Glyph == null || a.Space || b.Space || a.Level > 0 || b.Level > 0) continue;
            if (a.OldLine >= 0 && b.OldLine == a.OldLine && b.OldIndex == a.OldIndex + 1)
            {
                var line = _b.Lines[a.OldLine].Glyphs;
                double d = Dot(Sub(line[b.OldIndex].Origin, line[a.OldIndex].Origin), _b.U);
                if (d > 0 && Math.Abs(d - a.Width) < 0.3 * EmHeight(line[a.OldIndex])) a.Width = d;
                continue;
            }
            var st = a.Glyph.Style;
            if (_b.Vertical) continue;
            double k = _session.Kerning(st, a.Glyph.Code, a.Glyph.Text, b.Glyph.Style, b.Glyph.Code, b.Glyph.Text);
            if (k != 0) a.Width += k / 1000.0 * st.FontSize * st.Scaling / 100.0 * a.UserScale;
        }
    }

    /// <summary>The old glyph that old character <paramref name="k"/> starts, when all its characters map, in order, from new position <paramref name="j"/>.</summary>
    private (ContentGlyph Glyph, int Length)? Reusable(int k, int j, int to, int[] n2o)
    {
        var (line, glyph, sep) = _b.Chars[k];
        if (sep || glyph < 0) return null;
        if (k > 0 && _b.Chars[k - 1].Line == line && _b.Chars[k - 1].Glyph == glyph) return null; // not the glyph's first character
        int length = 0;
        while (k + length < _b.Chars.Count && _b.Chars[k + length].Line == line && _b.Chars[k + length].Glyph == glyph && !_b.Chars[k + length].Separator) length++;
        if (j + length > to) return null;
        for (int i = 0; i < length; i++)
            if (n2o[j + i] != k + i) return null;
        return (_b.Lines[line].Glyphs[glyph], length);
    }
}
