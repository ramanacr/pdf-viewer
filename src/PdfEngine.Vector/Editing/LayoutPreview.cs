using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using PdfEngine.Geometry;
using static PdfEngine.Vector.Editing.TextBlocks;

namespace PdfEngine.Vector.Editing;

/// <summary>
/// Where characters <see cref="From"/> to <see cref="To"/> of the new text are drawn, in the block's
/// frame (along its lines from its origin, and across them): on line <see cref="Line"/> of the new
/// layout, from the leading edge of the first (<see cref="Lead"/>) to the trailing edge of the last
/// (<see cref="Trail"/>; less than the lead right to left). An empty slot marks where a line starts.
/// A space or line break a line ends with has none: its caret stop is at the end of the line.
/// </summary>
internal readonly record struct LayoutSlot(int From, int To, int Line, double Lead, double Trail, double Baseline, double Ascent, double Descent);

/// <summary>What <see cref="BlockLayout"/> made of a paragraph's new text.</summary>
internal sealed class LayoutResult
{
    /// <summary>The old glyphs taken out, and the glyphs drawn instead.</summary>
    public HashSet<ContentGlyph> Gone { get; } = new();
    public List<OutGlyph> Output { get; } = new();
    /// <summary>The new text as laid out (<see cref="Normalize"/>).</summary>
    public required string Text { get; init; }
    /// <summary>Where every character is, lines left alone included.</summary>
    public List<LayoutSlot> Slots { get; } = new();

    /// <summary>
    /// The text as it is laid out: line breaks as '\n', tabs as spaces, composed (NFC), with where each
    /// offset of the text given is in it (<paramref name="map"/>, one past the end included).
    /// </summary>
    public static string Normalize(string text, out int[] map)
    {
        map = new int[text.Length + 1];
        var sb = new StringBuilder(text.Length);
        for (int i = 0; i < text.Length;)
        {
            // A text element ("\r\n" is one) composes on its own: composition does not reach past one.
            int length = StringInfo.GetNextTextElementLength(text, i);
            string element = text.Substring(i, length);
            for (int k = 0; k < length; k++) map[i + k] = sb.Length;
            sb.Append(element is "\r\n" or "\r" ? "\n" : element == "\t" ? " " : element.Normalize(NormalizationForm.FormC));
            i += length;
        }
        map[text.Length] = sb.Length;
        return sb.ToString();
    }

    /// <summary>How far a glyph's line reaches up and down from its baseline in user units (in a column: to each side of its centre line).</summary>
    public static (double Ascent, double Descent) Extent(ContentGlyph g, bool vertical)
    {
        double em = EmHeight(g);
        if (vertical) return (em / 2, em / 2);
        var font = g.Style.Font;
        return ((font != null ? Math.Max(font.Ascent, 0.7) : 0.9) * em, -(font != null ? Math.Min(font.Descent, -0.15) : -0.25) * em);
    }

