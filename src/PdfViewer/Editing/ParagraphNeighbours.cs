using System;
using System.Collections.Generic;
using PdfEngine.Geometry;

namespace PdfViewer.Editing;

/// <summary>
/// A paragraph or image of a page where it is: its box in user space and, for text, the direction of
/// its baseline, and whether it is written in vertical lines.
/// </summary>
public readonly record struct PlacedContent(int Id, PdfRect Bounds, double AngleDegrees, bool IsText, bool Vertical = false);

/// <summary>Which paragraph of a page comes directly above or below another, in reading order.</summary>
public static class ParagraphNeighbours
{
    // How far two paragraphs' boxes may reach into each other and still be one above the other (user units).
    private const double Slack = 3;

    /// <summary>
    /// The paragraph that can be joined to <paramref name="from"/>: the nearest text below it (or above),
    /// across its lines, beside it along them. Null when there is none, or when the nearest runs another
    /// way (no other paragraph may come between).
    /// </summary>
    public static int? Find(PlacedContent from, IEnumerable<PlacedContent> others, bool below)
    {
        ArgumentNullException.ThrowIfNull(others);
        // Vertical paragraphs follow each other across columns, not one below another; they are not joined.
        if (from.Vertical) return null;
        double a = from.AngleDegrees * Math.PI / 180;
        var u = new PdfPoint(Math.Cos(a), Math.Sin(a));
        var v = new PdfPoint(-Math.Sin(a), Math.Cos(a));
        var (along0, along1) = Extent(from.Bounds, u);
        var (across0, across1) = Extent(from.Bounds, v);
        PlacedContent? best = null;
        double bestDistance = double.MaxValue;
        foreach (var other in others)
        {
            if (!other.IsText || other.Id == from.Id) continue;
            var (oAlong0, oAlong1) = Extent(other.Bounds, u);
            if (Math.Min(along1, oAlong1) - Math.Max(along0, oAlong0) <= 0) continue;
            var (oAcross0, oAcross1) = Extent(other.Bounds, v);
            // "Up" is across the lines: below is lower along v.
            double distance = below ? across0 - oAcross1 : oAcross0 - across1;
            if (distance < -Slack || (below ? oAcross0 >= across0 : oAcross1 <= across1)) continue;
            if (distance < bestDistance)
            {
                bestDistance = distance;
                best = other;
            }
        }
        if (best is not { } found) return null;
        double turn = Math.Abs(((found.AngleDegrees - from.AngleDegrees) % 360 + 540) % 360 - 180);
        return turn < 0.5 && !found.Vertical ? found.Id : null;
    }

    /// <summary>Whether two boxes share more than a sliver (a point each way): lines that only touch do not.</summary>
    public static bool Overlap(PdfRect a, PdfRect b) =>
        Math.Min(a.X + a.Width, b.X + b.Width) - Math.Max(a.X, b.X) > 1 && Math.Min(a.Y + a.Height, b.Y + b.Height) - Math.Max(a.Y, b.Y) > 1;

    private static (double Low, double High) Extent(PdfRect r, PdfPoint axis)
    {
        double low = double.MaxValue, high = double.MinValue;
        foreach (var (x, y) in new[] { (r.X, r.Y), (r.X + r.Width, r.Y), (r.X, r.Y + r.Height), (r.X + r.Width, r.Y + r.Height) })
        {
            double d = x * axis.X + y * axis.Y;
            low = Math.Min(low, d);
            high = Math.Max(high, d);
        }
        return (low, high);
    }
}
