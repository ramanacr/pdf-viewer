using System.Globalization;

namespace PdfEngine.Vector.Create;

/// <summary>An RGB colour, each component from 0 to 1.</summary>
public sealed record PdfFlowColor(double R, double G, double B)
{
    /// <summary>Black.</summary>
    public static PdfFlowColor Black { get; } = new(0, 0, 0);

    /// <summary>White.</summary>
    public static PdfFlowColor White { get; } = new(1, 1, 1);

    /// <summary>A colour from 0–255 components.</summary>
    public static PdfFlowColor FromRgb(byte r, byte g, byte b) => new(r / 255.0, g / 255.0, b / 255.0);

    /// <summary>A colour from "#rrggbb" or "#rgb"; null when the text is not one.</summary>
    public static PdfFlowColor? FromHex(string? hex)
    {
        if (string.IsNullOrWhiteSpace(hex)) return null;
        string h = hex.Trim().TrimStart('#');
        if (h.Length == 3) h = string.Concat(h.Select(c => new string(c, 2)));
        if (h.Length != 6 || !int.TryParse(h, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int v)) return null;
        return FromRgb((byte)(v >> 16), (byte)(v >> 8), (byte)v);
    }
}

/// <summary>How the lines of a paragraph sit between its margins.</summary>
public enum PdfFlowAlignment
{
    /// <summary>At the left margin.</summary>
    Left,
    /// <summary>Centred.</summary>
    Center,
    /// <summary>At the right margin.</summary>
    Right,
    /// <summary>Spread to both margins by widening the spaces; the last line, and lines that end with a line break, stay at the left.</summary>
    Justify,
}

/// <summary>
/// The look of text. <see cref="FontFamily"/> "Helvetica", "Times" (or "Times-Roman") and "Courier"
/// are the standard PDF fonts, which every reader has and which are not embedded; any other family
/// is looked up in the document's <see cref="PdfFlowDocument.Fonts"/> and embedded as a subset, and
/// Helvetica is used when it is not installed.
/// </summary>
public sealed record PdfFlowStyle
{
    /// <summary>The font family.</summary>
    public string FontFamily { get; init; } = "Helvetica";

    /// <summary>The font size in points.</summary>
    public double FontSize { get; init; } = 11;

    /// <summary>Bold.</summary>
    public bool Bold { get; init; }

    /// <summary>Italic.</summary>
    public bool Italic { get; init; }

    /// <summary>A line under the text.</summary>
    public bool Underline { get; init; }

    /// <summary>A line through the text.</summary>
    public bool Strikethrough { get; init; }

    /// <summary>The text colour.</summary>
    public PdfFlowColor Color { get; init; } = PdfFlowColor.Black;
}

/// <summary>A piece of text with one style. A "\n" in the text breaks the line; a tab is a space.</summary>
/// <param name="Text">The text.</param>
/// <param name="Style">The style, or null for the paragraph's.</param>
public sealed record PdfFlowRun(string Text, PdfFlowStyle? Style = null);

/// <summary>Content that is laid out from the top of a page down, and continues on the next page.</summary>
public abstract record PdfFlowBlock;

/// <summary>A paragraph: runs of text set in lines that wrap at spaces and after hyphens.</summary>
public record PdfFlowParagraph : PdfFlowBlock
{
    /// <summary>An empty paragraph.</summary>
    public PdfFlowParagraph() { }

    /// <summary>A paragraph of one run in the paragraph style.</summary>
    public PdfFlowParagraph(string text) => Runs = [new PdfFlowRun(text)];

    /// <summary>A paragraph of the given runs.</summary>
    public PdfFlowParagraph(IEnumerable<PdfFlowRun> runs) => Runs = runs.ToList();

    /// <summary>The text.</summary>
    public IReadOnlyList<PdfFlowRun> Runs { get; init; } = [];

    /// <summary>The style of runs that have none; null for the document's <see cref="PdfFlowDocument.DefaultStyle"/>.</summary>
    public PdfFlowStyle? Style { get; init; }

    /// <summary>The alignment of the lines.</summary>
    public PdfFlowAlignment Alignment { get; init; }