    /// <summary>
    /// The preview of this layout of <paramref name="block"/>'s new text: its lines and caret stops in
    /// user space. A caret goes at the leading edge of its character, a character of several in one
    /// glyph (a ligature, a shaped cluster) at its share of the glyph's advance. Right to left the
    /// leading edge is the right one, so stops step backwards along the baseline in a right-to-left run
    /// (where runs of both directions meet, the stop at the boundary is that of the character after it).
    /// In vertical text the stops run down the column on its centre line, the caret drawn across it.
    /// Digits set together in one slot of a column (tate-chu-yoko) all have their stops at the slot's top.
    /// </summary>
    public PdfTextPreview ToPreview(TextBlock block, IReadOnlyList<string> warnings)
    {
        PdfPoint At(double s, double t) => new(block.Origin.X + s * block.U.X + t * block.V.X, block.Origin.Y + s * block.U.Y + t * block.V.Y);

        int length = Text.Length;
        var covering = new int[length];
        Array.Fill(covering, -1);
        var starts = new Dictionary<int, int>();
        for (int i = 0; i < Slots.Count; i++)
        {
            var slot = Slots[i];
            if (slot.To == slot.From) starts.TryAdd(slot.From, i);
            for (int c = Math.Max(slot.From, 0); c < Math.Min(slot.To, length); c++) covering[c] = i;
        }

        // Each position: before its character; else (a line break, the end) after the one before it,
        // or at the start of its line when it is empty.
        var stops = new List<(int Line, double S, double T, double Ascent, double Descent)>(length + 1);
        for (int c = 0; c <= length; c++)
        {
            if (c < length && covering[c] is int i and >= 0)
            {
                var slot = Slots[i];
                double share = (slot.Trail - slot.Lead) / (slot.To - slot.From);
                stops.Add((slot.Line, slot.Lead + share * (c - slot.From), slot.Baseline, slot.Ascent, slot.Descent));
            }
            else if (starts.TryGetValue(c, out int start) && (c == 0 || covering[c - 1] < 0 || Slots[covering[c - 1]].Line != Slots[start].Line))
            {
                var slot = Slots[start];
                stops.Add((slot.Line, slot.Lead, slot.Baseline, slot.Ascent, slot.Descent));
            }
            else if (c > 0 && covering[c - 1] is int before and >= 0)
            {
                var slot = Slots[before];
                stops.Add((slot.Line, slot.Trail, slot.Baseline, slot.Ascent, slot.Descent));
            }
            else if (c > 0) stops.Add(stops[^1]);
            else
            {
                var (ascent, descent) = Extent(block.Lines[0].Glyphs[0], block.Vertical);
                stops.Add((0, Dot(new PdfPoint(block.Lines[0].Glyphs[0].Origin.X - block.Origin.X, block.Lines[0].Glyphs[0].Origin.Y - block.Origin.Y), block.U), 0, ascent, descent));
            }
        }

        var lines = new List<PdfPreviewLine>();
        foreach (var group in Slots.GroupBy(s => s.Line).OrderBy(g => g.Key))
        {
            var chars = group.Where(s => s.To > s.From).ToList();
            int first = chars.Count > 0 ? chars.Min(s => s.From) : group.Min(s => s.From);
            int end = chars.Count > 0 ? chars.Max(s => s.To) : first;
            var drawn = chars.Count > 0 ? chars : group.ToList();
            double s0 = drawn.Min(s => Math.Min(s.Lead, s.Trail)), s1 = drawn.Max(s => Math.Max(s.Lead, s.Trail));
            double t = group.First().Baseline, ascent = group.Max(s => s.Ascent), descent = group.Max(s => s.Descent);
            var corners = new[] { At(s0, t - descent), At(s1, t - descent), At(s0, t + ascent), At(s1, t + ascent) };
            double x0 = corners.Min(p => p.X), y0 = corners.Min(p => p.Y);
            var box = new PdfRect(x0, y0, corners.Max(p => p.X) - x0, corners.Max(p => p.Y) - y0);
            lines.Add(new PdfPreviewLine(first, end - first, At(s0, t), At(s1, t), ascent, descent, box));
        }

        // How far down (across the lines) the paragraph reached before, and does now.
        double oldBottom = block.Lines.Min(l => Dot(new PdfPoint(l.Glyphs[0].Origin.X - block.Origin.X, l.Glyphs[0].Origin.Y - block.Origin.Y), block.V) - l.Glyphs.Max(g => Extent(g, block.Vertical).Descent));
        double newBottom = Slots.Count > 0 ? Slots.Min(s => s.Baseline - s.Descent) : oldBottom;

        return new PdfTextPreview
        {
            Text = Text,
            Lines = lines,
            Carets = stops.Select((s, c) => new PdfCaretStop(c, s.Line, At(s.S, s.T), At(s.S, s.T + s.Ascent), At(s.S, s.T - s.Descent))).ToList(),
            Bounds = lines.Count > 0 ? lines.Select(l => l.Bounds).Aggregate(Union) : default,
            Overflows = newBottom < oldBottom - 0.5,
            Warnings = warnings.Distinct().ToList(),
        };
    }
}