    /// <summary>Space above, in points; dropped at the top of a page.</summary>
    public double SpaceBefore { get; init; }

    /// <summary>Space below, in points; dropped at the top of a page.</summary>
    public double SpaceAfter { get; init; } = 6;

    /// <summary>Extra indent of the first line (negative for a hanging indent), in points.</summary>
    public double FirstLineIndent { get; init; }

    /// <summary>Indent from the left margin, in points.</summary>
    public double LeftIndent { get; init; }

    /// <summary>Indent from the right margin, in points.</summary>
    public double RightIndent { get; init; }

    /// <summary>The line height as a multiple of the largest font size on the line.</summary>
    public double LineSpacing { get; init; } = 1.2;

    /// <summary>The paragraph is kept on the same page as the start of the next block.</summary>
    public bool KeepWithNext { get; init; }
}

/// <summary>
/// A heading: a paragraph that is never the last thing on a page, and an entry of the document
/// outline (bookmarks) at its level. Without a <see cref="PdfFlowParagraph.Style"/> it is set bold,
/// in the default family, at 24, 20, 16, 14, 12 or 11 points for levels 1 to 6.
/// </summary>
public sealed record PdfFlowHeading : PdfFlowParagraph
{
    /// <summary>A heading of one run.</summary>
    public PdfFlowHeading(int level, string text) : base(text)
    {
        Level = level;
        SpaceBefore = 12;
    }

    /// <summary>A heading of the given runs.</summary>
    public PdfFlowHeading(int level, IEnumerable<PdfFlowRun> runs) : base(runs)
    {
        Level = level;
        SpaceBefore = 12;
    }

    /// <summary>The level, 1 (top) to 6.</summary>
    public int Level { get; init; } = 1;

    /// <summary>Whether the heading is added to the document outline.</summary>
    public bool InOutline { get; init; } = true;
}

/// <summary>An image, as wide as it is in pixels at 96 dpi unless <see cref="Width"/> is set, never wider than the space it is in.</summary>
/// <param name="Image">The pixels.</param>
public sealed record PdfFlowImage(PdfCreateImage Image) : PdfFlowBlock
{
    /// <summary>The width in points, or null; the height follows the image's aspect ratio.</summary>
    public double? Width { get; init; }

    /// <summary>The horizontal position; <see cref="PdfFlowAlignment.Justify"/> is read as left.</summary>
    public PdfFlowAlignment Alignment { get; init; }

    /// <summary>Space above, in points.</summary>
    public double SpaceBefore { get; init; }

    /// <summary>Space below, in points.</summary>
    public double SpaceAfter { get; init; } = 6;
}

/// <summary>A list item: blocks, the first of which gets the item's bullet or number.</summary>
/// <param name="Content">The item's blocks; a <see cref="PdfFlowList"/> among them nests.</param>
public sealed record PdfFlowListItem(IReadOnlyList<PdfFlowBlock> Content)
{
    /// <summary>An item of one paragraph.</summary>
    public PdfFlowListItem(string text) : this([new PdfFlowParagraph(text) { SpaceAfter = 2 }]) { }
}

/// <summary>A bulleted or numbered list.</summary>
/// <param name="Items">The items.</param>
public sealed record PdfFlowList(IReadOnlyList<PdfFlowListItem> Items) : PdfFlowBlock
{
    /// <summary>Numbered (1., 2., …) instead of bulleted.</summary>
    public bool Ordered { get; init; }

    /// <summary>The first number.</summary>
    public int Start { get; init; } = 1;

    /// <summary>The indent of the items' text from the list's left edge, in points.</summary>
    public double Indent { get; init; } = 18;

    /// <summary>The style of the bullets and numbers; null for the document's default.</summary>
    public PdfFlowStyle? MarkerStyle { get; init; }

    /// <summary>The bullet of an unordered list.</summary>
    public string Bullet { get; init; } = "•";

    /// <summary>Space below the list, in points.</summary>
    public double SpaceAfter { get; init; } = 6;
}

/// <summary>A column width: in points, or a share of the width the fixed columns leave.</summary>
/// <param name="Value">Points, or the share.</param>
/// <param name="Relative">Whether <paramref name="Value"/> is a share.</param>
public readonly record struct PdfFlowColumn(double Value, bool Relative)
{
    /// <summary>A column of a fixed width in points.</summary>
    public static PdfFlowColumn Points(double points) => new(points, false);

    /// <summary>A column that takes <paramref name="share"/> parts of the width left by the fixed columns.</summary>
    public static PdfFlowColumn Share(double share = 1) => new(share, true);
}

/// <summary>A table cell.</summary>
/// <param name="Content">The cell's blocks (paragraphs, lists, images, tables).</param>
public sealed record PdfFlowCell(IReadOnlyList<PdfFlowBlock> Content)
{
    /// <summary>A cell of one paragraph.</summary>
    public PdfFlowCell(string text) : this([new PdfFlowParagraph(text) { SpaceAfter = 0 }]) { }

    /// <summary>The number of columns the cell covers.</summary>
    public int ColumnSpan { get; init; } = 1;

    /// <summary>The cell's fill, or null for the row's.</summary>
    public PdfFlowColor? Background { get; init; }
}

/// <summary>A table row.</summary>
/// <param name="Cells">The cells, left to right.</param>
public sealed record PdfFlowRow(IReadOnlyList<PdfFlowCell> Cells)
{
    /// <summary>A row of one-paragraph cells.</summary>
    public PdfFlowRow(params string[] texts) : this(texts.Select(t => new PdfFlowCell(t)).ToList()) { }

    /// <summary>The fill of the row's cells, or null.</summary>
    public PdfFlowColor? Background { get; init; }
}

/// <summary>
/// A table. Rows go to the next page whole when they do not fit; a row taller than a page is split
/// between the lines of its cells. The first <see cref="HeaderRows"/> rows are repeated at the top of
/// each page the table continues on.
/// </summary>
/// <param name="Rows">The rows.</param>
public sealed record PdfFlowTable(IReadOnlyList<PdfFlowRow> Rows) : PdfFlowBlock
{
    /// <summary>The column widths; empty for equal shares of the width.</summary>
    public IReadOnlyList<PdfFlowColumn> Columns { get; init; } = [];

    /// <summary>The number of header rows.</summary>
    public int HeaderRows { get; init; }

    /// <summary>The space between a cell's border and its content, in points.</summary>
    public double CellPadding { get; init; } = 4;

    /// <summary>The width of the cell borders in points; 0 for none.</summary>
    public double BorderWidth { get; init; } = 0.5;

    /// <summary>The colour of the cell borders.</summary>
    public PdfFlowColor BorderColor { get; init; } = PdfFlowColor.Black;

    /// <summary>Space above, in points.</summary>
    public double SpaceBefore { get; init; }

    /// <summary>Space below, in points.</summary>
    public double SpaceAfter { get; init; } = 6;
}

/// <summary>A horizontal line across the space it is in.</summary>
public sealed record PdfFlowRule : PdfFlowBlock
{
    /// <summary>The thickness in points.</summary>
    public double Thickness { get; init; } = 0.5;

    /// <summary>The colour.</summary>
    public PdfFlowColor Color { get; init; } = PdfFlowColor.Black;

    /// <summary>Space above and below, in points.</summary>
    public double Space { get; init; } = 6;
}

/// <summary>Empty vertical space.</summary>
/// <param name="Height">The height in points.</param>
public sealed record PdfFlowSpacer(double Height) : PdfFlowBlock;

/// <summary>Starts a new page.</summary>
public sealed record PdfFlowPageBreak : PdfFlowBlock;

/// <summary>Page margins in points.</summary>
public sealed record PdfFlowMargins(double Left, double Top, double Right, double Bottom)
{
    /// <summary>The same margin on every side.</summary>
    public static PdfFlowMargins Uniform(double points) => new(points, points, points, points);
}

/// <summary>What <see cref="PdfFlowDocument.Write"/> produced.</summary>
/// <param name="Pages">The number of pages.</param>
/// <param name="OutlineEntries">The number of headings in the outline.</param>
public sealed record PdfFlowResult(int Pages, int OutlineEntries);
